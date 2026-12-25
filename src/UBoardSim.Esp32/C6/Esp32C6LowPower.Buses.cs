// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP-IDF's lp_uart_reg.h, lp_i2c_reg.h, lpperi_reg.h, and lp_clkrst_reg.h, and an ESP32-C6
// (tools/measurements/c6_low_power_buses).

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The LP UART and the LP I2C, which both cores can use (Arduino's Serial2 and Wire1): the HP system's peripherals with FIFOs of 16 bytes,
/// clocked by LP_FAST_CLK or half the crystal's clock (LP_CLKRST_LPPERI bits 31 and 30) and wired to LP_IO's pins, the UART's TXD GPIO5, RXD
/// GPIO4, RTS GPIO2, CTS GPIO3, and DTR GPIO0, and the I2C's SDA GPIO6 and SCL GPIO7. The rising edges of the UART's RXD can wake the LP core.
/// </summary>
public sealed partial class Esp32C6LowPower
{
    /// <summary>The signals' numbers for the pins' model, after the GPIO matrix's.</summary>
    public const uint TxSignal = 256, RtsSignal = 257, DtrSignal = 258, SdaSignal = 259, SclSignal = 260, RxSignal = 261, CtsSignal = 262;

    const uint LowPowerClocks = 0x0400, PeripheralClocks = 0x0428, PeripheralReset = 0x2804, UartWakeControl = 0x281C;
    const uint UartReset = 1u << 26, I2cReset = 1u << 28;
    const uint WakeFlagClear = 1, WakeFlag = 1u << 1, WakeEnable = 1u << 29;
    const ulong CrystalHalfHz = 20_000_000, RcFastHz = 17_500_000;

    /// <summary>The LP UART.</summary>
    public Esp32C6LowPowerUart Uart { get; } = new() { ResetValues = Esp32C6ResetValues.LowPowerUart };

    /// <summary>The LP I2C.</summary>
    public I2c I2c { get; } = new() { OnLines = true, MasterOnly = true, Clearing = I2c.BusClearing.PulsesAtOnce, FifoBytes = 16, ResetValues = Esp32C6ResetValues.LowPowerI2c };

    /// <summary>LP_FAST_CLK, which LP_CLKRST_LP_CLK_CONF's FAST_CLK_SEL (bit 2) picks.</summary>
    public ulong FastClockHz => 0 != (Get(LowPowerClocks) & 1u << 2) ? CrystalHalfHz : RcFastHz;

    // The RXD's rising edges since UART_WAKEUP_EN was set, and whether they were enough. That stays until the program clears the enable.
    uint wakeupEdges;
    bool uartWakes;

    ulong PeripheralClock(int select) => 0 != (Get(PeripheralClocks) >> select & 1) ? CrystalHalfHz : FastClockHz;

    void ConnectBuses()
    {
        Uart.SourceHz = () => PeripheralClock(31);
        I2c.SourceHz = () => PeripheralClock(30);
        Uart.ModuleReset();
        I2c.ModuleReset();
    }

    void ResetPeripherals(uint value)
    {
        uint begun = value & ~Get(PeripheralReset);
        Set(PeripheralReset, value);
        if (0 != (begun & UartReset)) Uart.ModuleReset();
        if (0 != (begun & I2cReset)) I2c.ModuleReset();
    }

    void WriteUartWakeControl(uint value)
    {
        uint flag = 0 != (value & WakeFlagClear) ? 0 : Get(UartWakeControl) & WakeFlag;
        Set(UartWakeControl, value & ~(WakeFlagClear | WakeFlag) | flag);
        if (0 != (value & WakeEnable)) return;
        wakeupEdges = 0;
        uartWakes = false;
    }

    void CountWakeupEdge(int pin, bool level)
    {
        if (!level || 0 == (Get(UartWakeControl) & WakeEnable) || PeripheralInput(RxSignal) != pin) return;
        ++wakeupEdges;
        if (uartWakes || Uart.WakeupEdges() is not uint needed || wakeupEdges < needed) return;
        uartWakes = true;
        Set(UartWakeControl, Get(UartWakeControl) | WakeFlag);
    }
}

/// <summary>
/// The ESP32-C6's LP UART: the chip's other UARTs (<see cref="Esp32C6Uart"/>) with FIFOs of 16 characters and room for 4 more on their way,
/// counts and thresholds without their lowest three bits, and a clock without a divider before the baud rate's. After an overflow a real
/// one's FIFOs give characters again that were read before; here they keep their order.
/// </summary>
public sealed class Esp32C6LowPowerUart : Esp32C6Uart
{
    const int Characters = 16 + 4;

    /// <summary>The clock's frequency in Hz.</summary>
    public Func<double> SourceHz { get; set; } = () => 20e6;

    protected override (double Hz, uint Prescaler) ClockSource(double apb) => (SourceHz(), 1);

    protected override int ReceiveFifoSize => Characters;

    protected override int TransmitFifoSize => Characters;

    protected override int CountShift => 3;

    // It has no baud rate detection.
    public override uint Read(uint offset) => offset is >= 0x70 and <= 0x84 ? 0 : base.Read(offset);
}
