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
/// An AVR TWI peripheral as an I2C bus: the program's START, address, data, and STOP go to the device at the
/// address, and each step finishes after the time it takes at the SCL frequency (9 SCL periods for an address or a
/// data byte with its acknowledge bit, and one for START and STOP).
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
    }

    public void AddDevice(II2cDevice device) => devices.Add(device);

    public void RemoveDevice(II2cDevice device) => devices.Remove(device);

    private long BitCycles => Math.Max(1, (long)Math.Round(freqHz / twi.SclFrequency));

    void ITwiEventHandler.Start(bool repeated) => cpu.AddClockEvent(twi.CompleteStart, BitCycles);

    void ITwiEventHandler.Stop()
    {
        current?.Stop();
        current = null;
        cpu.AddClockEvent(twi.CompleteStop, BitCycles);
    }

    void ITwiEventHandler.ConnectToSlave(byte address, bool write)
    {
        current = devices.FirstOrDefault(device => address == device.Address);
        bool ack = null != current && current.Connect(!write);
        if (!ack)
        {
            current = null;
        }
        cpu.AddClockEvent(() => twi.CompleteConnect(ack), 9 * BitCycles);
    }

    void ITwiEventHandler.WriteByte(byte value)
    {
        bool ack = null != current && current.Write(value);
        cpu.AddClockEvent(() => twi.CompleteWrite(ack), 9 * BitCycles);
    }

    void ITwiEventHandler.ReadByte(bool ack)
    {
        byte value = current?.Read(ack) ?? 0xFF;
        cpu.AddClockEvent(() => twi.CompleteRead(value), 9 * BitCycles);
    }
}
