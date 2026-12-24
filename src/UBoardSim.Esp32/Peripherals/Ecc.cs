// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register offsets and fields from ESP-IDF components/soc/esp32c6/register/soc/ecc_mult_reg.h, and the work modes that ESP-IDF
// uses from components/hal/esp32c6/include/hal/ecc_ll.h.

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The ESP32-C6's ECC accelerator, for the curves P-192 (KEY_LENGTH 0) and P-256 (1). Its memory holds the scalar K (0x100) and a
/// point's coordinates PX (0x120) and PY (0x140), least significant word first. START in CONF (0x1C) runs WORK_MODE (bits 5 to 7):
/// 0 multiplies the point by K, 2 verifies that it is on the curve (VERIFICATION_RESULT, bit 8), and 3 verifies it and, if it is,
/// multiplies it. As on an ESP32-C6 (tools/measurements/c3_c6_engine_times), a scalar of 1 gives twice the point, a verification
/// leaves the coordinates in Montgomery form, and VERIFICATION_RESULT stays until the next verification. The end of the work clears START and sets CALC_DONE. The division and Jacobian modes (1, 4, 6, and 7), which
/// ESP-IDF does not use, leave the memory as it is.
/// </summary>
public sealed class Ecc : EspDevice
{
    const uint InterruptRaw = 0x0C, InterruptStatus = 0x10, InterruptEnable = 0x14, InterruptClear = 0x18, Configuration = 0x1C;
    const uint Date = 0xFC, Scalar = 0x100, PointX = 0x120, PointY = 0x140;
    const uint Start = 1u << 0, ResetBit = 1u << 1, KeyLength = 1u << 2, Verified = 1u << 8, MemoryClockOn = 1u << 31;

    readonly record struct Curve(int Words, BigInteger Prime, BigInteger B);

    static BigInteger Hex(string digits) => BigInteger.Parse("0" + digits, System.Globalization.NumberStyles.HexNumber);

    static readonly Curve P192 = new(6, Hex("FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEFFFFFFFFFFFFFFFF"),
        Hex("64210519E59C80E70FA7E9AB72243049FEB8DEECC146B9B1"));

    static readonly Curve P256 = new(8, Hex("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF"),
        Hex("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B"));

    readonly RegRam registers = new();
    readonly EngineTimer timer = new();
    bool done;

    public Ecc() => registers.Set(Configuration, MemoryClockOn);

    /// <summary>The APB ticks that an operation takes, by WORK_MODE, the curve's words, the scalar, and whether the point is on the curve;
    /// none by default.</summary>
    public Func<uint, int, BigInteger, bool, ulong>? Time { get; init; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks) => timer.Tick(ticks);

    public override ulong? NextDeadline => timer.Deadline;

    // The operands stay in their memory through a reset.
    protected override void Clear()
    {
        for (uint offset = 0; Scalar > offset; offset += 4) registers.Set(offset, 0);
        registers.Set(Configuration, MemoryClockOn);
        timer.Cancel();
        done = false;
    }

    public override ulong InterruptSources => done && 0 != (registers.Read(InterruptEnable) & 1) ? 1ul : 0ul;

