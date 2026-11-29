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
/// SCL pins, as open-drain lines: the TWI drives a line low or releases it, and the addressed device drives SDA low
/// for its ACK and its 0 data bits. A released line is high if the board has pull-up resistors on it (the Mega's 10 kΩ
/// on D20 and D21), or if the pin's internal pull-up is enabled (the Wire library enables both pins' pull-ups);
/// otherwise nothing pulls it up, and it reads 0, as a floating line does in the simulator. After the acknowledge bit of each byte, the device
/// can hold SCL low (<see cref="II2cDevice.ClockStretchSeconds"/>); the next step then waits for SCL to go high before
/// its first SCL high period. When another master wins the arbitration (see AvrTwi.Slave.cs), the bus clocks out the
/// rest of the byte without driving SDA.
/// </summary>
public sealed class AvrI2cBus : II2cBus, ITwiEventHandler
{
    /// <summary>Schedules a clock event in this peripheral's clock domain, which the sleep modes and PRR can stop.</summary>
    private void AddClockEvent(Action callback, long cycles) => cpu.AddClockEvent(callback, cycles, ClockDomain.Twi);

    private readonly AvrCpu cpu;
    private readonly AvrTwi twi;
    private readonly long freqHz;
    private readonly List<II2cDevice> devices = [];
    private II2cDevice? current;

    /// <summary>The cycle until which a device holds SCL low.</summary>
    private long sclHeldUntil;

    /// <summary>The delay added to the events of the step being scheduled, for a device holding SCL low.</summary>
    private long stretchDelay;

    /// <param name="pullUpResistors">True when the board has pull-up resistors on SDA and SCL.</param>
    public AvrI2cBus(AvrCpu cpu, AvrTwi twi, long freqHz, bool pullUpResistors = true)
    {
        this.cpu = cpu;
        this.twi = twi;
        this.freqHz = freqHz;
        this.pullUpResistors = pullUpResistors;
        twi.EventHandler = this;
        ReleaseDeviceSda();
        var (sclPort, sclPin) = twi.Scl;
        ReleaseLine(sclPort, sclPin);
    }

    /// <summary>
    /// True when the board, or a module wired to the bus, has pull-up resistors on SDA and SCL, which hold a released
    /// line high. Most I2C breakout modules have them; set this when one is wired to a board without them.
    /// </summary>
    public bool PullUpResistors
    {
        get => pullUpResistors;
        set
        {
            pullUpResistors = value;
            var (sdaPort, sdaPin) = twi.Sda;
            var (sclPort, sclPin) = twi.Scl;
            if (!busHoldsSdaLow)
            {
                ReleaseLine(sdaPort, sdaPin);
            }
            if (!busHoldsSclLow)
            {
                ReleaseLine(sclPort, sclPin);
            }
        }
    }

    private bool pullUpResistors;

    // A device on the bus holds the line low.
    private bool busHoldsSdaLow;
    private bool busHoldsSclLow;

    /// <summary>Drives a line low from the bus side (a device).</summary>
    private void HoldLineLow(AvrIoPort? port, int pin, bool sda)
    {
        if (sda)
        {
            busHoldsSdaLow = true;
        }
        else
        {
            busHoldsSclLow = true;
        }
        port?.SetPin(pin, false);
    }

    /// <summary>Stops the bus side (a device) from pulling a line low: the pull-ups, if any, hold it high.</summary>
    private void ReleaseLine(AvrIoPort? port, int pin)
    {
        if (twi.Sda == (port, pin))
        {
            busHoldsSdaLow = false;
        }
        else
        {
            busHoldsSclLow = false;
        }
        if (PullUpResistors)
        {
            port?.SetPin(pin, true);
        }
        else
        {
            port?.ReleasePin(pin);
        }
    }

    public void AddDevice(II2cDevice device) => devices.Add(device);

    public void RemoveDevice(II2cDevice device) => devices.Remove(device);

    /// <summary>CPU cycles per SCL period.</summary>
    private long BitCycles => Math.Max(4, (long)Math.Round(freqHz / twi.SclFrequency));

    /// <summary>Half an SCL period, the time between edges.</summary>
    private long Half => BitCycles / 2;

    /// <summary>A quarter period: SDA changes this long after SCL falls, so it never changes while SCL is high.</summary>
    private long Quarter => Math.Max(1, BitCycles / 4);

    /// <summary>
    /// Runs <paramref name="action"/> <paramref name="offset"/> cycles from now (at once for 0). Offsets after the
    /// step's first SCL release are delayed by <see cref="stretchDelay"/>.
    /// </summary>
    private void At(long offset, Action action)
    {
        if (0 >= offset)
        {
            action();
        }
        else
        {
            AddClockEvent(action, Half >= offset ? offset : offset + stretchDelay);
        }
    }

    /// <summary>
    /// Starts scheduling a step. Each step first releases SCL half a period from now. If a device holds SCL low past
    /// that, SCL stays low on the wire, and the rest of the step waits until the device releases it.
    /// </summary>
    private void BeginStep() => stretchDelay = Math.Max(0, sclHeldUntil - (cpu.Cycles + Half));

