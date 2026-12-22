// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/twi.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "TWI - 2-wire
// Serial Interface" (I2C).

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// The devices on the I2C bus, as seen by the TWI in master mode. Each method starts a bus action; the handler
/// finishes it by calling the matching <c>Complete</c> method of <see cref="AvrTwi"/>.
/// </summary>
public interface ITwiEventHandler
{
    /// <summary>A START (or a repeated START) condition; finish with <see cref="AvrTwi.CompleteStart"/>.</summary>
    void Start(bool repeated);

    /// <summary>A STOP condition; finish with <see cref="AvrTwi.CompleteStop"/>.</summary>
    void Stop();

    /// <summary>SLA+W or SLA+R sent; finish with <see cref="AvrTwi.CompleteConnect"/>, passing whether a device acknowledged.</summary>
    void ConnectToSlave(byte address, bool write);

    /// <summary>A data byte sent; finish with <see cref="AvrTwi.CompleteWrite"/>, passing whether the device acknowledged.</summary>
    void WriteByte(byte value);

    /// <summary>A data byte requested, to be answered with ACK when <paramref name="ack"/> is true; finish with
    /// <see cref="AvrTwi.CompleteRead"/>.</summary>
    void ReadByte(bool ack);
}

/// <summary>A bus with no devices: START and STOP complete, and every address and byte gets NACK.</summary>
public class NoopTwiEventHandler(AvrTwi twi) : ITwiEventHandler
{
    protected AvrTwi Twi { get; } = twi;

    public virtual void Start(bool repeated) => Twi.CompleteStart();

    public virtual void Stop() => Twi.CompleteStop();

    public virtual void ConnectToSlave(byte address, bool write) => Twi.CompleteConnect(false);

    public virtual void WriteByte(byte value) => Twi.CompleteWrite(false);

    public virtual void ReadByte(bool ack) => Twi.CompleteRead(0xFF);
}

/// <summary>A TWI's interrupt vector and register addresses.</summary>
public sealed record AvrTwiConfig
{
    public required byte TwiInterrupt { get; init; }

    public required int TWBR { get; init; }
    public required int TWCR { get; init; }
    public required int TWSR { get; init; }
    public required int TWDR { get; init; }
    public required int TWAR { get; init; }
    public required int TWAMR { get; init; }

    // The SDA and SCL pins: the PORTx address of the port (0 means not connected), and the pin number.
    public int SdaPort { get; init; }
    public int SdaPin { get; init; }
    public int SclPort { get; init; }
    public int SclPin { get; init; }
}

/// <summary>The ATmega328P's TWI. SDA is PC4 (A4) and SCL is PC5 (A5).</summary>
public static class AvrTwiConfigs
{
    public static readonly AvrTwiConfig Twi = new()
    {
        TwiInterrupt = 0x30,
        TWBR = 0xB8,
        TWSR = 0xB9,
        TWAR = 0xBA,
        TWDR = 0xBB,
        TWCR = 0xBC,
        TWAMR = 0xBD,
        SdaPort = AvrPortConfigs.PortC.PORT,
        SdaPin = 4,
        SclPort = AvrPortConfigs.PortC.PORT,
        SclPin = 5,
    };
}

/// <summary>
/// The TWI (I2C). In master transmitter and master receiver modes, bus actions go to <see cref="EventHandler"/>,
/// which decides how long each takes. The slave modes and arbitration are in AvrTwi.Slave.cs.
/// </summary>
public sealed partial class AvrTwi
{
    /// <summary>Schedules a clock event in this peripheral's clock domain, which the sleep modes and PRR can stop.</summary>
    private void AddClockEvent(Action callback, long cycles) => cpu.Events.Add(callback, cycles, ClockDomain.Twi);

    // TWCR bits
    private const byte TWINT = 0x80; // TWI Interrupt Flag (cleared by writing 1)
    private const byte TWEA = 0x40; // TWI Enable Acknowledge
    private const byte TWSTA = 0x20; // TWI START Condition
    private const byte TWSTO = 0x10; // TWI STOP Condition
    private const byte TWWC = 0x08; // TWI Write Collision Flag (read only)
    private const byte TWEN = 0x04; // TWI Enable
    private const byte TWIE = 0x01; // TWI Interrupt Enable

    // TWSR bits
    private const byte TWS_MASK = 0xF8; // TWI Status (read only)
    private const byte TWPS_MASK = 0x03; // TWI Prescaler

    // Status codes (datasheet tables "Status codes for Master Transmitter Mode" and "... Master Receiver Mode")
    public const byte StatusIdle = 0xF8; // no relevant state information; TWINT = 0
    public const byte StatusStart = 0x08;
    public const byte StatusRepeatedStart = 0x10;
    public const byte StatusSlawAck = 0x18;
    public const byte StatusSlawNack = 0x20;
    public const byte StatusDataSentAck = 0x28;
    public const byte StatusDataSentNack = 0x30;
    public const byte StatusSlarAck = 0x40;
    public const byte StatusSlarNack = 0x48;
    public const byte StatusDataReceivedAck = 0x50;
    public const byte StatusDataReceivedNack = 0x58;

