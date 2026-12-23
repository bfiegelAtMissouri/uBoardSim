// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;
using Esp32Chip = UBoardSim.Esp32.Classic.Esp32;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's pads (ESP32 Technical Reference Manual chapter 6): edge interrupts on what the chip itself drives,
/// the configurations at reset, and the RTC side with its pull resistors, its outputs, and pad hold.
/// </summary>
public class Esp32ClassicPadTests
{
    const uint Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, Rtc = 0x3FF4_8000, Rmt = 0x3FF5_6000;
    const uint Out = Gpio + 0x04, OutSet = Gpio + 0x08, OutClear = Gpio + 0x0C, EnableSet = Gpio + 0x24, Input = Gpio + 0x3C,
        Status = Gpio + 0x44, StatusClear = Gpio + 0x4C, Pin0 = Gpio + 0x88, OutSelect0 = Gpio + 0x530;
    const uint InputOn = 1u << 9, MatrixFunction = 2u << 12;
    const uint Pad4 = IoMux + 0x48, Pad5 = IoMux + 0x6C, TouchPad0 = Rtc + 0x494;

    static Esp32Peripherals New() => new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);

    [Fact(DisplayName = "ESP32: an edge interrupt sees the levels GPIO_OUT drives on its own pin: rising, falling, or both by INT_TYPE")]
    public void OutputEdges()
    {
        var peripherals = New();
        peripherals.Write32(Pad4, MatrixFunction | InputOn);
        peripherals.Write32(EnableSet, 1u << 4);
        const uint pin = Pin0 + 4 * 4, bit = 1u << 4;
        // INT_TYPE, and whether a rising and a falling edge set the status.
        foreach (var (type, rising, falling) in new[] { (1u, true, false), (2u, false, true), (3u, true, true), (0u, false, false) })
        {
            peripherals.Write32(pin, type << 7 | 1u << 15);                    // the PRO CPU's interrupt
            Assert.Equal(0u, peripherals.Read32(Status) & bit);
            foreach (var (register, isEdge) in new[] { (OutSet, rising), (OutClear, falling) })
            {
                peripherals.Write32(register, bit);
                Assert.Equal(isEdge, 0 != (peripherals.Read32(Status) & bit));
                Assert.Equal(isEdge, 0 != (peripherals.SourceStatus(0)[0] & (1u << Esp32Peripherals.SourceGpio)));
                peripherals.Write32(StatusClear, bit);
            }
        }
        // A pin that gets its interrupt type while high starts from there, and one whose input is off sees nothing.
        peripherals.Write32(OutSet, bit);
        peripherals.Write32(pin, 1u << 7);
        Assert.Equal(0u, peripherals.Read32(Status));
        peripherals.Write32(OutClear, bit);
        peripherals.Write32(Pad4, MatrixFunction);
        peripherals.Write32(OutSet, bit);
        Assert.Equal(0u, peripherals.Read32(Status));
    }

    [Fact(DisplayName = "ESP32: an edge interrupt sees an RMT channel's symbols on its own pin, each when its level changes")]
    public void SignalEdges()
    {
        var peripherals = New();
        peripherals.Write32(Pad4, MatrixFunction | InputOn);
        peripherals.Write32(EnableSet, 1u << 4);
        peripherals.Write32(OutSelect0 + 4 * 4, Esp32Peripherals.SignalRmt0);
        peripherals.Write32(Pin0 + 4 * 4, 2u << 7);                            // falling
        // One symbol at 1 MHz of the 80 MHz APB clock: 100 us high, 50 us low.
        ulong Microseconds(ulong count) => count * Esp32Peripherals.ReferenceHz / 1_000_000;
        peripherals.Write32(Rmt + 0x24, 0xF20 | 1u << 17);
        peripherals.Write32(Rmt + 0x20, 0x0110_0000 | 80);
        peripherals.Write32(Rmt + 0xF0, 1);
        peripherals.Write32(Rmt + 0x800, 100 | 1u << 15 | 50u << 16);
        peripherals.Write32(Rmt + 0x804, 0);
        peripherals.Tick(Microseconds(100));                                   // APB_CLK is 40 MHz before the PLL runs
        peripherals.Write32(Rmt + 0x24, 0xF21 | 1u << 17);
        double apbMicrosecond = 80e6 / peripherals.ApbHz;
        peripherals.Tick((ulong)(Microseconds(99) * apbMicrosecond));
        Assert.Equal(0u, peripherals.Read32(Status));
        Assert.InRange(peripherals.CyclesUntilDeadline()!.Value, 0ul, (ulong)(Microseconds(1) * apbMicrosecond));
        peripherals.Tick((ulong)(Microseconds(2) * apbMicrosecond));
        Assert.Equal(1u << 4, peripherals.Read32(Status));
    }

    [Fact(DisplayName = "ESP32: the IO_MUX registers reset to the manual's pad configurations, and the sigma-delta registers to the header's")]
    public void PadsAtReset()
    {
        var peripherals = New();
        Assert.Equal(0xB00u, peripherals.Read32(IoMux + 0x44));                // GPIO0: input, pull-up, FUN_DRV 2
        Assert.Equal(0xA80u, peripherals.Read32(Pad4));                        // GPIO4: input, pull-down
        Assert.Equal(0xA00u, peripherals.Read32(IoMux + 0x70));                // GPIO18: input
        Assert.Equal(0x800u, peripherals.Read32(IoMux + 0x24));                // GPIO25: input off
        Assert.Equal(0u, peripherals.Read32(IoMux + 0x14));                    // GPIO34: input off, no output driver
        Assert.Equal(0u, peripherals.Read32(Gpio + 0x40) & (1u << 2));         // so GPIO_IN1 reads 0 for it
        Assert.Equal(1u << 5, peripherals.Read32(Input) & (1u << 5 | 1u << 4)); // GPIO5 is pulled up and GPIO4 down
        Assert.Equal(0xFF00u, peripherals.Read32(Gpio + 0xF1C));               // GPIO_SIGMADELTA7
    }

    [Fact(DisplayName = "ESP32: a pad with an RTC GPIO takes its pulls from RTC_IO, as gpio_pulldown_en sets them, and another pad from IO_MUX")]
    public void PullResistors()
    {
        var peripherals = New();
        bool High(int pin) => 0 != (peripherals.Read32(Input) & (1u << pin));
        const uint RtcPullUp = 1u << 27, RtcPullDown = 1u << 28;
        peripherals.Write32(Pad4, MatrixFunction | InputOn | 1u << 7);         // IO_MUX's pull-down does nothing there
        peripherals.Write32(TouchPad0, RtcPullUp);
        Assert.True(High(4));
        peripherals.Write32(TouchPad0, RtcPullDown);
        Assert.False(High(4));
        peripherals.Write32(Pad5, MatrixFunction | InputOn | 1u << 7);
        Assert.False(High(5));
        peripherals.Write32(Pad5, MatrixFunction | InputOn | 1u << 8);
        Assert.True(High(5));
    }

    [Fact(DisplayName = "ESP32: MUX_SEL gives a pad to RTC_GPIO_OUT and RTC_GPIO_IN, which keep it through a deep sleep; a digital pad lets go unless it is on hold, and a hold outlasts the reset")]
    public void RtcPadsAndHold()
    {
        var chip = new Esp32Chip();
        var bus = chip.Bus;
        bool? Driven(int pin) => bus.Peripherals.Gpio.Driven(pin);
        // GPIO4 (RTC GPIO 10) as an RTC output, high.
        const uint RtcBit = 1u << (14 + 10);
        bus.Write32(TouchPad0, 1u << 19 | 1u << 13);
        Assert.Null(Driven(4));
        bus.Write32(Rtc + 0x410, RtcBit);
        Assert.False(Driven(4));
        bus.Write32(Rtc + 0x404, RtcBit);
        Assert.True(Driven(4));
        Assert.Equal(RtcBit, bus.Read32(Rtc + 0x424));
        // GPIO18 and GPIO19 as digital outputs, high, GPIO19 on hold; a held pad ignores its registers.
        bus.Write32(EnableSet, 3u << 18);
        bus.Write32(OutSet, 3u << 18);
        bus.Write32(Rtc + 0x474, 1u << 12);
        bus.Write32(OutClear, 1u << 19);
        Assert.True(Driven(19));

        bus.Write32(Rtc + 0x38, 0);
        bus.Write32(Rtc + 0x84, 1u << 31);                                     // DG_WRAP_PD_EN: deep sleep
        bus.Write32(Rtc + 0x18, 1u << 31);
        Assert.Equal((true, null, true), (Driven(4), Driven(18), Driven(19)));

        chip.Reset(5);
        Assert.Equal((true, null, true), (Driven(4), Driven(18), Driven(19)));
        bus.Write32(Rtc + 0x474, 0);
        Assert.Null(Driven(19));
        bus.Write32(Rtc + 0x408, RtcBit);
        Assert.False(Driven(4));
    }
}
