// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace UBoardSim.Xtensa;

/// <summary>
/// The ESP32-S3's Processor Instruction Extensions (PIE, ESP32-S3 Technical Reference Manual version 1.8, chapter 1).
/// The state of section 1.5.1 is the eight 128-bit QR registers and the user registers RUR and WUR reach: ACCX_0 and
/// ACCX_1 (0 and 1, the 40-bit ACCX), QACC_H_0 to 4 (2 to 6) and QACC_L_0 to 4 (7 to 11, each a 160-bit half of
/// QACC), GPIO_OUT (12), SAR_BYTE (13), FFT_BIT_WIDTH (14), and UA_STATE_0 to 3 (15 to 18). All of it but GPIO_OUT
/// belongs to coprocessor 3 (ESP-IDF's tie.h, "cop_ai"); the FR registers the LDF and STF instructions move belong to
/// coprocessor 0. Each instruction takes one cycle. The results are those of a Feather ESP32-S3 TFT
/// (tools/measurements/s3_pie), also where the manual says otherwise or nothing.
/// </summary>
public sealed partial class XtensaCpu
{
    public const int Coprocessor3DisabledCause = 35;

    /// <summary>The user registers of the PIE state.</summary>
    public const int ACCX_0 = 0, ACCX_1 = 1, QACC_H_0 = 2, QACC_L_0 = 7, GPIO_OUT = 12, SAR_BYTE = 13,
        FFT_BIT_WIDTH = 14, UA_STATE_0 = 15;

    readonly byte[] qRegisters = new byte[8 * 16];

    /// <summary>The core has the ESP32-S3's PIE: the decoder knows its instructions, and coprocessor 3 holds its
    /// state.</summary>
    public bool HasPie { get; init; }

    /// <summary>Gives the 8-bit GPIO_IN port that EE.GET_GPIO_IN reads (section 1.5.2.2).</summary>
    public Func<uint>? GpioIn { get; set; }

    /// <summary>Called with the bits of GPIO_OUT, the 8-bit output port, that changed.</summary>
    public Action<uint>? GpioOutChanged { get; set; }

    // An instruction reads what the pins were GpioInCycles before it: the latest changes of GPIO_OUT, each with GPIO_IN before it.
    const int GpioInCycles = 5;
    readonly (long Cycle, uint Before)[] gpioOutChanges = new (long, uint)[8];
    int gpioOutChange;

    void SetGpioOut(uint value)
    {
        uint changed = (value ^ userRegisters[GPIO_OUT]) & 0xFF;
        if (0 == changed) return;
        if (null != GpioIn) gpioOutChanges[gpioOutChange++ & 7] = (cycles, GpioIn() & 0xFF);
        userRegisters[GPIO_OUT] = value & 0xFF;
        GpioOutChanged?.Invoke(changed);
    }

    uint ReadGpioIn()
    {
        if (null == GpioIn) return 0;
        for (int age = Math.Min(8, gpioOutChange); 0 < age; --age)
        {
            var (cycle, before) = gpioOutChanges[(gpioOutChange - age) & 7];
            if (cycles > cycle - GpioInCycles && cycle + GpioInCycles > cycles) return before;
        }
        return GpioIn() & 0xFF;
    }

    /// <summary>The QR register <paramref name="n"/>.</summary>
    public UInt128 GetQ(int n) => BinaryPrimitives.ReadUInt128LittleEndian(Q(n));

    /// <summary>Sets the QR register <paramref name="n"/>.</summary>
    public void SetQ(int n, UInt128 value) => BinaryPrimitives.WriteUInt128LittleEndian(Q(n), value);

    Span<byte> Q(int n) => qRegisters.AsSpan(16 * n, 16);

    static bool IsPieUserRegister(int ur) => 18 >= ur && GPIO_OUT != ur;

    static uint MaskUser(int ur, uint value) => ur switch
    {
        ACCX_1 or GPIO_OUT => value & 0xFF,
        SAR_BYTE or FFT_BIT_WIDTH => value & 0xF,
        _ => value,
    };

    /// <summary>ACCX as a signed 40-bit number.</summary>
    long Accx
    {
        get => (long)(((ulong)userRegisters[ACCX_1] << 56) | ((ulong)userRegisters[ACCX_0] << 24)) >> 24;
        set
        {
            userRegisters[ACCX_0] = (uint)value;
            userRegisters[ACCX_1] = (uint)(value >> 32) & 0xFF;
        }
    }

    /// <summary>ACCX as an unsigned 40-bit number.</summary>
    long AccxUnsigned => ((long)userRegisters[ACCX_1] << 32) | userRegisters[ACCX_0];

    // QACC is the 320-bit {QACC_H, QACC_L}: 16 segments of 20 bits for 8-bit data or 8 of 40 bits for 16-bit data.
    static int QaccUser(int word) => 5 > word ? QACC_L_0 + word : QACC_H_0 + word - 5;

    void ReadQacc(Span<long> segments, int width, bool signed)
    {
        Span<uint> words = stackalloc uint[12];
        for (int w = 0; 10 > w; ++w) words[w] = userRegisters[QaccUser(w)];
        for (int k = 0; segments.Length > k; ++k)
        {
            int offset = k * width, w = offset >> 5, shift = offset & 31;
            ulong low = words[w] | ((ulong)words[w + 1] << 32);
            ulong bits = (low >> shift) | (0 == shift ? 0 : (ulong)words[w + 2] << (64 - shift));
            segments[k] = signed ? (long)(bits << (64 - width)) >> (64 - width) : (long)(bits & ((1UL << width) - 1));
        }
    }

    void WriteQacc(ReadOnlySpan<long> segments, int width)
    {
        Span<uint> words = stackalloc uint[12];
        for (int k = 0; segments.Length > k; ++k)
        {
            ulong bits = (ulong)segments[k] & ((1UL << width) - 1);
            int offset = k * width;
            for (int done = 0; width > done;)
            {
                int position = offset + done, w = position >> 5, shift = position & 31;
                int count = Math.Min(32 - shift, width - done);
                uint chunk = (uint)((bits >> done) & ((1UL << count) - 1));
                words[w] |= chunk << shift;
                done += count;
            }
        }
        for (int w = 0; 10 > w; ++w) userRegisters[QaccUser(w)] = words[w];
    }

    static long Saturate(long value, long low, long high) => value < low ? low : value > high ? high : value;

    static Span<sbyte> S8(Span<byte> q) => MemoryMarshal.Cast<byte, sbyte>(q);

    static Span<short> S16(Span<byte> q) => MemoryMarshal.Cast<byte, short>(q);

    static Span<ushort> U16(Span<byte> q) => MemoryMarshal.Cast<byte, ushort>(q);

    static Span<int> S32(Span<byte> q) => MemoryMarshal.Cast<byte, int>(q);

    static Span<uint> U32(Span<byte> q) => MemoryMarshal.Cast<byte, uint>(q);

    void LoadBytes(uint address, Span<byte> data)
    {
        for (int k = 0; data.Length > k; k += 4)
            BinaryPrimitives.WriteUInt32LittleEndian(data[k..], Load32(address + (uint)k));
    }

    void StoreBytes(uint address, ReadOnlySpan<byte> data)
    {
        for (int k = 0; data.Length > k; k += 4)
            Store32(address + (uint)k, BinaryPrimitives.ReadUInt32LittleEndian(data[k..]));
    }

    /// <summary>Loads the 16 bytes at <paramref name="address"/> with its low 4 bits cleared.</summary>
    void Load128(uint address, Span<byte> data) => LoadBytes(address & ~15u, data[..16]);

