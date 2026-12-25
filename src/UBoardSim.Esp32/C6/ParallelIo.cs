// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP-IDF components/soc/esp32c6/register/soc/parl_io_reg.h and components/hal/esp32c6/include/hal/parlio_ll.h.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The ESP32-C6's parallel IO controller (PARL_IO): a transmitter that puts 1, 2, 4, 8, or 16 bits on its data lines at each clock, and a
/// receiver that takes as many, both through the GDMA. Their clocks come from the PCR. They work as an ESP32-C6's did
/// (tools/measurements/c6_parallel_io). This part has the registers, the clocks, and the signals.
/// </summary>
public sealed partial class ParallelIo : EspDevice
{
    const uint RxConfig0 = 0x00, RxConfig1 = 0x04, TxConfig0 = 0x08, TxConfig1 = 0x0C, Status = 0x10;
    const uint IntEna = 0x14, IntRaw = 0x18, IntSt = 0x1C, IntClr = 0x20, Version = 0x3FC;

    /// <summary>The interrupts' bits: the transmitter had no data, the receiver no room, and a transaction's last data are out.</summary>
    public const uint TxFifoEmpty = 1, RxFifoFull = 2, TxEof = 4;

    /// <summary>The GPIO matrix's signals: the data lines, the receiver's clock, and the transmitter's.</summary>
    const uint FirstData = 47, RxClockSignal = 69, TxClockSignal = 70;
    const int DataLines = 16, ValidLine = 15;

    const double TicksPerSecond = 80_000_000;

    // The fields of PCR_PARL_CLK_RX_CONF and PCR_PARL_CLK_TX_CONF.
    const uint ClockEnable = 1u << 18, ClockReset = 1u << 19;
    const uint External = 3;

    readonly RegRam registers = new();
    uint interruptRaw;
    Gpio? pins;

    // In ticks of 80 MHz, and at the end of the stretch before.
    double now, settled;

    /// <summary>PCR_PARL_CLK_RX_CONF and PCR_PARL_CLK_TX_CONF.</summary>
    public Func<(uint Rx, uint Tx)> ClockRegisters { get; set; } = () => (0, 0);

    public override ClockDomain? Clock => ClockDomain.Pll80;

    public override ulong InterruptSources => 0 != (interruptRaw & registers.Read(IntEna)) ? 1ul : 0ul;

    bool Has(uint register, int bit) => 0 != (registers.Read(register) & 1u << bit);

    int Field(uint register, int shift, int bits) => (int)(registers.Read(register) >> shift & (1u << bits) - 1);

    // BUS_WID_SEL: 0 16 bits, 1 8, 2 4, 3 2, and 4 1.
    static int Width(int selection) => 16 >> Math.Min(4, selection);

    /// <summary>A clock's ticks a cycle: its source (0 the 40 MHz crystal, 1 240 MHz, 2 RC_FAST) over DIV_NUM + 1.</summary>
    static double Period(uint conf) => ((conf & 0xFFFF) + 1) * TicksPerSecond / ((conf >> 16 & 3) switch { 0 => 40e6, 1 => 240e6, _ => 17.5e6 });

    static bool FromPin(uint conf) => External == (conf >> 16 & 3);

    protected override void Clear()
    {
        registers.ModuleReset();
        interruptRaw = 0;
        ResetTransmitter();
        ClearReceived();
        fresh = true;
    }

    /// <summary>The PCR's clock registers were written.</summary>
    public void ClocksChanged()
    {
        var (rx, tx) = ClockRegisters();
        if (0 != (tx & ClockReset)) ResetTransmitter();
        if (0 != (rx & ClockReset)) RestartReceiver();
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case Status:
                return Ready() ? 1u << 31 : 0;
            case IntRaw:
                return interruptRaw;
            case IntSt:
                return interruptRaw & registers.Read(IntEna);
            default:
                return registers.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case RxConfig0:
                WriteReceiver(value);
                break;
            case RxConfig1:
                registers.Write(offset, value & 0xFFFF_F008); // RX_REG_UPDATE ends at once
                break;
            case TxConfig0:
                WriteTransmitter(value);
                break;
            case TxConfig1:
                registers.Write(offset, value & 0xFFFF_0000);
                Rest();
                break;
            case IntEna:
                registers.Write(offset, value & 7);
                break;
            case IntClr:
                interruptRaw &= ~value;
                break;
            case IntRaw or IntSt or Status:
                break;
            default:
                registers.Write(offset, value);
                break;
        }
        return WriteEffect.None;
    }

    /// <summary>Puts the controller's signals on the GPIO matrix.</summary>
    internal void Connect(Gpio gpio)
    {
        pins = gpio;
        for (int n = 0; DataLines > n; ++n)
        {
            int line = n;
            gpio.ConnectSignal(FirstData + (uint)n, () => 0 != (shown & 1u << line));
        }
        gpio.ConnectSignal(TxClockSignal, ClockLevel);
        gpio.ListenOn(Enumerable.Range((int)FirstData, DataLines).Append((int)RxClockSignal).Append((int)TxClockSignal));
    }

    /// <summary>A pin's level has changed, so many seconds ago.</summary>
    internal void PinChanged(double age)
    {
        double at = now - age * TicksPerSecond;
        FollowTransmitClock(at);
        FollowReceiver(at);
    }

    public override void Tick(ulong ticks)
    {
        // The edges of the stretch before have reached the receiver by now.
        SampleUntil(now);
        settled = now;
        now += ticks;
        MoveTransmitter();
    }

    public override ulong? NextDeadline
    {
        get
        {
            double next = Math.Min(TransmitterDeadline, ReceiverDeadline);
            return double.IsFinite(next) ? (ulong)Math.Max(1, Math.Ceiling(next)) : null;
        }
    }
}
