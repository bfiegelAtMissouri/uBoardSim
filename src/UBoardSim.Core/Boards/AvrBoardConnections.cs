// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Cpu;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>A board header pin connected to one bit of an AVR GPIO port.</summary>
public sealed class AvrDigitalPin : IDigitalPin
{
    private PinDrive lastDrive;

    public AvrDigitalPin(string name, AvrIoPort port, int bit)
    {
        Name = name;
        Port = port;
        Bit = bit;
        lastDrive = Drive;
        port.AddListener((_, _) =>
        {
            var drive = Drive;
            if (drive != lastDrive)
            {
                lastDrive = drive;
                DriveChanged?.Invoke(this);
            }
        });
    }

    public string Name { get; }

    public AvrIoPort Port { get; }

    /// <summary>The bit number in the port, 0 to 7.</summary>
    public int Bit { get; }

    public PinDrive Drive => Port.GetPinState(Bit) switch
    {
        PinState.Low => PinDrive.Low,
        PinState.High => PinDrive.High,
        PinState.InputPullUp => PinDrive.InputPullUp,
        _ => PinDrive.Input,
    };

    public event Action<IDigitalPin>? DriveChanged;

    public void Apply(bool high) => Port.SetPin(Bit, high);
}

/// <summary>An AVR SPI peripheral as a bus: each byte the program sends goes to every device, and the selected one
/// answers on MISO.</summary>
public sealed class AvrSpiBus : ISpiBus
{
    /// <summary>The byte read when no device drives MISO.</summary>
    public const byte IdleMiso = 0xFF;

    private readonly List<ISpiDevice> devices = [];

    public AvrSpiBus(AvrSpi spi)
    {
        spi.OnTransfer = mosi =>
        {
            byte? miso = null;
            foreach (var device in devices.ToArray())
            {
                miso ??= device.Transfer(mosi);
            }
            return miso ?? IdleMiso;
        };
    }

    public void AddDevice(ISpiDevice device) => devices.Add(device);

    public void RemoveDevice(ISpiDevice device) => devices.Remove(device);
}

/// <summary>
/// An AVR TWI peripheral as an I2C bus. The program's START, address, data, and STOP go to the device at the address,
/// and each step finishes after the time it takes at the SCL frequency. The bus also puts each step on the SDA and
/// SCL pins, as open-drain lines held high by pull-up resistors: the TWI drives a line low or releases it, and the
/// addressed device drives SDA low for its ACK and its 0 data bits. Clock stretching and arbitration are not modeled.
/// </summary>
public sealed class AvrI2cBus : II2cBus, ITwiEventHandler
{
    private readonly AvrCpu cpu;
    private readonly AvrTwi twi;
    private readonly long freqHz;
    private readonly List<II2cDevice> devices = [];
    private II2cDevice? current;

    public AvrI2cBus(AvrCpu cpu, AvrTwi twi, long freqHz)
    {
        this.cpu = cpu;
        this.twi = twi;
        this.freqHz = freqHz;
        twi.EventHandler = this;
        ReleaseDeviceSda();
        var (sclPort, sclPin) = twi.Scl;
        sclPort?.SetPin(sclPin, true);
    }

    public void AddDevice(II2cDevice device) => devices.Add(device);

    public void RemoveDevice(II2cDevice device) => devices.Remove(device);

    /// <summary>CPU cycles per SCL period.</summary>
    private long BitCycles => Math.Max(4, (long)Math.Round(freqHz / twi.SclFrequency));

    /// <summary>Half an SCL period, the time between edges.</summary>
    private long Half => BitCycles / 2;

    /// <summary>A quarter period: SDA changes this long after SCL falls, so it never changes while SCL is high.</summary>
    private long Quarter => Math.Max(1, BitCycles / 4);

