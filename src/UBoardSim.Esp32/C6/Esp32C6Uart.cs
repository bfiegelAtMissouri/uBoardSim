// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP-IDF's uart_reg.h and pcr_reg.h for the ESP32-C6.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// A UART of the ESP32-C6: the ESP32-S3's (<see cref="Uart"/>), sending and receiving bit by bit, with the C6's registers. CONF0's bits
/// after TXD_BRK, the inversions and SW_DTR in CONF1, the software flow control, and the hardware flow control's and the timeout's own
/// registers are rearranged into the S3's. The clock comes from the PCR's UARTn_SCLK_CONF. A register that the UART's clock takes over
/// with REG_UPDATE works from the write on here, and REG_UPDATE reads 0. Each FIFO has 128 bytes. Not modeled: UART_CLK_CONF's core
/// resets, XON_XOFF_STILL_SEND, RX_TOUT_FLOW_DIS, DIS_RX_DAT_OVF, ERR_WR_MASK, the wakeup from sleep by the FIFO or by characters, and the memory and asynchronous FIFOs' status.
/// </summary>
public class Esp32C6Uart : Uart
{
    const uint Config0 = 0x20, Config1 = 0x24, HardwareFlow = 0x2C, SoftwareFlow0 = 0x3C, SoftwareFlow1 = 0x40, Timeout = 0x64,
        MachineStatus = 0x70, PositivePulse = 0x74, NegativePulse = 0x78, LowPulse = 0x7C, HighPulse = 0x80, EdgeCount = 0x84,
        Date = 0x8C, RegisterUpdate = 0x98;

    // The same registers in the ESP32-S3's UART.
    const uint S3FlowConfig = 0x34, S3MachineStatus = 0x6C, S3PositivePulse = 0x70, S3NegativePulse = 0x74, S3LowPulse = 0x28,
        S3HighPulse = 0x2C, S3EdgeCount = 0x30;

    const uint SendXon = 1u << 21, SendXoff = 1u << 22;

    /// <summary>Where the FIFOs' counts and thresholds begin in their fields, whose lowest bits a smaller UART leaves out.</summary>
    protected virtual int CountShift => 0;

    uint Threshold(uint register, int from) => (own.Read(register) >> from & 0xFF) >> CountShift;

    // What the program wrote, by the C6's offsets.
    readonly RegRam own = new();

    public Esp32C6Uart()
    {
        Timed = true;
        ReceiveThresholdMask = 0xFF;
    }

    /// <summary>The rising edges that wake the chip (<see cref="UartWakeup"/>), by UART_SLEEP_CONF2's WK_MODE_SEL (bits 26 and 27):
    /// ACTIVE_THRESHOLD + 3, or a start bit.</summary>
    public uint? WakeupEdges() => (own.Read(0x38) >> 26 & 3) switch { 0 => (own.Read(0x38) & 0x3FF) + 3, 2 => 0, _ => null };

    /// <summary>PCR_UARTn_SCLK_CONF: DIV_A (bits 0 to 5), DIV_B (6 to 11), DIV_NUM (12 to 19), and SEL (20 and 21).</summary>
    public Func<uint> FunctionClock { get; set; } = () => 3 << 20;

    protected override (double Hz, uint Prescaler) ClockSource(double apb)
    {
        uint clock = FunctionClock(), denominator = clock & 0x3F;
        double hz = ((clock >> 20) & 3) switch { 1 => 80_000_000, 2 => 17_500_000, _ => 40_000_000 };
        uint whole = ((clock >> 12) & 0xFF) + 1;
        return (0 == denominator ? hz : hz * whole / (whole + ((clock >> 6) & 0x3F) / (double)denominator), whole);
    }

    protected override int ReceiveFifoSize => FifoBlock;
    protected override int TransmitFifoSize => FifoBlock;