    private readonly AvrCpu cpu;
    private readonly AvrRegister TWCR;
    private readonly AvrRegister TWDR;
    private readonly AvrRegister TWSR;
    private readonly AvrRegister TWBR;
    private readonly AvrRegister TWAR;
    private readonly AvrRegister TWAMR;
    private readonly AvrTwiConfig config;

    /// <summary>The CPU clock frequency now, in hertz: the frequency given to the constructor unless the board sets it
    /// to follow CLKPR.</summary>
    public Func<double> ClockHz { get; init; }

    private readonly AvrInterruptConfig twiInterrupt;

    private bool busy;

    /// <summary>The bus devices. The default has none.</summary>
    public ITwiEventHandler EventHandler { get; set; }

    public AvrTwi(AvrCpu cpu, AvrTwiConfig config, long freqHz)
    {
        this.cpu = cpu;
        this.config = config;
        var io = cpu.Io;
        TWCR = io[config.TWCR];
        TWDR = io[config.TWDR];
        TWSR = io[config.TWSR];
        TWBR = io[config.TWBR];
        TWAR = io[config.TWAR];
        TWAMR = io[config.TWAMR];
        cpu.Io.SetDomain(ClockDomain.Twi, config.TWBR, config.TWCR, config.TWSR, config.TWDR, config.TWAR,
            config.TWAMR);
        ClockHz = () => freqHz;
        EventHandler = new NoopTwiEventHandler(this);
        twiInterrupt = cpu.Interrupts.Add(new AvrInterruptConfig
        {
            Address = config.TwiInterrupt, FlagRegister = (ushort)config.TWCR, FlagMask = TWINT,
            EnableRegister = (ushort)config.TWCR, EnableMask = TWIE,
            KeepsFlag = true, // taking the interrupt does not clear TWINT; the program clears it by writing 1
        });
        Reset();
        AttachBusMonitor();

        TWCR.OnWrite(value =>
        {
            byte oldValue = TWCR.Value;
            // TWINT is cleared by writing 1 and kept by writing 0; TWWC is read only.
            TWCR.Value = (byte)((value & ~(TWINT | TWWC)) | (oldValue & (TWINT | TWWC)));
            if ((value & TWEN) != (oldValue & TWEN))
            {
                TakeOverPins(0 != (value & TWEN));
            }
            bool clearInt = 0 != (value & TWINT);
            cpu.Interrupts.ClearWritten(twiInterrupt, value);
            byte status = Status;
            if (clearInt && 0 != (value & TWEN) && !busy)
            {
                byte twdrValue = TWDR.Value;
                if (SlaveStatus(status))
                {
                    SlaveTwintCleared(value);
                }
                AddClockEvent(() =>
                {
                    if (0 != (value & TWSTA))
                    {
                        if (busBusy && !masterActive)
                        {
                            startPending = true; // another master holds the bus: START when it is free
                            return;
                        }
                        busy = true;
                        masterActive = true;
                        arbitrationLost = false;
                        startRepeated = StatusIdle != status && !SlaveStatus(status) && StatusArbitrationLost != status
                            && StatusBusError != status;
                        EventHandler.Start(startRepeated);
                    }
                    else if (0 != (value & TWSTO))
                    {
                        busy = true;
                        EventHandler.Stop();
                    }
                    else if (StatusStart == status || StatusRepeatedStart == status)
                    {
                        busy = true;
                        EventHandler.ConnectToSlave((byte)(twdrValue >> 1), 0 == (twdrValue & 1));
                    }
                    else if (StatusSlawAck == status || StatusDataSentAck == status)
                    {
                        busy = true;
                        EventHandler.WriteByte(twdrValue);
                    }
                    else if (StatusSlarAck == status || StatusDataReceivedAck == status)
                    {
                        busy = true;
                        EventHandler.ReadByte(0 != (value & TWEA));
                    }
                }, 0);
            }
        });

        // The status bits are read only; only the prescaler bits are written.
        TWSR.OnWrite(value =>
        {
            byte oldValue = TWSR.Value;
            TWSR.Value = (byte)((oldValue & TWS_MASK) | (value & TWPS_MASK));
        });

        // TWDR can be written only while TWINT is set; a write at another time, with TWEN 0 too, sets TWWC
        // and is ignored.
        TWDR.OnWrite(value =>
        {
            if (!TWCR.Has(TWINT))
            {
                TWCR.Set(TWWC);
                return;
            }
            TWCR.Clear(TWWC);
            TWDR.Value = value;
        });
    }

