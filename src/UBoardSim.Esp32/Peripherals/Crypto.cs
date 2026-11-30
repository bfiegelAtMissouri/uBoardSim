// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The AES accelerator (ESP-IDF soc/esp32s3/include/soc/hwcrypto_reg.h). Typical mode: a TRIGGER write encrypts or
/// decrypts TEXT_IN into TEXT_OUT with the key in KEY_0 to KEY_7, by MODE (0 AES-128 encrypt, 2 AES-256 encrypt, 4
/// AES-128 decrypt, 6 AES-256 decrypt). DMA mode (DMA_ENABLE): a TRIGGER write asks for BLOCK_NUM blocks, which the
/// chip moves from the GDMA OUT channel bound to the AES (trigger 6) and back to its IN channel (see
/// <see cref="Esp32S3Bus"/>), in the BLOCK_MODE (ECB, CBC, OFB, CTR, CFB8, CFB128) with the IV in IV_MEM; the IV
/// memory then holds the chained IV, STATE reads 2 (done) and the interrupt is raised until DMA_EXIT. Registers hold
/// bytes in little-endian order. Operations finish at once; GCM is not modeled.
/// </summary>
public sealed class Aes : IEspDevice
{
    const uint KeyBase = 0x00, TextIn = 0x20, TextOut = 0x30, Mode = 0x40, Trigger = 0x48, State = 0x4C;
    const uint IvBase = 0x50, DmaEnable = 0x90, BlockMode = 0x94, BlockNum = 0x98, IncSel = 0x9C;
    const uint IntClear = 0xAC, IntEna = 0xB0, Date = 0xB4, DmaExit = 0xB8;

    public const uint StateIdle = 0, StateDone = 2;

    readonly RegRam registers = new();
    uint state;
    bool interrupt;

    /// <summary>Blocks a DMA-mode operation waits to move, or null.</summary>
    public int? DmaBlocksPending { get; private set; }

    public ulong InterruptSources => interrupt && 0 != (registers.Read(IntEna) & 1) ? 1ul : 0ul;

    public uint Read(uint offset) => offset switch
    {
        State => state,
        Date => 0x2019_1210,
        _ => registers.Read(offset),
    };

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case Trigger:
                if (0 == (value & 1)) break;
                if (0 != (registers.Read(DmaEnable) & 1))
                {
                    state = 1;
                    DmaBlocksPending = (int)registers.Read(BlockNum);
                }
                else RunTypical();
                break;
            case IntClear: interrupt = false; break;
            case DmaExit:
                state = StateIdle;
                break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    byte[] Bytes(uint offset, int count)
    {
        var bytes = new byte[count];
        for (int i = 0; count > i; ++i) bytes[i] = (byte)(registers.Read(offset + (uint)(i & ~3)) >> (8 * (i & 3)));
        return bytes;
    }

    void SetBytes(uint offset, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; bytes.Length > i; i += 4)
            registers.Write(offset + (uint)i, (uint)(bytes[i] | bytes[i + 1] << 8 | bytes[i + 2] << 16 | bytes[i + 3] << 24));
    }

    System.Security.Cryptography.Aes Cipher()
    {
        uint mode = registers.Read(Mode) & 7;
        var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = Bytes(KeyBase, 0 != (mode & 2) ? 32 : 16);
        return aes;
    }

    bool Decrypting => 0 != (registers.Read(Mode) & 4);

    void RunTypical()
    {
        using var aes = Cipher();
        var input = Bytes(TextIn, 16);
        var output = Decrypting ? aes.DecryptEcb(input, System.Security.Cryptography.PaddingMode.None)
            : aes.EncryptEcb(input, System.Security.Cryptography.PaddingMode.None);
        SetBytes(TextOut, output);
        state = StateIdle;
    }

    /// <summary>Processes the blocks of a DMA-mode operation; called by the bus with the bytes from the OUT channel.
    /// Returns the bytes for the IN channel.</summary>
    public byte[] RunDma(byte[] input)
    {
        DmaBlocksPending = null;
        using var aes = Cipher();
        var none = System.Security.Cryptography.PaddingMode.None;
        byte[] Encrypt(byte[] block) => aes.EncryptEcb(block, none);
        var iv = Bytes(IvBase, 16);
        var output = new byte[input.Length];
        bool decrypt = Decrypting;
        uint mode = registers.Read(BlockMode) & 7;
        if (4 == mode)
        {
            // CFB8: one byte a step through the shift register.
            for (int i = 0; input.Length > i; ++i)
            {
                byte key = Encrypt(iv)[0];
                output[i] = (byte)(input[i] ^ key);
                byte feedback = decrypt ? input[i] : output[i];
                Array.Copy(iv, 1, iv, 0, 15);
                iv[15] = feedback;
            }
        }
        else
        {
            for (int at = 0; input.Length >= at + 16; at += 16)
            {
                var block = input.AsSpan(at, 16).ToArray();
                byte[] result;
                switch (mode)
                {
                    case 1:
                        if (decrypt)
                        {
                            result = aes.DecryptEcb(block, none);
                            for (int i = 0; 16 > i; ++i) result[i] ^= iv[i];
                            iv = block;
                        }
                        else
                        {
                            for (int i = 0; 16 > i; ++i) block[i] ^= iv[i];
                            result = Encrypt(block);
                            iv = result;
                        }
                        break;
                    case 2:
                        iv = Encrypt(iv);
                        result = Xor(block, iv);
                        break;
                    case 3:
                        result = Xor(block, Encrypt(iv));
                        Increment(iv, 0 != (registers.Read(IncSel) & 1));
                        break;
                    case 5:
                        result = Xor(block, Encrypt(iv));
                        iv = decrypt ? block : result;
                        break;
                    default:
                        result = decrypt ? aes.DecryptEcb(block, none) : Encrypt(block);
                        break;
                }
                result.CopyTo(output, at);
            }
        }
        SetBytes(IvBase, iv);
        state = StateDone;
        interrupt = true;
        return output;
    }

    static byte[] Xor(byte[] a, byte[] b)
    {
        var result = new byte[a.Length];
        for (int i = 0; a.Length > i; ++i) result[i] = (byte)(a[i] ^ b[i]);
        return result;
    }

    /// <summary>CTR's counter: the last 4 bytes (INC_SEL 0) or all 16 (INC_SEL 1), big-endian.</summary>
    static void Increment(byte[] counter, bool all128)
    {
        int low = all128 ? 0 : 12;
        for (int i = 15; low <= i; --i)
            if (0 != ++counter[i]) break;
    }
}