    void Store128(uint address, ReadOnlySpan<byte> data) => StoreBytes(address & ~15u, data[..16]);

    /// <summary>The low 16 bytes of the 32-byte {high, low} shifted right by <paramref name="bytes"/> bytes.</summary>
    static void ShiftRightPair(ReadOnlySpan<byte> low, ReadOnlySpan<byte> high, int bytes, Span<byte> result)
    {
        Span<byte> pair = stackalloc byte[48];
        low[..16].CopyTo(pair);
        high[..16].CopyTo(pair[16..]);
        pair.Slice(bytes, 16).CopyTo(result);
    }

    /// <summary>Shifts the 32-byte {qs1, qs0} by <paramref name="bytes"/> bytes, left if <paramref name="left"/>,
    /// filling with zeros.</summary>
    void ShiftPair(int qs1, int qs0, int bytes, bool left)
    {
        Span<byte> pair = stackalloc byte[32];
        Span<byte> shifted = stackalloc byte[32];
        Q(qs0).CopyTo(pair);
        Q(qs1).CopyTo(pair[16..]);
        if (left) pair[..(32 - bytes)].CopyTo(shifted[bytes..]);
        else pair[bytes..].CopyTo(shifted);
        shifted[..16].CopyTo(Q(qs0));
        shifted[16..].CopyTo(Q(qs1));
    }

    /// <summary>The coprocessor whose state the instruction uses: 0 for the FR registers, 3 for the PIE state, or -1
    /// for the fast GPIO instructions, which use none.</summary>
    static int CoprocessorOf(PieOp op) => op switch
    {
        PieOp.GET_GPIO_IN or PieOp.SET_BIT_GPIO_OUT or PieOp.CLR_BIT_GPIO_OUT or PieOp.WR_MASK_GPIO_OUT => -1,
        PieOp.LDF_128_IP or PieOp.LDF_128_XP or PieOp.LDF_64_IP or PieOp.LDF_64_XP or PieOp.STF_128_IP
            or PieOp.STF_128_XP or PieOp.STF_64_IP or PieOp.STF_64_XP => 0,
        _ => 3,
    };

