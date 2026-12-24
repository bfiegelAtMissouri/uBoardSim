// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;
using UBoardSim.Esp32.C3;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// How long an ESP32-C6's cryptographic engines and memory copies take, in ticks of an 80 MHz clock, fitted to an ESP32-C6
/// (tools/measurements/c3_c6_engine_times). The engines run at 160 MHz, which the protection against power analysis slows by the level in
/// HP_SYSTEM_SEC_DPA_CONF_REG; ESP-IDF's start selects level 1. The DMA controller moves a word in 6 clocks.
/// </summary>
/// <param name="protection">The protection's level, 0 to 3.</param>
sealed class Esp32C6EngineTimes(Func<uint> protection)
{
    static ulong Apb(long clocks) => Esp32C3EngineTimes.Apb(clocks);

    // An engine's own clocks at the protection's level.
    ulong Protected(long clocks) => Apb(clocks * (protection() switch { 0 => 1000, 1 => 1063, 2 => 1213, _ => 1272 }) / 1000);

    /// <summary>One block from the message registers.</summary>
    public ulong Sha(uint mode) => Esp32C3EngineTimes.Sha(mode);

    /// <summary>Blocks by DMA, whose words come at 6 clocks each. SHA-256 without the protection is the one that they do not hold back
    /// (its blocks took 70 clocks in one run on the chip and 80 in another).</summary>
    public ulong ShaByDma(uint mode, int blocks)
    {
        long rounds = Esp32C3EngineTimes.ShaRounds(mode);
        ulong work = Protected(blocks * (rounds + 4));
        return Apb(rounds - 1) + (0 == protection() && 0 != mode ? work : Math.Max(work, Apb(96 * blocks)));
    }

    /// <summary>One block from the text registers, by AES_MODE.</summary>
    public ulong Aes(uint mode) => Esp32C3EngineTimes.Aes(mode);

    /// <summary>Blocks by DMA: the engine's own time, until the DMA controller, which carries a block in and out in 56 clocks, is the
    /// slower.</summary>
    public ulong AesByDma(uint mode, int blocks) => Apb((mode & 6) switch
    {
        0 => Math.Max(16 + 34L * blocks, 56L * blocks - 89),
        2 => Math.Max(15 + 41L * blocks, 56L * blocks - 81),
        4 => Math.Max(10 + 48L * blocks, 56L * blocks - 49),
        _ => Math.Max(10 + 53L * blocks, 56L * blocks - 33),
    });

    // From the start to the first product, and from the last one to the end.
    const ulong RsaStart = 8;

    ulong Rsa(ulong ticks) => RsaStart + Protected(2 * (long)ticks);

    /// <summary>A product of two numbers of so many words.</summary>
    public ulong RsaProduct(long words) => Rsa(Esp32S3EngineTimes.RsaProduct(words));

    /// <summary>A modular product.</summary>
    public ulong RsaModularProduct(long words) => Rsa(Esp32S3EngineTimes.RsaModularProduct(words));

    /// <summary>A modular power.</summary>
    public ulong RsaPower(long words, BigInteger exponent, long bits, bool constantTime) =>
        Rsa(Esp32S3EngineTimes.RsaPower(words, exponent, bits, constantTime));

    /// <summary>
    /// The ECC's work by WORK_MODE, the curve's words, and the scalar. A multiplication doubles the point for each digit of the
    /// scalar's non-adjacent form (digits -1, 0, and 1, no two neighbors both other than 0) and adds it for each that is not 0. A
    /// verification before a multiplication shares a part of its work with it.
    /// </summary>
    public ulong Ecc(uint mode, int words, BigInteger scalar, bool onCurve)
    {
        bool small = 6 == words;
        long verification = small ? 4100 : 5410;
        if (2 == mode || 3 == mode && !onCurve) return Protected(verification);
        if (0 != mode && 3 != mode) return 0;
        // The non-adjacent form's digits other than 0 are the bits in which 3 k and k differ, one place up.
        var digits = 3 * scalar ^ scalar;
        long length = Math.Max(2, (long)digits.GetBitLength() - 1), additions = 0;
        foreach (byte part in digits.ToByteArray(isUnsigned: true)) additions += BitOperations.PopCount(part);
        additions = Math.Max(0, additions - 1);
        long multiplication = small ? 192_212 + 2133 * (length - 2) + 2845 * additions : 255_688 + 2773 * (length - 2) + 3705 * additions;
        return Protected(multiplication + (3 == mode ? verification - (small ? 730 : 1076) : 0));
    }

    /// <summary>A copy from memory to memory by the DMA controller, with bursts (OUT_DATA_BURST_EN, IN_DATA_BURST_EN) or without on
    /// either side.</summary>
    public ulong Copy(int bytes, bool burstsReading, bool burstsWriting)
    {
        long words = (bytes + 3) / 4;
        return Apb((burstsReading, burstsWriting) switch
        {
            (true, true) => 199 + 16 * words,
            (true, false) => 194 + 18 * words,
            (false, true) => 200 + 20 * words,
            _ => 135 + 24 * words,
        });
    }

    /// <summary>The fixed part of an ADC conversion, in ticks of 80 MHz and controller clocks (tools/measurements/c3_c6_analog_times).
    /// </summary>
    public static readonly (double Ticks, double Clocks) Conversion = (8, 26);

    /// <summary>A transaction on the analog I2C bus, in ticks of 80 MHz.</summary>
    public const ulong AnalogBusTransaction = 46;
}