/// <summary>
/// The RSA (multiple precision integer) accelerator. Its memory blocks M (0x000), Z (0x200), Y (0x400), and X
/// (0x600) hold numbers of LENGTH + 1 32-bit words, least significant first. With R = 2 ** (32 (LENGTH + 1)) and
/// Rinv the value Z holds at the start (ESP-IDF loads R ** 2 mod M):
/// <list type="bullet">
/// <item>MOD_MULT_START: Z = X Y Rinv R ** -2 mod M (with Rinv = R ** 2, X Y mod M);</item>
/// <item>MODEXP_START: Z = (X Rinv R ** -2) ** Y mod M (X ** Y mod M), using the bits of Y up to SEARCH_POS when
/// SEARCH_ENABLE is set;</item>
/// <item>MULT_START: Z = X Z', where X is the low half of the LENGTH + 1 words and Z' the high half of Z.</item>
/// </list>
/// An even M has no Montgomery form, so Rinv is not applied. Operations finish at once: QUERY_INTERRUPT reads 1
/// until CLEAR_INTERRUPT, and QUERY_CLEAN reads 1 (memory ready). M_PRIME is not needed and is ignored.
/// </summary>
public sealed class Rsa : IEspDevice
{
    const uint BlockM = 0x000, BlockZ = 0x200, BlockY = 0x400, BlockX = 0x600, BlockWords = 128;
    const uint Length = 0x804, QueryClean = 0x808, ModExpStart = 0x80C, ModMultStart = 0x810, MultStart = 0x814;
    const uint QueryInterrupt = 0x818, ClearInterrupt = 0x81C, SearchEnable = 0x824, SearchPosition = 0x828;
    const uint InterruptEnable = 0x82C, Date = 0x830;

    readonly uint[] memory = new uint[4 * BlockWords];
    readonly RegRam registers = new();
    bool done;

    public ulong InterruptSources => done && 0 != (registers.Read(InterruptEnable) & 1) ? 1ul : 0ul;

    public uint Read(uint offset)
    {
        if (0x800 > offset) return memory[offset / 4];
        return offset switch
        {
            QueryClean => 1,
            QueryInterrupt => done ? 1u : 0u,
            Date => 0x2019_1210,
            _ => registers.Read(offset),
        };
    }

    public WriteEffect Write(uint offset, uint value)
    {
        if (0x800 > offset)
        {
            memory[offset / 4] = value;
            return WriteEffect.None;
        }
        switch (offset)
        {
            case ModExpStart: ModExp(); break;
            case ModMultStart: ModMult(); break;
            case MultStart: Mult(); break;
            case ClearInterrupt: done = false; break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    int Words => (int)Math.Min(BlockWords, (registers.Read(Length) & 0x7F) + 1);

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

    /// <summary>X Rinv R ** -2 mod M, the Montgomery conversion the hardware applies to its first operand.</summary>
    BigInteger Convert(BigInteger x, BigInteger rinv, BigInteger m, int words)
    {
        if (m.IsEven) return x % m;
        var r = BigInteger.One << (32 * words);
        var rInverse = Inverse(r % m, m);
        return x * rinv % m * rInverse % m * rInverse % m;
    }

    /// <summary>The inverse of <paramref name="a"/> modulo <paramref name="m"/> (they must be coprime), by the
    /// extended Euclidean algorithm.</summary>
    static BigInteger Inverse(BigInteger a, BigInteger m)
    {
        BigInteger oldR = a, r = m, oldS = 1, s = 0;
        while (!r.IsZero)
        {
            var quotient = BigInteger.DivRem(oldR, r, out var remainder);
            (oldR, r) = (r, remainder);
            (oldS, s) = (s, oldS - quotient * s);
        }
        return (oldS % m + m) % m;
    }

    void ModMult()
    {
        int n = Words;
        var m = Number(BlockM, 0, n);
        if (m.IsZero) return;
        var x = Number(BlockX, 0, n);
        var y = Number(BlockY, 0, n);
        var rinv = Number(BlockZ, 0, n);
        SetZ(Convert(x * y % m, rinv, m, n), n);
    }

    void ModExp()
    {
        int n = Words;
        var m = Number(BlockM, 0, n);
        if (m.IsZero) return;
        var x = Number(BlockX, 0, n);
        var y = Number(BlockY, 0, n);
        if (0 != (registers.Read(SearchEnable) & 1))
            y &= (BigInteger.One << (int)((registers.Read(SearchPosition) & 0xFFF) + 1)) - 1;
        var rinv = Number(BlockZ, 0, n);
        SetZ(BigInteger.ModPow(Convert(x, rinv, m, n), y, m), n);
    }

    void Mult()
    {
        int n = Words / 2;
        SetZ(Number(BlockX, 0, n) * Number(BlockZ, n, n), 2 * n);
    }
}