    /// <summary>Executes a PIE instruction (Op <see cref="XtensaOp.Pie"/>: R holds the <see cref="PieOp"/> and Imm the
    /// instruction word). Returns false if it took a Coprocessor Disabled exception instead.</summary>
    bool ExecutePie(in XtensaInstruction i)
    {
        var encoding = XtensaPie.Encodings[i.R];
        var op = encoding.Op;
        int coprocessor = CoprocessorOf(op);
        if (0 <= coprocessor && 0 == (specialRegisters[CPENABLE] & (1u << coprocessor)))
        {
            GeneralException(Coprocessor0DisabledCause + coprocessor);
            return false;
        }
        uint word = (uint)i.Imm;
        Span<int> v = stackalloc int[8];
        for (int k = 0; encoding.Operands.Length > k; ++k) v[k] = encoding.Operands[k].Value(word);
        Span<byte> data = stackalloc byte[16];
        Span<byte> result = stackalloc byte[16];
        int sar = (int)(specialRegisters[SAR] & 0x3F);
        int sarByte = (int)(userRegisters[SAR_BYTE] & 0xF);
        switch (op)
        {
            // Loads: qu, as, imm or ad.
            case PieOp.VLD_128_IP: case PieOp.VLD_128_XP:
            case PieOp.LD_128_USAR_IP: case PieOp.LD_128_USAR_XP:
            {
                uint address = Ar(v[1]);
                Load128(address, data);
                data.CopyTo(Q(v[0]));
                if (PieOp.LD_128_USAR_IP == op || PieOp.LD_128_USAR_XP == op) userRegisters[SAR_BYTE] = address & 0xF;
                SetAr(v[1], address + PostIncrement(op, v[2]));
                break;
            }
            case PieOp.LD_QR:
                LoadBytes(Ar(v[1]) + (uint)v[2], data);
                data.CopyTo(Q(v[0]));
                break;
            case PieOp.VLD_H_64_IP: case PieOp.VLD_H_64_XP: case PieOp.VLD_L_64_IP: case PieOp.VLD_L_64_XP:
            {
                uint address = Ar(v[1]);
                LoadBytes(address & ~7u, data[..8]);
                bool high = PieOp.VLD_H_64_IP == op || PieOp.VLD_H_64_XP == op;
                data[..8].CopyTo(Q(v[0])[(high ? 8 : 0)..]);
                SetAr(v[1], address + PostIncrement(op, v[2]));
                break;
            }
            case PieOp.VLDBC_8: case PieOp.VLDBC_8_IP: case PieOp.VLDBC_8_XP:
            case PieOp.VLDBC_16: case PieOp.VLDBC_16_IP: case PieOp.VLDBC_16_XP:
            case PieOp.VLDBC_32: case PieOp.VLDBC_32_IP: case PieOp.VLDBC_32_XP:
            {
                uint address = Ar(v[1]);
                int size = op is PieOp.VLDBC_8 or PieOp.VLDBC_8_IP or PieOp.VLDBC_8_XP ? 1
                    : op is PieOp.VLDBC_16 or PieOp.VLDBC_16_IP or PieOp.VLDBC_16_XP ? 2 : 4;
                LoadBroadcast(size, address, Q(v[0]));
                if (PieOp.VLDBC_8 != op && PieOp.VLDBC_16 != op && PieOp.VLDBC_32 != op)
                    SetAr(v[1], address + PostIncrement(op, v[2]));
                break;
            }
            case PieOp.VLDHBC_16_INCP:
            {
                uint address = Ar(v[2]);
                Load128(address, data);
                var lanes = U16(data);
                var low = U16(Q(v[0]));
                var high = U16(Q(v[1]));
                for (int k = 0; 4 > k; ++k) high[2 * k] = high[2 * k + 1] = lanes[4 + k];
                for (int k = 0; 4 > k; ++k) low[2 * k] = low[2 * k + 1] = lanes[k];
                SetAr(v[2], address + 16);
                break;
            }
            case PieOp.LDQA_S8_128_IP: case PieOp.LDQA_S8_128_XP: case PieOp.LDQA_U8_128_IP:
            case PieOp.LDQA_U8_128_XP: case PieOp.LDQA_S16_128_IP: case PieOp.LDQA_S16_128_XP:
            case PieOp.LDQA_U16_128_IP: case PieOp.LDQA_U16_128_XP:
            {
                uint address = Ar(v[0]);
                Load128(address, data);
                MoveToQacc(data, op is PieOp.LDQA_S16_128_IP or PieOp.LDQA_S16_128_XP or PieOp.LDQA_U16_128_IP
                    or PieOp.LDQA_U16_128_XP, op is PieOp.LDQA_S8_128_IP or PieOp.LDQA_S8_128_XP
                    or PieOp.LDQA_S16_128_IP or PieOp.LDQA_S16_128_XP);
                SetAr(v[0], address + PostIncrement(op, v[1]));
                break;
            }
            case PieOp.LD_ACCX_IP:
            {
                uint address = Ar(v[0]);
                LoadBytes(address & ~7u, data[..8]);
                userRegisters[ACCX_0] = BinaryPrimitives.ReadUInt32LittleEndian(data);
                userRegisters[ACCX_1] = data[4];
                SetAr(v[0], address + (uint)v[1]);
                break;
            }
            case PieOp.LD_QACC_H_H_32_IP: case PieOp.LD_QACC_L_H_32_IP:
            {
                uint address = Ar(v[0]);
                uint value = Load32(address & ~3u);
                userRegisters[(PieOp.LD_QACC_H_H_32_IP == op ? QACC_H_0 : QACC_L_0) + 4] = value;
                SetAr(v[0], address + (uint)v[1]);
                break;
            }
            case PieOp.LD_QACC_H_L_128_IP: case PieOp.LD_QACC_L_L_128_IP: case PieOp.LD_UA_STATE_IP:
            {
                uint address = Ar(v[0]);
                Load128(address, data);
                int first = PieOp.LD_QACC_H_L_128_IP == op ? QACC_H_0 : PieOp.LD_QACC_L_L_128_IP == op ? QACC_L_0
                    : UA_STATE_0;
                for (int k = 0; 4 > k; ++k) userRegisters[first + k] = U32(data)[k];
                SetAr(v[0], address + (uint)v[1]);
                break;
            }
            case PieOp.LDF_128_IP: case PieOp.LDF_128_XP:
            {
                uint address = Ar(v[4]);
                Load128(address, data);
                // When operands name one register, the one written last here keeps it.
                foreach (int k in (ReadOnlySpan<int>)[0, 2, 3, 1]) floatRegisters[v[3 - k]] = U32(data)[k];
                SetAr(v[4], address + PostIncrement(op, v[5]));
                break;
            }
            case PieOp.LDF_64_IP: case PieOp.LDF_64_XP:
            {
                uint address = Ar(v[2]);
                LoadBytes(address & ~7u, data[..8]);
                floatRegisters[v[1]] = U32(data)[0];
                floatRegisters[v[0]] = U32(data)[1];
                SetAr(v[2], address + PostIncrement(op, v[3]));
                break;
            }
            case PieOp.LDXQ_32:
            {
                uint index = U16(Q(v[1]))[v[4]];
                uint value = Load32((Ar(v[2]) + index * 4) & ~3u);
                U32(Q(v[0]))[v[3]] = value;
                break;
            }

            // Stores: qv, as, imm or ad.
            case PieOp.VST_128_IP: case PieOp.VST_128_XP:
            {
                uint address = Ar(v[1]);
                Store128(address, Q(v[0]));
                SetAr(v[1], address + PostIncrement(op, v[2]));
                break;
            }
            case PieOp.ST_QR:
                StoreBytes(Ar(v[1]) + (uint)v[2], Q(v[0]));
                break;
            case PieOp.VST_H_64_IP: case PieOp.VST_H_64_XP: case PieOp.VST_L_64_IP: case PieOp.VST_L_64_XP:
            {
                uint address = Ar(v[1]);
                bool high = PieOp.VST_H_64_IP == op || PieOp.VST_H_64_XP == op;
                StoreBytes(address & ~7u, Q(v[0]).Slice(high ? 8 : 0, 8));
                SetAr(v[1], address + PostIncrement(op, v[2]));
                break;
            }
            case PieOp.ST_ACCX_IP:
            {
                uint address = Ar(v[0]);
                Store32(address & ~7u, userRegisters[ACCX_0]);
                Store32((address & ~7u) + 4, userRegisters[ACCX_1]);
                SetAr(v[0], address + (uint)v[1]);
                break;
            }
            case PieOp.ST_QACC_H_H_32_IP: case PieOp.ST_QACC_L_H_32_IP:
            {
                uint address = Ar(v[0]);
                Store32(address & ~3u, userRegisters[(PieOp.ST_QACC_H_H_32_IP == op ? QACC_H_0 : QACC_L_0) + 4]);
                SetAr(v[0], address + (uint)v[1]);
                break;
            }
            case PieOp.ST_QACC_H_L_128_IP: case PieOp.ST_QACC_L_L_128_IP: case PieOp.ST_UA_STATE_IP:
            {
                uint address = Ar(v[0]);
                int first = PieOp.ST_QACC_H_L_128_IP == op ? QACC_H_0 : PieOp.ST_QACC_L_L_128_IP == op ? QACC_L_0
                    : UA_STATE_0;
                for (int k = 0; 4 > k; ++k) U32(data)[k] = userRegisters[first + k];
                Store128(address, data);
                SetAr(v[0], address + (uint)v[1]);
                break;
            }
            case PieOp.STF_128_IP: case PieOp.STF_128_XP:
            {
                uint address = Ar(v[4]);
                for (int k = 0; 4 > k; ++k) U32(data)[k] = floatRegisters[v[3 - k]];
                Store128(address, data);
                SetAr(v[4], address + PostIncrement(op, v[5]));
                break;
            }
            case PieOp.STF_64_IP: case PieOp.STF_64_XP:
            {
                uint address = Ar(v[2]);
                U32(data)[0] = floatRegisters[v[1]];
                U32(data)[1] = floatRegisters[v[0]];
                StoreBytes(address & ~7u, data[..8]);
                SetAr(v[2], address + PostIncrement(op, v[3]));
                break;
            }
            case PieOp.STXQ_32:
            {
                uint index = U16(Q(v[1]))[v[4]];
                Store32((Ar(v[2]) + index * 4) & ~3u, U32(Q(v[0]))[v[3]]);
                break;
            }

            // Moves and logic.
            case PieOp.MV_QR: Q(v[1]).CopyTo(Q(v[0])); break;
            case PieOp.ZERO_Q: Q(v[0]).Clear(); break;
            case PieOp.ZERO_ACCX: userRegisters[ACCX_0] = userRegisters[ACCX_1] = 0; break;
            case PieOp.ZERO_QACC:
                for (int k = 0; 5 > k; ++k) userRegisters[QACC_H_0 + k] = userRegisters[QACC_L_0 + k] = 0;
                break;
            case PieOp.ANDQ: case PieOp.ORQ: case PieOp.XORQ:
            {
                var x = U32(Q(v[1]));
                var y = U32(Q(v[2]));
                var a = U32(result);
                for (int k = 0; 4 > k; ++k)
                    a[k] = PieOp.ANDQ == op ? x[k] & y[k] : PieOp.ORQ == op ? x[k] | y[k] : x[k] ^ y[k];
                result.CopyTo(Q(v[0]));
                break;
            }
            case PieOp.NOTQ:
            {
                var x = U32(Q(v[1]));
                var a = U32(Q(v[0]));
                for (int k = 0; 4 > k; ++k) a[k] = ~x[k];
                break;
            }
            case PieOp.MOVI_32_A: SetAr(v[1], U32(Q(v[0]))[v[2]]); break;
            case PieOp.MOVI_32_Q: U32(Q(v[0]))[v[2]] = Ar(v[1]); break;
            case PieOp.MOV_S8_QACC: case PieOp.MOV_U8_QACC: case PieOp.MOV_S16_QACC: case PieOp.MOV_U16_QACC:
                Q(v[0]).CopyTo(data);
                MoveToQacc(data, PieOp.MOV_S16_QACC == op || PieOp.MOV_U16_QACC == op,
                    PieOp.MOV_S8_QACC == op || PieOp.MOV_S16_QACC == op);
                break;
            case PieOp.VZIP_8: case PieOp.VZIP_16: case PieOp.VZIP_32:
            case PieOp.VUNZIP_8: case PieOp.VUNZIP_16: case PieOp.VUNZIP_32:
            {
                int size = op is PieOp.VZIP_8 or PieOp.VUNZIP_8 ? 1 : op is PieOp.VZIP_16 or PieOp.VUNZIP_16 ? 2 : 4;
                Zip(v[0], v[1], size, op is PieOp.VUNZIP_8 or PieOp.VUNZIP_16 or PieOp.VUNZIP_32);
                break;
            }

            // Unaligned data: {qs1, qs0} shifted by bytes.
            case PieOp.SRC_Q: case PieOp.SRC_Q_QUP:
                ShiftRightPair(Q(v[1]), Q(v[2]), sarByte, result);
                if (PieOp.SRC_Q_QUP == op) Q(v[2]).CopyTo(Q(v[1]));
                result.CopyTo(Q(v[0]));
                break;
            case PieOp.SRC_Q_LD_IP: case PieOp.SRC_Q_LD_XP:
            {
                uint address = Ar(v[1]);
                Load128(address, data);
                ShiftRightPair(Q(v[3]), Q(v[4]), sarByte, result);
                result.CopyTo(Q(v[3]));
                data.CopyTo(Q(v[0]));
                SetAr(v[1], address + PostIncrement(op, v[2]));
                break;
            }
            case PieOp.SRCQ_128_ST_INCP:
            {
                uint address = Ar(v[2]);
                ShiftRightPair(Q(v[0]), Q(v[1]), sarByte, result);
                Store128(address, result);
                SetAr(v[2], address + 16);
                break;
            }
            case PieOp.SLCI_2Q: ShiftPair(v[0], v[1], v[2] + 1, true); break;
            case PieOp.SRCI_2Q: ShiftPair(v[0], v[1], v[2] + 1, false); break;
            case PieOp.SLCXXP_2Q: case PieOp.SRCXXP_2Q:
            {
                uint address = Ar(v[2]);
                ShiftPair(v[0], v[1], (int)(address & 0xF) + 1, PieOp.SLCXXP_2Q == op);
                SetAr(v[2], address + Ar(v[3]));
                break;
            }

            // Element-wise arithmetic: qa (or qz), qx, qy, with the .LD.INCP and .ST.INCP forms' qu or qv and as
            // in front.
            case PieOp.VADDS_S8: case PieOp.VADDS_S16: case PieOp.VADDS_S32:
            case PieOp.VSUBS_S8: case PieOp.VSUBS_S16: case PieOp.VSUBS_S32:
            case PieOp.VMAX_S8: case PieOp.VMAX_S16: case PieOp.VMAX_S32:
            case PieOp.VMIN_S8: case PieOp.VMIN_S16: case PieOp.VMIN_S32:
            case PieOp.VMUL_S8: case PieOp.VMUL_S16: case PieOp.VMUL_U8: case PieOp.VMUL_U16:
            case PieOp.VCMP_EQ_S8: case PieOp.VCMP_EQ_S16: case PieOp.VCMP_EQ_S32:
            case PieOp.VCMP_GT_S8: case PieOp.VCMP_GT_S16: case PieOp.VCMP_GT_S32:
            case PieOp.VCMP_LT_S8: case PieOp.VCMP_LT_S16: case PieOp.VCMP_LT_S32:
                ElementWise(op, Q(v[1]), Q(v[2]), sar, result);
                result.CopyTo(Q(v[0]));
                break;
            case PieOp.VADDS_S8_LD_INCP: case PieOp.VADDS_S16_LD_INCP: case PieOp.VADDS_S32_LD_INCP:
            case PieOp.VSUBS_S8_LD_INCP: case PieOp.VSUBS_S16_LD_INCP: case PieOp.VSUBS_S32_LD_INCP:
            case PieOp.VMAX_S8_LD_INCP: case PieOp.VMAX_S16_LD_INCP: case PieOp.VMAX_S32_LD_INCP:
            case PieOp.VMIN_S8_LD_INCP: case PieOp.VMIN_S16_LD_INCP: case PieOp.VMIN_S32_LD_INCP:
            case PieOp.VMUL_S8_LD_INCP: case PieOp.VMUL_S16_LD_INCP: case PieOp.VMUL_U8_LD_INCP:
            case PieOp.VMUL_U16_LD_INCP:
            {
                uint address = Ar(v[1]);
                Load128(address, data);
                ElementWise(PieBase[(int)op], Q(v[3]), Q(v[4]), sar, result);
                data.CopyTo(Q(v[0]));
                result.CopyTo(Q(v[2]));
                SetAr(v[1], address + 16);
                break;
            }
            case PieOp.VADDS_S8_ST_INCP: case PieOp.VADDS_S16_ST_INCP: case PieOp.VADDS_S32_ST_INCP:
            case PieOp.VSUBS_S8_ST_INCP: case PieOp.VSUBS_S16_ST_INCP: case PieOp.VSUBS_S32_ST_INCP:
            case PieOp.VMAX_S8_ST_INCP: case PieOp.VMAX_S16_ST_INCP: case PieOp.VMAX_S32_ST_INCP:
            case PieOp.VMIN_S8_ST_INCP: case PieOp.VMIN_S16_ST_INCP: case PieOp.VMIN_S32_ST_INCP:
            case PieOp.VMUL_S8_ST_INCP: case PieOp.VMUL_S16_ST_INCP: case PieOp.VMUL_U8_ST_INCP:
            case PieOp.VMUL_U16_ST_INCP:
            {
                uint address = Ar(v[1]);
                Store128(address, Q(v[0]));
                ElementWise(PieBase[(int)op], Q(v[3]), Q(v[4]), sar, result);
                result.CopyTo(Q(v[2]));
                SetAr(v[1], address + 16);
                break;
            }
            case PieOp.VRELU_S8: case PieOp.VRELU_S16:
            {
                var s = Q(v[0]);
                int shift = (int)Ar(v[2]);
                if (PieOp.VRELU_S8 == op)
                {
                    long scale = (sbyte)Ar(v[1]);
                    var lanes = S8(s);
                    for (int k = 0; 16 > k; ++k)
                        if (0 >= lanes[k]) lanes[k] = (sbyte)ShiftProduct(lanes[k] * scale, shift & 0x1F, 16);
                }
                else
                {
                    long scale = (short)Ar(v[1]);
                    var lanes = S16(s);
                    for (int k = 0; 8 > k; ++k)
                        if (0 >= lanes[k]) lanes[k] = (short)ShiftProduct(lanes[k] * scale, shift & 0x3F, 32);
                }
                break;
            }
            case PieOp.VPRELU_S8: case PieOp.VPRELU_S16:
            {
                int shift = (int)Ar(v[3]);
                if (PieOp.VPRELU_S8 == op)
                {
                    var x = S8(Q(v[1]));
                    var y = S8(Q(v[2]));
                    var z = S8(result);
                    for (int k = 0; 16 > k; ++k)
                        z[k] = 0 >= x[k] ? (sbyte)ShiftProduct((long)x[k] * y[k], shift & 0x1F, 16) : x[k];
                }
                else
                {
                    var x = S16(Q(v[1]));
                    var y = S16(Q(v[2]));
                    var z = S16(result);
                    for (int k = 0; 8 > k; ++k)
                        z[k] = 0 >= x[k] ? (short)ShiftProduct((long)x[k] * y[k], shift & 0x3F, 32) : x[k];
                }
                result.CopyTo(Q(v[0]));
                break;
            }
            case PieOp.VSL_32: case PieOp.VSR_32:
            {
                var s = S32(Q(v[1]));
                var a = S32(result);
                for (int k = 0; 4 > k; ++k) 
                    a[k] = 32 <= sar ? PieOp.VSR_32 == op ? 0 : 0 > s[k] ? int.MinValue : int.MaxValue
                        : PieOp.VSL_32 == op ? s[k] << sar : s[k] >> sar;
                result.CopyTo(Q(v[0]));
                break;
            }

            // Multiply-accumulate.
            case PieOp.VMULAS_S8_ACCX: case PieOp.VMULAS_S16_ACCX: case PieOp.VMULAS_U8_ACCX:
            case PieOp.VMULAS_U16_ACCX:
            case PieOp.VMULAS_S8_QACC: case PieOp.VMULAS_S16_QACC: case PieOp.VMULAS_U8_QACC:
            case PieOp.VMULAS_U16_QACC:
                MultiplyAccumulate(op, Q(v[0]), Q(v[1]));
                break;
            case PieOp.VMULAS_S8_ACCX_LD_IP: case PieOp.VMULAS_S8_ACCX_LD_XP: case PieOp.VMULAS_S8_ACCX_LD_IP_QUP:
            case PieOp.VMULAS_S8_ACCX_LD_XP_QUP:
            case PieOp.VMULAS_S16_ACCX_LD_IP: case PieOp.VMULAS_S16_ACCX_LD_XP: case PieOp.VMULAS_S16_ACCX_LD_IP_QUP:
            case PieOp.VMULAS_S16_ACCX_LD_XP_QUP:
            case PieOp.VMULAS_U8_ACCX_LD_IP: case PieOp.VMULAS_U8_ACCX_LD_XP: case PieOp.VMULAS_U8_ACCX_LD_IP_QUP:
            case PieOp.VMULAS_U8_ACCX_LD_XP_QUP:
            case PieOp.VMULAS_U16_ACCX_LD_IP: case PieOp.VMULAS_U16_ACCX_LD_XP: case PieOp.VMULAS_U16_ACCX_LD_IP_QUP:
            case PieOp.VMULAS_U16_ACCX_LD_XP_QUP:
            case PieOp.VMULAS_S8_QACC_LD_IP: case PieOp.VMULAS_S8_QACC_LD_XP: case PieOp.VMULAS_S8_QACC_LD_IP_QUP:
            case PieOp.VMULAS_S8_QACC_LD_XP_QUP:
            case PieOp.VMULAS_S16_QACC_LD_IP: case PieOp.VMULAS_S16_QACC_LD_XP: case PieOp.VMULAS_S16_QACC_LD_IP_QUP:
            case PieOp.VMULAS_S16_QACC_LD_XP_QUP:
            case PieOp.VMULAS_U8_QACC_LD_IP: case PieOp.VMULAS_U8_QACC_LD_XP: case PieOp.VMULAS_U8_QACC_LD_IP_QUP:
            case PieOp.VMULAS_U8_QACC_LD_XP_QUP:
            case PieOp.VMULAS_U16_QACC_LD_IP: case PieOp.VMULAS_U16_QACC_LD_XP: case PieOp.VMULAS_U16_QACC_LD_IP_QUP:
            case PieOp.VMULAS_U16_QACC_LD_XP_QUP:
            {
                // qu, as, imm or ad, qx, qy, and for .QUP qs0 and qs1.
                uint address = Ar(v[1]);
                Load128(address, data);
                MultiplyAccumulate(PieBase[(int)op], Q(v[3]), Q(v[4]));
                if (PieAligns[(int)op]) ShiftRightPair(Q(v[5]), Q(v[6]), sarByte, result);
                data.CopyTo(Q(v[0]));
                if (PieAligns[(int)op]) result.CopyTo(Q(v[5]));
                SetAr(v[1], address + PostIncrement(op, v[2]));
                break;
            }
            case PieOp.VMULAS_S8_QACC_LDBC_INCP: case PieOp.VMULAS_S8_QACC_LDBC_INCP_QUP:
            case PieOp.VMULAS_S16_QACC_LDBC_INCP: case PieOp.VMULAS_S16_QACC_LDBC_INCP_QUP:
            case PieOp.VMULAS_U8_QACC_LDBC_INCP: case PieOp.VMULAS_U8_QACC_LDBC_INCP_QUP:
            case PieOp.VMULAS_U16_QACC_LDBC_INCP: case PieOp.VMULAS_U16_QACC_LDBC_INCP_QUP:
            {
                // qu, as, qx, qy, and for .QUP qs0 and qs1.
                uint address = Ar(v[1]);
                int size = op is PieOp.VMULAS_S8_QACC_LDBC_INCP or PieOp.VMULAS_S8_QACC_LDBC_INCP_QUP
                    or PieOp.VMULAS_U8_QACC_LDBC_INCP or PieOp.VMULAS_U8_QACC_LDBC_INCP_QUP ? 1 : 2;
                LoadBroadcast(size, address, data);
                MultiplyAccumulate(PieBase[(int)op], Q(v[2]), Q(v[3]));
                if (PieAligns[(int)op]) ShiftRightPair(Q(v[4]), Q(v[5]), sarByte, result);
                data.CopyTo(Q(v[0]));
                if (PieAligns[(int)op]) result.CopyTo(Q(v[4]));
                SetAr(v[1], address + (uint)size);
                break;
            }
            case PieOp.VSMULAS_S8_QACC: case PieOp.VSMULAS_S16_QACC:
                ScalarMultiplyAccumulate(PieOp.VSMULAS_S8_QACC == op, Q(v[0]), Q(v[1]), v[2]);
                break;
            case PieOp.VSMULAS_S8_QACC_LD_INCP: case PieOp.VSMULAS_S16_QACC_LD_INCP:
            {
                uint address = Ar(v[1]);
                Load128(address, data);
                ScalarMultiplyAccumulate(PieOp.VSMULAS_S8_QACC_LD_INCP == op, Q(v[2]), Q(v[3]), v[4]);
                data.CopyTo(Q(v[0]));
                SetAr(v[1], address + 16);
                break;
            }
            case PieOp.SRS_ACCX:
            {
                long shifted = ShiftAccumulator(Accx, Ar(v[1]), 0x3F, 40, 0 != v[2]);
                Accx = shifted;
                SetAr(v[0], (uint)Saturate(shifted, int.MinValue, int.MaxValue));
                break;
            }
            case PieOp.SRCMB_S8_QACC: case PieOp.SRCMB_S16_QACC:
            {
                bool bytes = PieOp.SRCMB_S8_QACC == op;
                int count = bytes ? 16 : 8, width = bytes ? 20 : 40;
                Span<long> segments = stackalloc long[count];
                ReadQacc(segments, width, true);
                for (int k = 0; count > k; ++k)
                {
                    segments[k] = ShiftAccumulator(segments[k], Ar(v[1]), bytes ? 0x1Fu : 0x3Fu, width, 0 != v[2]);
                    if (bytes) S8(result)[k] = (sbyte)Saturate(segments[k], sbyte.MinValue, sbyte.MaxValue);
                    else S16(result)[k] = (short)Saturate(segments[k], short.MinValue, short.MaxValue);
                }
                WriteQacc(segments, width);
                result.CopyTo(Q(v[0]));
                break;
            }

            // Complex multiplication and FFT.
            case PieOp.CMUL_S16:
                ComplexMultiply(Q(v[1]), Q(v[2]), v[3], sar, Q(v[0]));
                break;
            case PieOp.CMUL_S16_LD_INCP: case PieOp.CMUL_S16_ST_INCP:
            {
                // qu or qv, as, qz, qx, qy, sel4.
                uint address = Ar(v[1]);
                Q(v[4]).CopyTo(result);
                Q(v[3]).CopyTo(data);
                if (PieOp.CMUL_S16_LD_INCP == op) Load128(address, Q(v[0]));
                else Store128(address, Q(v[0]));
                ComplexMultiply(data, result, v[5], sar, Q(v[2]));
                SetAr(v[1], address + 16);
                break;
            }
            case PieOp.FFT_CMUL_S16_LD_XP:
            {
                // qu, as, ad, qz, qx, qy, sel8.
                uint address = Ar(v[1]);
                Load128(address, data);
                var product = FftComplexProduct(S16(Q(v[4])), S16(Q(v[5])), v[6], sar);
                data.CopyTo(Q(v[0]));
                var z = S16(Q(v[3]));
                (z[2 * (v[6] >> 1)], z[2 * (v[6] >> 1) + 1]) = product;
                SetAr(v[1], address + Ar(v[2]));
                break;
            }
            case PieOp.FFT_CMUL_S16_ST_XP:
            {
                // qx, qy, qv, as, ad, sel8, upd4, sar4.
                uint address = Ar(v[3]);
                var x = S16(Q(v[0]));
                var stored = S16(result);
                (short real, short imaginary) = FftComplexProduct(x, S16(Q(v[1])), v[5], sar);
                var qv = U32(Q(v[2]));
                var words = U32(result);
                int scale = v[7];
                switch (v[6])
                {
                    case 1:
                        for (int k = 0; 4 > k; ++k) stored[k] = (short)(x[k] >> scale);
                        words[2] = qv[2];
                        break;
                    case 2:
                        stored[0] = (short)(x[0] >> scale);
                        stored[1] = (short)(x[1] >> scale);
                        words[1] = qv[2];
                        stored[4] = (short)(x[2] >> scale);
                        stored[5] = (short)(x[3] >> scale);
                        break;
                    case 0:
                        for (int k = 0; 3 > k; ++k) words[k] = qv[k];
                        break;
                    default:
                        real = imaginary = 0;
                        words.Clear();
                        break;
                }
                stored[6] = real;
                stored[7] = imaginary;
                Store128(address, result);
                SetAr(v[3], address + Ar(v[4]));
                break;
            }
            case PieOp.FFT_R2BF_S16:
                Radix2Butterfly(v[0], v[1], Q(v[2]), Q(v[3]), v[4]);
                break;
            case PieOp.FFT_R2BF_S16_ST_INCP:
            {
                // qa0, qx, qy, as, sar4.
                uint address = Ar(v[3]);
                var x = S16(Q(v[1]));
                var y = S16(Q(v[2]));
                var difference = S16(data);
                var sum = S16(result);
                for (int k = 0; 8 > k; ++k)
                {
                    difference[k] = (short)(x[k] - y[k]);
                    sum[k] = (short)((short)(x[k] + y[k]) >> v[4]);
                }
                Store128(address, result);
                data.CopyTo(Q(v[0]));
                SetAr(v[3], address + 16);
                break;
            }
            case PieOp.FFT_VST_R32_DECP:
            {
                uint address = Ar(v[1]);
                var s = S16(Q(v[0]));
                var stored = S16(result);
                for (int k = 0; 4 > k; ++k)
                {
                    stored[2 * k] = (short)(s[6 - 2 * k] >> v[2]);
                    stored[2 * k + 1] = (short)(s[7 - 2 * k] >> v[2]);
                }
                Store128(address, result);
                SetAr(v[1], address - 16);
                break;
            }
            case PieOp.FFT_AMS_S16_LD_INCP: case PieOp.FFT_AMS_S16_LD_INCP_UAUP: case PieOp.FFT_AMS_S16_LD_R32_DECP:
            {
                // qu, as, qz, qz1, qx, qy, qm, sel2.
                uint address = Ar(v[1]);
                Load128(address, data);
                int pair = PieOp.FFT_AMS_S16_LD_INCP_UAUP == op ? 0 : PieOp.FFT_AMS_S16_LD_INCP == op ? 1 : 2;
                AddMultiplySubtract(pair, Q(v[4]), Q(v[5]), Q(v[6]), v[7], sar, out short z0, out short z1,
                    out short w0, out short w1);
                var u = U32(Q(v[0]));
                var loaded = U32(data);
                if (PieOp.FFT_AMS_S16_LD_INCP_UAUP == op)
                {
                    Span<byte> state = stackalloc byte[16];
                    for (int k = 0; 4 > k; ++k) U32(state)[k] = userRegisters[UA_STATE_0 + k];
                    ShiftRightPair(state, data, sarByte, Q(v[0]));
                    for (int k = 0; 4 > k; ++k) userRegisters[UA_STATE_0 + k] = loaded[k];
                }
                else if (PieOp.FFT_AMS_S16_LD_R32_DECP == op)
                {
                    for (int k = 0; 4 > k; ++k) u[k] = loaded[3 - k];
                }
                else data.CopyTo(Q(v[0]));
                var z = S16(Q(v[2]));
                (z[2 * pair], z[2 * pair + 1]) = (z0, z1);
                var w = S16(Q(v[3]));
                (w[2 * pair], w[2 * pair + 1]) = (w0, w1);
                SetAr(v[1], PieOp.FFT_AMS_S16_LD_R32_DECP == op ? address - 16 : address + 16);
                break;
            }
            case PieOp.FFT_AMS_S16_ST_INCP:
            {
                // qv, qz1, at, as, qx, qy, qm, sel2.
                uint address = Ar(v[3]);
                uint at = Ar(v[2]);
                var qv = S16(Q(v[0]));
                var stored = S16(result);
                if (0 == v[7])
                {
                    stored[0] = (short)((short)at >> 1);
                    stored[1] = (short)((short)(at >> 16) >> 1);
                    for (int k = 0; 6 > k; ++k) stored[2 + k] = (short)(qv[k] >> 1);
                }
                else
                {
                    U32(result)[0] = at;
                    for (int k = 0; 3 > k; ++k) U32(result)[1 + k] = U32(Q(v[0]))[k];
                }
                Store128(address, result);
                AddMultiplySubtract(3, Q(v[4]), Q(v[5]), Q(v[6]), v[7], sar, out short z0, out short z1,
                    out short w0, out short w1);
                var w = S16(Q(v[1]));
                (w[6], w[7]) = (w0, w1);
                SetAr(v[3], address + 16);
                SetAr(v[2], ((uint)(ushort)z1 << 16) | (ushort)z0);
                break;
            }
            case PieOp.BITREV:
            {
                uint base16 = Ar(v[1]);
                int width = (int)(userRegisters[FFT_BIT_WIDTH] & 7);
                if (3 > width) width += 8;
                result.Clear();
                var a = U16(result);
                for (int k = 0; 8 > k; ++k)
                {
                    if (3 == width && 6 <= k) break;
                    int index = (int)((base16 + (uint)k) & ((1u << width) - 1));
                    int reversed = 0;
                    for (int b = 0; width > b; ++b) reversed |= ((index >> b) & 1) << (width - 1 - b);
                    a[k] = (ushort)Math.Max(index, reversed);
                }
                result.CopyTo(Q(v[0]));
                SetAr(v[1], base16 + 8);
                break;
            }

            // The fast GPIO interface (section 1.5.2).
            case PieOp.GET_GPIO_IN: SetAr(v[0], ReadGpioIn()); break;
            case PieOp.SET_BIT_GPIO_OUT: SetGpioOut(userRegisters[GPIO_OUT] | (uint)v[0]); break;
            case PieOp.CLR_BIT_GPIO_OUT: SetGpioOut(userRegisters[GPIO_OUT] & ~(uint)v[0]); break;
            case PieOp.WR_MASK_GPIO_OUT:
            {
                uint mask = Ar(v[1]) & 0xFF;
                SetGpioOut((userRegisters[GPIO_OUT] & ~mask) | (Ar(v[0]) & mask));
                break;
            }

            default:
                throw new InvalidOperationException("Not executed: " + encoding.Mnemonic);
        }
        return true;
    }

