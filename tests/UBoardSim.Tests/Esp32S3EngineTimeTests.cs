// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32;

namespace UBoardSim.Tests;

/// <summary>The times of an ESP32-S3's SHA, AES, RSA, and copies by DMA against what a Feather ESP32-S3 TFT printed
/// (tools/measurements/s3_engine_times), and of analogRead (s3_analog_times), skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_ENGINES_SKETCH and UBOARDSIM_FEATHER_ANALOG_SKETCH the sketches; and what a copy from memory to memory does.</summary>
public class Esp32S3EngineTimeTests
{
    [Fact(DisplayName = "ESP32-S3: SHA, AES, RSA, and memory-to-memory DMA take a real Feather's times")]
    public void TimesAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_ENGINES_SKETCH", "S3EngineTimes");
        string[] printed = FeatherMeasurement.Printed("s3_engine_times", "measured_feather_esp32s3_tft.txt");
        Assert.Equal(printed.Length, said.Count);
        foreach (var (real, own) in printed.Zip(said))
        {
            string[] line = real.Split(": "), ownLine = own.Split(": ");
            Assert.Equal(line[0], ownLine[0]);
            // The board's 128 blocks in ECB and CBC were taken for done too early; watched all the way (the folder's second sketch) they took 7,200.
            if (2 != line.Length || line[0].StartsWith("AES by DMA, mode 0, cipher ") && line[0].EndsWith("blocks 128")) continue;
            long cycles = long.Parse(line[1]), ownCycles = long.Parse(ownLine[1]);
            // The cores run in turns of 64 cycles.
            Assert.True(Math.Max(128, cycles / 40) >= Math.Abs(cycles - ownCycles), $"{cycles} on the Feather: {own}");
        }
    }

    [Fact(DisplayName = "ESP32-S3: analogRead and the ADCs' conversions take a real Feather's times, and so do the pin functions")]
    public void AnalogTimesAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_ANALOG_SKETCH", "S3AnalogTimes");
        string[] printed = FeatherMeasurement.Printed("s3_analog_times", "measured_feather_esp32s3_tft.txt");
        Assert.Equal(printed.Length, said.Count);
        foreach (var (real, own) in printed.Zip(said))
        {
            string[] line = real.Split(": "), ownLine = own.Split(": ");
            // The first touch reading and the temperature sensor are quicker here (GAPS S3-19).
            if (2 != line.Length || line[0].StartsWith("temperatureRead")) continue;
            Assert.Equal(line[0], ownLine[0]);
            // "least to most, mean on average", in microseconds or cycles.
            int mean = Mean(line[1]), ownMean = Mean(ownLine[1]);
            Assert.True(Math.Max(2, mean / 12) >= Math.Abs(mean - ownMean), $"{mean} on the Feather: {own}");
        }

        static int Mean(string times) => int.Parse(times.Split(", ")[1].Split(' ')[0]);
    }

    [Fact(DisplayName = "ESP32-S3: the DMA controller copies a list of buffers from memory to memory, in the time it takes, and raises both ends' interrupts")]
    public void CopiesMemory()
    {
        const uint Channel = 0x6003_F000 + 2 * 0xC0, OutList = 0x3FC9_0000, InList = 0x3FC9_0040, Source = 0x3FC9_1000, Target = 0x3FC9_2000;
        var bus = new UBoardSim.Esp32.Esp32S3().Bus;
        bus.Write32(0x600C_0010, 2);                                  // the CPU at 240 MHz from the PLL
        bus.Write32(0x600C_0060, 1u << 10);
        bus.Write32(0x600C_001C, uint.MaxValue);
        for (uint n = 0; 200 > n; ++n) bus.Write8(Source + n, (byte)(n * 7));
        // Two OUT descriptors, of 120 bytes and of 80 with EOF, and two IN descriptors of 100 bytes.
        uint[] lists = [1u << 31 | 120u << 12 | 120, Source, OutList + 12, 1u << 31 | 1u << 30 | 80u << 12 | 80, Source + 120, 0];
        for (uint n = 0; lists.Length > n; ++n) bus.Write32(OutList + 4 * n, lists[n]);
        lists = [1u << 31 | 100, Target, InList + 12, 1u << 31 | 100, Target + 100, 0];
        for (uint n = 0; lists.Length > n; ++n) bus.Write32(InList + 4 * n, lists[n]);
        bus.Write32(Channel, 1u << 4);                                // MEM_TRANS_EN
        bus.Write32(Channel + 0x20, InList & 0xF_FFFF | 1u << 22);    // INLINK_START
        bus.Write32(Channel + 0x80, OutList & 0xF_FFFF | 1u << 21);   // OUTLINK_START
        bus.Peripherals.Tick(900);                                    // 50 words take 120 cycles and 18 a word: 1,020
        Assert.Equal(0u, bus.Read32(Channel + 0x08) & 3);
        Assert.Equal(0, bus.Read8(Target));
        bus.Peripherals.Tick(300);
        Assert.Equal(3u, bus.Read32(Channel + 0x08) & 3);             // IN_DONE and IN_SUC_EOF
        Assert.Equal(1u << 1, bus.Read32(Channel + 0x68) & (1u << 1)); // OUT_EOF
        for (uint n = 0; 200 > n; ++n) Assert.Equal((byte)(n * 7), bus.Read8(Target + n));
    }
}
