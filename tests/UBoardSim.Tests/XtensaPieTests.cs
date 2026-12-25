// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.IO.Compression;
using System.Numerics;
using UBoardSim.Xtensa;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-S3's Processor Instruction Extensions (PIE): the decoder against xtensa-esp32s3-elf-objdump
/// (tests/XtensaGolden/pie.txt.gz, written by tools/gen_xtensa_pie.py), and each instruction group executed from
/// words that xtensa-esp32s3-elf-as assembled, with results worked out from the ESP32-S3 Technical Reference Manual
/// (version 1.8, section 1.8).
/// </summary>
public class XtensaPieTests
{
    const uint Code = XtensaTestBus.RamStart + 0x100;
    const uint Data = XtensaTestBus.RamStart + 0x1000;
    const int Offset = (int)(Data - XtensaTestBus.RamStart);

    /// <summary>Instruction words from xtensa-esp32s3-elf-as (esp-15.2.0_20251204).</summary>
    static readonly Dictionary<string, uint> Words = new()
    {
        ["ee.vld.128.ip q1, a2, 16"] = 0x838124,
        ["ee.vld.128.xp q2, a3, a4"] = 0x9D2434,
        ["ee.vst.128.ip q1, a5, -32"] = 0xCAFE54,
        ["ee.vst.128.xp q7, a5, a6"] = 0xBDF654,
        ["ee.vld.h.64.ip q3, a2, 8"] = 0x988124,
        ["ee.vld.l.64.xp q3, a2, a4"] = 0x9DB424,
        ["ee.vst.h.64.ip q3, a2, -8"] = 0xDBFF24,
        ["ee.vst.l.64.xp q3, a2, a4"] = 0xDDC424,
        ["ee.ld.128.usar.ip q4, a2, 16"] = 0xA10124,
        ["ee.ld.128.usar.xp q4, a2, a3"] = 0xAD0324,
        ["ee.vldbc.8 q0, a2"] = 0xCD3B24,
        ["ee.vldbc.16.ip q0, a2, 2"] = 0x850124,
        ["ee.vldbc.32.xp q0, a2, a3"] = 0x8D1324,
        ["ee.vldhbc.16.incp q0, q1, a2"] = 0xCC1224,
        ["ee.ldqa.s8.128.ip a2, 16"] = 0x110124,
        ["ee.ldqa.u16.128.xp a2, a3"] = 0x7A4324,
        ["ee.ld.accx.ip a2, 8"] = 0x0E0124,
        ["ee.st.accx.ip a2, -8"] = 0x427F24,
        ["ee.ld.qacc_h.h.32.ip a2, 4"] = 0x1E0124,
        ["ee.ld.qacc_h.l.128.ip a2, 16"] = 0x060124,
        ["ee.ld.qacc_l.h.32.ip a2, 4"] = 0x160124,
        ["ee.ld.qacc_l.l.128.ip a2, 16"] = 0x000124,
        ["ee.st.qacc_h.h.32.ip a2, 4"] = 0x120124,
        ["ee.st.qacc_l.l.128.ip a2, 16"] = 0x0C0124,
        ["ee.ld.ua_state.ip a2, 16"] = 0x100124,
        ["ee.st.ua_state.ip a2, -16"] = 0x5C7F24,
        ["ee.ldf.128.ip f3, f2, f1, f0, a2, 16"] = 0x8109112E,
        ["ee.stf.64.xp f1, f0, a2, a3"] = 0x071320,
        ["ld.qr q1, a2, 32"] = 0xCDA224,
        ["st.qr q3, a4, -16"] = 0xDDEF44,
        ["mv.qr q2, q5"] = 0x9F0824,
        ["ee.ldxq.32 q0, q1, a2, 2, 3"] = 0xE1F05D2E,
        ["ee.stxq.32 q0, q1, a2, 1, 5"] = 0xE688602E,
        ["ee.movi.32.a q1, a2, 3"] = 0xCDFD24,
        ["ee.movi.32.q q1, a3, 2"] = 0xCDBA34,
        ["ee.orq q2, q0, q1"] = 0xDD7024,
        ["ee.andq q2, q0, q1"] = 0xDD3024,
        ["ee.xorq q2, q0, q1"] = 0xDD3124,
        ["ee.notq q2, q0"] = 0xDD7F04,
        ["ee.zero.q q2"] = 0xDD7FA4,
        ["ee.zero.accx"] = 0x250804,
        ["ee.zero.qacc"] = 0x250844,
        ["ee.src.q q0, q1, q2"] = 0xDC1304,
        ["ee.src.q.qup q0, q1, q2"] = 0xDC1704,
        ["ee.src.q.ld.ip q3, a2, 16, q1, q2"] = 0xE023412E,
        ["ee.srcq.128.st.incp q1, q2, a2"] = 0xDC1E24,
        ["ee.slci.2q q1, q0, 3"] = 0xCC8634,
        ["ee.srci.2q q1, q0, 3"] = 0xCC8A34,
        ["ee.slcxxp.2q q1, q0, a2, a3"] = 0x868324,
        ["ee.srcxxp.2q q1, q0, a2, a3"] = 0xC68324,
        ["ee.vmulas.s16.accx q0, q1"] = 0x1A0884,
        ["ee.vmulas.s8.accx.ld.ip q2, a2, 16, q0, q1"] = 0xF182012E,
        ["ee.vmulas.u8.accx q0, q1"] = 0x0A08C4,
        ["ee.vmulas.s8.qacc q0, q1"] = 0x1A28C4,
        ["ee.vmulas.s16.qacc.ld.xp.qup q2, a2, a3, q0, q1, q4, q5"] = 0xB5C5032E,
        ["ee.vmulas.u16.qacc q0, q1"] = 0x0A2884,
        ["ee.vmulas.s16.qacc.ldbc.incp q2, a2, q0, q1"] = 0x878824,
        ["ee.vsmulas.s16.qacc q0, q1, 3"] = 0x9EA8C4,
        ["ee.srs.accx a3, a4, 0"] = 0x7E1344,
        ["ee.srcmb.s16.qacc q3, a4, 0"] = 0xDDF244,
        ["ee.srcmb.s8.qacc q3, a4, 0"] = 0xDDFA44,
        ["ee.mov.s16.qacc q1"] = 0xCDFF24,
        ["ee.mov.u8.qacc q1"] = 0xCDFF74,
        ["ee.vmul.s16 q2, q0, q1"] = 0x9E2884,
        ["ee.vmul.u8 q2, q0, q1"] = 0x9E28B4,
        ["ee.vmul.s8.st.incp q3, a2, q2, q0, q1"] = 0xE5B2032E,
        ["ee.vadds.s8 q2, q0, q1"] = 0x9E0884,
        ["ee.vsubs.s16 q2, q0, q1"] = 0x9E28D4,
        ["ee.vadds.s32.ld.incp q3, a2, q2, q0, q1"] = 0xE1BA0D2E,
        ["ee.vrelu.s16 q0, a2, a3"] = 0xCD1234,
        ["ee.vprelu.s8 q2, q0, q1, a2"] = 0x9C2824,
        ["ee.vcmp.gt.s16 q2, q0, q1"] = 0x9E08C4,
        ["ee.vmax.s32 q2, q0, q1"] = 0x9E2834,
        ["ee.vmin.s8 q2, q0, q1"] = 0x9E2874,
        ["ee.vsr.32 q2, q0"] = 0xCD3FA4,
        ["ee.vsl.32 q2, q0"] = 0xCD3F24,
        ["ee.vzip.16 q0, q1"] = 0xCC83B4,
        ["ee.vunzip.8 q0, q1"] = 0xCC83A4,
        ["ee.cmul.s16 q2, q0, q1, 0"] = 0x9E0804,
        ["ee.cmul.s16 q2, q0, q1, 3"] = 0x9E0834,
        ["ee.cmul.s16.ld.incp q3, a2, q2, q0, q1, 1"] = 0xE18A0D2E,
        ["ee.fft.r2bf.s16 q2, q3, q0, q1, 0"] = 0xDC3024,
        ["ee.fft.r2bf.s16.st.incp q2, q0, q1, a2, 1"] = 0xE89A042E,
        ["ee.fft.ams.s16.ld.incp q4, a2, q2, q3, q0, q1, q5, 0"] = 0xD01D1C2E,
        ["ee.fft.ams.s16.st.incp q4, q3, a3, a2, q0, q1, q5, 1"] = 0xA5C8623E,
        ["ee.fft.cmul.s16.ld.xp q4, a2, a3, q2, q0, q1, 1"] = 0xDC1A232E,
        ["ee.fft.cmul.s16.st.xp q0, q1, q2, a2, a3, 7, 1, 1"] = 0xAA9A332E,
        ["ee.fft.vst.r32.decp q0, a2, 1"] = 0xCD3724,
        ["ee.bitrev q0, a2"] = 0xCD7B24,
        ["ee.wr_mask_gpio_out a2, a3"] = 0x724324,
        ["ee.set_bit_gpio_out 129"] = 0x754814,
        ["ee.clr_bit_gpio_out 1"] = 0x764014,
        ["ee.get_gpio_in a2"] = 0x650824,
        ["rur.accx_0 a2"] = 0xE32000,
        ["rur.gpio_out a2"] = 0xE320C0,
        ["wur.accx_1 a2"] = 0xF30120,
    };