    /// <summary>The instructions whose address increment is a register (the .XP forms).</summary>
    static readonly bool[] PieIndexed = XtensaPie.Encodings.Select(e => e.Mnemonic.Contains(".xp")).ToArray();

    /// <summary>The instructions that also align data from qs0 and qs1 (the .QUP forms).</summary>
    static readonly bool[] PieAligns = XtensaPie.Encodings.Select(e => e.Mnemonic.EndsWith(".qup")).ToArray();

    /// <summary>For an arithmetic instruction with a load or store, the instruction without it: the one whose
    /// mnemonic ends before .LD, .LDBC, or .ST.</summary>
    static readonly PieOp[] PieBase = XtensaPie.Encodings.Select(e => BaseOf(e)).ToArray();

    static PieOp BaseOf(PieEncoding encoding)
    {
        string name = encoding.Mnemonic;
        foreach (string suffix in new[] { ".ld.", ".ldbc.", ".st." })
        {
            int end = name.IndexOf(suffix, StringComparison.Ordinal);
            if (0 > end) continue;
            foreach (var other in XtensaPie.Encodings)
                if (name[..end] == other.Mnemonic) return other.Op;
        }
        return encoding.Op;
    }

    /// <summary>The address increment of a load or store's .IP immediate (already scaled) or .XP register.</summary>
    uint PostIncrement(PieOp op, int operand) => PieIndexed[(int)op] ? Ar(operand) : (uint)operand;

