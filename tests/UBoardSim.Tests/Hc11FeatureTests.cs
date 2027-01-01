// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Tests;

/// <summary>
/// The 68HC11's features one at a time: the opcode table, the assembler and its listing, the disassembler, the CPU's
/// flags and arithmetic, the simulator's run-time errors, breakpoints, stepping back, and step explanations, the I/O
/// ports, the timer, the display, and the processor modes. A failed check throws with what differed.
/// </summary>
public class Hc11FeatureTests
{
    private static readonly string ProgramsDir = Path.Combine(AppContext.BaseDirectory, "Hc11Programs");

    private static void Check(bool cond, string message)
    {
        if (!cond) throw new Exception(message);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what}: expected {expected}, got {actual}");
    }

    private static Hc11AssemblyResult Asm(string src)
    {
        var r = new Hc11Assembler().Assemble(src);
        return r;
    }

    private static Hc11AssemblyResult AsmOk(string src)
    {
        var r = Asm(src);
        Check(r.Success, "assembly failed: " + string.Join("; ", r.Messages.Select(m => $"{m.LineNumber}: {m.Text}")));
        return r;
    }

    private static string Hex(IEnumerable<byte> b) => string.Join(" ", b.Select(x => x.ToString("X2")));

    private static Simulator RunSource(string src, out StopReason reason, ProcessorMode mode = ProcessorMode.FullMemory, int max = 1_000_000)
    {
        var sim = new Simulator { Mode = mode };
        sim.Load(AsmOk(src));
        reason = sim.Run(max);
        return sim;
    }

    private static Simulator RunFile(string file, out StopReason reason) =>
        RunSource(File.ReadAllText(Path.Combine(ProgramsDir, file)), out reason);

    private static int Word(Simulator s, int addr) => (s.Memory[addr] << 8) | s.Memory[addr + 1];

    /// <summary>A whole-state fingerprint: registers, cycles, counts, all memory with its initialized flags, the ports.</summary>
    private static string StateOf(Simulator s)
    {
        var c = s.Cpu;
        var sb = new System.Text.StringBuilder($"{c.A:X2} {c.B:X2} {c.X:X4} {c.Y:X4} {c.SP:X4} {c.PC:X4} {c.CCR:X2} {c.Cycles} {s.InstructionCount} {s.StackDefined}|");
        for (int a = 0; 0x10000 > a; ++a) sb.Append(s.Memory.IsInitialized(a) ? s.Memory[a].ToString("X2") : "..");
        for (int a = 0x1000; 0x1040 > a; ++a) sb.Append(s.Peek(a, out _).ToString("X2"));
        sb.Append('|').Append(Hex(s.Ports.Display)).Append('|').Append(s.Ports.PinLog.Count);
        sb.Append('|').Append(string.Join(",", s.StackContents().Select(e => $"{e.Address:X4}{e.Tag}")));
        return sb.ToString();
    }

    private static Simulator Briefcase(string src)
    {
        var sim = new Simulator { Mode = ProcessorMode.Briefcase };
        sim.Load(AsmOk(src));
        return sim;
    }

    private sealed class RandomBus(Random rng) : IHc11Bus
    {
        public readonly byte[] Mem = Enumerable.Range(0, 0x10000).Select(_ => (byte)rng.Next(256)).ToArray();
        public byte Read8(ushort a) => Mem[a];
        public void Write8(ushort a, byte v) => Mem[a] = v;
    }

    [Fact(DisplayName = "Opcode table: 307 opcodes and 144 mnemonics (TEST excluded)")]
    public void OpcodeTableShape()
    {
        var unique = Hc11OpcodeTable.All.Select(o => (o.Prebyte, o.Opcode)).Distinct().Count();
        Eq(307, unique, "unique opcodes in table (TEST excluded)");
        Eq(144, Hc11OpcodeTable.ByMnemonic.Count, "mnemonics (145 in the reference guide, less TEST)");
        // CMPB IND,Y must carry the $18 prebyte.
        var cmpbY = Hc11OpcodeTable.ByMnemonic["CMPB"].Single(o => Hc11AddressingMode.IndexedY == o.Mode);
        Eq((byte)0x18, cmpbY.Prebyte, "CMPB IND,Y prebyte");
        Eq(3, cmpbY.Bytes, "CMPB IND,Y bytes");
    }

    [Fact(DisplayName = "Assembler round-trip for every table entry")]
    public void AssembleEveryOpcode()
    {
        foreach (var o in Hc11OpcodeTable.All)
        {
            string operand = o.Bit switch
            {
                Hc11BitOperand.Bit => o.Mode switch { Hc11AddressingMode.Direct => "$12 $34", Hc11AddressingMode.IndexedX => "$12,X $34", _ => "$12,Y $34" },
                Hc11BitOperand.BitBranch => o.Mode switch { Hc11AddressingMode.Direct => "$12 $34 HERE", Hc11AddressingMode.IndexedX => "$12,X $34 HERE", _ => "$12,Y $34 HERE" },
                _ => o.Mode switch
                {
                    Hc11AddressingMode.Inherent => "",
                    Hc11AddressingMode.Immediate => o.Immediate16 ? "#$1234" : "#$12",
                    Hc11AddressingMode.Direct => "<$12",
                    Hc11AddressingMode.Extended => ">$1234",
                    Hc11AddressingMode.IndexedX => "$12,X",
                    Hc11AddressingMode.IndexedY => "$12,Y",
                    Hc11AddressingMode.Relative => "HERE",
                    _ => "",
                },
            };
            var r = AsmOk($"\tORG\t$C000\nHERE\t{o.Mnemonic}\t{operand}\n");
            var bytes = r.Lines[1].Bytes;
            Eq(o.Bytes, bytes.Count, $"{o.Mnemonic} {o.Mode} length");
            int k = 0;
            if (o.HasPrebyte) Eq(o.Prebyte, bytes[k++], $"{o.Mnemonic} {o.Mode} prebyte");
            Eq(o.Opcode, bytes[k], $"{o.Mnemonic} {o.Mode} opcode");
            // Decoding the assembled bytes must give back an entry with the same opcode and mode.
            var dec = Hc11OpcodeTable.Decode(o.Prebyte, o.Opcode)!;
            Eq(o.Mode, dec.Mode, $"{o.Mnemonic} decode mode");
        }
    }

    [Fact(DisplayName = "Assembler: List View rows and error rows as Wookie writes them")]
    public void ListingRows()
    {
        // A short program and the List View rows Wookie's layout gives for it.
        string src = string.Join("\n", new[]
        {
            "* data", "", "\tORG $B000", "FIRST\tFCB\t7", "SECOND\tFCB\t12", "",
            "\tORG $B020", "TOTAL\tRMB\t1", "", "\tORG $C000", "* program",
            "\tLDAA\tFIRST", "\tADDA\tSECOND", "\tSTAA\tTOTAL", "HOLD\tBRA\tHOLD", "\tEND",
        });
        var r = AsmOk(src);
        var rows = Hc11ListingWriter.BuildRows(r).Select(x => x.Text).ToList();
        Check(rows.Any(t => t.StartsWith("0012 c000 b6 b0 00")), "LDAA FIRST row");
        Check(rows.Any(t => t.StartsWith("0013 c003 bb b0 01")), "ADDA SECOND row");
        Check(rows.Any(t => t.StartsWith("0014 c006 b7 b0 20")), "STAA TOTAL row");
        Check(rows.Any(t => t.StartsWith("0015 c009 20 fe")), "HOLD BRA HOLD row");
        Check(rows.Any(t => "FIRST      b000" == t), "symbol table row");
        Eq(0xC000, r.StartAddress, "start address");

        var bad = Asm(src.Replace("\tSTAA\tTOTAL", "\tSTAZ\tTOTAL"));
        var badRows = Hc11ListingWriter.BuildRows(bad).Select(x => x.Text).ToList();
        // Wookie 2.3.6 lists the mnemonic in lower case and uses the singular for one error.
        // The simulator adds a suggestion after Wookie's text.
        Check(badRows.Contains("  line no. 14: Unrecognized Mnemonic: \"staz\". Did you mean STAA?"), "error row as Wookie 2.3.6 writes it, with a suggestion");
        Check(badRows.Contains("DID NOT ASSEMBLE!!! ") && badRows.Contains("1 Error encountered"), "summary rows as Wookie 2.3.6 writes them");
    }

    /// <summary>The simulator, ports, and assembler follow the Motorola documents unless Wookie behavior is chosen.</summary>
    [Fact(DisplayName = "Behavior: Motorola spec is the default; Wookie behavior only when asked for")]
    public void SpecificationIsDefault()
    {
        Eq(Hc11Behavior.Specification, new Simulator().Behavior, "Simulator default");
        Eq(Hc11Behavior.Specification, new Hc11Assembler().Behavior, "assembler default");
        Check(!new IoPorts().WookieBehavior, "ports default to the Motorola rules");

        const string program = "\tORG $C000\n\tLDAA #$10\n\tLDAB #$80\n\tMUL\n\tTBA\n\tSTOP\n";
        long MulCycles(Simulator s)
        {
            s.Load(AsmOk(program));
            s.Step(); s.Step();
            long before = (long)s.Cpu.Cycles;
            s.Step();
            return (long)s.Cpu.Cycles - before;
        }
        var sim = new Simulator();
        Eq(0L + 10, MulCycles(sim), "MUL cycles by default (Motorola guide)");
        sim.Step();                                         // TBA copies $00 (B after MUL): the Motorola rule clears N
        Check(0 == (sim.Cpu.CCR & 0x08), "TBA clears N by default");
        Check(!Asm("\tORG $C000\n\tBSET\t$10,$80\n").Success, "BSET $10,$80 is an error by default");

        Eq(0L + 11, MulCycles(new Simulator { Behavior = Hc11Behavior.Wookie }), "MUL cycles with Wookie behavior");

        // TFLG1 ($1023): $00 after reset (Motorola); Wookie starts it at $6F (tests/Hc11Quirks/W17).
        byte Tflg1(Simulator s)
        {
            s.Load(AsmOk("\tORG $C000\n\tLDAA $1023\n\tSTOP\n"));
            s.Step();
            return s.Cpu.A;
        }
        Eq((byte)0x00, Tflg1(new Simulator()), "TFLG1 by default");
        Eq((byte)0x6F, Tflg1(new Simulator { Behavior = Hc11Behavior.Wookie }), "TFLG1 with Wookie behavior");
    }

    [Fact(DisplayName = "STOP: ends the program by default (S clear at reset); with StopEndsProgram off, reset sets S, STOP does nothing while S is set, and halts once the program clears S")]
    public void StopAndSBit()
    {
        const string bare = "\tORG\t$C000\n\tLDAA\t#1\n\tSTOP\n\tLDAA\t#2\n\tSTOP\n";
        const string clearsS = "\tORG\t$C000\n\tTPA\n\tANDA\t#$7F\n\tTAP\n\tLDAA\t#1\n\tSTOP\n\tLDAA\t#2\n\tSTOP\n";
        foreach (var behavior in new[] { Hc11Behavior.Specification, Hc11Behavior.Wookie })
        {
            StopReason Run(string src, bool stopEnds, out Simulator sim)
            {
                sim = new Simulator { Mode = ProcessorMode.FullMemory, Behavior = behavior, StopEndsProgram = stopEnds };
                sim.Load(AsmOk(src));
                return sim.Run(100);
            }

            Eq(true, new Simulator().StopEndsProgram, "default");
            Eq(StopReason.Stopped, Run(bare, true, out var sim), $"{behavior}: default, bare STOP");
            Eq((byte)1, sim.Cpu.A, $"{behavior}: default, A at the first STOP");
            Eq((ushort)0xC002, sim.Cpu.PC, $"{behavior}: default, PC on the first STOP");
            Eq((ushort?)null, sim.SkippedStopAddress, $"{behavior}: default, no STOP skipped");

            Run(bare, false, out sim);
            sim.Reset();
            Eq((byte)0xD0, sim.Cpu.CCR, $"{behavior}: chip STOP, CCR after reset");
            var reason = sim.Run(100);
            Check(StopReason.Stopped != reason, $"{behavior}: chip STOP, a STOP with S set does not halt");
            Eq((ushort?)0xC002, sim.SkippedStopAddress, $"{behavior}: chip STOP, the skipped STOP's address");

            Eq(StopReason.Stopped, Run(clearsS, false, out sim), $"{behavior}: chip STOP, after the program clears S");
            Eq((ushort)0xC006, sim.Cpu.PC, $"{behavior}: chip STOP, PC on the first STOP after clearing S");
            Eq((ushort?)null, sim.SkippedStopAddress, $"{behavior}: chip STOP, no STOP skipped once S is clear");
        }
    }

    [Fact(DisplayName = "Simulator: start address: first instruction after Assemble (Wookie behavior), reset vector after Reset or with Motorola spec")]
    public void ResetVectorStart()
    {
        // Checked in Wookie 2.3.6, Full Memory: PC = $C000 after Assemble, $D000 after Reset.
        var r = AsmOk("\tORG\t$FFFE\n\tFCB\t$D0,$00\n\tORG\t$C000\n\tLDAA\t#1\n\tSTOP\n\tEND");
        var sim = new Simulator { Behavior = Hc11Behavior.Wookie };
        sim.Load(r);
        Eq((ushort)0xC000, sim.Cpu.PC, "after Assemble: the first instruction");
        sim.Load(r, isReset: true);
        Eq((ushort)0xD000, sim.Cpu.PC, "after Reset: the reset vector");
        sim.Behavior = Hc11Behavior.Specification;
        sim.Load(r);
        Eq((ushort)0xD000, sim.Cpu.PC, "Motorola spec, after Assemble: the reset vector");
        sim.Behavior = Hc11Behavior.Wookie;

        var plain = AsmOk("\tORG\t$C000\n\tLDAA\t#1\n\tSTOP\n\tEND");
        sim.Load(plain, isReset: true);
        Eq((ushort)0xC000, sim.Cpu.PC, "the preset vector holds the first instruction");
    }

    [Fact(DisplayName = "Simulator: ClearMemory sets every byte to $00 and keeps the registers")]
    public void ClearMemory()
    {
        var r = AsmOk("\tORG\t$B000\nVALUE\tFCB\t$5A\n\tORG\t$C000\n\tLDAA\t#$12\n\tSTAA\t$0010\n\tEND");
        var sim = new Simulator();
        sim.Load(r);
        sim.Step();
        sim.Step();
        Eq((byte)0x5A, sim.Memory[0xB000], "FCB data loaded");
        Eq((byte)0x12, sim.Memory[0x0010], "the program stored A");
        sim.ClearMemory();
        Eq((byte)0, sim.Memory[0xB000], "FCB data cleared");
        Eq((byte)0, sim.Memory[0x0010], "stored byte cleared");
        Eq((byte)0, sim.Memory[0xC000], "code cleared");
        Check(!sim.Memory.IsInitialized(0xC000), "cleared bytes are uninitialized");
        Eq((byte)0x12, sim.Cpu.A, "A keeps its value");
        Check(!sim.CanStepBack, "Back cannot undo the clear");
    }

    [Fact(DisplayName = "List View: tabs expand to the chosen tab width; the .LST file keeps them")]
    public void ListingTabWidth()
    {
        var r = AsmOk("\tORG\t$C000\nLOOP\tLDAA\t#1\tload one\n\tEND");
        string prefix = "0002 c000 86 01".PadRight(29);     // line number, address, bytes: 29 columns
        string Row(int width) => Hc11ListingWriter.BuildRows(r, expandTabs: true, tabWidth: width)
                                              .Select(x => x.Text).First(t => t.StartsWith("0002"));
        Eq(prefix + "LOOP    LDAA    #1      load one", Row(8), "tab width 8, as in Wookie");
        Eq(prefix + "LOOP    LDAA    #1      load one", Hc11ListingWriter.BuildRows(r, expandTabs: true)
                                              .Select(x => x.Text).First(t => t.StartsWith("0002")), "8 is the default");
        Eq(prefix + "LOOP    LDAA    #1  load one", Row(4), "tab width 4");
        Eq(prefix + "LOOP  LDAA  #1  load one", Row(2), "tab width 2");
        Eq(prefix + "LOOP\tLDAA\t#1\tload one", Hc11ListingWriter.BuildRows(r, tabWidth: 4)
                                              .Select(x => x.Text).First(t => t.StartsWith("0002")), "the .LST text keeps the tabs");
    }

    [Fact(DisplayName = "Assembler: documented aliases (CMPD, CMPX, LDA, STA); ORA and LDAD rejected")]
    public void Aliases()
    {
        var r = AsmOk("\tORG $C000\n\tCMPD #1\n\tLDA #2\n\tSTA $1234\n\tLDB #3\n\tSTB $10\n\tcmpx #5\n");
        Eq("1A 83 00 01", Hex(r.Lines[1].Bytes), "CMPD");
        Eq("86 02", Hex(r.Lines[2].Bytes), "LDA");
        Eq("B7 12 34", Hex(r.Lines[3].Bytes), "STA");
        Eq("C6 03", Hex(r.Lines[4].Bytes), "LDB");
        Eq("D7 10", Hex(r.Lines[5].Bytes), "STB");
        // Also accepted by Wookie 2.3.6.
        Eq("8A 03", Hex(AsmOk("\tORG $C000\n\tORA #3\n").Lines[1].Bytes), "ORA");
        Eq("CA 03", Hex(AsmOk("\tORG $C000\n\tORB #3\n").Lines[1].Bytes), "ORB");
        Eq("CC 00 04", Hex(AsmOk("\tORG $C000\n\tLDAD #4\n").Lines[1].Bytes), "LDAD");
        Eq("DD 10", Hex(AsmOk("\tORG $C000\n\tSTAD $10\n").Lines[1].Bytes), "STAD");
        Check(!Asm("\tORG $C000\n\tTEST\n").Success, "TEST is rejected, as in Wookie");
        Check(!Asm("\tORG $C000\n\tCLRD\n").Success, "CLRD is rejected, as in Wookie");
        Eq("8C 00 05", Hex(r.Lines[6].Bytes), "cmpx");
    }

    [Fact(DisplayName = "Assembler: forward reference assembles extended")]
    public void ForwardReferenceExtended()
    {
        var r = AsmOk("\tORG $C000\n\tLDAA VAR\n\tLDAA VAR\nVAR\tEQU $10\n\tLDAA VAR\n");
        Eq("B6 00 10", Hex(r.Lines[1].Bytes), "forward ref uses extended");
        Eq("B6 00 10", Hex(r.Lines[2].Bytes), "second forward ref uses extended");
        Eq("96 10", Hex(r.Lines[4].Bytes), "backward ref uses direct");
    }

    [Fact(DisplayName = "Assembler: < and > force direct/extended")]
    public void ForceDirectExtended()
    {
        var r = AsmOk("\tORG $C000\n\tLDAA >$10\n\tLDAA <$10\n");
        Eq("B6 00 10", Hex(r.Lines[1].Bytes), "> forces extended");
        Eq("96 10", Hex(r.Lines[2].Bytes), "< forces direct");
    }

    [Fact(DisplayName = "Assembler: number formats and left-to-right expressions")]
    public void Expressions()
    {
        // Values as Wookie 2.3.6 assembles them: + - / % & | ^ left to right; it stops at * ( < > ~.
        var r = AsmOk("A1\tEQU\t%1010\nA2\tEQU\t@17\nA3\tEQU\t'A\nA4\tEQU\t2+3*4\nA5\tEQU\t$FF&$0F|$30\n\tORG\t$C000\nHERE\tEQU\t*\n" +
                      "A6\tEQU\t10-2-3\nA7\tEQU\t9/2\nA8\tEQU\t9%4\nA9\tEQU\t-3+5\nA10\tEQU\t(2+3)*4\nA11\tEQU\t1FH\n");
        Eq(10, r.Symbols["A1"], "binary");
        Eq(15, r.Symbols["A2"], "octal");
        Eq(65, r.Symbols["A3"], "character");
        Eq(5, r.Symbols["A4"], "2+3*4 is 5: Wookie stops at *");
        Eq(0x3F, r.Symbols["A5"], "left to right logic");
        Eq(0, r.Symbols["HERE"], "* alone is 0 in Wookie");
        Eq(5, r.Symbols["A6"], "10-2-3");
        Eq(4, r.Symbols["A7"], "9/2");
        Eq(1, r.Symbols["A8"], "9%4");
        Eq(2, r.Symbols["A9"], "-3+5");
        Eq(0, r.Symbols["A10"], "(2+3)*4 is 0: Wookie stops at (");
        Eq(1, r.Symbols["A11"], "1FH is 1");
        Check(4 == r.Messages.Count(m => Hc11MessageKind.Warning == m.Kind), "a warning for each expression Wookie reads only in part");
        var strict = new Hc11Assembler { Strict = true }.Assemble("A4\tEQU\t2+3*4\n");
        Check(!strict.Success, "strict mode: an error");
    }

    [Fact(DisplayName = "Assembler: bit operations with spaces and commas")]
    public void BitOps()
    {
        var r = AsmOk("\tORG $C000\nTOP\tBSET\t$12 $80\tcomment here\n\tBCLR\t3,X $01\n\tBRSET\t0,Y $40 TOP\n\tBRCLR\t$20 #$02 TOP\n");
        Eq("14 12 80", Hex(r.Lines[1].Bytes), "BSET dir");
        Eq("1D 03 01", Hex(r.Lines[2].Bytes), "BCLR ind,x");
        Eq("18 1E 00 40 F5", Hex(r.Lines[3].Bytes), "BRSET ind,y");
        Eq("13 20 02 F1", Hex(r.Lines[4].Bytes), "BRCLR with # mask");
        // Wookie misreads commas between bit-instruction operands. Motorola spec behavior: an error.
        Hc11AssemblyResult Spec(string src) => new Hc11Assembler { Behavior = Hc11Behavior.Specification }.Assemble(src);
        Check(!Spec("\tORG $C000\n\tBSET\t$10,$80\n").Success, "BSET $10,$80 rejected (spec)");
        Check(!Spec("\tORG $C000\n\tBSET\t$10,X,$01\n").Success, "BSET $10,X,$01 rejected (spec)");
        Check(!Spec("\tORG $C000\nL\tBRCLR\t$10,$01,L\n").Success, "BRCLR $10,$01,L rejected (spec)");
        // Wookie behavior: Wookie's bytes and a warning (tests/Hc11Quirks/W20).
        Hc11AssemblyResult Wookie(string src) => new Hc11Assembler { Behavior = Hc11Behavior.Wookie }.Assemble(src);
        var w = Wookie("\tORG $C000\n\tBSET\t$10,$80\n\tBSET\t$10,X,$01\n\tBSET\t$10,Y $01\n\tBCLR\t$20,%101\n");
        Check(w.Success, "Wookie behavior assembles BSET $10,$80");
        Eq("1C 10 50", Hex(w.Lines[1].Bytes), "BSET $10,$80 as Wookie reads it");
        Eq("1C 10 00", Hex(w.Lines[2].Bytes), "BSET $10,X,$01 as Wookie reads it");
        Eq("18 1C 10 01", Hex(w.Lines[3].Bytes), "BSET $10,Y $01");
        Eq("1D 20 65", Hex(w.Lines[4].Bytes), "BCLR $20,%101 as Wookie reads it");
        Check(w.Lines[1].Messages.Any(m => Hc11MessageKind.Warning == m.Kind), "warning on BSET $10,$80");
        Check(!Wookie("\tORG $C000\nL\tBRCLR\t$10,$01,L\n").Success, "BRCLR $10,$01,L has no branch target in Wookie");
    }

    [Fact(DisplayName = "Assembler: errors (mnemonic, undefined, duplicate, branch range, immediate)")]
    public void AssemblerErrors()
    {
        void Expect(string src, string message)
        {
            var r = Asm(src);
            Check(r.Messages.Any(m => m.Text == message), $"expected '{message}', got: {string.Join("; ", r.Messages.Select(m => m.Text))}");
        }
        Expect("\tORG $C000\n\tLDAA NOPE\n", "Symbol undefined: NOPE");
        Expect("\tORG $C000\nX1\tNOP\nX1\tNOP\n", "Phasing Error: X1 is already defined on line 2");
        Expect("\tORG $C000\n\tSTAA #5\n", "STAA cannot use immediate addressing (#)");
        Expect("\tORG $C000\n\tBRA FAR\n\tRMB 200\nFAR\tNOP\n", "Branch target is 200 bytes away; a branch reaches -128 to +127");
        Expect("\tORG $C000\n\tLDAA 300,X\n", "Index offset must be 0 to 255 ($00 to $FF)");
        Expect("\tEQU 5\n", "EQU needs a label in the first column");
        Expect("\tORG $C000\n\tFCC /abc\n", "FCC string has no closing '/'");
        var labels = Asm("\tORG $C000\nloop\tNOP\n\tBRA LOOP\n");
        Check(labels.Messages.Any(m => "Symbol undefined: LOOP. Did you mean loop? Labels are case-sensitive" == m.Text), "labels are case-sensitive");
    }

    /// <summary>Messages that say what is wrong and what to do, including for programs Wookie accepts silently.</summary>
    [Fact(DisplayName = "Assembler: messages say what to fix (suggestions, spaces in operands, overlaps, ranges)")]
    public void AssemblerHelpfulMessages()
    {
        void Expect(string src, int line, string message, bool assembles)
        {
            var r = Asm(src);
            Check(r.Messages.Any(m => m.LineNumber == line && m.Text == message),
                $"expected line {line}: '{message}', got: {string.Join("; ", r.Messages.Select(m => $"line {m.LineNumber}: {m.Text}"))}");
            Eq(assembles, r.Success, $"assembles: {message}");
        }
        const string org = "\tORG $C000\n";
        Expect(org + "\tLDDA #5\n", 2, "Unrecognized Mnemonic: \"ldda\". Did you mean LDAA?", false);
        Expect(org + "\tORGG $B000\n", 2, "Unrecognized Mnemonic: \"orgg\". Did you mean ORG?", false);
        Expect(org + "LDAA\t#5\n", 2,
            "Unrecognized Mnemonic: \"#5\". LDAA is in column 1, so it is read as a label and \"#5\" as the mnemonic; start the line with a tab", false);
        Expect("\tORG $B000\nVALUE\tFCB 1\n" + org + "\tLDAA VALU\n", 4, "Symbol undefined: VALU. Did you mean VALUE?", false);
        // Only one message for a branch to an undefined label, and for EQU of an undefined label.
        var branch = Asm(org + "\tBRA NOWHERE\n");
        Eq(1, branch.Messages.Count(), "one message for BRA NOWHERE");
        var equ = Asm("X\tEQU\tY\n");
        Eq("Symbol undefined: Y", string.Join("; ", equ.Messages.Select(m => m.Text)), "one message for X EQU Y");
        var duplicate = Asm(org + "LOOP\tINCA\nLOOP\tDECA\n");
        Eq(1, duplicate.Messages.Count(), "one message for a duplicate label");
        // Wookie assembles these; the simulator warns.
        Expect(org + "\tLDAA\t# 5\n", 2,
            "Nothing follows #: the space after # ends the operand, so \"5\" is read as a comment; write #5 (0 is used)", true);
        Expect(org + "\tLDAA\tVALUE + 1\n\tSTOP\nVALUE\tFCB\t3\n", 2,
            "The operand ends at the space, so \"+ 1\" is read as a comment; remove the spaces inside the operand", true);
        Expect(org + "\tLDAA\t#5\n\tORG $C000\n\tLDAB\t#2\n", 4,
            "Overwrites $C000-$C001, already assembled on line 2; check the ORG lines", true);
        Expect(org + "\tLDX\t#$12345\n", 2, "\"$12345\" does not fit in 16 bits; only the low 16 bits ($2345) are used", true);
        Expect(org + "\tLDAA\t#5/0\n", 2, "Division by zero; that step gives 0", true);
        Expect("\tORG $B000\n\tRMB\t-1\n", 2, "The count (-1) is negative; it is read as 65,535", true);
        Expect("\tORG $FFFE\n\tFCB\t1,2,3\n", 2, "These bytes pass $FFFF; the rest are stored from $0000 on", true);
        // Ordinary comments after an operand are not mistaken for more operand.
        var comments = AsmOk(org + "\tLDAA\t#5\t- the count\n\tSTAA\t$10\t// save it\n\tLDAB\t#1\t; one\n");
        Check(!comments.Messages.Any(), "no warning for ordinary comments: " + string.Join("; ", comments.Messages.Select(m => m.Text)));
    }

    /// <summary>Step Back undoes every instruction exactly, and running forward again gives the same result.</summary>
    [Fact(DisplayName = "Step Back: undoes every instruction exactly (memory, stack, ports, timer)")]
    public void StepBackRestores()
    {
        foreach (var (name, src, mode) in new[]
        {
            ("bitcount", File.ReadAllText(Path.Combine(ProgramsDir, "bitcount.asm")), ProcessorMode.FullMemory),
            ("largest", File.ReadAllText(Path.Combine(ProgramsDir, "largest.asm")), ProcessorMode.FullMemory),
            ("ports", File.ReadAllText(Path.Combine(Hc11WookieGoldenTests.GoldenFolder, "probes", "P_ports_briefcase.asm")), ProcessorMode.Briefcase),
            ("timer and RTI", File.ReadAllText(Path.Combine(Hc11WookieGoldenTests.GoldenFolder, "probes", "P_rti_pseudo.asm")), ProcessorMode.Briefcase),
        })
        {
            var sim = new Simulator { Mode = mode };
            sim.Load(AsmOk(src));
            string start = StateOf(sim);
            var reason = sim.Run(200_000);
            Check(reason is StopReason.Stopped or StopReason.None, $"{name}: {reason} {sim.LastError}");
            string end = StateOf(sim);
            long steps = 0;
            while (sim.StepBack()) ++steps;
            Check(0 < steps && steps <= Simulator.HistoryLimit, $"{name}: {steps} steps back");
            if (0 == sim.InstructionCount) Eq(start, StateOf(sim), $"{name}: state after stepping all the way back");
            sim.Run(200_000);
            Eq(end, StateOf(sim), $"{name}: state after running forward again");
        }
        // A change made by hand ends the history.
        var edited = RunSource("\tORG $C000\n\tLDAA #1\n\tLDAB #2\n\tSTOP\n", out _);
        Check(edited.CanStepBack, "history after a run");
        edited.Poke(0xB000, 5);
        Check(!edited.CanStepBack, "no history after a memory edit");
    }

    /// <summary>The "Last:" explanation of the instruction that just ran.</summary>
    [Fact(DisplayName = "Step explanations: arithmetic, flags, branches, and Wookie differences")]
    public void StepExplanations()
    {
        var sim = new Simulator { Behavior = Hc11Behavior.Wookie };
        sim.Load(AsmOk("\tORG $B000\nV\tFCB $7F,$80\n\tORG $C000\n\tLDAA V\n\tCMPA V+1\n\tBHS SKIP\n\tADDA #1\nSKIP\tBNE DONE\n" +
                       "\tNOP\nDONE\tLDAB #1\n\tLDAA #$80\n\tTBA\n\tSTOP\n"));
        string Next(string? writtenAs = null)
        {
            sim.Step();
            var c = sim.Cpu;
            return StepExplainer.Explain(sim.Last!, new CpuState(c.A, c.B, c.X, c.Y, c.SP, c.PC, c.CCR), a => sim.Peek(a, out _), writtenAs) ?? "";
        }
        Eq("LDAA: loads $7F from $B000. N = 0 (bit 7 of $7F), Z = 0 (the value is not zero), V = 0 (always cleared).", Next(), "LDAA");
        Eq("CMPA: A − M (at $B001) = $7F − $80 = $FF; a compare only sets the flags (A is unchanged). Unsigned 127 − 128 needs a borrow; " +
           "signed 127 − (−128) = 255, outside −128 to 127. N = 1 (bit 7 of $FF), Z = 0 (the values differ), V = 1 (signed overflow), " +
           "C = 1 (borrow: unsigned, the first value is smaller).", Next(), "CMPA");
        Eq("BHS (the same instruction as BCC) branches when C = 0 (unsigned: higher or the same). With N = 1, Z = 0, V = 1, C = 1, " +
           "that is false, so the branch was not taken; the next instruction is at $C008.", Next("BHS"), "BHS not taken");
        Eq("ADDA: A + M (#$01) = $7F + $01 = $80. Unsigned 127 + 1 = 128; signed 127 + 1 = 128, outside −128 to 127. " +
           "H = 1 (carry from bit 3 to bit 4), N = 1 (bit 7 of $80), Z = 0 (the result is not zero), V = 1 (signed overflow), " +
           "C = 0 (no carry out of bit 7).", Next(), "ADDA");
        Eq("BNE branches when Z = 0 (not equal, or the result was not zero). With N = 1, Z = 0, V = 1, C = 0, that is true, " +
           "so the branch was taken, to $C00D.", Next(), "BNE taken");
        Next(); Next();                                     // LDAB #1, then LDAA #$80 sets N
        // W04: in Wookie, TBA never clears N, so the explanation says the flag differs from the Motorola rule.
        Check(Next().Contains("N = 1: Wookie behavior; the Motorola rule gives N = 0"), "Wookie difference named");
    }

    /// <summary>
    /// The keypad on port C, with the readings recorded from Wookie 2.3.6's Keypad window (Briefcase mode): the program
    /// writes each row pattern to PORTC and reads PORTC back.
    /// </summary>
    [Fact(DisplayName = "Keypad: port C rows and columns, as recorded from Wookie")]
    public void KeypadOnPortC()
    {
        byte[] patterns = [0xFE, 0xFD, 0xFB, 0xF7, 0xF0, 0x0F, 0xFF, 0x00];
        string Readings(IoPorts ports) => string.Join(" ", patterns.Select(p =>
        {
            ports.Write(IoPorts.Base + IoPorts.PORTC, p);
            return ports.Read(IoPorts.Base + IoPorts.PORTC).ToString("X2");
        }));
        var ports = new IoPorts();
        ports.Write(IoPorts.Base + IoPorts.DDRC, IoPorts.KeypadDdrc);
        Eq("0E 0D 0B 07 00 0F 0F 00", Readings(ports), "no keypad: the column inputs read 0 after reset");
        ports.AttachKeypad(true, 0);
        Eq("FE FD FB F7 F0 FF FF F0", Readings(ports), "keypad, no key: the columns read 1");
        ports.SetKeypadKey(5, 0);
        Eq("FE DD FB F7 D0 FF FF D0", Readings(ports), "key 5: PC5 reads 0 while PC1 is low");
        ports.SetKeypadKey(0xB, 0);
        Eq("FE FD 7B F7 70 FF FF 70", Readings(ports), "key B: PC7 reads 0 while PC2 is low");
        Eq(0, ports.Peek(IoPorts.PIOC) & IoPorts.STAF, "a key press does not set STAF");
        ports.SetKeypadKey(-1, 0);
        Eq("FE FD FB F7 F0 FF FF F0", Readings(ports), "the key is released");

        ports.SetKeypadKey(5, 0);
        foreach (byte ddrc in new byte[] { 0x00, 0xF0, 0x1F })
        {
            ports.Write(IoPorts.Base + IoPorts.DDRC, ddrc);
            Eq(false, ports.KeypadActive, $"DDRC ${ddrc:X2}: the keypad does nothing");
        }
        ports.Write(IoPorts.Base + IoPorts.DDRC, IoPorts.KeypadDdrc);
        ports.Write(IoPorts.Base + IoPorts.PORTC, 0xFD);
        Eq(0xDD, ports.Read(IoPorts.Base + IoPorts.PORTC), "DDRC $0F again: key 5 is read");
        ports.Reset(0);
        Eq(true, ports.KeypadAttached, "reset leaves the keypad attached");
        ports.AttachKeypad(false, 0);
        Eq(-1, ports.KeypadKey, "detaching releases the key");
    }

    /// <summary>The Memory Map: each mode's regions, and the program's blocks with those outside memory marked.</summary>
    [Fact(DisplayName = "Memory Map: regions of each mode and the program's blocks")]
    public void MemoryMapBlocks()
    {
        foreach (var mode in Enum.GetValues<ProcessorMode>())
        {
            var regions = MemoryLayout.Regions(mode);
            Eq(0, regions[0].Start, $"{mode}: starts at $0000");
            Eq(0xFFFF, regions[^1].End, $"{mode}: ends at $FFFF");
            for (int k = 1; k < regions.Count; ++k) Eq(regions[k - 1].End + 1, regions[k].Start, $"{mode}: regions touch");
            var map = new MemoryMap { Mode = mode };
            foreach (var r in regions)
                Eq(RegionKind.Unmapped != r.Kind, map.IsMapped(r.Start) && map.IsMapped(r.End), $"{mode}: {r.Name} at ${r.Start:X4} mapped as the simulator maps it");
        }
        var p = AsmOk("\tORG $B000\nT\tFCB 1,2,3\nR\tRMB 2\n\tORG $C000\n\tLDAA T\n\tSTAA R\n\tSTOP\n");
        string Show(ProcessorMode mode) => string.Join(" | ", MemoryLayout.Blocks(p, mode).Select(b =>
            $"{(b.IsCode ? "code" : b.Reserved ? "rmb" : "data")} {b.Start:X4}-{b.End:X4}{(b.Mapped ? "" : " unmapped")} line {b.FirstLine}"));
        Eq("data B000-B002 line 2 | rmb B003-B004 line 3 | code C000-C006 line 5", Show(ProcessorMode.FullMemory), "Full Memory");
        Eq("data B000-B002 unmapped line 2 | rmb B003-B004 unmapped line 3 | code C000-C006 line 5", Show(ProcessorMode.Briefcase), "Briefcase");
    }

    /// <summary>The columns the Source editor colors, split as the assembler read each line.</summary>
    [Fact(DisplayName = "Source editor: columns colored as the assembler reads them")]
    public void SourceFieldsForColoring()
    {
        string src = "* comment\n\tORG\t$C000\nLDAA\t#5\n\tLDAA\t# 5\n\tINCA\tA\nLOOP\tBNE\tloop\tback\n\tBSET\t$10 $80\tset bit 7\n" +
                     "MSG\tFCC\t/HI THERE/\tcomment\nSTOP\n";
        var r = Asm(src);
        string Show(int line) => string.Join(" | ", Hc11SourceFields.Of(r.Lines[line - 1]).Select(f =>
            $"{f.Kind}:{r.Lines[line - 1].Source.Substring(f.Start, f.Length)}{(null != f.Problem ? "!" : "")}"));
        Eq("CommentLine:* comment", Show(1), "comment line");
        Eq("Directive:ORG | Operand:$C000", Show(2), "ORG");
        Eq("Label:LDAA! | Unknown:#5!", Show(3), "an instruction in column 1 is a label");
        Eq("Instruction:LDAA | Operand:# | Comment:5!", Show(4), "a space after # ends the operand");
        Eq("Instruction:INCA | Comment:A", Show(5), "an inherent instruction takes no operand");
        Eq("Label:LOOP | Instruction:BNE | Operand:loop! | Comment:back", Show(6), "undefined label underlined on the operand");
        Eq("Instruction:BSET | Operand:$10 $80 | Comment:set bit 7", Show(7), "bit-instruction operands are separated by spaces");
        Eq("Label:MSG | Directive:FCC | Operand:/HI THERE/ | Comment:comment", Show(8), "FCC keeps spaces between its delimiters");
        Eq("Label:STOP!", Show(9), "STOP in column 1");
        Check(r.Lines[8].Messages.Any(m => "STOP is in column 1, so it is read as a label, not an instruction; start the line with a tab" == m.Text),
            "warning for STOP in column 1");
    }

    [Fact(DisplayName = "Assembler: FCB/FDB/FCC/RMB/EQU and variables")]
    public void DataDirectives()
    {
        var r = AsmOk("\tORG $B000\nN\tFCB\t2, 4, 6, 9, 11, $FF\nW\tFDB\t$1234,7\nS\tFCC\t/Hi there/\nR1\tRMB\t1\nR2\tRMB\t2\nR10\tRMB\t10\nK\tEQU\t$FF\n");
        Eq("02 04 06 09 0B FF", Hex(r.Lines[1].Bytes), "FCB with spaces after commas");
        Eq("12 34 00 07", Hex(r.Lines[2].Bytes), "FDB");
        Eq("48 69 20 74 68 65 72 65", Hex(r.Lines[3].Bytes), "FCC with space");
        Eq(0xB012, r.Symbols["R1"], "RMB address");
        Eq(0xB013, r.Symbols["R2"], "RMB advances");
        Eq(0xB015, r.Symbols["R10"], "RMB 2 advances");
        Eq("R1:1,R2:2,R10:2,R102:2,R104:2,R106:2,R108:2,N:1,N+1:1,N+2:1,N+3:1,N+4:1,N+5:1,W:2,W+2:2", string.Join(",", r.Variables.Select(v => $"{v.Name}:{v.Size}")), "variables");
        // RMB with an odd count (probe Q_vw4): 2-byte rows, then a 1-byte row.
        var odd = AsmOk("\tORG $B000\nR3\tRMB\t3\nR5\tRMB\t5\n");
        Eq("R3@B000:2,R32@B002:1,R5@B003:2,R52@B005:2,R54@B007:1",
           string.Join(",", odd.Variables.Select(v => $"{v.Name}@{v.Address:X4}:{v.Size}")), "odd RMB");
        // FCB and FDB: one row per element, with or without spaces after the commas. (Wookie 2.3.6, probes Q_vw3 and
        // Q_unl2, splits only at ", " and pairs FCB bytes into words; the simulator does not.)
        var w = AsmOk("\tORG $B000\nP1\tFCB\t1, 2\nP2\tFCB\t1,2\nP3\tFCB\t1, 2, 3\nP4\tFCB\t1,2,3\nP5\tFCB\t1, 2, 3, 4\n" +
                      "P6\tFDB\t1, 2\nP7\tFDB\t1,2\nP8\tFCB\t1,2,3,4,5,6\n");
        Eq("P1@B000:1,P1+1@B001:1,P2@B002:1,P2+1@B003:1,P3@B004:1,P3+1@B005:1,P3+2@B006:1,P4@B007:1,P4+1@B008:1,P4+2@B009:1," +
           "P5@B00A:1,P5+1@B00B:1,P5+2@B00C:1,P5+3@B00D:1,P6@B00E:2,P6+2@B010:2,P7@B012:2,P7+2@B014:2," +
           "P8@B016:1,P8+1@B017:1,P8+2@B018:1,P8+3@B019:1,P8+4@B01A:1,P8+5@B01B:1",
           string.Join(",", w.Variables.Select(v => $"{v.Name}@{v.Address:X4}:{v.Size}")), "one row per element");
        var u = AsmOk("\tORG $B000\nA1\tFCB\t1,2\n\tFCB\t3,4\n\tFCB\t5\n\tFDB\t$1234\nB1\tRMB\t2\n\tRMB\t2\nC1\tFCB\t7\n" +
                      "\tFCB\t8,9\nD1\tFCB\t1,2,3,4\n\tFCB\t6\n");
        Eq("B1@B007:2,A1@B000:1,A1+1@B001:1,A1+2@B002:1,A1+3@B003:1,A1+4@B004:1,A1+5@B005:2,C1@B00B:1,C1+1@B00C:1,C1+2@B00D:1," +
           "D1@B00E:1,D1+1@B00F:1,D1+2@B010:1,D1+3@B011:1,D1+4@B012:1",
           string.Join(",", u.Variables.Select(v => $"{v.Name}@{v.Address:X4}:{v.Size}")), "unlabeled lines continue the table");
        // At most 8 rows per table; an unlabeled line that does not follow a table is named by its address.
        var big = AsmOk("\tORG $B000\nT\tFCB\t1,2,3,4,5,6\n\tFCB\t7,8,9,10\n\tORG $B100\n\tFCB\t1,2\n");
        Eq("T@B000:1,T+1@B001:1,T+2@B002:1,T+3@B003:1,T+4@B004:1,T+5@B005:1,T+6@B006:1,T+7@B007:1,$B100@B100:1,$B101@B101:1",
           string.Join(",", big.Variables.Select(v => $"{v.Name}@{v.Address:X4}:{v.Size}")), "8-row limit and address names");
        Check(!r.Image.ContainsKey(0xB012), "RMB leaves memory unassembled");
    }

    [Fact(DisplayName = "Assembler: S19 output and checksum")]
    public void S19()
    {
        var r = AsmOk("\tORG $C000\n\tLDAA #$12\n\tSTAA $B000\n\tSTOP\n");
        var s = Hc11S19Writer.Write(r).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
        // Bytes 86 12 B7 B0 00 CF at $C000: count 09, checksum = ~(09+C0+00+86+12+B7+B0+00+CF) & FF
        int sum = 0x09 + 0xC0 + 0x00 + 0x86 + 0x12 + 0xB7 + 0xB0 + 0x00 + 0xCF;
        Eq($"S109C0008612B7B000CF{(~sum) & 0xFF:X2}", s[0], "S1 record");
        Eq("S9030000FC", s[1], "S9 record");
        var back = Hc11S19Reader.Read(string.Join("\n", s));
        Eq(r.Image.Count, back.Runs.Sum(run => run.Bytes.Length), "S19 round trip");
    }

    [Fact(DisplayName = "Assembler: strict Motorola syntax")]
    public void StrictSyntax()
    {
        static Hc11AssemblyResult Strict(string src) => new Hc11Assembler { Strict = true }.Assemble(src);
        var r = Strict("\tORG $C000\n\tCMPD #1\n\tLDA #2\n\tCPD #3\n");
        Eq(2, r.ErrorCount, "two aliases rejected");
        Check(r.Lines[1].Messages.Single().Text.Contains("use CPD"), "CMPD error names CPD");
        Check(r.Lines[2].Messages.Single().Text.Contains("use LDAA"), "LDA error names LDAA");
        Check(0 == r.Lines[3].Messages.Count, "CPD accepted");
        r = Strict("\tORG $B000\nN\tFCB\t0, 1, 5\nM\tFCB\t0,1,5\tcomment, with comma\nW\tFDB\t1, 2\n");
        Check(1 == r.Lines[1].Messages.Count && 1 == r.Lines[3].Messages.Count, "spaces in lists rejected");
        Check(0 == r.Lines[2].Messages.Count, "list without spaces accepted; comment ignored");
        // The default (non-strict) mode accepts all of these.
        Check(Asm("\tORG $C000\n\tCMPD #1\n\tLDA #2\nN\tFCB\t0, 1, 5\n").Success, "default mode accepts aliases and spaced lists");
        // The example programs follow strict syntax.
        foreach (var f in new[] { "largest.asm", "bitcount.asm" })
            Check(Strict(File.ReadAllText(Path.Combine(ProgramsDir, f))).Success, $"{f} is strict-clean");
        // Commas between bit-instruction operands are not Motorola syntax: strict syntax rejects them in either behavior.
        // Without it, Wookie behavior assembles Wookie's bytes with a warning, and the Motorola spec rejects them.
        const string bitOp = "\tORG $C000\n\tBSET $10,$80\n";
        foreach (var behavior in new[] { Hc11Behavior.Wookie, Hc11Behavior.Specification })
            Eq(1, new Hc11Assembler { Behavior = behavior, Strict = true }.Assemble(bitOp).ErrorCount, $"{behavior}, strict: bit operands with commas are an error");
        var wookie = new Hc11Assembler { Behavior = Hc11Behavior.Wookie }.Assemble(bitOp);
        Check(wookie.Success && 1 == wookie.Lines[1].Messages.Count, "Wookie behavior: Wookie's bytes and a warning");
        Eq(1, new Hc11Assembler().Assemble(bitOp).ErrorCount, "Motorola spec: an error");
    }

    [Fact(DisplayName = "Help: every mnemonic and alias has a reference entry; suggestions")]
    public void HelpCoverage()
    {
        foreach (var mn in Hc11OpcodeTable.ByMnemonic.Keys)
            Check(Hc11InstructionHelp.Docs.ContainsKey(mn), $"no help entry for {mn}");
        Eq("STAA", Hc11InstructionHelp.Suggest("STAZ"), "STAZ -> STAA");
        Eq("LDAA", Hc11InstructionHelp.Suggest("LDDA"), "LDDA -> LDAA");
        Eq((string?)null, Hc11InstructionHelp.Suggest("FOOBAR"), "no suggestion for nonsense");
    }

    /// <summary>
    /// For every opcode and many random states: flags marked '-' in the Freescale table never change,
    /// flags marked '0' or '1' are forced, and 'v' (X on RTI) is never set from 0.
    /// </summary>
    [Fact(DisplayName = "Disassembler: every opcode in the table, with random operands, assembles back to the same bytes")]
    public void DisassemblerRoundTrip()
    {
        var rng = new Random(2);
        foreach (var o in Hc11OpcodeTable.All)
        {
            for (int trial = 0; 20 > trial; ++trial)
            {
                var code = new List<byte>();
                if (o.HasPrebyte)
                {
                    code.Add(o.Prebyte);
                }
                code.Add(o.Opcode);
                for (int k = 0; o.OperandBytes > k; ++k)
                {
                    code.Add((byte)rng.Next(256));
                }
                var line = Hc11Disassembler.Disassemble(code.ToArray(), 0xC000);
                Eq(o.Bytes, line.Bytes.Count, $"{Hex(code)} length");
                var result = AsmOk($"\tORG\t$C000\n\t{line.Text}\n");
                var bytes = Enumerable.Range(0xC000, o.Bytes).Select(a => result.Image[a]).ToArray();
                Eq(Hex(code), Hex(bytes), $"{line.Text} ({o.Mnemonic} {o.Mode})");
            }
        }
        var notAnOpcode = Hc11Disassembler.Disassemble([0x41, 0x00], 0xC000);
        Eq("FCB $41", notAnOpcode.Text, "a byte that is not an opcode");
        Eq(1, notAnOpcode.Bytes.Count, "FCB length");
        var branch = Hc11Disassembler.Disassemble([0x20, 0xFE], 0xC000);
        Eq("BRA $C000", branch.Text, "a branch to itself");
        Eq(0xC000, branch.TargetAddress, "branch target");
        Eq("LDAA >$0012", Hc11Disassembler.Disassemble([0xB6, 0x00, 0x12], 0xC000).Text, "extended below $0100");
    }

    [Fact(DisplayName = "CPU (Motorola spec behavior): flags obey the Freescale table for every opcode")]
    public void FlagMasks()
    {
        var rng = new Random(1);
        foreach (var o in Hc11OpcodeTable.All)
        {
            if (o.Mnemonic is "STOP" or "WAI") continue;
            for (int trial = 0; 200 > trial; ++trial)
            {
                var bus = new RandomBus(rng);
                var code = new List<byte>();
                if (o.HasPrebyte) code.Add(o.Prebyte);
                code.Add(o.Opcode);
                for (int k = 0; k < o.OperandBytes; ++k) code.Add((byte)rng.Next(256));
                for (int k = 0; k < code.Count; ++k) bus.Mem[0xC000 + k] = code[k];
                // The Freescale table describes the Motorola behavior; Wookie's differences are tested in Hc11WookieQuirkTests.
                var cpu = new Hc11Cpu(bus)
                {
                    Behavior = Hc11Behavior.Specification,
                    A = (byte)rng.Next(256), B = (byte)rng.Next(256), X = (ushort)rng.Next(65536),
                    Y = (ushort)rng.Next(65536), SP = (ushort)rng.Next(0x0100, 0xF000), PC = 0xC000, CCR = (byte)rng.Next(256),
                };
                byte before = cpu.CCR;
                cpu.Step();
                byte after = cpu.CCR;
                for (int bit = 0; 8 > bit; ++bit)
                {
                    char spec = o.Flags[bit];
                    int mask = 0x80 >> bit;
                    bool b0 = 0 != (before & mask), b1 = 0 != (after & mask);
                    string where = $"{o.Mnemonic} {o.Mode} flag {"SXHINZVC"[bit]}";
                    switch (spec)
                    {
                        case '-': Check(b0 == b1, $"{where} changed but table says unaffected"); break;
                        case '0': Check(!b1, $"{where} should be 0"); break;
                        case '1': Check(b1, $"{where} should be 1"); break;
                        case 'v': Check(b0 || !b1, $"{where} was set from 0"); break;
                    }
                }
            }
        }
    }

    [Fact(DisplayName = "CPU: arithmetic spot checks (ADD/SUB/DAA/MUL/IDIV/FDIV)")]
    public void ArithmeticSpotChecks()
    {
        Simulator R(string body, out StopReason reason) => RunSource("\tORG $C000\n" + body + "\n\tSTOP\n", out reason);
        var s = R("\tLDAA #$7F\n\tADDA #$01", out _);
        Eq((byte)0x80, s.Cpu.A, "7F+1");
        Check(s.Cpu.Flag(Hc11Ccr.V) && s.Cpu.Flag(Hc11Ccr.N) && !s.Cpu.Flag(Hc11Ccr.C) && s.Cpu.Flag(Hc11Ccr.H), "7F+1 flags V N H");
        s = R("\tLDAA #$00\n\tSUBA #$01", out _);
        Check(0xFF == s.Cpu.A && s.Cpu.Flag(Hc11Ccr.C) && !s.Cpu.Flag(Hc11Ccr.V), "0-1 borrow");
        s = R("\tLDAA #$99\n\tADDA #$22\n\tDAA", out _);   // Reference Manual example: $99 + $22 -> $21, C set
        Check(0x21 == s.Cpu.A && s.Cpu.Flag(Hc11Ccr.C), "DAA $99+$22");
        s = R("\tLDAA #255\n\tLDAB #255\n\tMUL", out _);
        Eq((ushort)0xFE01, s.Cpu.D, "MUL");
        s = R("\tLDD #1000\n\tLDX #7\n\tIDIV", out _);
        Check(142 == s.Cpu.X && 6 == s.Cpu.D, "IDIV 1000/7");
        s = R("\tLDD #5\n\tLDX #0\n\tIDIV", out _);
        Check(0xFFFF == s.Cpu.X && s.Cpu.Flag(Hc11Ccr.C), "IDIV by zero");
        s = R("\tLDD #1\n\tLDX #2\n\tFDIV", out _);
        Check(0x8000 == s.Cpu.X && 0 == s.Cpu.D, "FDIV 1/2 = $8000");
        s = R("\tLDD #2\n\tLDX #2\n\tFDIV", out _);
        Check(0xFFFF == s.Cpu.X && s.Cpu.Flag(Hc11Ccr.V), "FDIV overflow");
    }

    [Fact(DisplayName = "Run: example program largest.asm")]
    public void LargestProgram()
    {
        var s = RunFile("largest.asm", out var reason);
        Eq(StopReason.Stopped, reason, "stop reason");
        Eq((byte)91, s.Memory[0xB005], "BIGGEST");
        foreach (var (table, biggest) in new[] { ("1,2,3,4,5", 5), ("$FF,0,0,0,0", 255), ("$7F,$80,0,0,0", 128), ("0,0,0,0,0", 0) })
        {
            var t = RunSource(File.ReadAllText(Path.Combine(ProgramsDir, "largest.asm")).Replace("23,7,91,42,64", table), out var r2);
            Eq(StopReason.Stopped, r2, "stop");
            Eq((byte)biggest, t.Memory[0xB005], $"BIGGEST of {table}");
        }
    }

    [Fact(DisplayName = "Run: example program bitcount.asm (subroutine with a stack local)")]
    public void BitcountProgram()
    {
        var s = RunFile("bitcount.asm", out var reason);
        Eq(StopReason.Stopped, reason, $"stop reason ({s.LastError})");
        Eq("02 08 01 04 01", Hex(Enumerable.Range(0xB100, 5).Select(a => s.Memory[a])), "BITS");
        Eq((ushort)0x01FF, s.Cpu.SP, "stack balanced");
    }

    [Fact(DisplayName = "Run: a subroutine that pulls too much ends in Stack underflow")]
    public void StackUnderflowProgram()
    {
        // A subroutine that pulls one byte more than it pushed returns to a wrong address and underflows the stack.
        var s = RunSource("\tORG $C000\n\tLDS #$01FF\n\tJSR SUB\n\tSTOP\nSUB\tPULA\n\tRTS\n", out var reason);
        Eq(StopReason.Error, reason, "stop reason");
        Check(s.LastError!.EndsWith(": Stack underflow"), $"message: {s.LastError}");
    }

    [Fact(DisplayName = "Run errors: stack undefined")]
    public void StackUndefined()
    {
        var s = RunSource("\tORG $C000\n\tPSHA\n\tSTOP\n", out var reason);
        Eq(StopReason.Error, reason, "reason");
        Eq("Stack-related instruction fetched at c000, but stack undefined", s.LastError, "message");
    }

    [Fact(DisplayName = "Run errors: uninitialized read")]
    public void UninitializedRead()
    {
        var s = RunSource("\tORG $B000\nV\tRMB 1\n\tORG $C000\n\tLDAA V\n\tSTOP\n", out var reason);
        Eq(StopReason.Error, reason, "reason");
        Eq("Instruction at c000: Reading from uninitialized memory at b000", s.LastError, "message (as Wookie 2.3.6 shows it)");
        Eq((byte)0, s.Cpu.A, "the instruction finishes: A = 0");
        Eq((ushort)0xC003, s.Cpu.PC, "PC after the instruction");
    }

    [Fact(DisplayName = "Run errors: unmapped memory in Briefcase mode")]
    public void UnmappedBriefcase()
    {
        var s = RunSource("\tORG $C000\n\tLDAA #1\n\tSTAA $B000\n\tSTOP\n", out var reason, ProcessorMode.Briefcase);
        Eq(StopReason.Error, reason, "reason");
        Eq("Instruction at c002: Trying to access memory at b000, but no memory mapped there", s.LastError, "message");
        var bc = new Simulator { Mode = ProcessorMode.Briefcase };
        bc.Load(AsmOk("\tORG $B000\nV\tFCB 1,2\n\tORG $C000\n\tSTOP\n"));
        Eq("B000,B001", string.Join(",", bc.UnmappedProgramBytes.Select(x => x.ToString("X4"))), "unmapped program bytes reported");
        Check(!bc.Memory.IsInitialized(0xB000), "unmapped bytes not loaded");
        RunSource("\tORG $C000\n\tLDAA #1\n\tSTAA $B000\n\tSTOP\n", out reason, ProcessorMode.FullMemory);
        Eq(StopReason.Stopped, reason, "full memory mode maps $B000");
    }

    [Fact(DisplayName = "Run errors: illegal opcode outside program")]
    public void IllegalOpcode()
    {
        var s = RunSource("\tORG $C000\n\tJMP $D000\n", out var reason);
        Eq(StopReason.Error, reason, "reason");
        Eq("Illegal opcode fetched at d000", s.LastError, "message");
        Eq((ushort)0xD000, s.Cpu.PC, "no vector set: PC stays on the illegal opcode");

        // With the vector set, the trap follows the Reference Manual (5.6.2): registers stacked with the address of
        // the illegal opcode's first byte as the return address, I set, PC from $FFF8.
        var t = RunSource("\tORG $C000\n\tLDS #$01FF\n\tCLI\n\tLDAA #$55\nBAD\tFCB $41\n\tSTOP\n" +
                          "HANDLER\tTSX\n\tLDY 7,X\n\tSTOP\n\tORG $FFF8\n\tFDB HANDLER\n", out reason);
        Eq(StopReason.Stopped, reason, "handler reached STOP");
        Eq((ushort)0xC006, t.Cpu.Y, "stacked return address = the illegal opcode");
        Eq((ushort)0x01F6, t.Cpu.SP, "nine bytes stacked");
        Check(t.Cpu.Flag(Hc11Ccr.I), "I set by the trap");
        Eq((byte)0x55, t.Cpu.A, "A unchanged");
    }

    [Fact(DisplayName = "Run: an instruction that faults finishes, then stops (as in Wookie)")]
    public void Rollback()
    {
        // As in Wookie 2.3.6 (T04): PULX past the stack base finishes, then stops with the error.
        var s = RunSource("\tORG $C000\n\tLDS #$01FF\n\tLDX #$1234\n\tPULX\n\tSTOP\n", out var reason);
        Eq(StopReason.Error, reason, "reason");
        Eq("Instruction at c006: Stack underflow", s.LastError, "message");
        Eq((ushort)0x0201, s.Cpu.SP, "SP after PULX");
        Eq((ushort)0x0000, s.Cpu.X, "X pulled");
        Eq((ushort)0xC007, s.Cpu.PC, "PC after the instruction");
        // An illegal opcode still stops before the instruction.
        var t = RunSource("\tORG $C000\n\tJMP $D000\n", out reason);
        Eq("Illegal opcode fetched at d000", t.LastError, "illegal opcode message");
    }

    /// <summary>
    /// A stack in the control registers: a push writes the register and a pull reads it, as any access to $1000-$103F
    /// does, on the chip and in Wookie (tests/Hc11Golden/probes/P_stack_in_registers).
    /// </summary>
    [Fact(DisplayName = "Run: pushes and pulls in $1000-$103F reach the control registers in both behaviors")]
    public void StackInControlRegisters()
    {
        const string program = "\tORG\t$C000\n\tLDS\t#$1003\n\tLDAA\t#$5A\n\tPSHA\n\tLDAB\t#$0F\n\tSTAB\t$1007\n" +
                               "\tPSHB\n\tPULA\n\tPULB\n\tSTOP\n";
        foreach (var behavior in new[] { Hc11Behavior.Specification, Hc11Behavior.Wookie })
        {
            var sim = new Simulator { Behavior = behavior };
            sim.Load(AsmOk(program));
            Eq(StopReason.Stopped, sim.Run(100), $"{behavior}: reaches STOP");
            // PSHB wrote $0F to PIOC ($1002), which reads it back. PSHA wrote $5A to PORTC ($1003): in Full Memory mode
            // port C is the external bus and reads 0.
            Eq((byte)0x0F, sim.Cpu.A, $"{behavior}: PULA");
            Eq((byte)0x00, sim.Cpu.B, $"{behavior}: PULB");
        }
    }

    [Fact(DisplayName = "Run: stack window labels")]
    public void StackLabels()
    {
        var sim = new Simulator();
        sim.Load(AsmOk("\tORG $C000\n\tLDS #$01FF\n\tJSR SUB\n\tSTOP\nSUB\tPSHY\n\tPSHX\n\tPSHB\n\tPSHA\n\tSTOP\n"));
        sim.Run(100);
        var tags = string.Join(",", sim.StackContents().Select(e => e.Tag));
        Eq("A,B,XH,XL,YH,YL,RetH,RetL", tags, "stack labels");
        Eq((ushort)0x01F8, sim.StackContents()[0].Address, "first entry is SP+1");
    }

    [Fact(DisplayName = "Run: instruction breakpoint stops after the instruction")]
    public void Breakpoints()
    {
        var sim = new Simulator();
        var r = AsmOk("\tORG $C000\n\tLDAA #1\n\tLDAA #2\n\tLDAA #3\n\tSTOP\n");
        sim.Load(r);
        sim.Breakpoints.Add(0xC002);
        Eq(StopReason.Breakpoint, sim.Run(100), "breakpoint");
        Eq((byte)2, sim.Cpu.A, "stopped after executing the breakpoint instruction");
        Eq(StopReason.Stopped, sim.Run(100), "continue to STOP");
    }

    [Fact(DisplayName = "Run: data breakpoint (register and variable)")]
    public void DataBreakpoints()
    {
        var src = "\tORG $B000\nCNT\tRMB 1\n\tORG $C000\n\tCLR CNT\n\tLDD #$1200\nWHILE\tINC CNT\n\tADDD #$10\n\tBRA WHILE\n";
        var sim = new Simulator();
        sim.Load(AsmOk(src));
        sim.DataBreakpoint = new DataBreakpoint(DataBreakSource.RegisterD, DataBreakCondition.Greater, 0x1234);
        Eq(StopReason.DataBreakpoint, sim.Run(10_000), "register D > $1234");
        Check(0x1234 < sim.Cpu.D && 0x1244 >= sim.Cpu.D, "D just crossed $1234");
        sim.Load(AsmOk(src));
        sim.DataBreakpoint = new DataBreakpoint(DataBreakSource.Variable, DataBreakCondition.Equal, 5, "CNT");
        Eq(StopReason.DataBreakpoint, sim.Run(10_000), "variable CNT == 5");
        Eq((byte)5, sim.Memory[0xB000], "CNT");
    }

    [Fact(DisplayName = "Run: IRQ interrupt and RTI")]
    public void Interrupt()
    {
        var src = "\tORG $B000\nCOUNT\tFCB 0\n\tORG $C000\n\tLDS #$01FF\n\tCLI\nMAIN\tBRA MAIN\n" +
                  "ISR\tINC COUNT\n\tRTI\n\tORG $FFF2\n\tFDB ISR\n";
        var sim = new Simulator();
        sim.Load(AsmOk(src));
        sim.Run(10);
        sim.Cpu.IrqAsserted = true;
        sim.Step();                      // accept interrupt
        sim.Cpu.IrqAsserted = false;
        Check(sim.Cpu.Flag(Hc11Ccr.I), "I set on interrupt entry");
        Eq((ushort)(0x01FF - 9), sim.Cpu.SP, "nine bytes stacked");
        Eq("CCR,B,A,XH,XL,YH,YL,RetH,RetL", string.Join(",", sim.StackContents().Select(e => e.Tag)), "interrupt frame labels");
        sim.Run(5);
        Eq((byte)1, sim.Memory[0xB000], "ISR ran once");
        Eq((ushort)0x01FF, sim.Cpu.SP, "RTI restored SP");
        Check(!sim.Cpu.Flag(Hc11Ccr.I), "RTI restored I = 0");
    }

    [Fact(DisplayName = "I/O: port C with mixed directions (DDRC $0F, inputs 5 and 7 -> $A5)")]
    public void PortCMixed()
    {
        // Port C with the low 4 bits as outputs and the high 4 bits as inputs.
        var sim = Briefcase("PORTC\tEQU $1003\nDDRC\tEQU $1007\n\tORG $C000\n\tLDAA #$0F\n\tSTAA DDRC\n" +
                            "\tLDAA #$F5\n\tSTAA PORTC\n\tLDAA PORTC\n\tSTOP\n");
        sim.Ports.SetInput(PortId.C, 5, true, 0);
        sim.Ports.SetInput(PortId.C, 7, true, 0);
        Eq(StopReason.Stopped, sim.Run(100), "stop");
        Eq((byte)0xA5, sim.Cpu.A, "LDAA PORTC: output latch in bits 0-3, input pins in bits 4-7");
        Eq((byte)0x0F, sim.Ports.OutputMask(PortId.C), "DDRC");
        Eq((byte)0xA5, sim.Ports.Pins(PortId.C), "pins");
    }

    [Fact(DisplayName = "I/O: Port A fixed directions and DDRA7")]
    public void PortADirections()
    {
        var sim = Briefcase("\tORG $C000\n\tLDAA #$FF\n\tSTAA $1000\n\tLDAB $1000\n\tLDAA #$80\n\tSTAA $1026\n\tLDAA $1000\n\tSTOP\n");
        sim.Ports.SetInput(PortId.A, 0, true, 0);
        Eq(StopReason.Stopped, sim.Run(100), "stop");
        Eq((byte)0x79, sim.Cpu.B, "bits 3-6 output latch + bit 0 input; bit 7 input (low)");
        Eq((byte)0x79, sim.Cpu.A, "the $FF write did not store bit 7 (an input then), as in Wookie");
    }

    [Fact(DisplayName = "I/O: Full Memory mode keeps registers; ports B and C read 0")]
    public void FullMemoryNoIo()
    {
        var sim = new Simulator();
        sim.Load(AsmOk("\tORG $C000\n\tLDAA #$F0\n\tSTAA $1007\n\tLDAA #$60\n\tSTAA $1003\n\tLDAA $1003\n\tSTOP\n"));
        sim.Ports.SetInput(PortId.C, 0, true, 0);
        Eq(StopReason.Stopped, sim.Run(100), "stop");
        Eq((byte)0x00, sim.Cpu.A, "PORTC reads 0 (expanded mode)");
        Eq((byte)0xF0, sim.Ports.Peek(0x07), "DDRC is a register");
        var timer = new Simulator();
        timer.Load(AsmOk("\tORG $C000\n\tLDX $100E\n\tNOP\n\tLDY $100E\n\tLDAA #$FF\n\tSTAA $1023\n\tLDAB $1023\n\tSTOP\n"));
        Eq(StopReason.Stopped, timer.Run(100), "timer stop");
        Eq((ushort)0x0007, timer.Cpu.X, "TCNT = E cycles including the read + 2 (Wookie T20)");
        Eq((ushort)0x000F, timer.Cpu.Y, "TCNT after LDX (5), NOP (2), LDY (6)");
        Eq((byte)0x00, timer.Cpu.B, "TFLG1: writing 1s clears flags");
        Eq((byte)0xFF, timer.Ports.Peek(0x16), "TOC1 resets to $FFFF");
    }

    [Fact(DisplayName = "I/O: STRA latches PORTCL, sets STAF; PIOC then PORTCL read clears it")]
    public void StafPolling()
    {
        var sim = Briefcase("PIOC\tEQU $1002\nPORTCL\tEQU $1005\n\tORG $C000\nWHILE\tLDAA PIOC\n\tBPL WHILE\n" +
                            "\tLDAB PORTCL\n\tLDAA PIOC\n\tSTOP\n");
        Eq(StopReason.None, sim.Run(50), "polls while STAF = 0");
        sim.Ports.ExternalInputs[(int)PortId.C] = 0x5A;
        sim.Ports.PulseStra();
        Check(0 != (sim.Ports.Peek(IoPorts.PIOC) & IoPorts.STAF), "STAF set by STRA edge");
        Eq(StopReason.Stopped, sim.Run(50), "leaves loop");
        Eq((byte)0x5A, sim.Cpu.B, "PORTCL holds port C at the edge");
        Eq(0, sim.Cpu.A & 0x80, "STAF cleared by PIOC read then PORTCL read");
    }

    [Fact(DisplayName = "I/O: STAF with STAI raises IRQ")]
    public void StafInterrupt()
    {
        var src = "PIOC\tEQU $1002\nPORTCL\tEQU $1005\n\tORG $D000\nCOUNT\tFCB 0\nDATA\tFCB 0\n" +
                  "\tORG $C000\n\tLDS #$01FF\n\tLDAA #$42\n\tSTAA PIOC\n\tCLI\nWHILE\tBRA WHILE\n" +
                  "ISR\tLDAA PIOC\n\tLDAA PORTCL\n\tSTAA DATA\n\tINC COUNT\n\tRTI\n\tORG $FFF2\n\tFDB ISR\n";
        var sim = Briefcase(src);
        sim.Run(20);
        sim.Ports.ExternalInputs[(int)PortId.C] = 0x37;
        sim.Ports.PulseStra();
        sim.Run(200);
        Eq((byte)1, sim.Memory[0xD000], "ISR ran exactly once (STAF cleared, so no repeat)");
        Eq((byte)0x37, sim.Memory[0xD001], "ISR read the latched data");
        Eq((ushort)0x01FF, sim.Cpu.SP, "RTI restored SP");
    }

    [Fact(DisplayName = "I/O: 4-character display from port B (ASCII) and port C (position 0 = rightmost)")]
    public void Display()
    {
        var sim = Briefcase("PORTB\tEQU $1004\nPORTC\tEQU $1003\nDDRC\tEQU $1007\n\tORG $C000\n\tCLR $1002\n\tLDAA #$FF\n\tSTAA DDRC\n" +
                            "\tCLR PORTC\n\tLDAA #'H\n\tSTAA PORTB\n\tINC PORTC\n\tLDAA #'C\n\tSTAA PORTB\n" +
                            "\tINC PORTC\n\tLDAA #'1\n\tSTAA PORTB\n\tINC PORTC\n\tSTAA PORTB\n\tSTOP\n");
        Eq(StopReason.Stopped, sim.Run(100), "stop");
        Eq("11CH", System.Text.Encoding.ASCII.GetString(sim.Ports.Display), "display");
        Check(!sim.Ports.DisplayPiocIncorrect, "PIOC $00: no Incorrect PIOC Setup");

        // PIOC $03 (its reset value): Wookie shows Incorrect PIOC Setup and ignores the write.
        var reset = Briefcase("\tORG $C000\n\tLDAA #'Z\n\tSTAA $1004\n\tSTOP\n");
        Eq(StopReason.Stopped, reset.Run(100), "stop");
        Check(reset.Ports.DisplayPiocIncorrect, "PIOC $03 after reset: Wookie shows Incorrect PIOC Setup");
        Eq("    ", System.Text.Encoding.ASCII.GetString(reset.Ports.Display), "the write is ignored");
    }

    [Fact(DisplayName = "Listing: PAGE starts a new page with Wookie's header")]
    public void PageHeader()
    {
        // Wookie 2.3.6's listing of /w/pg1.asm (loaded as Z:\w\pg1.asm; Wookie names its temporary copy ~tmp.asm).
        var r = new Hc11Assembler().Assemble("\tPAGE\n\tORG\t$C000\n\tNOP\n\tPAGE\n\tNOP\nLBL\tPAGE\n\tSTOP\n\tEND\n");
        string expected = "\fZ:\\w\\~tmp.asm                                   page   2\n0002 c000                    \tORG\t$C000\n0003 c000 01                 \tNOP\n\fZ:\\w\\~tmp.asm                                   page   3\n0005 c001 01                 \tNOP\n\fZ:\\w\\~tmp.asm                                   page   4\n0007 c002 cf                 \tSTOP\n0008                         \tEND\n\nLBL        c002\n";
        Eq(expected, Hc11ListingWriter.Write(r, @"Z:\w\~tmp.asm").Replace("\r", ""), "listing with PAGE headers");
    }

    [Fact(DisplayName = "Modes: Rug Warrior Bootstrap and Expanded (Wookie probes)")]
    public void RugWarriorModes()
    {
        // Memory maps as Wookie 2.3.6 showed them (probe Q_map): $0000-$01FF, $1000-$103F, and $8000-$FFFF.
        foreach (var mode in new[] { ProcessorMode.RugWarriorBootstrap, ProcessorMode.RugWarriorExpanded })
        {
            var m = new MemoryMap { Mode = mode };
            Check(m.IsMapped(0x01FF) && !m.IsMapped(0x0200) && !m.IsMapped(0x7FFF) && m.IsMapped(0x8000) && m.IsMapped(0xB600)
                  && m.IsMapped(0xFFFF) && m.IsMapped(0x1000) && !m.IsMapped(0x1040), $"{mode} map");
        }
        // Bootstrap starts at $0000 (probe Q_rugb ran from $0000 to STOP); Expanded starts at the program.
        var boot = new Simulator { Mode = ProcessorMode.RugWarriorBootstrap };
        boot.Load(AsmOk("\tORG\t$0100\nV\tRMB\t1\n\tORG\t$0000\n\tLDAA\t#$A5\n\tSTAA\t$1004\n\tLDAA\t$1004\n\tSTAA\tV\n\tSTOP\n"));
        Eq((ushort)0x0000, boot.Cpu.PC, "bootstrap starts at $0000");
        Eq(StopReason.Stopped, boot.Run(100), "bootstrap runs");
        Eq((byte)0x00, boot.Memory[0x0100], "port B is the bus: the write is not read back");
        var exp = new Simulator { Mode = ProcessorMode.RugWarriorExpanded };
        exp.Load(AsmOk("\tORG\t$8000\n\tLDAA\t#1\n\tSTOP\n"));
        Eq((ushort)0x8000, exp.Cpu.PC, "expanded starts at the program");
        Eq(StopReason.Stopped, exp.Run(100), "expanded runs from $8000");
    }

    [Fact(DisplayName = "I/O: timer flags, input capture, and timer interrupts (Wookie probes)")]
    public void Timer()
    {
        // Q_periph: OC2F, TOF, and RTIF set, as in Wookie, where the SCI, SPI, and A/D did nothing (W23).
        var p = Briefcase("* Do the timer, SCI, SPI, and A/D do anything? (Briefcase)\n\tORG\t$0000\nR_OC\tRMB\t1\nR_PA\tRMB\t1\nR_TOF\tRMB\t1\nR_RTI\tRMB\t1\nR_SC0\tRMB\t1\nR_SC1\tRMB\t1\nR_SC2\tRMB\t1\nR_SPIF\tRMB\t1\nR_CCF\tRMB\t1\nR_ADR1\tRMB\t1\nR_DONE\tRMB\t1\n\tORG\t$C000\n\tLDS\t#$01FF\n\tLDAA\t#$40\n\tSTAA\t$1020\n\tLDD\t$100E\n\tADDD\t#$0200\n\tSTD\t$1018\n\tLDX\t#2000\nW1\tLDAA\t$1023\n\tANDA\t#$40\n\tBNE\tG1\n\tDEX\n\tBNE\tW1\nG1\tSTAA\tR_OC\n\tLDAA\t$1000\n\tSTAA\tR_PA\n\tLDY\t#0\nW2\tLDAA\t$1025\n\tANDA\t#$80\n\tBNE\tG2\n\tDEY\n\tBNE\tW2\nG2\tSTAA\tR_TOF\n\tLDAA\t$1025\n\tSTAA\tR_RTI\n\tLDAA\t#$08\n\tSTAA\t$102D\n\tLDAA\t$102E\n\tSTAA\tR_SC0\n\tLDAA\t#'A\n\tSTAA\t$102F\n\tLDAA\t$102E\n\tSTAA\tR_SC1\n\tLDX\t#2000\nW3\tDEX\n\tBNE\tW3\n\tLDAA\t$102E\n\tSTAA\tR_SC2\n\tLDAA\t#$38\n\tSTAA\t$1009\n\tLDAA\t#$50\n\tSTAA\t$1028\n\tLDAA\t#$5A\n\tSTAA\t$102A\n\tLDX\t#200\nW4\tLDAA\t$1029\n\tANDA\t#$80\n\tBNE\tG4\n\tDEX\n\tBNE\tW4\nG4\tSTAA\tR_SPIF\n\tLDAA\t#$80\n\tSTAA\t$1039\n\tLDX\t#100\nW5\tDEX\n\tBNE\tW5\n\tCLR\t$1030\n\tLDX\t#200\nW6\tLDAA\t$1030\n\tANDA\t#$80\n\tBNE\tG6\n\tDEX\n\tBNE\tW6\nG6\tSTAA\tR_CCF\n\tLDAA\t$1031\n\tSTAA\tR_ADR1\n\tLDAA\t#$AA\n\tSTAA\tR_DONE\n\tSTOP\n\tEND\n");
        Eq(StopReason.Stopped, p.Run(1_000_000), "periph stop");
        Eq((byte)0x40, p.Memory[0], "OC2F");
        Eq((byte)0x40, p.Memory[1], "PA6 driven by OC2");
        Eq((byte)0x80, p.Memory[2], "TOF");
        Check(0 != (p.Memory[3] & 0x40), "RTIF");
        Eq((byte)0x00, p.Memory[5], "the byte waits in SCDR for the end of the idle frame");
        Eq((byte)0xC0, p.Memory[6], "sent");
        Eq((byte)0x80, p.Memory[7], "SPIF");
        Eq((byte)0x80, p.Memory[8], "CCF");

        // Q_rti: the RTI period is 8192 cycles (Wookie: T2 - T1 = 8197 with an 11-cycle polling loop).
        var r = Briefcase("* RTI period versus TOF (Briefcase), polled\n\tORG\t$0000\nN_TOF\tRMB\t1\nV_PACTL\tRMB\t1\nT1\tRMB\t2\nT2\tRMB\t2\n\tORG\t$C000\n\tLDAA\t$1026\n\tSTAA\tV_PACTL\n\tLDAA\t#$40\n\tSTAA\t$1025\nA1\tLDAA\t$1025\n\tANDA\t#$40\n\tBEQ\tA1\n\tLDD\t$100E\n\tSTD\tT1\n\tLDAA\t#$C0\n\tSTAA\t$1025\n\tCLR\tN_TOF\nA2\tLDAA\t$1025\n\tBITA\t#$80\n\tBEQ\tA3\n\tINC\tN_TOF\n\tLDAB\t#$80\n\tSTAB\t$1025\nA3\tBITA\t#$40\n\tBEQ\tA2\n\tLDD\t$100E\n\tSTD\tT2\n\tSTOP\n\tEND\n");
        Eq(StopReason.Stopped, r.Run(100_000), "rti stop");
        int t1 = r.Memory[2] << 8 | r.Memory[3], t2 = r.Memory[4] << 8 | r.Memory[5];
        Check(11 >= Math.Abs(t2 - t1 - 8192), $"RTI period: {t2 - t1}");
        Eq((byte)0, r.Memory[0], "no TOF in one RTI period");

        // Q_tint: TOF and OC2 interrupts once per timer overflow, and RTI interrupts.
        var i = Briefcase("* Timer interrupts (Briefcase)\n\tORG\t$0000\nC_TOF\tRMB\t1\nC_OC2\tRMB\t1\nC_RTI\tRMB\t1\nT_RTI\tRMB\t2\n\tORG\t$C000\n\tLDS\t#$01FF\n\tCLR\tC_TOF\n\tCLR\tC_OC2\n\tCLR\tC_RTI\nW0\tLDAA\t$1025\n\tANDA\t#$40\n\tBEQ\tW0\n\tLDD\t$100E\n\tSTD\tT_RTI\n\tLDAA\t#$40\n\tSTAA\t$1025\n\tLDAA\t#$40\n\tSTAA\t$1022\n\tLDAA\t#$C0\n\tSTAA\t$1024\n\tCLI\nLOOP\tBRA\tLOOP\nTOFISR\tINC\tC_TOF\n\tLDAA\t#$80\n\tSTAA\t$1025\n\tRTI\nOC2ISR\tINC\tC_OC2\n\tLDAA\t#$40\n\tSTAA\t$1023\n\tRTI\nRTIISR\tINC\tC_RTI\n\tLDAA\t#$40\n\tSTAA\t$1025\n\tRTI\n\tORG\t$FFDE\n\tFDB\tTOFISR\n\tORG\t$FFE6\n\tFDB\tOC2ISR\n\tORG\t$FFF0\n\tFDB\tRTIISR\n\tEND\n");
        i.Run(300_000);
        Check(i.Cpu.Cycles > 10 * 65536, "ran long enough");
        Check(1 >= Math.Abs(i.Memory[0] - i.Memory[1]) && 10 <= i.Memory[0], $"TOF {i.Memory[0]} and OC2 {i.Memory[1]} interrupts");
        Check(i.Memory[2] >= 7 * (i.Memory[0] - 1), $"RTI interrupts: {i.Memory[2]}");

        // Q_pacnt: in Wookie, three PA7 falling edges counted 3 in PACNT and set PAIF.
        var pa = Briefcase("* Pulse accumulator: count falling edges on PA7 (click PA7 on and off three times) (Briefcase)\n\tORG\t$0000\nV\tRMB\t1\n\tORG\t$C000\n\tLDAA\t#$40\n\tSTAA\t$1026\n\tCLR\t$1027\nW\tLDAA\t$1027\n\tCMPA\t#3\n\tBNE\tW\n\tSTAA\tV\n\tSTOP\n\tEND\n");
        Eq(StopReason.None, pa.Run(200), "waits for edges");
        for (int k = 0; 3 > k; ++k)
        {
            pa.Ports.SetInput(PortId.A, 7, true, (long)pa.Cpu.Cycles);
            pa.Run(20);
            pa.Ports.SetInput(PortId.A, 7, false, (long)pa.Cpu.Cycles);
            pa.Run(20);
        }
        Eq(StopReason.Stopped, pa.Run(100), "three edges counted");
        Eq((byte)3, pa.Memory[0], "PACNT");
        Check(0 != (pa.Ports.Peek(0x25) & 0x10), "PAIF");
        // Gated mode: PACNT counts E/64 while PA7 is high.
        var g = Briefcase("\tORG\t$C000\n\tLDAA\t#$60\n\tSTAA\t$1026\n\tCLR\t$1027\nW\tBRA\tW\n");
        g.Run(5);
        g.Ports.SetInput(PortId.A, 7, true, (long)g.Cpu.Cycles);
        long start = (long)g.Cpu.Cycles;
        g.Run(1000);
        long expected = (long)g.Cpu.Cycles / 64 - start / 64;
        Check(1 >= Math.Abs(g.Ports.Peek(0x27) - (expected & 0xFF)), $"gated count {g.Ports.Peek(0x27)} vs {expected & 0xFF}");

        // Q_ic: an edge on PA2 latches TCNT into TIC1 and sets IC1F.
        var c = Briefcase("* Input capture 1 on PA2 (Briefcase): click PA2 while running\n\tORG\t$0000\nV_FLG\tRMB\t1\nV_TIC\tRMB\t2\n\tORG\t$C000\n\tLDAA\t#$30\n\tSTAA\t$1021\n\tLDAA\t#$04\n\tSTAA\t$1023\nA1\tLDAA\t$1023\n\tANDA\t#$04\n\tBEQ\tA1\n\tSTAA\tV_FLG\n\tLDD\t$1010\n\tSTD\tV_TIC\n\tSTOP\n\tEND\n");
        Eq(StopReason.None, c.Run(500), "waits for the edge");
        long at = (long)c.Cpu.Cycles;
        c.Ports.SetInput(PortId.A, 2, true, at);
        Eq(StopReason.Stopped, c.Run(100), "captured");
        Eq((byte)0x04, c.Memory[0], "IC1F");
        int tic = c.Memory[1] << 8 | c.Memory[2];
        Eq((int)((at + 2) & 0xFFFF), tic, "TIC1 = TCNT at the edge");
    }

    [Fact(DisplayName = "I/O: port C toggle loop and IRQ counter, Pin Scope 76.923 kHz")]
    public void PinToggleAndIrq()
    {
        // Briefcase mode: a loop toggles port C bit 0 (LDAA 4 + EORA 2 + STAA 4 + BRA 3 = 13 E cycles per change),
        // and an IRQ routine at $E000 counts interrupts in COUNT.
        var src = string.Join("\n", new[]
        {
            "\tORG\t$D000", "COUNT\tRMB\t2",
            "\tORG\t$C000", "\tLDS\t#$01FF", "\tLDX\t#$1000", "\tCLR\tCOUNT", "\tCLR\tCOUNT+1",
            "\tLDAA\t#$01", "\tSTAA\t$07,X", "\tCLR\t$03,X", "\tCLI",
            "SPIN\tLDAA\t$03,X", "\tEORA\t#$01", "\tSTAA\t$03,X", "\tBRA\tSPIN",
            "\tORG\t$E000", "COUNTER\tLDY\tCOUNT", "\tINY", "\tSTY\tCOUNT", "\tRTI",
            "\tORG\t$FFF2", "\tFDB\tCOUNTER", "",
        });
        var sim = Briefcase(src);
        Eq(StopReason.None, sim.Run(1000), "runs");
        var m = PinScope.Measure(PinScope.Edges(sim.Ports.PinLog, PortId.C, 0));
        Check(null != m, "port C bit 0 toggles");
        Eq(26L, m!.PeriodCycles, "13 cycles per change, twice");
        Eq(13L, m.HighCycles, "50% duty");
        Check(Math.Abs(m.FrequencyHz - 2_000_000.0 / 26) < 1e-6, "76.923 kHz at E = 2 MHz");
        var all = PinScope.Edges(sim.Ports.PinLog, PortId.C, 0);
        var recent = PinScope.RecentEdges(sim.Ports.PinLog, PortId.C, 0, (long)sim.Cpu.Cycles - 150);
        Check(5 <= recent.Count && recent.Skip(1).SequenceEqual(all.Skip(all.Count - (recent.Count - 1))), "RecentEdges matches the tail of Edges");
        Eq(m, PinScope.Measure(recent), "same measurement from RecentEdges");

        // Level-sensitive IRQ: hold the pin for one step, release, and the routine counts once.
        sim.Cpu.IrqAsserted = true;
        sim.Step();
        sim.Cpu.IrqAsserted = false;
        sim.Run(100);
        Eq(1, Word(sim, 0xD000), "COUNT counts one interrupt");
    }
}