    readonly XtensaTestBus bus = new();
    readonly XtensaCpu cpu;

    public XtensaPieTests()
    {
        cpu = new XtensaCpu(bus) { HasPie = true };
        cpu.WriteSpecial(XtensaCpu.PS, 0);
    }

    /// <summary>Executes one instruction at Code and checks that it took no exception and one cycle.</summary>
    void Execute(string text)
    {
        uint word = Words[text];
        int length = XtensaDecoder.LengthOf((byte)word);
        for (int k = 0; length > k; ++k) bus.Ram[Code - XtensaTestBus.RamStart + k] = (byte)(word >> (8 * k));
        cpu.Pc = Code;
        long before = cpu.Cycles;
        cpu.Step();
        Assert.Equal(Code + (uint)length, cpu.Pc);
        Assert.Equal(before + 1, cpu.Cycles);
    }

    /// <summary>Executes one instruction at Code that must take the exception <paramref name="cause"/>.</summary>
    void ExecuteFaulting(string text, int cause)
    {
        uint word = Words[text];
        for (int k = 0; 4 > k; ++k) bus.Ram[Code - XtensaTestBus.RamStart + k] = (byte)(word >> (8 * k));
        cpu.Pc = Code;
        cpu.Step();
        Assert.Equal((uint)cause, cpu.ReadSpecial(XtensaCpu.EXCCAUSE));
        Assert.Equal(Code, cpu.ReadSpecial(XtensaCpu.EPC1));
    }

    static UInt128 FromBytes(ReadOnlySpan<byte> bytes)
    {
        var padded = new byte[16];
        bytes.CopyTo(padded);
        return BitConverter.ToUInt128(padded);
    }

    static byte[] Bytes(UInt128 value)
    {
        var bytes = new byte[16];
        BitConverter.TryWriteBytes(bytes, value);
        return bytes;
    }

    static UInt128 Q8(params int[] lanes) => FromBytes(lanes.Select(l => (byte)l).ToArray());

    static UInt128 Q16(params int[] lanes) =>
        FromBytes(lanes.SelectMany(l => BitConverter.GetBytes((short)l)).ToArray());

    static UInt128 Q32(params long[] lanes) =>
        FromBytes(lanes.SelectMany(l => BitConverter.GetBytes((uint)l)).ToArray());

    static sbyte[] S8(UInt128 q) => Bytes(q).Select(b => (sbyte)b).ToArray();

    static short[] S16(UInt128 q) =>
        Enumerable.Range(0, 8).Select(k => BitConverter.ToInt16(Bytes(q), 2 * k)).ToArray();

    static int[] S32(UInt128 q) => Enumerable.Range(0, 4).Select(k => BitConverter.ToInt32(Bytes(q), 4 * k)).ToArray();

    static UInt128 Sequence(int first) => FromBytes(Enumerable.Range(first, 16).Select(b => (byte)b).ToArray());

    void Poke(uint address, UInt128 value) => Bytes(value).CopyTo(bus.Ram, (int)(address - XtensaTestBus.RamStart));

    UInt128 Peek(uint address) => FromBytes(bus.Ram.AsSpan((int)(address - XtensaTestBus.RamStart), 16));

    uint Peek32(uint address) => BitConverter.ToUInt32(bus.Ram, (int)(address - XtensaTestBus.RamStart));

    /// <summary>QACC's segments of <paramref name="width"/> bits (20 or 40), from the user registers QACC_L_0 to 4
    /// (bits 0 to 159) and QACC_H_0 to 4 (bits 160 to 319).</summary>
    static int QaccUser(int word) => 5 > word ? XtensaCpu.QACC_L_0 + word : XtensaCpu.QACC_H_0 + word - 5;

    long[] Qacc(int width, bool signed = true)
    {
        BigInteger all = 0;
        for (int w = 9; 0 <= w; --w) all = (all << 32) | cpu.ReadUser(QaccUser(w));
        var segments = new long[320 / width];
        for (int k = 0; segments.Length > k; ++k)
        {
            long value = (long)((all >> (k * width)) & ((BigInteger.One << width) - 1));
            segments[k] = signed && 0 != (value >> (width - 1)) ? value - (1L << width) : value;
        }
        return segments;
    }

    void SetQacc(int width, params long[] segments)
    {
        BigInteger all = 0;
        for (int k = segments.Length - 1; 0 <= k; --k) all = (all << width) | (segments[k] & ((1L << width) - 1));
        for (int w = 0; 10 > w; ++w)
            cpu.WriteUser(QaccUser(w), (uint)((all >> (32 * w)) & 0xFFFF_FFFF));
    }

    long Accx => ((long)cpu.ReadUser(XtensaCpu.ACCX_1) << 56 | (long)cpu.ReadUser(XtensaCpu.ACCX_0) << 24) >> 24;

    void SetAccx(long value)
    {
        cpu.WriteUser(XtensaCpu.ACCX_0, (uint)value);
        cpu.WriteUser(XtensaCpu.ACCX_1, (uint)(value >> 32));
    }

    /// <summary>The 16 bytes from byte <paramref name="shift"/> of the 32-byte {high, low}.</summary>
    static UInt128 Concatenated(UInt128 low, UInt128 high, int shift) =>
        (UInt128)(((new BigInteger(Bytes(high).Concat(new byte[1]).ToArray()) << 128) |
            new BigInteger(Bytes(low).Concat(new byte[1]).ToArray())) >> (8 * shift) & ((BigInteger.One << 128) - 1));