    /// <summary>A signed product shifted right: one shifted by <paramref name="width"/>, the product's width, or more is
    /// 0, also when it is negative.</summary>
    static long ShiftProduct(long product, int shift, int width) => width > shift ? product >> shift : 0;

    /// <summary>An accumulator of <paramref name="width"/> bits shifted right by the bits of <paramref name="amount"/> under
    /// <paramref name="mask"/>, 0 when that is the width or more. If <paramref name="round"/>, half of the whole register
    /// <paramref name="amount"/> is first added to a number that is not negative and subtracted from a negative one, without
    /// a carry out of the accumulator. That half has the accumulator's width too, with the register's bit 31 as its sign.</summary>
    static long ShiftAccumulator(long value, uint amount, uint mask, int width, bool round)
    {
        int shift = (int)(amount & mask);
        if (width <= shift) return 0;
        if (round)
        {
            long low = (1L << (width - 1)) - 1;
            long half = 0 > (int)amount ? ((int)amount >> 1) | ~low : ((int)amount >> 1) & low;
            value = (value + (0 > value ? -half : half)) << (64 - width) >> (64 - width);
        }
        return value >> shift;
    }

    void LoadBroadcast(int size, uint address, Span<byte> q)
    {
        uint value = 1 == size ? Load8(address) : 2 == size ? Load16(address & ~1u) : Load32(address & ~3u);
        for (int k = 0; 16 > k; k += size)
            for (int b = 0; size > b; ++b) q[k + b] = (byte)(value >> (8 * b));
    }

