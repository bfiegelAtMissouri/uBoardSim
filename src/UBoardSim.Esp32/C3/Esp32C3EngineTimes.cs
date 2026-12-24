// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Esp32.C3;

/// <summary>
/// How long an ESP32-C3's cryptographic engines and memory copies take, in ticks of the 80 MHz APB clock, fitted to a XIAO ESP32C3
/// (tools/measurements/c3_c6_engine_times). The engines run at 160 MHz. RSA's products take what the ESP32-S3's do.
/// </summary>
static class Esp32C3EngineTimes
{
    internal static ulong Apb(long clocks) => (ulong)(clocks + 1) / 2;

    internal static int ShaRounds(uint mode) => 0 == mode ? 80 : 64;

    /// <summary>One block from the message registers.</summary>
    public static ulong Sha(uint mode) => Apb(ShaRounds(mode) + 16);

    /// <summary>Blocks by DMA, whose words come at 5 clocks each.</summary>
    public static ulong ShaByDma(uint mode, int blocks) => Apb(ShaRounds(mode) - 2 + blocks * Math.Max(ShaRounds(mode) + 4, 80L));

    /// <summary>One block from the text registers, by AES_MODE.</summary>
    public static ulong Aes(uint mode) => Apb((mode & 6) switch { 0 => 38, 2 => 44, _ => 50 });

    /// <summary>Blocks by DMA, which carries each word in and out in 10 clocks.</summary>
    public static ulong AesByDma(uint mode, int blocks) => Apb((mode & 6) switch
    {
        0 => Math.Max(20 + 34L * blocks, 40L * blocks - 22),
        2 => 24 + 42L * blocks,
        4 => 13 + 52L * blocks,
        _ => 14 + 56L * blocks,
    });

    // From the start to the first product, and from the last one to the end.
    const ulong RsaStart = 8;

    /// <summary>A product of two numbers of so many words.</summary>
    public static ulong RsaProduct(long words) => RsaStart + Esp32S3EngineTimes.RsaProduct(words);

    /// <summary>A modular product.</summary>
    public static ulong RsaModularProduct(long words) => RsaStart + Esp32S3EngineTimes.RsaModularProduct(words);

    /// <summary>A modular power, as on the ESP32-S3.</summary>
    public static ulong RsaPower(long words, BigInteger exponent, long bits, bool constantTime) =>
        RsaStart + Esp32S3EngineTimes.RsaPower(words, exponent, bits, constantTime);

    /// <summary>A copy from memory to memory by the DMA controller, with bursts (OUT_DATA_BURST_EN, IN_DATA_BURST_EN) or without on
    /// either side.</summary>
    public static ulong Copy(int bytes, bool burstsReading, bool burstsWriting)
    {
        long words = (bytes + 3) / 4;
        return Apb(burstsReading && burstsWriting ? 92 + 10 * words : burstsReading || burstsWriting ? 115 + 11 * words : 80 + 12 * words);
    }

    /// <summary>The fixed part of an ADC conversion, in ticks of 80 MHz and controller clocks (tools/measurements/c3_c6_analog_times).
    /// </summary>
    public static readonly (double Ticks, double Clocks) Conversion = (5, 28);

    /// <summary>A transaction on the analog I2C bus, over which programs set the ADC's calibration.</summary>
    public static ulong AnalogBusTransaction(ulong apbHz) => apbHz / 1_000_000 * 29 / 10;
}