    [Fact(DisplayName = "PIE: the decoder gives the text xtensa-esp32s3-elf-objdump gives")]
    public void DecoderMatchesObjdump()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "XtensaGolden", "pie.txt.gz"));
        using var reader = new StreamReader(new GZipStream(file, CompressionMode.Decompress));
        var mismatches = new List<string>();
        var seen = new HashSet<PieOp>();
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            string[] fields = line.Split('\t', 2);
            uint word = Convert.ToUInt32(fields[0], 16);
            var instruction = XtensaDecoder.Decode(word, pie: true);
            string? ours = XtensaDisassembler.Disassemble(instruction, 0);
            if (XtensaOp.Pie != instruction.Op || fields[1] != ours ||
                XtensaDecoder.LengthOf((byte)word) != instruction.Length)
                mismatches.Add($"{fields[0]}: objdump \"{fields[1]}\", uBoardSim \"{ours}\"");
            else seen.Add((PieOp)instruction.R);
            Assert.NotEqual(XtensaOp.Pie, XtensaDecoder.Decode(word).Op);
            ++count;
        }
        Assert.Equal(220 * 24, count);
        Assert.Empty(mismatches.Take(20));
        Assert.Equal(XtensaPie.Encodings.Length, seen.Count);
    }

    [Fact(DisplayName = "PIE: the test words disassemble to the text they were assembled from")]
    public void TestWordsRoundTrip()
    {
        foreach (var (text, word) in Words)
        {
            var instruction = XtensaDecoder.Decode(word, pie: true);
            if (XtensaOp.Pie != instruction.Op) continue;
            int space = text.IndexOf(' ');
            string expected = 0 > space ? text : text[..space] + "\t" + text[(space + 1)..];
            Assert.Equal(expected, XtensaDisassembler.Disassemble(instruction, 0));
        }
    }

    [Fact(DisplayName = "PIE: a core without the extension (the ESP32-S2's) takes IllegalInstruction")]
    public void NoPieIsIllegal()
    {
        var plain = new XtensaCpu(bus);
        plain.WriteSpecial(XtensaCpu.PS, 0);
        uint word = Words["ee.vld.128.ip q1, a2, 16"];
        for (int k = 0; 3 > k; ++k) bus.Ram[Code - XtensaTestBus.RamStart + k] = (byte)(word >> (8 * k));
        plain.Pc = Code;
        plain.Step();
        Assert.Equal((uint)XtensaCpu.IllegalInstructionCause, plain.ReadSpecial(XtensaCpu.EXCCAUSE));
    }

    [Fact(DisplayName = "Xtensa: a core configured without loops, MAC16, booleans, floating point, and S32C1I (the ESP32-S2's) takes IllegalInstruction for them and their registers")]
    public void MissingOptionsAreIllegal()
    {
        var s2 = new XtensaCpu(bus)
        {
            Missing = XtensaMissingOptions.Loops | XtensaMissingOptions.Mac16 | XtensaMissingOptions.Booleans
                | XtensaMissingOptions.FloatingPoint | XtensaMissingOptions.S32C1I,
        };
        // add.s f0, f1, f2; loop a2, +16; s32c1i a2, a3, 0; rsr.lcount a2; andb b0, b1, b2; mula.dd.ll.lddec m0, a2, m0, m2
        (uint Word, XtensaOp Op)[] cases =
        [
            (0x0A_0120, XtensaOp.ADD_S), (0x10_8276, XtensaOp.LOOP), (0x00_E322, XtensaOp.S32C1I),
            (0x03_0220, XtensaOp.RSR), (0x02_0120, XtensaOp.ANDB),
        ];
        foreach (var (word, op) in cases)
        {
            Assert.Equal(op, XtensaDecoder.Decode(word, false, false).Op);
            s2.WriteSpecial(XtensaCpu.PS, 0);
            s2.WriteSpecial(XtensaCpu.CPENABLE, 1);
            s2.WriteSpecial(XtensaCpu.EXCCAUSE, 63);
            for (int k = 0; 3 > k; ++k) bus.Ram[Code - XtensaTestBus.RamStart + k] = (byte)(word >> (8 * k));
            s2.Pc = Code;
            s2.Step();
            Assert.Equal((uint)XtensaCpu.IllegalInstructionCause, s2.ReadSpecial(XtensaCpu.EXCCAUSE));
        }
        // A plain add still runs.
        s2.WriteSpecial(XtensaCpu.EXCCAUSE, 63);
        uint add = 0x80_2340;   // add a2, a3, a4
        Assert.Equal(XtensaOp.ADD, XtensaDecoder.Decode(add, false, false).Op);
        for (int k = 0; 3 > k; ++k) bus.Ram[Code - XtensaTestBus.RamStart + k] = (byte)(add >> (8 * k));
        s2.Pc = Code;
        s2.Step();
        Assert.Equal(Code + 3, s2.Pc);
    }

    [Fact(DisplayName = "PIE: CPENABLE bit 3 gates the PIE state, bit 0 the LDF and STF instructions")]
    public void CoprocessorGating()
    {
        cpu.SetA(2, Data);
        cpu.WriteSpecial(XtensaCpu.CPENABLE, 0xF7);
        ExecuteFaulting("ee.vld.128.ip q1, a2, 16", XtensaCpu.Coprocessor3DisabledCause);
        Assert.Equal(Data, cpu.GetA(2));
        cpu.WriteSpecial(XtensaCpu.PS, 0);
        ExecuteFaulting("ee.zero.accx", XtensaCpu.Coprocessor3DisabledCause);
        cpu.WriteSpecial(XtensaCpu.PS, 0);
        ExecuteFaulting("rur.accx_0 a2", XtensaCpu.Coprocessor3DisabledCause);
        cpu.WriteSpecial(XtensaCpu.PS, 0);
        ExecuteFaulting("wur.accx_1 a2", XtensaCpu.Coprocessor3DisabledCause);
        cpu.WriteSpecial(XtensaCpu.PS, 0);
        cpu.WriteUser(XtensaCpu.GPIO_OUT, 0x5A);
        Execute("rur.gpio_out a2");
        Assert.Equal(0x5Au, cpu.GetA(2));
        cpu.SetA(2, Data);
        Execute("ee.ldf.128.ip f3, f2, f1, f0, a2, 16");
        cpu.WriteSpecial(XtensaCpu.CPENABLE, 0xFE);
        ExecuteFaulting("ee.ldf.128.ip f3, f2, f1, f0, a2, 16", XtensaCpu.Coprocessor0DisabledCause);
        cpu.WriteSpecial(XtensaCpu.PS, 0);
        cpu.SetA(2, Data);
        Execute("ee.vld.128.ip q1, a2, 16");
        cpu.WriteSpecial(XtensaCpu.CPENABLE, 0);
        Execute("ee.set_bit_gpio_out 129");
    }

    [Fact(DisplayName = "PIE: the 128-bit and 64-bit loads and stores align the address and update it")]
    public void VectorLoadsAndStores()
    {
        Poke(Data, Sequence(0x10));
        Poke(Data + 16, Sequence(0x40));
        cpu.SetA(2, Data + 5);
        Execute("ee.vld.128.ip q1, a2, 16");
        Assert.Equal(Sequence(0x10), cpu.GetQ(1));
        Assert.Equal(Data + 21, cpu.GetA(2));
        cpu.SetA(3, Data + 16);
        cpu.SetA(4, unchecked((uint)-16));
        Execute("ee.vld.128.xp q2, a3, a4");
        Assert.Equal(Sequence(0x40), cpu.GetQ(2));
        Assert.Equal(Data, cpu.GetA(3));
        cpu.SetA(5, Data + 0x47);
        Execute("ee.vst.128.ip q1, a5, -32");
        Assert.Equal(Sequence(0x10), Peek(Data + 0x40));
        Assert.Equal(Data + 0x27, cpu.GetA(5));
        cpu.SetQ(7, Sequence(0x80));
        cpu.SetA(5, Data + 0x60);
        cpu.SetA(6, 0x100);
        Execute("ee.vst.128.xp q7, a5, a6");
        Assert.Equal(Sequence(0x80), Peek(Data + 0x60));
        Assert.Equal(Data + 0x160, cpu.GetA(5));
        cpu.SetQ(3, 0);
        cpu.SetA(2, Data + 12);
        Execute("ee.vld.h.64.ip q3, a2, 8");
        Assert.Equal(Sequence(0x18) << 64, cpu.GetQ(3));
        Assert.Equal(Data + 20, cpu.GetA(2));
        cpu.SetA(4, 8);
        Execute("ee.vld.l.64.xp q3, a2, a4");
        Assert.Equal((Sequence(0x18) << 64) | (Sequence(0x40) & ulong.MaxValue), cpu.GetQ(3));
        Assert.Equal(Data + 28, cpu.GetA(2));
        cpu.SetA(2, Data + 0x80);
        Execute("ee.vst.h.64.ip q3, a2, -8");
        Assert.Equal((ulong)(Sequence(0x18) & ulong.MaxValue), (ulong)(Peek(Data + 0x80) & ulong.MaxValue));
        Assert.Equal(Data + 0x78, cpu.GetA(2));
        Execute("ee.vst.l.64.xp q3, a2, a4");
        Assert.Equal((ulong)(Sequence(0x40) & ulong.MaxValue), (ulong)(Peek(Data + 0x78) & ulong.MaxValue));
        Assert.Equal(Data + 0x80, cpu.GetA(2));
    }

    [Fact(DisplayName = "PIE: LD.128.USAR, the broadcast loads, and LDXQ and STXQ")]
    public void UnalignedBroadcastAndIndexedLoads()
    {
        Poke(Data, Sequence(0x10));
        Poke(Data + 16, Sequence(0x40));
        cpu.SetA(2, Data + 0x13);
        Execute("ee.ld.128.usar.ip q4, a2, 16");
        Assert.Equal(Sequence(0x40), cpu.GetQ(4));
        Assert.Equal(3u, cpu.ReadUser(XtensaCpu.SAR_BYTE));
        Assert.Equal(Data + 0x23, cpu.GetA(2));
        cpu.SetA(2, Data + 0x0A);
        cpu.SetA(3, 6);
        Execute("ee.ld.128.usar.xp q4, a2, a3");
        Assert.Equal(Sequence(0x10), cpu.GetQ(4));
        Assert.Equal(0xAu, cpu.ReadUser(XtensaCpu.SAR_BYTE));
        Assert.Equal(Data + 0x10, cpu.GetA(2));
        cpu.SetA(2, Data + 3);
        Execute("ee.vldbc.8 q0, a2");
        Assert.Equal(Q8(Enumerable.Repeat(0x13, 16).ToArray()), cpu.GetQ(0));
        Assert.Equal(Data + 3, cpu.GetA(2));
        Execute("ee.vldbc.16.ip q0, a2, 2");
        Assert.Equal(Q16(Enumerable.Repeat(0x1312, 8).ToArray()), cpu.GetQ(0));
        Assert.Equal(Data + 5, cpu.GetA(2));
        cpu.SetA(2, Data + 6);
        cpu.SetA(3, unchecked((uint)-4));
        Execute("ee.vldbc.32.xp q0, a2, a3");
        Assert.Equal(Q32(Enumerable.Repeat(0x17161514L, 4).ToArray()), cpu.GetQ(0));
        Assert.Equal(Data + 2, cpu.GetA(2));
        cpu.SetA(2, Data + 16);
        Execute("ee.vldhbc.16.incp q0, q1, a2");
        Assert.Equal(Q16(0x4140, 0x4140, 0x4342, 0x4342, 0x4544, 0x4544, 0x4746, 0x4746), cpu.GetQ(0));
        Assert.Equal(Q16(0x4948, 0x4948, 0x4B4A, 0x4B4A, 0x4D4C, 0x4D4C, 0x4F4E, 0x4F4E), cpu.GetQ(1));
        Assert.Equal(Data + 32, cpu.GetA(2));
        cpu.SetQ(1, Q16(0, 0, 0, 5, 0, 2, 0, 0));
        cpu.SetQ(0, 0);
        cpu.SetA(2, Data);
        Execute("ee.ldxq.32 q0, q1, a2, 2, 3");
        Assert.Equal(Q32(0, 0, 0x47464544L, 0), cpu.GetQ(0));
        cpu.SetQ(0, Q32(0, 0x11223344L, 0, 0));
        Execute("ee.stxq.32 q0, q1, a2, 1, 5");
        Assert.Equal(0x11223344u, Peek32(Data + 8));
    }

    [Fact(DisplayName = "PIE: QACC, ACCX, UA_STATE, FR, and LD.QR, ST.QR, and MV.QR loads and stores")]
    public void AccumulatorAndRegisterLoadsAndStores()
    {
        Poke(Data, Q8(0x80, 0x7F, 0xFF, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 0x90));
        cpu.SetA(2, Data);
        Execute("ee.ldqa.s8.128.ip a2, 16");
        Assert.Equal(new long[] { -128, 127, -1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, -112 }, Qacc(20));
        Assert.Equal(Data + 16, cpu.GetA(2));
        cpu.SetA(2, Data);
        cpu.SetA(3, 32);
        Execute("ee.ldqa.u16.128.xp a2, a3");
        Assert.Equal(new long[] { 0x7F80, 0x01FF, 0x0302, 0x0504, 0x0706, 0x0908, 0x0B0A, 0x900C }, Qacc(40, false));
        Assert.Equal(Data + 32, cpu.GetA(2));
        Poke(Data + 0x20, Q32(0x55667788, 0x11223344, 0, 0));
        cpu.SetA(2, Data + 0x23);
        Execute("ee.ld.accx.ip a2, 8");
        Assert.Equal(0x55667788u, cpu.ReadUser(XtensaCpu.ACCX_0));
        Assert.Equal(0x44u, cpu.ReadUser(XtensaCpu.ACCX_1));
        Assert.Equal(Data + 0x2B, cpu.GetA(2));
        cpu.SetA(2, Data + 0x30);
        Execute("ee.st.accx.ip a2, -8");
        Assert.Equal(Q32(0x55667788, 0x44, 0, 0), Peek(Data + 0x30));
        Assert.Equal(Data + 0x28, cpu.GetA(2));
        Poke(Data + 0x40, Q32(1, 2, 3, 4));
        Poke(Data + 0x50, Q32(5, 6, 7, 8));
        cpu.SetA(2, Data + 0x40);
        Execute("ee.ld.qacc_h.l.128.ip a2, 16");
        Execute("ee.ld.qacc_h.h.32.ip a2, 4");
        Assert.Equal(new uint[] { 1, 2, 3, 4, 5 }, Enumerable.Range(XtensaCpu.QACC_H_0, 5).Select(cpu.ReadUser));
        cpu.SetA(2, Data + 0x50);
        Execute("ee.ld.qacc_l.l.128.ip a2, 16");
        cpu.SetA(2, Data + 0x40);
        Execute("ee.ld.qacc_l.h.32.ip a2, 4");
        Assert.Equal(new uint[] { 5, 6, 7, 8, 1 }, Enumerable.Range(XtensaCpu.QACC_L_0, 5).Select(cpu.ReadUser));
        cpu.SetA(2, Data + 0x60);
        Execute("ee.st.qacc_l.l.128.ip a2, 16");
        Execute("ee.st.qacc_h.h.32.ip a2, 4");
        Assert.Equal(Q32(5, 6, 7, 8), Peek(Data + 0x60));
        Assert.Equal(5u, Peek32(Data + 0x70));
        Assert.Equal(Data + 0x74, cpu.GetA(2));
        cpu.SetA(2, Data + 0x50);
        Execute("ee.ld.ua_state.ip a2, 16");
        Assert.Equal(new uint[] { 5, 6, 7, 8 }, Enumerable.Range(XtensaCpu.UA_STATE_0, 4).Select(cpu.ReadUser));
        cpu.SetA(2, Data + 0x80);
        Execute("ee.st.ua_state.ip a2, -16");
        Assert.Equal(Q32(5, 6, 7, 8), Peek(Data + 0x80));
        Assert.Equal(Data + 0x70, cpu.GetA(2));
        cpu.SetA(2, Data + 0x40);
        Execute("ee.ldf.128.ip f3, f2, f1, f0, a2, 16");
        Assert.Equal(new uint[] { 1, 2, 3, 4 }, Enumerable.Range(0, 4).Select(cpu.GetF));
        cpu.SetA(2, Data + 0x90);
        cpu.SetA(3, 8);
        Execute("ee.stf.64.xp f1, f0, a2, a3");
        Assert.Equal(1u, Peek32(Data + 0x90));
        Assert.Equal(2u, Peek32(Data + 0x94));
        Assert.Equal(Data + 0x98, cpu.GetA(2));
        cpu.SetA(2, Data + 0x20);
        Execute("ld.qr q1, a2, 32");
        Assert.Equal(Q32(1, 2, 3, 4), cpu.GetQ(1));
        Assert.Equal(Data + 0x20, cpu.GetA(2));
        cpu.SetQ(3, Sequence(0xA0));
        cpu.SetA(4, Data + 0xB0);
        Execute("st.qr q3, a4, -16");
        Assert.Equal(Sequence(0xA0), Peek(Data + 0xA0));
        cpu.SetQ(5, Sequence(0xC0));
        Execute("mv.qr q2, q5");
        Assert.Equal(Sequence(0xC0), cpu.GetQ(2));
    }

    [Fact(DisplayName = "PIE: moves, logic, and the user registers")]
    public void MovesAndLogic()
    {
        cpu.SetQ(1, Q32(1, 2, 3, 4));
        Execute("ee.movi.32.a q1, a2, 3");
        Assert.Equal(4u, cpu.GetA(2));
        cpu.SetA(3, 0xDEADBEEF);
        Execute("ee.movi.32.q q1, a3, 2");
        Assert.Equal(Q32(1, 2, 0xDEADBEEF, 4), cpu.GetQ(1));
        UInt128 x = Sequence(0x30), y = Sequence(0x0F) * 3;
        cpu.SetQ(0, x);
        cpu.SetQ(1, y);
        Execute("ee.orq q2, q0, q1");
        Assert.Equal(x | y, cpu.GetQ(2));
        Execute("ee.andq q2, q0, q1");
        Assert.Equal(x & y, cpu.GetQ(2));
        Execute("ee.xorq q2, q0, q1");
        Assert.Equal(x ^ y, cpu.GetQ(2));
        Execute("ee.notq q2, q0");
        Assert.Equal(~x, cpu.GetQ(2));
        Execute("ee.zero.q q2");
        Assert.Equal(UInt128.Zero, cpu.GetQ(2));
        SetAccx(-5);
        Execute("ee.zero.accx");
        Assert.Equal(0, Accx);
        SetQacc(20, Enumerable.Repeat(-1L, 16).ToArray());
        Execute("ee.zero.qacc");
        Assert.All(Qacc(20), s => Assert.Equal(0, s));
        cpu.WriteUser(XtensaCpu.ACCX_1, 0x1234);
        cpu.WriteUser(XtensaCpu.SAR_BYTE, 0x1F);
        cpu.WriteUser(XtensaCpu.FFT_BIT_WIDTH, 0xFF);
        cpu.WriteUser(XtensaCpu.GPIO_OUT, 0x1FF);
        Assert.Equal(new uint[] { 0x34, 0xF, 0xF, 0xFF },
            new[] { XtensaCpu.ACCX_1, XtensaCpu.SAR_BYTE, XtensaCpu.FFT_BIT_WIDTH, XtensaCpu.GPIO_OUT }
                .Select(cpu.ReadUser));
        cpu.SetA(2, 0xFFFF_FF80);
        Execute("wur.accx_1 a2");
        Execute("rur.accx_0 a2");
        Assert.Equal(0x80u, cpu.ReadUser(XtensaCpu.ACCX_1));
    }

    [Fact(DisplayName = "PIE: the byte shifts of {qs1, qs0} by SAR_BYTE and by immediates")]
    public void ByteShifts()
    {
        UInt128 low = Sequence(0x00), high = Sequence(0x10);
        cpu.WriteUser(XtensaCpu.SAR_BYTE, 5);
        cpu.SetQ(1, low);
        cpu.SetQ(2, high);
        Execute("ee.src.q q0, q1, q2");
        Assert.Equal(Concatenated(low, high, 5), cpu.GetQ(0));
        Execute("ee.src.q.qup q0, q1, q2");
        Assert.Equal(Concatenated(low, high, 5), cpu.GetQ(0));
        Assert.Equal(high, cpu.GetQ(1));
        cpu.SetQ(1, low);
        Poke(Data, Sequence(0x80));
        cpu.SetA(2, Data);
        Execute("ee.src.q.ld.ip q3, a2, 16, q1, q2");
        Assert.Equal(Concatenated(low, high, 5), cpu.GetQ(1));
        Assert.Equal(Sequence(0x80), cpu.GetQ(3));
        Assert.Equal(Data + 16, cpu.GetA(2));
        cpu.SetQ(1, low);
        Execute("ee.srcq.128.st.incp q1, q2, a2");
        Assert.Equal(Concatenated(low, high, 5), Peek(Data + 16));
        Assert.Equal(Data + 32, cpu.GetA(2));
        cpu.SetQ(0, low);
        cpu.SetQ(1, high);
        Execute("ee.slci.2q q1, q0, 3");
        Assert.Equal(low << 32, cpu.GetQ(0));
        Assert.Equal((high << 32) | (low >> 96), cpu.GetQ(1));
        cpu.SetQ(0, low);
        cpu.SetQ(1, high);
        Execute("ee.srci.2q q1, q0, 3");
        Assert.Equal(Concatenated(low, high, 4), cpu.GetQ(0));
        Assert.Equal(high >> 32, cpu.GetQ(1));
        cpu.SetQ(0, low);
        cpu.SetQ(1, high);
        cpu.SetA(2, Data + 1);
        cpu.SetA(3, 16);
        Execute("ee.slcxxp.2q q1, q0, a2, a3");
        Assert.Equal(low << 16, cpu.GetQ(0));
        Assert.Equal(Data + 17, cpu.GetA(2));
        cpu.SetQ(0, low);
        cpu.SetQ(1, high);
        Execute("ee.srcxxp.2q q1, q0, a2, a3");
        Assert.Equal(Concatenated(low, high, 2), cpu.GetQ(0));
        Assert.Equal(high >> 16, cpu.GetQ(1));
        Assert.Equal(Data + 33, cpu.GetA(2));
    }

    [Fact(DisplayName = "PIE: the multiply-accumulates into ACCX saturate at 40 bits")]
    public void AccxMultiplyAccumulate()
    {
        int[] x = [100, -200, 300, -400, 500, -600, 700, -32768];
        int[] y = [7, 8, -9, 10, 11, -12, 13, -32768];
        cpu.SetQ(0, Q16(x));
        cpu.SetQ(1, Q16(y));
        SetAccx(1000);
        Execute("ee.vmulas.s16.accx q0, q1");
        Assert.Equal(1000 + x.Zip(y, (a, b) => (long)a * b).Sum(), Accx);
        SetAccx((1L << 39) - 10);
        Execute("ee.vmulas.s16.accx q0, q1");
        Assert.Equal((1L << 39) - 1, Accx);
        sbyte[] bx = [1, -2, 3, -4, 5, -6, 7, -8, 9, -10, 11, -12, 13, -14, 127, -128];
        sbyte[] by = [-1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 127, -128];
        cpu.SetQ(0, Q8(bx.Select(b => (int)b).ToArray()));
        cpu.SetQ(1, Q8(by.Select(b => (int)b).ToArray()));
        Poke(Data, Sequence(0x20));
        cpu.SetA(2, Data);
        SetAccx(-(1L << 39) + 5);
        Execute("ee.vmulas.s8.accx.ld.ip q2, a2, 16, q0, q1");
        long sum = bx.Zip(by, (a, b) => (long)a * b).Sum();
        Assert.Equal(Math.Max(-(1L << 39), -(1L << 39) + 5 + sum), Accx);
        Assert.Equal(Sequence(0x20), cpu.GetQ(2));
        Assert.Equal(Data + 16, cpu.GetA(2));
        cpu.SetQ(0, Q8(Enumerable.Repeat(200, 16).ToArray()));
        cpu.SetQ(1, Q8(Enumerable.Repeat(250, 16).ToArray()));
        SetAccx(0);
        Execute("ee.vmulas.u8.accx q0, q1");
        Assert.Equal(16L * 200 * 250, Accx);
        cpu.SetA(4, 4);
        SetAccx(-(1L << 34) - 3);
        Execute("ee.srs.accx a3, a4, 0");
        Assert.Equal((-(1L << 34) - 3) >> 4, Accx);
        Assert.Equal(unchecked((uint)(int)((-(1L << 34) - 3) >> 4)), cpu.GetA(3));
        SetAccx(-(1L << 39));
        cpu.SetA(4, 2);
        Execute("ee.srs.accx a3, a4, 0");
        Assert.Equal(0x8000_0000u, cpu.GetA(3));
    }

    [Fact(DisplayName = "PIE: the multiply-accumulates into QACC saturate each segment")]
    public void QaccMultiplyAccumulate()
    {
        var x8 = Enumerable.Range(0, 16).Select(k => k * 9 - 70).ToArray();
        var y8 = Enumerable.Range(0, 16).Select(k => 60 - k * 7).ToArray();
        var start = Enumerable.Range(0, 16).Select(k => (long)(k * 1000 - 8000)).ToArray();
        start[3] = (1L << 19) - 2;
        start[4] = -(1L << 19) + 1;
        SetQacc(20, start);
        cpu.SetQ(0, Q8(x8));
        cpu.SetQ(1, Q8(y8));
        Execute("ee.vmulas.s8.qacc q0, q1");
        var expected = Enumerable.Range(0, 16)
            .Select(k => Math.Clamp(start[k] + (sbyte)x8[k] * (sbyte)y8[k], -(1L << 19), (1L << 19) - 1)).ToArray();
        Assert.Equal(expected, Qacc(20));
        int[] x16 = [1000, -2000, 3000, -4000, 5000, -6000, 7000, 32767];
        int[] y16 = [-3, 5, 7, -11, 13, 17, -19, 32767];
        SetQacc(40, 1, 2, 3, 4, 5, 6, 7, (1L << 39) - 100);
        cpu.SetQ(0, Q16(x16));
        cpu.SetQ(1, Q16(y16));
        cpu.SetQ(4, Sequence(0x00));
        cpu.SetQ(5, Sequence(0x10));
        cpu.WriteUser(XtensaCpu.SAR_BYTE, 9);
        Poke(Data, Sequence(0x60));
        cpu.SetA(2, Data);
        cpu.SetA(3, 48);
        Execute("ee.vmulas.s16.qacc.ld.xp.qup q2, a2, a3, q0, q1, q4, q5");
        var expected16 = Enumerable.Range(0, 8)
            .Select(k => Math.Clamp(new long[] { 1, 2, 3, 4, 5, 6, 7, (1L << 39) - 100 }[k] + (long)x16[k] * y16[k],
                -(1L << 39), (1L << 39) - 1)).ToArray();
        Assert.Equal(expected16, Qacc(40));
        Assert.Equal(Sequence(0x60), cpu.GetQ(2));
        Assert.Equal(Concatenated(Sequence(0x00), Sequence(0x10), 9), cpu.GetQ(4));
        Assert.Equal(Data + 48, cpu.GetA(2));
        SetQacc(40, 0, 0, 0, 0, 0, 0, 0, (1L << 40) - 5);
        cpu.SetQ(0, Q16(Enumerable.Repeat(0xFFFF, 8).ToArray()));
        cpu.SetQ(1, Q16(Enumerable.Repeat(2, 8).ToArray()));
        Execute("ee.vmulas.u16.qacc q0, q1");
        Assert.Equal(new long[] { 131070, 131070, 131070, 131070, 131070, 131070, 131070, (1L << 40) - 1 },
            Qacc(40, false));
        SetQacc(40, new long[8]);
        Poke(Data, Q16(-7, 9));
        cpu.SetA(2, Data);
        cpu.SetQ(0, Q16(1, 2, 3, 4, 5, 6, 7, 8));
        cpu.SetQ(1, Q16(-1, -1, -1, -1, 2, 2, 2, 2));
        Execute("ee.vmulas.s16.qacc.ldbc.incp q2, a2, q0, q1");
        Assert.Equal(new long[] { -1, -2, -3, -4, 10, 12, 14, 16 }, Qacc(40));
        Assert.Equal(Q16(Enumerable.Repeat(-7, 8).ToArray()), cpu.GetQ(2));
        Assert.Equal(Data + 2, cpu.GetA(2));
        cpu.SetQ(1, Q16(0, 0, 0, -3, 0, 0, 0, 0));
        Execute("ee.vsmulas.s16.qacc q0, q1, 3");
        Assert.Equal(new long[] { -4, -8, -12, -16, -5, -6, -7, -8 }, Qacc(40));
    }

    [Fact(DisplayName = "PIE: SRCMB shifts QACC and saturates it into a QR register; MOV fills QACC")]
    public void QaccShiftsAndMoves()
    {
        SetQacc(40, 0x12345, -0x12345, 1L << 30, -(1L << 30), 100, -100, 0, -1);
        cpu.SetA(4, 4);
        Execute("ee.srcmb.s16.qacc q3, a4, 0");
        var shifted = new long[] { 0x1234, -0x1235, 1L << 26, -(1L << 26), 6, -7, 0, -1 };
        Assert.Equal(shifted, Qacc(40));
        Assert.Equal(shifted.Select(s => (short)Math.Clamp(s, short.MinValue, short.MaxValue)).ToArray(),
            S16(cpu.GetQ(3)));
        var segments = Enumerable.Range(0, 16).Select(k => (long)(k * 9000 - 70000)).ToArray();
        SetQacc(20, segments);
        cpu.SetA(4, 0x23);
        Execute("ee.srcmb.s8.qacc q3, a4, 0");
        Assert.Equal(segments.Select(s => s >> 3).ToArray(), Qacc(20));
        Assert.Equal(segments.Select(s => (sbyte)Math.Clamp(s >> 3, sbyte.MinValue, sbyte.MaxValue)).ToArray(),
            S8(cpu.GetQ(3)));
        cpu.SetQ(1, Q16(-1, 2, -3, 4, -5, 6, -32768, 32767));
        Execute("ee.mov.s16.qacc q1");
        Assert.Equal(new long[] { -1, 2, -3, 4, -5, 6, -32768, 32767 }, Qacc(40));
        cpu.SetQ(1, Q8(Enumerable.Range(250, 16).ToArray()));
        Execute("ee.mov.u8.qacc q1");
        Assert.Equal(Enumerable.Range(250, 16).Select(b => (long)(byte)b).ToArray(), Qacc(20));
    }

    [Fact(DisplayName = "PIE: the element-wise multiplications shift by SAR and wrap")]
    public void Multiplications()
    {
        cpu.WriteSpecial(XtensaCpu.SAR, 4);
        int[] x = [100, -200, 300, -400, 32767, -32768, 7, -7];
        int[] y = [3, 5, -7, -9, 32767, 32767, -1, -1];
        cpu.SetQ(0, Q16(x));
        cpu.SetQ(1, Q16(y));
        Execute("ee.vmul.s16 q2, q0, q1");
        Assert.Equal(x.Zip(y, (a, b) => (short)(((long)a * b) >> 4)).ToArray(), S16(cpu.GetQ(2)));
        var bx = Enumerable.Range(0, 16).Select(k => 255 - 13 * k).ToArray();
        var by = Enumerable.Range(0, 16).Select(k => 17 * k).ToArray();
        cpu.SetQ(0, Q8(bx));
        cpu.SetQ(1, Q8(by));
        Execute("ee.vmul.u8 q2, q0, q1");
        Assert.Equal(bx.Zip(by, (a, b) => (byte)((byte)a * (byte)b >> 4)).ToArray(),
            S8(cpu.GetQ(2)).Select(b => (byte)b));
        cpu.SetQ(3, Sequence(0x70));
        cpu.SetA(2, Data + 4);
        Execute("ee.vmul.s8.st.incp q3, a2, q2, q0, q1");
        Assert.Equal(bx.Zip(by, (a, b) => (sbyte)((sbyte)a * (sbyte)b >> 4)).ToArray(), S8(cpu.GetQ(2)));
        Assert.Equal(Sequence(0x70), Peek(Data));
        Assert.Equal(Data + 20, cpu.GetA(2));
    }

    [Fact(DisplayName = "PIE: the saturating additions and subtractions, comparisons, minimum, and maximum")]
    public void AdditionsAndComparisons()
    {
        int[] x = [100, -100, 127, -128, 50, -50, 0, 1, 2, 3, 4, 5, 6, 7, 8, -9];
        int[] y = [100, -100, 1, -1, -50, 50, 0, -1, 2, -3, 4, -5, 6, -7, 8, 9];
        cpu.SetQ(0, Q8(x));
        cpu.SetQ(1, Q8(y));
        Execute("ee.vadds.s8 q2, q0, q1");
        Assert.Equal(x.Zip(y, (a, b) => (sbyte)Math.Clamp(a + b, -128, 127)).ToArray(), S8(cpu.GetQ(2)));
        Execute("ee.vmin.s8 q2, q0, q1");
        Assert.Equal(x.Zip(y, (a, b) => (sbyte)Math.Min(a, b)).ToArray(), S8(cpu.GetQ(2)));
        int[] h = [30000, -30000, 5, -5, 32767, -32768, 0, 1];
        int[] g = [-10000, 10000, 5, 6, -1, 1, 0, 2];
        cpu.SetQ(0, Q16(h));
        cpu.SetQ(1, Q16(g));
        Execute("ee.vsubs.s16 q2, q0, q1");
        Assert.Equal(h.Zip(g, (a, b) => (short)Math.Clamp(a - b, -32768, 32767)).ToArray(), S16(cpu.GetQ(2)));
        Execute("ee.vcmp.gt.s16 q2, q0, q1");
        Assert.Equal(h.Zip(g, (a, b) => (short)(a > b ? -1 : 0)).ToArray(), S16(cpu.GetQ(2)));
        long[] w = [int.MaxValue, int.MinValue, -5, 7];
        long[] v = [1, -1, -6, 7];
        cpu.SetQ(0, Q32(w));
        cpu.SetQ(1, Q32(v));
        Execute("ee.vmax.s32 q2, q0, q1");
        Assert.Equal(new[] { int.MaxValue, -1, -5, 7 }, S32(cpu.GetQ(2)));
        Poke(Data, Sequence(0x50));
        cpu.SetA(2, Data + 8);
        Execute("ee.vadds.s32.ld.incp q3, a2, q2, q0, q1");
        Assert.Equal(new[] { int.MaxValue, int.MinValue, -11, 14 }, S32(cpu.GetQ(2)));
        Assert.Equal(Sequence(0x50), cpu.GetQ(3));
        Assert.Equal(Data + 24, cpu.GetA(2));
    }

    [Fact(DisplayName = "PIE: ReLU, PReLU, the 32-bit shifts, and zip and unzip")]
    public void ReluShiftsAndZips()
    {
        cpu.SetQ(0, Q16(-100, 100, -32768, 0, 5, -1, 32767, -2));
        cpu.SetA(2, 3);
        cpu.SetA(3, 1);
        Execute("ee.vrelu.s16 q0, a2, a3");
        Assert.Equal(new short[] { -150, 100, unchecked((short)-49152), 0, 5, -2, 32767, -3 }, S16(cpu.GetQ(0)));
        int[] x = [-100, 100, -128, 0, 5, -1, 127, -2, -50, 50, -10, 10, -20, 20, -30, 30];
        int[] y = [3, 3, 3, 3, -3, -3, -3, -3, 100, 100, 100, 100, -100, -100, -100, -100];
        cpu.SetQ(0, Q8(x));
        cpu.SetQ(1, Q8(y));
        cpu.SetA(2, 2);
        Execute("ee.vprelu.s8 q2, q0, q1, a2");
        Assert.Equal(x.Zip(y, (a, b) => (sbyte)(0 >= a ? (a * b) >> 2 : a)).ToArray(), S8(cpu.GetQ(2)));
        cpu.SetQ(0, Q32(-256, 256, int.MinValue, 0x40000001));
        cpu.WriteSpecial(XtensaCpu.SAR, 3);
        Execute("ee.vsr.32 q2, q0");
        Assert.Equal(new[] { -32, 32, int.MinValue >> 3, 0x40000001 >> 3 }, S32(cpu.GetQ(2)));
        Execute("ee.vsl.32 q2, q0");
        Assert.Equal(new[] { -2048, 2048, 0, 8 }, S32(cpu.GetQ(2)));
        cpu.SetQ(0, Q16(0, 1, 2, 3, 4, 5, 6, 7));
        cpu.SetQ(1, Q16(10, 11, 12, 13, 14, 15, 16, 17));
        Execute("ee.vzip.16 q0, q1");
        Assert.Equal(new short[] { 0, 10, 1, 11, 2, 12, 3, 13 }, S16(cpu.GetQ(0)));
        Assert.Equal(new short[] { 4, 14, 5, 15, 6, 16, 7, 17 }, S16(cpu.GetQ(1)));
        cpu.SetQ(0, Sequence(0));
        cpu.SetQ(1, Sequence(16));
        Execute("ee.vunzip.8 q0, q1");
        Assert.Equal(Enumerable.Range(0, 16).Select(k => (sbyte)(2 * k)).ToArray(), S8(cpu.GetQ(0)));
        Assert.Equal(Enumerable.Range(0, 16).Select(k => (sbyte)(2 * k + 1)).ToArray(), S8(cpu.GetQ(1)));
    }

    static short Shifted(long value, int shift) => (short)(value >> shift);

    [Fact(DisplayName = "PIE: the complex multiplications")]
    public void ComplexMultiplications()
    {
        int[] x = [100, -200, 300, 400, -500, 600, 700, -800];
        int[] y = [9, 8, -7, 6, 5, -4, 3, 2];
        cpu.SetQ(0, Q16(x));
        cpu.SetQ(1, Q16(y));
        cpu.SetQ(2, Q16(1, 1, 1, 1, 1, 1, 1, 1));
        cpu.WriteSpecial(XtensaCpu.SAR, 2);
        Execute("ee.cmul.s16 q2, q0, q1, 0");
        var z = S16(cpu.GetQ(2));
        for (int p = 0; 2 > p; ++p)
        {
            Assert.Equal(Shifted(x[2 * p] * y[2 * p] - x[2 * p + 1] * y[2 * p + 1], 2), z[2 * p]);
            Assert.Equal(Shifted(x[2 * p] * y[2 * p + 1] + x[2 * p + 1] * y[2 * p], 2), z[2 * p + 1]);
        }
        Assert.Equal(new short[] { 1, 1, 1, 1 }, z[4..]);
        Execute("ee.cmul.s16 q2, q0, q1, 3");
        z = S16(cpu.GetQ(2));
        for (int p = 2; 4 > p; ++p)
        {
            Assert.Equal(Shifted(x[2 * p] * y[2 * p] + x[2 * p + 1] * y[2 * p + 1], 2), z[2 * p]);
            Assert.Equal(Shifted(x[2 * p] * y[2 * p + 1] - x[2 * p + 1] * y[2 * p], 2), z[2 * p + 1]);
        }
        Poke(Data, Sequence(0x30));
        cpu.SetA(2, Data);
        cpu.SetQ(2, 0);
        Execute("ee.cmul.s16.ld.incp q3, a2, q2, q0, q1, 1");
        z = S16(cpu.GetQ(2));
        Assert.Equal(Shifted(x[4] * y[4] - x[5] * y[5], 2), z[4]);
        Assert.Equal(Shifted(x[6] * y[7] + x[7] * y[6], 2), z[7]);
        Assert.Equal(Sequence(0x30), cpu.GetQ(3));
        Assert.Equal(Data + 16, cpu.GetA(2));
        cpu.SetQ(2, 0);
        cpu.SetA(2, Data);
        cpu.SetA(3, 32);
        Execute("ee.fft.cmul.s16.ld.xp q4, a2, a3, q2, q0, q1, 1");
        z = S16(cpu.GetQ(2));
        Assert.Equal(Shifted(x[0] * y[0] - x[1] * y[1], 2), z[0]);
        Assert.Equal(Shifted(x[1] * y[0] + x[0] * y[1], 2), z[1]);
        Assert.Equal(new short[6], z[2..]);
        Assert.Equal(Data + 32, cpu.GetA(2));
        cpu.SetQ(2, Q32(0x11111111, 0x22222222, 0x33333333, 0x44444444));
        cpu.SetA(2, Data + 0x40);
        cpu.SetA(3, unchecked((uint)-16));
        Execute("ee.fft.cmul.s16.st.xp q0, q1, q2, a2, a3, 7, 1, 1");
        var stored = S16(Peek(Data + 0x40));
        Assert.Equal(new short[] { 50, -100, 150, 200 }, stored[..4]);
        Assert.Equal(0x33333333u, Peek32(Data + 0x48));
        Assert.Equal(Shifted(x[6] * y[6] - x[7] * y[7], 2), stored[6]);
        Assert.Equal(Shifted(x[7] * y[6] + x[6] * y[7], 2), stored[7]);
        Assert.Equal(Data + 0x30, cpu.GetA(2));
    }

    [Fact(DisplayName = "PIE: the FFT butterflies, add-multiply-subtract, the reversed store, and BITREV")]
    public void FftInstructions()
    {
        int[] x = [100, -200, 300, 400, -500, 600, 700, -800];
        int[] y = [9, 8, -7, 6, 5, -4, 3, 2];
        int[] m = [16384, -16384, 8192, 4096, -8192, 2048, 1000, -1000];
        cpu.SetQ(0, Q16(x));
        cpu.SetQ(1, Q16(y));
        Execute("ee.fft.r2bf.s16 q2, q3, q0, q1, 0");
        int[] a = [x[0], x[1], x[2], x[3], y[0], y[1], y[2], y[3]];
        int[] b = [x[4], x[5], x[6], x[7], y[4], y[5], y[6], y[7]];
        Assert.Equal(Enumerable.Range(0, 8).Select(k => (short)(4 > k ? a[k] + b[k] : a[k - 4] - b[k - 4])).ToArray(),
            S16(cpu.GetQ(2)));
        Assert.Equal(Enumerable.Range(0, 8).Select(k => (short)(4 > k ? a[4 + k] + b[4 + k] : a[k] - b[k])).ToArray(),
            S16(cpu.GetQ(3)));
        cpu.SetA(2, Data);
        Execute("ee.fft.r2bf.s16.st.incp q2, q0, q1, a2, 1");
        Assert.Equal(x.Zip(y, (p, q) => (short)(p - q)).ToArray(), S16(cpu.GetQ(2)));
        Assert.Equal(x.Zip(y, (p, q) => (short)((p + q) >> 1)).ToArray(), S16(Peek(Data)));
        Assert.Equal(Data + 16, cpu.GetA(2));
        cpu.SetQ(5, Q16(m));
        cpu.WriteSpecial(XtensaCpu.SAR, 15);
        cpu.SetQ(2, 0);
        cpu.SetQ(3, 0);
        Poke(Data + 0x20, Sequence(0x90));
        cpu.SetA(2, Data + 0x20);
        Execute("ee.fft.ams.s16.ld.incp q4, a2, q2, q3, q0, q1, q5, 0");
        {
            int t0 = (short)(x[2] + y[2]), t1 = (short)(x[3] - y[3]);
            int t2 = (short)(((x[2] - y[2]) * m[2] - (x[3] + y[3]) * m[3]) >> 15);
            int t3 = (short)(((x[2] - y[2]) * m[3] + (x[3] + y[3]) * m[2]) >> 15);
            Assert.Equal(new short[] { 0, 0, (short)(t0 + t2), (short)(t1 + t3), 0, 0, 0, 0 }, S16(cpu.GetQ(2)));
            Assert.Equal(new short[] { 0, 0, (short)(t0 - t2), (short)(t3 - t1), 0, 0, 0, 0 }, S16(cpu.GetQ(3)));
        }
        Assert.Equal(Sequence(0x90), cpu.GetQ(4));
        Assert.Equal(Data + 0x30, cpu.GetA(2));
        cpu.SetQ(4, Q32(0x11111111, 0x22222222, 0x33333333, 0x44444444));
        cpu.SetA(3, 0x55555555);
        cpu.SetA(2, Data + 0x40);
        Execute("ee.fft.ams.s16.st.incp q4, q3, a3, a2, q0, q1, q5, 1");
        Assert.Equal(Q32(0x55555555, 0x11111111, 0x22222222, 0x33333333), Peek(Data + 0x40));
        {
            int t0 = (short)(x[6] + y[6]), t1 = (short)(x[7] - y[7]);
            int t2 = (short)(((x[7] + y[7]) * m[7] + (x[6] - y[6]) * m[6]) >> 15);
            int t3 = (short)(((x[7] + y[7]) * m[6] - (x[6] - y[6]) * m[7]) >> 15);
            Assert.Equal(((uint)(ushort)(short)(t1 + t3) << 16) | (ushort)(short)(t0 + t2), cpu.GetA(3));
            Assert.Equal(new short[] { (short)(t0 - t2), (short)(t3 - t1) }, S16(cpu.GetQ(3))[6..]);
        }
        Assert.Equal(Data + 0x50, cpu.GetA(2));
        cpu.SetQ(0, Q16(-2, 4, -6, 8, -10, 12, -14, 16));
        cpu.SetA(2, Data + 0x60);
        Execute("ee.fft.vst.r32.decp q0, a2, 1");
        Assert.Equal(new short[] { -7, 8, -5, 6, -3, 4, -1, 2 }, S16(Peek(Data + 0x60)));
        Assert.Equal(Data + 0x50, cpu.GetA(2));
        cpu.WriteUser(XtensaCpu.FFT_BIT_WIDTH, 4);
        cpu.SetA(2, 8);
        Execute("ee.bitrev q0, a2");
        int[] reversed = [0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15];
        Assert.Equal(Enumerable.Range(8, 8).Select(k => (short)Math.Max(k, reversed[k])).ToArray(), S16(cpu.GetQ(0)));
        Assert.Equal(16u, cpu.GetA(2));
    }

    /// <summary>tools/build_esp_dsp_program.sh builds pie_dsp.bin from ESP-DSP's Apache-2.0 sources; the binary is
    /// not kept in the repository, so the test runs once it is built.</summary>
    private static bool EspDspProgramMissing => !File.Exists(Path.Combine(AppContext.BaseDirectory, "XtensaPrograms",
        "esp_dsp", "pie_dsp.bin"));

    [Fact(DisplayName = "PIE: ESP-DSP's ESP32-S3 kernels give the results of its ANSI C versions")]
    public void EspDspKernels()
    {
        Assert.SkipWhen(EspDspProgramMissing, "Build pie_dsp.bin with tools/build_esp_dsp_program.sh first.");
        var (output, _) = XtensaTests.RunProgram(Path.Combine("esp_dsp", "pie_dsp"), pie: true);
        string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "XtensaPrograms", "esp_dsp",
            "pie_dsp.expected"));
        Assert.Equal(expected, output);
    }

    [Fact(DisplayName = "PIE: the vector registers whose results an instruction's timing waits for are those it reads, and those it leaves late it writes")]
    public void VectorUses()
    {
        const int Registers = 8;
        int[] state = [.. Enumerable.Range(0, 12), .. Enumerable.Range(13, 6)]; // all but GPIO_OUT
        var wrong = new List<string>();
        var random = new Random(1);
        foreach (var encoding in XtensaPie.Encodings)
        {
            var uses = XtensaCpu.VectorUses(encoding.Op);
            // A QR register of its own for each operand, and a2 to a4 for the address registers.
            uint word = encoding.Match;
            int vectors = 0, addresses = 2;
            var registers = new int[encoding.Operands.Length];
            for (int k = 0; registers.Length > k; ++k)
            {
                var (kind, bits) = (encoding.Operands[k].Kind, encoding.Operands[k].Bits);
                if (kind is not (PieOperandKind.Q or PieOperandKind.A)) continue;
                registers[k] = PieOperandKind.Q == kind ? vectors++ : addresses++;
                for (int b = 0; bits.Length > b; ++b) word |= (uint)(registers[k] >> b & 1) << bits[b];
            }
            for (int k = 0; 4 > k; ++k) bus.Ram[Code - XtensaTestBus.RamStart + k] = (byte)(word >> 8 * k);
            var before = new UInt128[Registers];
            var memory = new byte[256];

            // The state after the instruction: the vectors, and everything else.
            (UInt128[] Vectors, string Others) After()
            {
                memory.CopyTo(bus.Ram, Offset - 128);
                for (int k = 0; Registers > k; ++k) cpu.SetQ(k, before[k]);
                foreach (int user in state) cpu.WriteUser(user, 0x1234);
                cpu.WriteSpecial(XtensaCpu.SAR, 3);
                for (int a = 2; 6 > a; ++a) cpu.SetA(a, Data);
                cpu.Pc = Code;
                cpu.Step();
                Assert.Equal(Code + (uint)encoding.Length, cpu.Pc);
                return ([.. Enumerable.Range(0, Registers).Select(cpu.GetQ)], Convert.ToHexString(bus.Ram, Offset - 128, 256)
                    + string.Join(' ', state.Select(cpu.ReadUser)) + string.Join(' ', Enumerable.Range(2, 4).Select(cpu.GetA)));
            }

            var (read, written) = (new bool[registers.Length], new bool[registers.Length]);
            for (int round = 0; 64 > round; ++round)
            {
                random.NextBytes(memory);
                // Small indices, for the instructions that take an address from a vector, and nearly equal vectors, for those that compare.
                for (int k = 0; Registers > k; ++k) before[k] = Q16([.. Enumerable.Range(0, 8).Select(_ => random.Next(encoding.Op is PieOp.LDXQ_32 or PieOp.STXQ_32 ? 16 : 0 == round % 2 ? 2 : 0x10000))]);
                var (whole, rest) = After();
                for (int k = 0; registers.Length > k; ++k)
                {
                    if (PieOperandKind.Q != encoding.Operands[k].Kind) continue;
                    var kept = before[registers[k]];
                    written[k] |= whole[registers[k]] != kept;
                    before[registers[k]] = kept ^ UInt128.One << random.Next(16) * 8 ^ UInt128.One << random.Next(4);
                    var (changed, changedRest) = After();
                    read[k] |= rest != changedRest || Enumerable.Range(0, Registers).Any(r => registers[k] != r && whole[r] != changed[r]);
                    before[registers[k]] = kept;
                }
            }
            for (int k = 0; registers.Length > k; ++k)
            {
                if (PieOperandKind.Q != encoding.Operands[k].Kind) continue;
                // These change the vector they read, which nothing else may show.
                bool alone = written[k] && 0 != (uses[k] & XtensaCpu.VectorUse.Reads)
                    && (new[] { "VRELU", "SLC", "SRC" }.Any(encoding.Op.ToString().StartsWith) || encoding.Op.ToString().EndsWith("_QUP"));
                if (read[k] != (0 != (uses[k] & XtensaCpu.VectorUse.Reads)) && !alone) wrong.Add($"{encoding.Mnemonic}, operand {k}: reads {read[k]}, {uses[k]}");
                if (!written[k] && 0 != (uses[k] & (XtensaCpu.VectorUse.Writes | XtensaCpu.VectorUse.WritesLate))) wrong.Add($"{encoding.Mnemonic}, operand {k}: does not write, {uses[k]}");
            }
        }
        Assert.True(0 == wrong.Count, string.Join('\n', wrong));
    }

    [Fact(DisplayName = "PIE: the fast GPIO instructions use GPIO_OUT and GPIO_IN")]
    public void FastGpio()
    {
        cpu.WriteUser(XtensaCpu.GPIO_OUT, 0xF0);
        cpu.SetA(2, 0x0F);
        cpu.SetA(3, 0x3C);
        Execute("ee.wr_mask_gpio_out a2, a3");
        Assert.Equal(0xCCu, cpu.ReadUser(XtensaCpu.GPIO_OUT));
        Execute("ee.set_bit_gpio_out 129");
        Assert.Equal(0xCDu, cpu.ReadUser(XtensaCpu.GPIO_OUT));
        Execute("ee.clr_bit_gpio_out 1");
        Assert.Equal(0xCCu, cpu.ReadUser(XtensaCpu.GPIO_OUT));
        cpu.GpioIn = () => 0x1A5;
        Execute("ee.get_gpio_in a2");
        Assert.Equal(0xA5u, cpu.GetA(2));
    }
}