    /// <summary>Sets the status to "no relevant state information" (0xF8) with TWINT clear, as after reset.</summary>
    public void Reset()
    {
        busy = false;
        ResetSlave();
        TakeOverPins(false);
        TWSR.Value = StatusIdle;
        TWCR.Value = 0;
        TWDR.Value = 0xFF;
        WasReset?.Invoke();
    }

    /// <summary>Raised after a reset, for the bus to stop clocking.</summary>
    public event Action? WasReset;

    /// <summary>The bit rate prescaler from TWPS1:0.</summary>
    public int Prescaler => (TWSR.Value & TWPS_MASK) switch
    {
        0 => 1,
        1 => 4,
        2 => 16,
        _ => 64,
    };

    /// <summary>The SCL frequency in hertz (datasheet section "Bit Rate Generator Unit").</summary>
    private AvrIoPort? SdaPort => cpu.GpioByPort.GetValueOrDefault(config.SdaPort);

    private AvrIoPort? SclPort => cpu.GpioByPort.GetValueOrDefault(config.SclPort);

    /// <summary>
    /// With TWEN set, the TWI takes over SDA and SCL as open-drain lines: each is released (an input, so the pull-up
    /// holds it high) until the TWI drives it low. With TWEN clear, the pins are the port's again.
    /// </summary>
    private void TakeOverPins(bool enabled)
    {
        SdaPort?.PeripheralOverridePin(config.SdaPin, enabled ? false : null, null);
        SclPort?.PeripheralOverridePin(config.SclPin, enabled ? false : null, null);
        // The bus monitor starts from the lines as they are, whatever changed while it was off (a reset of the port).
        lastSda = SdaPort?.PinLevel(config.SdaPin) ?? true;
        lastScl = SclPort?.PinLevel(config.SclPin) ?? true;
    }

    /// <summary>Drives SDA low (<paramref name="low"/> true) or releases it, while the TWI is enabled.</summary>
    public void DriveSda(bool low) => DriveLine(SdaPort, config.SdaPin, low);

    /// <summary>Drives SCL low (<paramref name="low"/> true) or releases it, while the TWI is enabled.</summary>
    public void DriveScl(bool low) => DriveLine(SclPort, config.SclPin, low);

    private void DriveLine(AvrIoPort? port, int pin, bool low)
    {
        if (TWCR.Has(TWEN))
        {
            port?.PeripheralOverridePin(pin, low ? true : false, low ? false : null);
        }
    }

    /// <summary>The level of SDA as the pin reads it.</summary>
    public bool SdaLevel => SdaPort?.PinLevel(config.SdaPin) ?? true;

    /// <summary>The SDA port and pin, for the bus to apply the level a device drives.</summary>
    public (AvrIoPort? Port, int Pin) Sda => (SdaPort, config.SdaPin);

    /// <summary>The SCL port and pin.</summary>
    public (AvrIoPort? Port, int Pin) Scl => (SclPort, config.SclPin);

    public double SclFrequency => ClockHz() / (16.0 + 2 * TWBR.Value * Prescaler);

    /// <summary>True when the START in progress is a repeated START (the TWI is master of the bus already).</summary>
    private bool startRepeated;

    public void CompleteStart()
    {
        busy = false;
        UpdateStatus(startRepeated ? StatusRepeatedStart : StatusStart);
    }

    /// <summary>Finishes a STOP condition: clears TWSTO and returns to the idle status. TWINT is not set after a STOP.</summary>
    public void CompleteStop()
    {
        busy = false;
        masterActive = false;
        TWCR.Clear(TWSTO);
        TWSR.Value = (byte)((TWSR.Value & ~TWS_MASK) | StatusIdle);
    }

    public void CompleteConnect(bool ack)
    {
        busy = false;
        if (TWDR.Has(1))
        {
            UpdateStatus(ack ? StatusSlarAck : StatusSlarNack);
        }
        else
        {
            UpdateStatus(ack ? StatusSlawAck : StatusSlawNack);
        }
    }

    public void CompleteWrite(bool ack)
    {
        busy = false;
        UpdateStatus(ack ? StatusDataSentAck : StatusDataSentNack);
    }

    public void CompleteRead(byte value)
    {
        busy = false;
        bool ack = TWCR.Has(TWEA);
        TWDR.Value = value;
        UpdateStatus(ack ? StatusDataReceivedAck : StatusDataReceivedNack);
    }

    /// <summary>The status code in TWSR (TWS7:3).</summary>
    public byte Status => (byte)(TWSR.Value & TWS_MASK);

    private void UpdateStatus(byte value)
    {
        TWSR.Value = (byte)((TWSR.Value & ~TWS_MASK) | value);
        cpu.Interrupts.Raise(twiInterrupt);
    }
}
