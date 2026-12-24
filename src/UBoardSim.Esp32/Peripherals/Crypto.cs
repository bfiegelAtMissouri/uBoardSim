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
/// bytes in little-endian order. An operation takes the time that <see cref="BlockTime"/> or <see cref="DmaTime"/> gives, and is done at
/// once without it; GCM is not modeled.
/// </summary>
public sealed class Aes : EspDevice
{
    const uint KeyBase = 0x00, TextIn = 0x20, TextOut = 0x30, Mode = 0x40, Trigger = 0x48, State = 0x4C;
    const uint IvBase = 0x50, DmaEnable = 0x90, BlockMode = 0x94, BlockNum = 0x98, IncSel = 0x9C;
    const uint IntClear = 0xAC, IntEna = 0xB0, Date = 0xB4, DmaExit = 0xB8;

    public const uint StateIdle = 0, StateDone = 2;

    readonly RegRam registers = new();
    uint state;
    bool interrupt;

    /// <summary>The APB ticks that a block from TEXT_IN takes, by MODE; none by default.</summary>
    public Func<uint, ulong>? BlockTime { get; init; }

    /// <summary>The APB ticks that blocks by DMA take, by MODE and their number; none by default.</summary>
    public Func<uint, int, ulong>? DmaTime { get; init; }

