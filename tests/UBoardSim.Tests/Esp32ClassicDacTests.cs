// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>The classic ESP32's DACs (ESP32 Technical Reference Manual section 31.4): their codes and their cosine generator, which
/// the ADC reads on the same pins.</summary>
public class Esp32ClassicDacTests
{
    const uint Rtc = 0x3FF4_8000, PadDac1 = Rtc + 0x484, PadDac2 = Rtc + 0x488, ToneControl = Rtc + 0x898, WaveControl = Rtc + 0x89C;
    const uint On = 1u << 18 | 1u << 10;

    static Esp32Peripherals New() => new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);

    [Fact(DisplayName = "ESP32: a DAC that is on gives its pin 3.3 V times its code over 255, and ADC2 converts it")]
    public void Codes()
    {
        var peripherals = New();
        peripherals.Write32(WaveControl, 0);
        Assert.Null(peripherals.Dac.Volts(25));
        peripherals.Write32(PadDac1, On | 128u << 19);
        peripherals.Write32(PadDac2, On | 255u << 19);
        Assert.Equal(3.3 * 128 / 255, peripherals.Dac.Volts(25)!.Value, 6);
        Assert.Equal(3.3, peripherals.Dac.Volts(26)!.Value, 6);
        Assert.Null(peripherals.Dac.Volts(27));

        // GPIO25 is ADC2's channel 8, at 12 dB and 12 bits.
        peripherals.Write32(Rtc + 0x838, 0xFFFF_FFFF);
        peripherals.Write32(Rtc + 0x82C, 3u << 2);
        peripherals.Write32(Rtc + 0x890, 1u << 29);
        uint Convert()
        {
            peripherals.Write32(Rtc + 0x894, 1u << (19 + 8) | 1u << 18);
            peripherals.Write32(Rtc + 0x894, 1u << (19 + 8) | 1u << 18 | 1u << 17);
            return peripherals.Read32(Rtc + 0x894) & 0xFFFF;
        }
        Assert.InRange(ClassicAdc.Millivolts(Convert(), 3, true), 1655, 1658);
        peripherals.Rtc.PinVolts = _ => 1.0;
        Assert.InRange(ClassicAdc.Millivolts(Convert(), 3, true), 1655, 1658);
        peripherals.Write32(PadDac1, 0);
        Assert.InRange(ClassicAdc.Millivolts(Convert(), 3, true), 999, 1001);
    }

    [Fact(DisplayName = "ESP32: the DACs' cosine generator gives FSTEP / 65536 of 8 MHz, scaled, offset, held within the codes, and turned over on the other channel")]
    public void Cosine()
    {
        var peripherals = New();
        // Both channels from the generator with the top bit inverted; channel 2 with the other bits instead (180 degrees), at half
        // the swing and offset by 32.
        peripherals.Write32(PadDac1, On);
        peripherals.Write32(PadDac2, On);
        peripherals.Write32(WaveControl, 3u << 24 | 2u << 20 | 3u << 22 | 1u << 18 | 32u << 8);
        peripherals.Write32(ToneControl, 1u << 16 | 8);                        // 976.5625 Hz
        const ulong Quarter = 256 * 240;                                       // 256 us, in reference ticks
        int Code(int pin) => (int)Math.Round(peripherals.Dac.Volts(pin)!.Value * 255 / 3.3);
        var codes = new List<(int, int)>();
        for (int quarter = 0; 5 > quarter; ++quarter)
        {
            codes.Add((Code(25), Code(26)));
            peripherals.Tick(Quarter);
        }
        Assert.Equal([(255, 127 - 63 - 32), (128, 127 - 32), (1, 127 + 64 - 32), (128, 127 - 32), (255, 127 - 63 - 32)], codes);

        // An offset past the codes' end holds the wave's top at it.
        peripherals.Write32(ToneControl, 0);
        peripherals.Write32(WaveControl, 1u << 24 | 2u << 20 | 100);
        Assert.Equal(255, Code(25));
    }
}