    /// <summary>Puts the 16 bytes or 8 halfwords of <paramref name="data"/> in QACC's segments, sign extended if
    /// <paramref name="signed"/>.</summary>
    void MoveToQacc(Span<byte> data, bool halfwords, bool signed)
    {
        Span<long> segments = stackalloc long[16];
        if (halfwords)
        {
            for (int k = 0; 8 > k; ++k) segments[k] = signed ? S16(data)[k] : U16(data)[k];
            WriteQacc(segments[..8], 40);
        }
        else
        {
            for (int k = 0; 16 > k; ++k) segments[k] = signed ? S8(data)[k] : data[k];
            WriteQacc(segments, 20);
        }
    }

    static void ElementWise(PieOp op, Span<byte> qx, Span<byte> qy, int sar, Span<byte> result)
    {
        switch (op)
        {
            case PieOp.VADDS_S8: case PieOp.VSUBS_S8: case PieOp.VMAX_S8: case PieOp.VMIN_S8: case PieOp.VMUL_S8:
            case PieOp.VCMP_EQ_S8: case PieOp.VCMP_GT_S8: case PieOp.VCMP_LT_S8:
            {
                var x = S8(qx);
                var y = S8(qy);
                var a = S8(result);
                for (int k = 0; 16 > k; ++k) a[k] = (sbyte)Lane(op, x[k], y[k], sbyte.MinValue, sbyte.MaxValue, sar);
                break;
            }
            case PieOp.VADDS_S16: case PieOp.VSUBS_S16: case PieOp.VMAX_S16: case PieOp.VMIN_S16: case PieOp.VMUL_S16:
            case PieOp.VCMP_EQ_S16: case PieOp.VCMP_GT_S16: case PieOp.VCMP_LT_S16:
            {
                var x = S16(qx);
                var y = S16(qy);
                var a = S16(result);
                for (int k = 0; 8 > k; ++k) a[k] = (short)Lane(op, x[k], y[k], short.MinValue, short.MaxValue, sar);
                break;
            }
            case PieOp.VMUL_U8:
                for (int k = 0; 16 > k; ++k) result[k] = (byte)(((long)qx[k] * qy[k]) >> sar);
                break;
            case PieOp.VMUL_U16:
            {
                var x = U16(qx);
                var y = U16(qy);
                var a = U16(result);
                for (int k = 0; 8 > k; ++k) a[k] = (ushort)(((long)x[k] * y[k]) >> sar);
                break;
            }
            default:
            {
                var x = S32(qx);
                var y = S32(qy);
                var a = S32(result);
                for (int k = 0; 4 > k; ++k) a[k] = (int)Lane(op, x[k], y[k], int.MinValue, int.MaxValue, sar);
                break;
            }
        }
    }