    public override uint Read(uint offset) => offset switch
    {
        InterruptRaw => done ? 1u : 0,
        InterruptStatus => (uint)InterruptSources,
        InterruptClear => 0,
        Date => 0x0220_1240,
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case InterruptRaw or InterruptStatus: break;
            case InterruptClear:
                if (0 != (value & 1)) done = false;
                break;
            case Configuration:
                if (0 != (value & ResetBit))
                {
                    Clear();
                    break;
                }
                // START stays set while the engine works, and the program cannot write VERIFICATION_RESULT.
                registers.Set(offset, value & ~(Start | Verified) | registers.Read(offset) & Verified | (timer.Busy ? Start : 0));
                if (0 != (value & Start) && !timer.Busy) Begin(value);
                break;
            default: registers.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    void Begin(uint configuration)
    {
        var curve = 0 != (configuration & KeyLength) ? P256 : P192;
        uint mode = configuration >> 5 & 7;
        registers.Set(Configuration, configuration & ~Verified | registers.Read(Configuration) & Verified | Start);
        var point = (X: Number(PointX, curve.Words), Y: Number(PointY, curve.Words));
        bool onCurve = curve.Prime > point.X && curve.Prime > point.Y && OnCurve(curve, point.X, point.Y);
        timer.Start(Time?.Invoke(mode, curve.Words, Number(Scalar, curve.Words), onCurve) ?? 0, () => Finish(curve, mode, point, onCurve));
    }

    void Finish(Curve curve, uint mode, (BigInteger X, BigInteger Y) point, bool onCurve)
    {
        if (0 == mode || 3 == mode && onCurve)
        {
            // The engine doubles the point for a scalar of 1 as it does for 2.
            var product = Multiply(curve, BigInteger.Max(2, Number(Scalar, curve.Words)), point) ?? (BigInteger.Zero, BigInteger.Zero);
            Store(PointX, product.X, curve.Words);
            Store(PointY, product.Y, curve.Words);
        }
        else if (2 == mode)
        {
            // The coordinates stay in the Montgomery form that the engine works in.
            Store(PointX, (point.X << 32 * curve.Words) % curve.Prime, curve.Words);
            Store(PointY, (point.Y << 32 * curve.Words) % curve.Prime, curve.Words);
        }
        uint configuration = registers.Read(Configuration) & ~Start;
        registers.Set(Configuration, mode is not (2 or 3) ? configuration : onCurve ? configuration | Verified : configuration & ~Verified);
        done = true;
    }

    BigInteger Number(uint offset, int words)
    {
        var value = BigInteger.Zero;
        for (int n = words - 1; 0 <= n; --n) value = value << 32 | registers.Read(offset + 4 * (uint)n);
        return value;
    }

    void Store(uint offset, BigInteger value, int words)
    {
        for (int n = 0; words > n; ++n) registers.Set(offset + 4 * (uint)n, (uint)(value >> 32 * n & uint.MaxValue));
    }

    // y ** 2 = x ** 3 - 3 x + b.
    static bool OnCurve(Curve curve, BigInteger x, BigInteger y) => (y * y - (x * x * x - 3 * x + curve.B)) % curve.Prime == 0;

    static BigInteger Modulo(BigInteger value, BigInteger prime) => (value % prime + prime) % prime;

    static (BigInteger X, BigInteger Y)? Add(Curve curve, (BigInteger X, BigInteger Y)? first, (BigInteger X, BigInteger Y)? second)
    {
        if (first is not { } a) return second;
        if (second is not { } b) return first;
        var prime = curve.Prime;
        BigInteger slope;
        if (a.X == b.X)
        {
            if (Modulo(a.Y + b.Y, prime).IsZero) return null;
            slope = Modulo(3 * a.X * a.X - 3, prime) * Rsa.Inverse(Modulo(2 * a.Y, prime), prime);
        }
        else slope = Modulo(b.Y - a.Y, prime) * Rsa.Inverse(Modulo(b.X - a.X, prime), prime);
        var x = Modulo(slope * slope - a.X - b.X, prime);
        return (x, Modulo(slope * (a.X - x) - a.Y, prime));
    }

    static (BigInteger X, BigInteger Y)? Multiply(Curve curve, BigInteger scalar, (BigInteger X, BigInteger Y) point)
    {
        (BigInteger X, BigInteger Y)? sum = null, power = (point.X % curve.Prime, point.Y % curve.Prime);
        for (; !scalar.IsZero; scalar >>= 1)
        {
            if (!scalar.IsEven) sum = Add(curve, sum, power);
            power = Add(curve, power, power);
        }
        return sum;
    }
}