    protected override uint? FlowThreshold => 0 != (own.Read(HardwareFlow) & 0x100) ? Threshold(HardwareFlow, 0) : null;
    protected override double? TimeoutBits => 0 != (own.Read(Timeout) & 1) ? (own.Read(Timeout) >> 2) & 0x3FF : null;

    protected override (uint Threshold, byte Character) Xon => (Threshold(SoftwareFlow1, 0), (byte)own.Read(SoftwareFlow0));
    protected override (uint Threshold, byte Character) Xoff =>
        (Threshold(SoftwareFlow1, 8), (byte)(own.Read(SoftwareFlow0) >> 8));

    protected override void Clear()
    {
        own.ModuleReset();
        base.Clear();
    }

    /// <summary>CONF0 and CONF1's line controls, as the ESP32-S3's CONF0.</summary>
    uint S3Config0()
    {
        uint conf0 = own.Read(Config0), conf1 = own.Read(Config1);
        uint Move(uint register, int from, int bits, int to) => ((register >> from) & ((1u << bits) - 1)) << to;
        return conf0 & 0x3F
            | Move(conf0, 6, 1, 8)      // TXD_BRK
            | Move(conf0, 7, 7, 9)      // IRDA_DPLX to IRDA_RX_INV, LOOPBACK, TX_FLOW_EN
            | Move(conf0, 14, 1, 16)    // IRDA_EN
            | Move(conf0, 15, 1, 19)    // RXD_INV
            | Move(conf0, 16, 1, 22)    // TXD_INV
            | Move(conf0, 19, 1, 27)    // AUTOBAUD_EN
            | Move(conf0, 21, 1, 6)     // SW_RTS
            | Move(conf0, 22, 2, 17)    // RXFIFO_RST, TXFIFO_RST
            | Move(conf1, 16, 2, 20)    // CTS_INV, DSR_INV
            | Move(conf1, 18, 2, 23)    // RTS_INV, DTR_INV
            | Move(conf1, 20, 1, 7);    // SW_DTR
    }

    public override uint Read(uint offset) => offset switch
    {
        0x1C when 0 != CountShift => base.Read(offset) is var status ? status & ~0x3FF_03FFu | (status & 0xFF) << CountShift | (status >> 16 & 0xFF) << 16 + CountShift : 0,
        <= 0x10 or 0x1C => base.Read(offset),
        MachineStatus => base.Read(S3MachineStatus),
        PositivePulse => Pulse(S3PositivePulse),
        NegativePulse => Pulse(S3NegativePulse),
        LowPulse => Pulse(S3LowPulse),
        HighPulse => Pulse(S3HighPulse),
        EdgeCount => base.Read(S3EdgeCount),
        Date => 0x0220_1260,
        RegisterUpdate => 0,
        _ => own.Read(offset),
    };

    // The shortest pulses read their longest count until the baud rate detection has begun.
    uint Pulse(uint register) => null == ShortestPeriods ? LongestPulse : base.Read(register);

    public override WriteEffect Write(uint offset, uint value)
    {
        own.Set(offset, value);
        switch (offset)
        {
            case Config0 or Config1:
                base.Write(Config0, S3Config0());
                if (Config1 == offset) base.Write(Config1, Threshold(Config1, 0) | Threshold(Config1, 8) << 8);
                break;
            case HardwareFlow or Timeout: ReceiveCountChanged(); break;
            case SoftwareFlow0 or SoftwareFlow1:
                base.Write(S3FlowConfig, (own.Read(SoftwareFlow0) >> 17) & 0xF);
                if (SoftwareFlow0 != offset) break;
                if (0 != (value & SendXon)) SendControl(Xon.Character);
                if (0 != (value & SendXoff)) SendControl(Xoff.Character);
                break;
            // The FIFO, the interrupts, CLKDIV, RX_FILT, and TXBRK_CONF to AT_CMD_CHAR are where the ESP32-S3 has them.
            case <= 0x18 or (>= 0x44 and <= 0x5C): base.Write(offset, value); break;
        }
        return WriteEffect.None;
    }
}