    /// <summary>
    /// Schedules the end of a byte's acknowledge bit, <paramref name="offset"/> cycles from now: when SCL falls, the
    /// device may hold it low. The hold is counted from the scheduled cycle, not from the instruction boundary at which
    /// the event runs.
    /// </summary>
    private void StretchAfterAcknowledge(long offset, II2cDevice? device)
    {
        long fallsAt = cpu.Cycles + offset + stretchDelay;
        At(offset, () => Stretch(fallsAt, device));
    }

    private void Stretch(long fallsAt, II2cDevice? device)
    {
        double seconds = device?.ClockStretchSeconds ?? 0;
        long cycles = (long)Math.Round(seconds * freqHz);
        if (0 >= cycles)
        {
            return;
        }
        var (port, pin) = twi.Scl;
        sclHeldUntil = fallsAt + cycles;
        HoldLineLow(port, pin, false);
        AddClockEvent(() => ReleaseLine(port, pin), sclHeldUntil - cpu.Cycles);
    }

    private void DeviceSda(bool low)
    {
        var (port, pin) = twi.Sda;
        if (low)
        {
            HoldLineLow(port, pin, true);
        }
        else
        {
            ReleaseLine(port, pin);
        }
    }

    private void ReleaseDeviceSda() => DeviceSda(false);

    void ITwiEventHandler.Start(bool repeated)
    {
        BeginStep();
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
        BeginStep();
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
        SendByte((byte)((address << 1) | (write ? 0 : 1)), ack, current, () => twi.CompleteConnect(ack));
    }

    void ITwiEventHandler.WriteByte(byte value)
    {
        bool ack = null != current && current.Write(value);
        SendByte(value, ack, current, () => twi.CompleteWrite(ack), BitStretchCycles(current));
    }

    void ITwiEventHandler.ReadByte(bool ack)
    {
        var device = current;
        byte value = device?.Read(ack) ?? 0xFF;
        long stretch = BitStretchCycles(device);
        BeginStep();
        long half = Half;
        long period = 2 * half + stretch;
        At(0, () => twi.DriveSda(false)); // the TWI releases SDA; the device drives the data bits
        for (int bit = 0; 8 > bit; ++bit)
        {
            bool one = 0 != (value & (0x80 >> bit));
            long start = bit * period;
            At(start + Quarter, () => DeviceSda(!one));
            Pulse(start + half, stretch);
        }
        long ackStart = 8 * period;
        At(ackStart + Quarter, () =>
        {
            ReleaseDeviceSda();
            twi.DriveSda(ack); // ACK: the TWI pulls SDA low; NACK: it leaves SDA high
        });
        Pulse(ackStart + half);
        StretchAfterAcknowledge(ackStart + 2 * half, device);
        At(ackStart + 2 * half + Quarter, () => twi.CompleteRead(value));
    }

    /// <summary>Puts a byte on SDA, most significant bit first, then the device's ACK or NACK, with nine SCL pulses.</summary>
    private void SendByte(byte value, bool ack, II2cDevice? device, Action complete, long stretch = 0)
    {
        BeginStep();
        long half = Half;
        long period = 2 * half + stretch;
        for (int bit = 0; 8 > bit; ++bit)
        {
            bool one = 0 != (value & (0x80 >> bit));
            long start = bit * period;
            At(start + Quarter, () =>
            {
                if (!twi.ArbitrationLost)
                {
                    twi.DriveSda(!one);
                }
            });
            Pulse(start + half, stretch);
            At(start + half + stretch + 1, () => twi.CheckArbitration(one)); // SDA as it is while SCL is high
        }
        long ackStart = 8 * period;
        At(ackStart + Quarter, () =>
        {
            if (twi.ArbitrationLost)
            {
                return; // the TWI is no longer the master; it may be the addressed slave
            }
            twi.DriveSda(false); // the TWI releases SDA for the acknowledge bit
            DeviceSda(ack);
        });
        Pulse(ackStart + half);
        StretchAfterAcknowledge(ackStart + 2 * half, device);
        At(ackStart + 2 * half + Quarter, ReleaseDeviceSda);
        At(ackStart + 2 * half + Quarter, () =>
        {
            if (twi.ArbitrationLost)
            {
                current = null;
                twi.CompleteLostArbitration();
            }
            else
            {
                complete();
            }
        });
    }

    /// <summary>The cycles a device holds SCL low before each bit of a data byte.</summary>
    private long BitStretchCycles(II2cDevice? device) =>
        Math.Max(0, (long)Math.Round((device?.BitClockStretchSeconds ?? 0) * freqHz));

    /// <summary>
    /// Releases SCL at <paramref name="offset"/>; a device stretching the clock by <paramref name="stretch"/> cycles
    /// holds it low from the start of the low period until <paramref name="stretch"/> cycles after the release. SCL is
    /// driven low again half a period after it rises.
    /// </summary>
    private void Pulse(long offset, long stretch)
    {
        if (0 >= stretch)
        {
            Pulse(offset);
            return;
        }
        var (port, pin) = twi.Scl;
        At(offset - Half, () => HoldLineLow(port, pin, false));
        At(offset, () => twi.DriveScl(false));
        At(offset + stretch, () => ReleaseLine(port, pin));
        At(offset + stretch + Half, () => twi.DriveScl(true));
    }

    /// <summary>Releases SCL at <paramref name="offset"/> and drives it low again half a period later.</summary>
    private void Pulse(long offset)
    {
        At(offset, () => twi.DriveScl(false));
        At(offset + Half, () => twi.DriveScl(true));
    }
}