    readonly EngineTimer timer = new();

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks) => timer.Tick(ticks);

    public override ulong? NextDeadline => timer.Deadline;

    /// <summary>Blocks a DMA-mode operation waits to move, or null.</summary>
    public int? DmaBlocksPending { get; private set; }

    public override ulong InterruptSources => interrupt && 0 != (registers.Read(IntEna) & 1) ? 1ul : 0ul;

    public override uint Read(uint offset) => offset switch
    {
        State => state,
        Date => 0x2019_1210,
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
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
                else
                {
                    state = 1;
                    timer.Start(BlockTime?.Invoke(registers.Read(Mode)) ?? 0, RunTypical);
                }
                break;
            case IntClear: interrupt = false; break;
            case DmaExit:
                state = StateIdle;
                break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    protected override void Clear()
    {
        registers.ModuleReset();
        timer.Cancel();
        state = StateIdle;
        interrupt = false;
        DmaBlocksPending = null;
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

    /// <summary>Works on the blocks of a DMA-mode operation, called by the bus with the bytes from the OUT channel, and gives the bytes
    /// for the IN channel when they are done.</summary>
    public void RunDma(byte[] input, Action<byte[]> deliver)
    {
        DmaBlocksPending = null;
        timer.Start(DmaTime?.Invoke(registers.Read(Mode), input.Length / 16) ?? 0, () => deliver(RunDma(input)));
    }

    /// <summary>Processes the blocks of a DMA-mode operation at once. Returns the bytes for the IN channel.</summary>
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
/// An even M has no Montgomery form, so Rinv is not applied. An operation takes the time that the properties for
/// it give, and none without them; QUERY_INTERRUPT then reads 1 until CLEAR_INTERRUPT, and QUERY_CLEAN reads 1 (memory ready). M_PRIME is not needed and is ignored.
/// </summary>
public sealed class Rsa : EspDevice
{
    const uint BlockM = 0x000, BlockZ = 0x200, BlockY = 0x400, BlockX = 0x600, BlockWords = 128;
    const uint Length = 0x804, QueryClean = 0x808, ModExpStart = 0x80C, ModMultStart = 0x810, MultStart = 0x814;
    const uint QueryInterrupt = 0x818, ClearInterrupt = 0x81C, SearchEnable = 0x824, SearchPosition = 0x828;
    const uint InterruptEnable = 0x82C, Date = 0x830, ConstantTime = 0x820;

    /// <summary>The APB ticks of a product and of a modular product by the words of their operands; none by default.</summary>
    public Func<long, ulong>? ProductTime { get; init; }

    /// <inheritdoc cref="ProductTime"/>
    public Func<long, ulong>? ModularProductTime { get; init; }

    /// <summary>The APB ticks of a modular power by its words, exponent, the exponent's bits that it uses, and CONSTANT_TIME.</summary>
    public Func<long, BigInteger, long, bool, ulong>? PowerTime { get; init; }

    /// <summary>Whether RSA_QUERY_INTERRUPT_REG reads 1 whenever the engine is idle, as the ESP32-C3's and ESP32-C6's do, instead of from
    /// an operation's end until the program clears the interrupt.</summary>
    public bool QueryReadsIdle { get; init; }

    readonly EngineTimer timer = new();

    /// <summary>The APB ticks for which the engine clears its memory after a reset and after the memory's power comes back; writes are
    /// lost after a reset until it is done.</summary>
    public (ulong Reset, ulong Power) ClearingTime { get; init; }

    readonly EngineTimer clearing = new();
    bool resetting;

    protected override void Clear()
    {
        registers.ModuleReset();
        Array.Clear(memory);
        timer.Cancel();
        done = false;
        registers.Set(ConstantTime, 1);
        registers.Set(InterruptEnable, 1);
        resetting = true;
        clearing.Cancel();
    }

    /// <summary>A reset is over: the engine clears its memory.</summary>
    public void Released() => clearing.Start(ClearingTime.Reset, () => resetting = false);

    /// <summary>The memory's power is back; the memory still holds what it held.</summary>
    public void PowerOn()
    {
        if (!resetting) clearing.Start(ClearingTime.Power, () => { });
    }

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks)
    {
        timer.Tick(ticks);
        clearing.Tick(ticks);
    }

    public override ulong? NextDeadline => timer.Deadline;

    public Rsa() => registers.Set(ConstantTime, 1);

    readonly uint[] memory = new uint[4 * BlockWords];
    readonly RegRam registers = new();
    bool done;

    public override ulong InterruptSources => done && 0 != (registers.Read(InterruptEnable) & 1) ? 1ul : 0ul;

    public override uint Read(uint offset)
    {
        if (0x800 > offset) return memory[offset / 4];
        return offset switch
        {
            QueryClean => resetting || clearing.Busy ? 0u : 1u,
            QueryInterrupt => (QueryReadsIdle ? !timer.Busy : done) ? 1u : 0u,
            Date => 0x2019_1210,
            _ => registers.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (resetting) return WriteEffect.None;
        if (0x800 > offset)
        {
            memory[offset / 4] = value;
            return WriteEffect.None;
        }
        switch (offset)
        {
            case ModExpStart: timer.Start(TimeOfPower(), ModExp); break;
            case ModMultStart: timer.Start(ModularProductTime?.Invoke(Words) ?? 0, ModMult); break;
            case MultStart: timer.Start(ProductTime?.Invoke(Words / 2) ?? 0, Mult); break;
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
    internal static BigInteger Inverse(BigInteger a, BigInteger m)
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

    /// <summary>The bits of the exponent that a power uses: up to SEARCH_POS with SEARCH_ENABLE, else all.</summary>
    int ExponentBits => 0 != (registers.Read(SearchEnable) & 1) ? Math.Min(32 * Words, (int)(registers.Read(SearchPosition) & 0xFFF) + 1) : 32 * Words;

    BigInteger Exponent() => Number(BlockY, 0, Words) & ((BigInteger.One << ExponentBits) - 1);

    ulong TimeOfPower() => PowerTime?.Invoke(Words, Exponent(), ExponentBits, 0 != (registers.Read(ConstantTime) & 1)) ?? 0;

    void ModExp()
    {
        int n = Words;
        var m = Number(BlockM, 0, n);
        if (m.IsZero) return;
        var x = Number(BlockX, 0, n);
        var y = Exponent();
        var rinv = Number(BlockZ, 0, n);
        SetZ(BigInteger.ModPow(Convert(x, rinv, m, n), y, m), n);
    }

    void Mult()
    {
        int n = Words / 2;
        SetZ(Number(BlockX, 0, n) * Number(BlockZ, n, n), 2 * n);
    }
}

/// <summary>
/// The HMAC accelerator: HMAC-SHA256 with a key in eFuse. START begins; SET_PARA_PURPOSE (8 HMAC_UP for the program, 7
/// for the digital signature block, 6 for JTAG, 5 for both downstream uses) and SET_PARA_KEY (KEY0 to KEY5) choose the
/// key, and SET_PARA_FINISH checks that the key's eFuse purpose allows that use (QUERY_ERROR 1 if not). Upstream, each
/// SET_MESSAGE_ONE hashes the 64-byte block in WR_MESSAGE; the program pads the message itself, as ESP-IDF does, and
/// RD_RESULT gives the HMAC. Downstream, the key derived for the digital signature block is HMAC(key, 32 bytes of
/// 0xFF), as ESP-IDF's configure_ds.py computes it, and stays available until SET_INVALIDATE_DS. Operations finish at
/// once (QUERY_BUSY reads 0).
/// </summary>
public sealed class Hmac : EspDevice
{
    const uint Start = 0x40, Purpose = 0x44, Key = 0x48, ParameterFinish = 0x4C, MessageOne = 0x50;
    const uint InvalidateJtag = 0x60, InvalidateDs = 0x64, QueryError = 0x68, QueryBusy = 0x6C, Message = 0x80, Result = 0xC0;

    public const int PurposeDownAll = 5, PurposeDownJtag = 6, PurposeDownDigitalSignature = 7, PurposeUp = 8;

    readonly Efuse efuse;
    readonly RegRam registers = new();
    readonly uint[] message = new uint[16];
    readonly uint[] inner = new uint[8];
    byte[]? key;
    bool error;
    byte[]? result;

    /// <summary>The key the digital signature block decrypts its parameters with, or null.</summary>
    public byte[]? DigitalSignatureKey { get; private set; }

    public Hmac(Efuse efuse) => this.efuse = efuse;

    static readonly uint[] Sha256Initial =
        [0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19];

    static uint[] BigEndianWords(ReadOnlySpan<byte> block)
    {
        var w = new uint[16];
        for (int i = 0; 16 > i; ++i) w[i] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(block[(4 * i)..]);
        return w;
    }

    public override uint Read(uint offset) => offset switch
    {
        QueryError => error ? 1u : 0,
        QueryBusy => 0,
        >= Result and < Result + 32 => ReadResult(offset),
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case Start:
                key = null;
                result = null;
                error = false;
                break;
            case ParameterFinish: Configure(); break;
            case >= Message and < Message + 64: message[(offset - Message) / 4] = value; break;
            case MessageOne when null != key:
            {
                var block = new byte[64];
                for (int i = 0; 16 > i; ++i) BitConverter.TryWriteBytes(block.AsSpan(4 * i), message[i]);
                ShaCompression.Sha256(inner, BigEndianWords(block));
                result = null;
                break;
            }
            case InvalidateDs: DigitalSignatureKey = null; break;
            case InvalidateJtag: break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    void Configure()
    {
        int purpose = (int)registers.Read(Purpose) & 0xF;
        int keyBlock = (int)registers.Read(Key) & 7;
        int fuse = 6 > keyBlock ? efuse.KeyPurpose(keyBlock) : -1;
        bool allowed = purpose == fuse || (PurposeDownAll == fuse && (PurposeDownJtag == purpose || PurposeDownDigitalSignature == purpose));
        error = !allowed;
        if (!allowed) return;
        byte[] secret = efuse.Key(keyBlock);
        if (PurposeUp == purpose)
        {
            key = secret;
            Sha256Initial.CopyTo(inner, 0);
            var pad = new byte[64];
            for (int i = 0; 64 > i; ++i) pad[i] = (byte)((32 > i ? secret[i] : 0) ^ 0x36);
            ShaCompression.Sha256(inner, BigEndianWords(pad));
            return;
        }
        if (PurposeDownDigitalSignature == purpose)
            DigitalSignatureKey = System.Security.Cryptography.HMACSHA256.HashData(secret, Enumerable.Repeat((byte)0xFF, 32).ToArray());
    }

    /// <summary>The upstream result: SHA-256 of (key XOR opad) and the inner digest.</summary>
    uint ReadResult(uint offset)
    {
        if (null == key) return 0;
        if (null == result)
        {
            var innerDigest = new byte[32];
            for (int i = 0; 8 > i; ++i) System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(innerDigest.AsSpan(4 * i), inner[i]);
            var outer = new byte[96];
            for (int i = 0; 64 > i; ++i) outer[i] = (byte)((32 > i ? key[i] : 0) ^ 0x5C);
            innerDigest.CopyTo(outer, 64);
            result = System.Security.Cryptography.SHA256.HashData(outer);
        }
        return BitConverter.ToUInt32(result, (int)(offset - Result));
    }
}

/// <summary>
/// The digital signature block: RSA signing with a private key that only the chip can decrypt. START takes the key
/// the HMAC block derived (QUERY_BUSY stays 1 without one, which ESP-IDF reports as an HMAC failure). SET_ME decrypts
/// the parameters C (C_Y, C_M, C_RB, and C_BOX at 0x000 to 0x62F) with AES-256-CBC under that key and the IV at
/// 0x630, giving Y, M, Rb (512 bytes each, least significant byte first), the digest MD, M', L, and the 8-byte padding
/// of 0x08, as ESP-IDF's configure_ds.py builds them. It checks MD against SHA-256(Y, M, Rb, M', L, IV) and the
/// padding (QUERY_CHECK bit 0 and bit 1 set on failure) and, if both pass, writes Z = X ** Y mod M (through the
/// Montgomery form with Rb, as the RSA block computes) for X at 0x800, numbers of 32 (L + 1) bits. Operations finish
/// at once.
/// </summary>
public sealed class DigitalSignature : EspDevice
{
    const uint IvBase = 0x630, XBase = 0x800, ZBase = 0xA00, Start = 0xE00, SignStart = 0xE04, Finish = 0xE08;
    const uint QueryBusy = 0xE0C, QueryKeyWrong = 0xE10, QueryCheck = 0xE14, Date = 0xE20;
    const int NumberBytes = 512;

    readonly Hmac hmac;
    readonly byte[] memory = new byte[0xC00];
    byte[]? key;
    bool started;
    uint check;

    public DigitalSignature(Hmac hmac) => this.hmac = hmac;

    public override uint Read(uint offset) => offset switch
    {
        < 0xC00 => BitConverter.ToUInt32(memory, (int)offset),
        QueryBusy => started && null == key ? 1u : 0,
        QueryKeyWrong => started && null == key ? 0u : 1,
        QueryCheck => check,
        Date => 0x2019_1210,
        _ => 0,
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case < 0xC00: BitConverter.TryWriteBytes(memory.AsSpan((int)offset), value); break;
            case Start:
                started = true;
                key = hmac.DigitalSignatureKey;
                check = 0;
                break;
            case SignStart when null != key: Sign(key); break;
            case Finish:
                started = false;
                key = null;
                Array.Clear(memory);
                break;
        }
        return WriteEffect.None;
    }

    static System.Numerics.BigInteger Number(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true);

    void Sign(byte[] aesKey)
    {
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = aesKey;
        byte[] iv = memory.AsSpan((int)IvBase, 16).ToArray();
        byte[] plain = aes.DecryptCbc(memory.AsSpan(0, 3 * NumberBytes + 48), iv, System.Security.Cryptography.PaddingMode.None);
        var y = plain.AsSpan(0, NumberBytes);
        var m = plain.AsSpan(NumberBytes, NumberBytes);
        var rb = plain.AsSpan(2 * NumberBytes, NumberBytes);
        var md = plain.AsSpan(3 * NumberBytes, 32);
        var primeAndLength = plain.AsSpan(3 * NumberBytes + 32, 8);
        var padding = plain.AsSpan(3 * NumberBytes + 40, 8);
        var digestInput = new byte[3 * NumberBytes + 8 + 16];
        plain.AsSpan(0, 3 * NumberBytes).CopyTo(digestInput);
        primeAndLength.CopyTo(digestInput.AsSpan(3 * NumberBytes));
        iv.CopyTo(digestInput, 3 * NumberBytes + 8);
        check = 0;
        if (!md.SequenceEqual(System.Security.Cryptography.SHA256.HashData(digestInput))) check |= 1;
        foreach (byte b in padding)
            if (8 != b) check |= 2;
        Array.Clear(memory, (int)ZBase, NumberBytes);
        if (0 != check) return;
        int bits = 32 * ((BitConverter.ToInt32(primeAndLength[4..]) & 0x7F) + 1);
        var modulus = Number(m);
        if (modulus.IsZero) return;
        var x = Number(memory.AsSpan((int)XBase, bits / 8));
        var r = System.Numerics.BigInteger.One << bits;
        var montgomery = modulus.IsEven ? x % modulus
            : x * Number(rb) % modulus * Rsa.Inverse(r % modulus, modulus) % modulus * Rsa.Inverse(r % modulus, modulus) % modulus;
        var z = System.Numerics.BigInteger.ModPow(montgomery, Number(y), modulus).ToByteArray(isUnsigned: true);
        z.AsSpan(0, Math.Min(z.Length, bits / 8)).CopyTo(memory.AsSpan((int)ZBase));
    }
}