    /// <summary>One element of an element-wise instruction on signed elements whose range is
    /// <paramref name="min"/> to <paramref name="max"/>.</summary>
    static long Lane(PieOp op, long x, long y, long min, long max, int sar) => op switch
    {
        PieOp.VADDS_S8 or PieOp.VADDS_S16 or PieOp.VADDS_S32 => Saturate(x + y, min, max),
        PieOp.VSUBS_S8 or PieOp.VSUBS_S16 or PieOp.VSUBS_S32 => Saturate(x - y, min, max),
        PieOp.VMAX_S8 or PieOp.VMAX_S16 or PieOp.VMAX_S32 => x >= y ? x : y,
        PieOp.VMIN_S8 or PieOp.VMIN_S16 or PieOp.VMIN_S32 => x <= y ? x : y,
        PieOp.VMUL_S8 => ShiftProduct(x * y, sar, 16),
        PieOp.VMUL_S16 => ShiftProduct(x * y, sar, 32),
        PieOp.VCMP_EQ_S8 or PieOp.VCMP_EQ_S16 or PieOp.VCMP_EQ_S32 => x == y ? -1 : 0,
        PieOp.VCMP_GT_S8 or PieOp.VCMP_GT_S16 or PieOp.VCMP_GT_S32 => x > y ? -1 : 0,
        _ => x < y ? -1 : 0,
    };

