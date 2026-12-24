// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Esp32;

/// <summary>
/// How long an ESP32-S3's cryptographic engines, memory copies, and ADC conversions take, in ticks of the 80 MHz APB clock, fitted to a Feather ESP32-S3
/// TFT (tools/measurements/s3_engine_times). The engines run at 160 MHz, and the DMA controller moves a word in 5 of those clocks.
/// </summary>
static class Esp32S3EngineTimes
{
    // The words the DMA controller has fetched for an engine before the program starts it.
    const long Prefetched = 36;

    static ulong Apb(long clocks) => (ulong)(clocks + 1) / 2;

    static int RoundsOf(uint shaMode) => shaMode is 1 or 2 ? 64 : 80;

    static long ShaBlock(uint mode) => RoundsOf(mode) + 4;

    /// <summary>One block from the message registers.</summary>
    public static ulong Sha(uint mode) => Apb(ShaBlock(mode));

    /// <summary>Blocks by DMA: the engine loads the first at 2 clocks a word and works through the others as it takes the next, unless
    /// the DMA controller brings them slower.</summary>
    public static ulong ShaByDma(uint mode, int blocks)
    {
        long words = 3 <= mode ? 32 : 16, block = ShaBlock(mode);
        return Apb(Math.Max(2 * words + blocks * block, (blocks * words - Prefetched) * 5 + block));
    }

    /// <summary>One block from the text registers, by AES_MODE.</summary>
    public static ulong Aes(uint mode) => Apb((mode & 6) switch { 0 => 20, 2 => 29, 4 => 32, _ => 34 });

    /// <summary>Blocks by DMA, which carries each word in and out.</summary>
    public static ulong AesByDma(uint mode, int blocks)
    {
        long block = (mode & 6) switch { 0 => 34, 2 => 42, 4 => 52, _ => 56 };
        return Apb(Math.Max(4 + blocks * block, (4 * blocks - Prefetched) * 10 + 24));
    }

    /// <summary>A product of two numbers of so many words.</summary>
    public static ulong RsaProduct(long words) => Apb(4 * words * words + 6 * words + 2);

    /// <summary>A modular product: two Montgomery multiplications.</summary>
    public static ulong RsaModularProduct(long words) => Apb(4 * words * words + 12 * words + 10);

    /// <summary>A modular power. In constant time (CONSTANT_TIME) every bit of the exponent, or every bit up to SEARCH_POS, takes a square and a
    /// product; otherwise a 0 takes only the square, and the zeros above the highest 1 take 2 clocks each.</summary>
    public static ulong RsaPower(long words, BigInteger exponent, long bits, bool constantTime)
    {
        long montgomery = 2 * words * words + 6 * words + 7;
        if (constantTime) return Apb((2 * bits + 2) * montgomery);
        long used = (long)exponent.GetBitLength(), ones = 0;
        foreach (byte part in exponent.ToByteArray(isUnsigned: true)) ones += BitOperations.PopCount(part);
        return Apb((used + ones) * montgomery + 2 * (bits - used));
    }

    /// <summary>A one-shot ADC conversion, which the RTC controller times on RC_FAST_CLK (17.5 MHz): 21 clocks of the SAR ADC, each
    /// SAR_CLK_DIV long, and what comes before and after them (tools/measurements/s3_analog_times).</summary>
    public static ulong Conversion(bool adc2, uint divider, ulong apbHz) => (ulong)((adc2 ? 43 : 64) + 21 * Math.Max(1, divider)) * apbHz / 17_500_000;

    /// <summary>A transaction on the analog I2C bus, over which programs set the ADC's calibration.</summary>
    public static ulong AnalogBusTransaction(ulong apbHz) => apbHz / 1_000_000 * 28 / 10;

    /// <summary>A copy from memory to memory by the DMA controller, with bursts (OUT_DATA_BURST_EN, IN_DATA_BURST_EN) or without on either side.
    /// </summary>
    public static ulong Copy(int bytes, bool burstsReading, bool burstsWriting)
    {
        long words = (bytes + 3) / 4;
        return Apb(80 + words * (12 - (burstsReading ? 1 : 0) - (burstsWriting ? 1 : 0)));
    }
}
