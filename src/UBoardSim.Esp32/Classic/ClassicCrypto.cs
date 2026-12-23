// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's AES accelerator (0x3FF01000; ESP-IDF soc/esp32/include/soc/hwcrypto_reg.h and
/// hal/esp32/aes_ll.h). A START write transforms the block in AES_TEXT_0 to AES_TEXT_3 in place with the key in
/// AES_KEY_0 to AES_KEY_7, by AES_MODE (0, 1, and 2 encrypt with a 128, 192, and 256-bit key; 4, 5, and 6 decrypt).
/// The registers hold the key and text bytes in little-endian order, as ESP-IDF writes them with AES_ENDIAN at its
/// reset value; AES_ENDIAN's other byte and word orders are not modeled. An operation finishes at once, so AES_IDLE
/// reads 1.
/// </summary>
public sealed class ClassicAes : EspDevice
{
    const uint Start = 0x00, Idle = 0x04, Mode = 0x08, KeyBase = 0x10, TextBase = 0x30;

    readonly RegRam registers = new();

    protected override void Clear() => registers.ModuleReset();

    public override uint Read(uint offset) => Idle == offset ? 1u : registers.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        if (Start == offset)
        {
            if (0 != (value & 1)) Transform();
        }
        else registers.Write(offset, value);
        return WriteEffect.None;
    }

    byte[] Bytes(uint offset, int count)
    {
        var bytes = new byte[count];
        for (int i = 0; count > i; ++i) bytes[i] = (byte)(registers.Read(offset + (uint)(i & ~3)) >> (8 * (i & 3)));
        return bytes;
    }

    void Transform()
    {
        uint mode = registers.Read(Mode) & 7;
        // Mode 3 and 7 name no key length; the transform is skipped.
        if (3 == (mode & 3)) return;
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = Bytes(KeyBase, 16 + 8 * (int)(mode & 3));
        var none = System.Security.Cryptography.PaddingMode.None;
        var input = Bytes(TextBase, 16);
        var output = 0 != (mode & 4) ? aes.DecryptEcb(input, none) : aes.EncryptEcb(input, none);
        for (int i = 0; 16 > i; i += 4)
            registers.Write(TextBase + (uint)i,
                (uint)(output[i] | output[i + 1] << 8 | output[i + 2] << 16 | output[i + 3] << 24));
    }
}

/// <summary>
/// The classic ESP32's RSA accelerator (0x3FF02000; hwcrypto_reg.h, hal/esp32/mpi_ll.h, and the ESP32 paths of
/// mbedtls/port/bignum/bignum_alt.c). Its memory holds the M, Z, Y, and X blocks (128 little-endian words each).
/// <list type="bullet">
/// <item>MODEXP_START: Z = X ** Y mod M, with N words (MODEXP_MODE + 1) × 16, Rb (R ** 2 mod M, R = 2 ** 32N) in Z,
/// and M' in M_DASH.</item>
/// <item>MULT_START with MULT_MODE 0 to 3: the Montgomery product Z = X Z R ** -1 mod M with N words
/// (MULT_MODE + 1) × 16. ESP-IDF multiplies modulo M in two such steps: X with Rb in Z, then Y written to X.</item>
/// <item>MULT_START with MULT_MODE 8 or more: Z = X Y, a product of (MULT_MODE - 7) × 16 words, where X is the low half
/// of that many words of the X block and Y the high half of the Z block.</item>
/// </list>
/// An even M has no Montgomery form; Z is then X Z mod M and X ** Y mod M. Results are fully reduced; M_DASH is not
/// needed and is ignored. Operations finish at once: RSA_INTERRUPT reads 1 until a write of 1 clears it, which raises
/// interrupt source 51, and RSA_CLEAN reads 1 (memory ready).
/// </summary>
public sealed class ClassicRsa : EspDevice
{
    const uint BlockM = 0x000, BlockZ = 0x200, BlockY = 0x400, BlockX = 0x600, BlockWords = 128;
    const uint ModExpMode = 0x804, ModExpStart = 0x808, MultMode = 0x80C, MultStart = 0x810, Interrupt = 0x814;
    const uint Clean = 0x818;

    readonly uint[] memory = new uint[4 * BlockWords];
    readonly RegRam registers = new();
    bool done;

    protected override void Clear()
    {
        Array.Clear(memory);
        registers.ModuleReset();
        done = false;
    }

    public override ulong InterruptSources => done ? 1ul : 0ul;

    public override uint Read(uint offset)
    {
        if (0x800 > offset) return memory[offset / 4];
        return offset switch
        {
            Interrupt => done ? 1u : 0u,
            Clean => 1,
            _ => registers.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x800 > offset)
        {
            memory[offset / 4] = value;
            return WriteEffect.None;
        }
        switch (offset)
        {
            case ModExpStart:
                if (0 != (value & 1)) ModExp();
                break;
            case MultStart:
                if (0 != (value & 1)) Mult();
                break;
            case Interrupt:
                if (0 != (value & 1)) done = false;
                break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    BigInteger Number(uint block, int from, int words)
    {
        var bytes = new byte[words * 4];
        for (int i = 0; words > i; ++i) BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), memory[block / 4 + from + i]);
        return new BigInteger(bytes, isUnsigned: true);
    }

    void SetZ(BigInteger value, int words)
    {
        var bytes = value.ToByteArray(isUnsigned: true);
        for (int i = 0; words > i; ++i)
        {
            uint word = 0;
            for (int b = 0; 4 > b; ++b)
                if (bytes.Length > i * 4 + b) word |= (uint)bytes[i * 4 + b] << (8 * b);
            memory[BlockZ / 4 + i] = word;
        }
        done = true;
    }

    /// <summary>R ** -1 mod M for an odd M, or null for an even one.</summary>
    static BigInteger? InverseR(BigInteger m, int words) =>
        m.IsEven ? null : Rsa.Inverse((BigInteger.One << (32 * words)) % m, m);

    void ModExp()
    {
        int n = 16 * (int)((registers.Read(ModExpMode) & 3) + 1);
        var m = Number(BlockM, 0, n);
        if (m.IsZero) return;
        var x = Number(BlockX, 0, n);
        var y = Number(BlockY, 0, n);
        var rb = Number(BlockZ, 0, n);
        // The hardware takes X into Montgomery form with Rb (X Rb R ** -1) and out again at the end (R ** -1), so a
        // correct Rb gives X ** Y mod M.
        var rInverse = InverseR(m, n);
        var converted = rInverse is { } inverse ? x * rb % m * inverse % m * inverse % m : x % m;
        SetZ(BigInteger.ModPow(converted, y, m), n);
    }

    void Mult()
    {
        uint mode = registers.Read(MultMode) & 0xF;
        if (8 <= mode)
        {
            int half = 8 * (int)(mode - 7);
            SetZ(Number(BlockX, 0, half) * Number(BlockZ, half, half), 2 * half);
            return;
        }
        if (3 < mode) return;
        int n = 16 * (int)(mode + 1);
        var m = Number(BlockM, 0, n);
        if (m.IsZero) return;
        var product = Number(BlockX, 0, n) * Number(BlockZ, 0, n) % m;
        SetZ(InverseR(m, n) is { } inverse ? product * inverse % m : product, n);
    }
}