    void MultiplyAccumulate(PieOp op, Span<byte> qx, Span<byte> qy)
    {
        bool bytes = op is PieOp.VMULAS_S8_ACCX or PieOp.VMULAS_U8_ACCX or PieOp.VMULAS_S8_QACC or PieOp.VMULAS_U8_QACC;
        bool unsigned = op is PieOp.VMULAS_U8_ACCX or PieOp.VMULAS_U16_ACCX or PieOp.VMULAS_U8_QACC
            or PieOp.VMULAS_U16_QACC;
        int count = bytes ? 16 : 8;
        Span<long> products = stackalloc long[16];
        for (int k = 0; count > k; ++k)
            products[k] = bytes
                ? unsigned ? (long)qx[k] * qy[k] : (long)S8(qx)[k] * S8(qy)[k]
                : unsigned ? (long)U16(qx)[k] * U16(qy)[k] : (long)S16(qx)[k] * S16(qy)[k];
        if (op is PieOp.VMULAS_S8_ACCX or PieOp.VMULAS_U8_ACCX or PieOp.VMULAS_S16_ACCX or PieOp.VMULAS_U16_ACCX)
        {
            long sum = unsigned ? AccxUnsigned : Accx;
            for (int k = 0; count > k; ++k) sum += products[k];
            Accx = unsigned ? Saturate(sum, 0, (1L << 40) - 1) : Saturate(sum, -(1L << 39), (1L << 39) - 1);
            return;
        }
        int width = bytes ? 20 : 40;
        Span<long> segments = stackalloc long[count];
        ReadQacc(segments, width, !unsigned);
        for (int k = 0; count > k; ++k)
            segments[k] = unsigned
                ? Math.Min(segments[k] + products[k], (1L << width) - 1)
                : Saturate(segments[k] + products[k], -(1L << (width - 1)), (1L << (width - 1)) - 1);
        WriteQacc(segments, width);
    }

    void ScalarMultiplyAccumulate(bool bytes, Span<byte> qx, Span<byte> qy, int select)
    {
        int count = bytes ? 16 : 8, width = bytes ? 20 : 40;
        long scalar = bytes ? S8(qy)[select] : S16(qy)[select];
        Span<long> segments = stackalloc long[count];
        ReadQacc(segments, width, true);
        for (int k = 0; count > k; ++k)
        {
            long product = (bytes ? S8(qx)[k] : S16(qx)[k]) * scalar;
            segments[k] = Saturate(segments[k] + product, -(1L << (width - 1)), (1L << (width - 1)) - 1);
        }
        WriteQacc(segments, width);
    }

    /// <summary>EE.CMUL.S16: the complex products of the pairs of halfwords that <paramref name="select"/> names (0
    /// and 2 the low four halfwords, 1 and 3 the high four; 2 and 3 multiply by the conjugate of qy).</summary>
    static void ComplexMultiply(Span<byte> qx, Span<byte> qy, int select, int sar, Span<byte> qz)
    {
        var x = S16(qx);
        var y = S16(qy);
        Span<short> z = stackalloc short[8];
        S16(qz).CopyTo(z);
        bool conjugate = 2 <= select;
        for (int pair = 2 * (select & 1); 2 * (select & 1) + 2 > pair; ++pair)
        {
            int re = 2 * pair, im = re + 1;
            long real = (long)x[re] * y[re] + (conjugate ? 1 : -1) * (long)x[im] * y[im];
            long imaginary = (long)x[re] * y[im] - (conjugate ? 1 : -1) * (long)x[im] * y[re];
            z[re] = (short)ShiftProduct(real, sar, 32);
            z[im] = (short)ShiftProduct(imaginary, sar, 32);
        }
        z.CopyTo(S16(qz));
    }

    /// <summary>EE.FFT.CMUL.S16's product of the complex number in halfwords 2k and 2k + 1, k =
    /// <paramref name="select"/> / 2: by the conjugate of qy's if <paramref name="select"/> is even.</summary>
    static (short Real, short Imaginary) FftComplexProduct(Span<short> x, Span<short> y, int select, int sar)
    {
        int re = 2 * (select >> 1), im = re + 1;
        int sign = 0 == (select & 1) ? 1 : -1;
        long real = (long)x[re] * y[re] + sign * (long)x[im] * y[im];
        long imaginary = (long)x[im] * y[re] - sign * (long)x[re] * y[im];
        return ((short)ShiftProduct(real, sar, 32), (short)ShiftProduct(imaginary, sar, 32));
    }

    void Radix2Butterfly(int qa0, int qa1, Span<byte> qx, Span<byte> qy, int select)
    {
        var x = U32(qx);
        var y = U32(qy);
        Span<uint> a = stackalloc uint[4];
        Span<uint> b = stackalloc uint[4];
        if (0 == select)
        {
            (a[0], a[1], a[2], a[3]) = (x[0], x[1], y[0], y[1]);
            (b[0], b[1], b[2], b[3]) = (x[2], x[3], y[2], y[3]);
        }
        else
        {
            (a[0], a[1], a[2], a[3]) = (x[0], x[2], y[0], y[2]);
            (b[0], b[1], b[2], b[3]) = (x[1], x[3], y[1], y[3]);
        }
        var opA = MemoryMarshal.Cast<uint, short>(a);
        var opB = MemoryMarshal.Cast<uint, short>(b);
        var first = S16(Q(qa0));
        var second = S16(Q(qa1));
        Span<short> low = stackalloc short[8];
        Span<short> high = stackalloc short[8];
        for (int k = 0; 4 > k; ++k)
        {
            low[k] = (short)(opA[k] + opB[k]);
            low[4 + k] = (short)(opA[k] - opB[k]);
            high[k] = (short)(opA[4 + k] + opB[4 + k]);
            high[4 + k] = (short)(opA[4 + k] - opB[4 + k]);
        }
        high.CopyTo(second);
        low.CopyTo(first);
    }

    /// <summary>The add, multiply, and subtract of the EE.FFT.AMS instructions on halfwords 2p and 2p + 1:
    /// <paramref name="z0"/> and <paramref name="z1"/> go to qz, <paramref name="w0"/> and <paramref name="w1"/> to
    /// qz1.</summary>
    static void AddMultiplySubtract(int pair, Span<byte> qx, Span<byte> qy, Span<byte> qm, int select, int sar,
        out short z0, out short z1, out short w0, out short w1)
    {
        int re = 2 * pair, im = re + 1;
        long xr = S16(qx)[re], xi = S16(qx)[im], yr = S16(qy)[re], yi = S16(qy)[im];
        long mr = S16(qm)[re], mi = S16(qm)[im];
        short temp0 = (short)(xr + yr), temp1 = (short)(xi - yi);
        long dr = (short)(xr - yr), di = (short)(xi + yi);
        long real = 0 == select ? dr * mr - di * mi : di * mi + dr * mr;
        long imaginary = 0 == select ? dr * mi + di * mr : di * mr - dr * mi;
        short temp2 = (short)ShiftProduct(real, sar, 32), temp3 = (short)ShiftProduct(imaginary, sar, 32);
        z0 = (short)(temp0 + temp2);
        z1 = (short)(temp1 + temp3);
        w0 = (short)(temp0 - temp2);
        w1 = (short)(temp3 - temp1);
    }

    /// <summary>EE.VZIP interleaves the elements of {qs1, qs0}; EE.VUNZIP (<paramref name="unzip"/>) puts the even
    /// ones in qs0 and the odd ones in qs1.</summary>
    void Zip(int qs0, int qs1, int size, bool unzip)
    {
        Span<byte> pair = stackalloc byte[32];
        Span<byte> shuffled = stackalloc byte[32];
        Q(qs0).CopyTo(pair);
        Q(qs1).CopyTo(pair[16..]);
        int count = 16 / size;
        for (int k = 0; count > k; ++k)
        {
            if (unzip)
            {
                pair.Slice(2 * k * size, size).CopyTo(shuffled[(k * size)..]);
                pair.Slice((2 * k + 1) * size, size).CopyTo(shuffled[(16 + k * size)..]);
            }
            else
            {
                pair.Slice(k * size, size).CopyTo(shuffled[(2 * k * size)..]);
                pair.Slice(16 + k * size, size).CopyTo(shuffled[((2 * k + 1) * size)..]);
            }
        }
        shuffled[..16].CopyTo(Q(qs0));
        shuffled[16..].CopyTo(Q(qs1));
    }
}