    /// <summary>Runs <paramref name="action"/> <paramref name="offset"/> cycles from now (at once for 0).</summary>
    private void At(long offset, Action action)
    {
        if (0 >= offset)
        {
            action();
        }
        else
        {
            cpu.AddClockEvent(action, offset);
        }
    }

    private void DeviceSda(bool low)
    {
        var (port, pin) = twi.Sda;
        port?.SetPin(pin, !low);
    }

    private void ReleaseDeviceSda() => DeviceSda(false);

    void ITwiEventHandler.Start(bool repeated)
    {
        long half = Half;
        if (repeated)
        {
            // SCL is low after the last byte: release SDA, then SCL, then pull SDA low while SCL is high.
            At(0, () => twi.DriveSda(false));
            At(half, () => twi.DriveScl(false));
            At(2 * half, () => twi.DriveSda(true));
            At(3 * half, () => twi.DriveScl(true));
            At(4 * half, twi.CompleteStart);
        }
        else
        {
            // SDA falls while SCL is high, then SCL falls.
            At(0, () => twi.DriveSda(true));
            At(half, () => twi.DriveScl(true));
            At(2 * half, twi.CompleteStart);
        }
    }

    void ITwiEventHandler.Stop()
    {
        current?.Stop();
        current = null;
        long half = Half;
        // SDA low while SCL is low, SCL released, then SDA released while SCL is high.
        At(0, () => twi.DriveSda(true));
        At(half, () => twi.DriveScl(false));
        At(2 * half, () => twi.DriveSda(false));
        At(2 * half + Quarter, twi.CompleteStop);
    }

    void ITwiEventHandler.ConnectToSlave(byte address, bool write)
    {
        current = devices.FirstOrDefault(device => address == device.Address);
        bool ack = null != current && current.Connect(!write);
        if (!ack)
        {
            current = null;
        }
        SendByte((byte)((address << 1) | (write ? 0 : 1)), ack, () => twi.CompleteConnect(ack));
    }

    void ITwiEventHandler.WriteByte(byte value)
    {
        bool ack = null != current && current.Write(value);
        SendByte(value, ack, () => twi.CompleteWrite(ack));
    }

    void ITwiEventHandler.ReadByte(bool ack)
    {
        byte value = current?.Read(ack) ?? 0xFF;
        long half = Half;
        At(0, () => twi.DriveSda(false)); // the TWI releases SDA; the device drives the data bits
        for (int bit = 0; 8 > bit; ++bit)
        {
            bool one = 0 != (value & (0x80 >> bit));
            long start = 2 * bit * half;
            At(start + Quarter, () => DeviceSda(!one));
            Pulse(start + half);
        }
        At(16 * half + Quarter, () =>
        {
            ReleaseDeviceSda();
            twi.DriveSda(ack); // ACK: the TWI pulls SDA low; NACK: it leaves SDA high
        });
        Pulse(17 * half);
        At(18 * half + Quarter, () => twi.CompleteRead(value));
    }

    /// <summary>Puts a byte on SDA, most significant bit first, then the device's ACK or NACK, with nine SCL pulses.</summary>
    private void SendByte(byte value, bool ack, Action complete)
    {
        long half = Half;
        for (int bit = 0; 8 > bit; ++bit)
        {
            bool one = 0 != (value & (0x80 >> bit));
            long start = 2 * bit * half;
            At(start + Quarter, () => twi.DriveSda(!one));
            Pulse(start + half);
        }
        At(16 * half + Quarter, () =>
        {
            twi.DriveSda(false); // the TWI releases SDA for the acknowledge bit
            DeviceSda(ack);
        });
        Pulse(17 * half);
        At(18 * half + Quarter, ReleaseDeviceSda);
        At(18 * half + Quarter, complete);
    }

    /// <summary>Releases SCL at <paramref name="offset"/> and drives it low again half a period later.</summary>
    private void Pulse(long offset)
    {
        At(offset, () => twi.DriveScl(false));
        At(offset + Half, () => twi.DriveScl(true));
    }
}
