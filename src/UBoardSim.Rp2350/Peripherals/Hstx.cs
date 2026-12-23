// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 12.11 (HSTX); pico-sdk src/rp2350/hardware_regs (hstx_ctrl.h, hstx_fifo.h).

using System.Numerics;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The high-speed serial transmit block: its control registers (HSTX_CTRL at 0x400C0000, <see cref="Control"/>), its
/// FIFO (HSTX_FIFO at 0x50600000, <see cref="Fifo"/>), the command expander, the output shift register, the clock
/// generator, and the bit crossbar onto GPIO 12 to 19 (function 0). The FIFO holds 8 words; a write to a full FIFO is
/// dropped and sets STAT.WOF (write one to clear). DREQ_HSTX is asserted while the FIFO is not full.
/// <para>
/// Each cycle of clk_hstx the shift register rotates right by SHIFT, and after N_SHIFTS cycles it takes the next word, from
/// the FIFO or the expander. What follows was measured on a Pico 2 W's pins (tools/measurements/rp2350_hstx). With no
/// word to take, the register keeps the value its last rotation left, the crossbar still shows SEL_P's bit and then SEL_N's,
/// and the generated clock stays at its phase. Clearing EN clears the register, the clock's phase, the expander's
/// word, and the TMDS balances, but not the FIFO or the command: after an endless RAW_REPEAT, the first word that follows
/// EN is that command's data again. (That a command with words left goes on the same way is taken from this.)
/// </para>
/// <para>
/// The expander takes one FIFO word a cycle, commands included, so with N_SHIFTS 1 each command leaves the output one cycle
/// without data, and each NOP one more; a command's upper half and a NOP's count are ignored. RAW_REPEAT and TMDS_REPEAT rotate
/// their word and return to it after RAW_N_SHIFTS or ENC_N_SHIFTS words, where the data sheet has them ignore those fields. The reserved
/// opcodes measured (4, 5, and 14) pass their data on unencoded with the ENC shifts; the others are taken to do the
/// same. The three TMDS balances last from one TMDS command to the next, through NOPs, and any other command's data clears
/// them.
/// </para>
/// </summary>
public sealed class Hstx
{
    public const int FifoDepth = 8, FirstPin = 12, Pins = 8;

    /// <summary>The GPIO function that connects HSTX.</summary>
    public const uint Function = 0;
    const uint Enable = 1, ExpandEnable = 2, CoupledMode = 0x10;
    const uint OpcodeRawRepeat = 1, OpcodeTmds = 2, OpcodeTmdsRepeat = 3, OpcodeNone = 15;

    /// <summary>From the cycle that EN is set to the first word's, with that word in the FIFO already.</summary>
    const int StartCycles = 2;

    /// <summary>The cycles of clk_sys by which a PIO output comes later through coupled mode than from its own pin.</summary>
    const int CoupledDelay = 2;
    readonly Queue<uint> fifo = new();
    readonly RegisterBlock registers = new(RegisterTables.HstxCtrl);
    readonly int[] balances = new int[3];
    bool overflow;

    /// <summary>The output shift register, the shifts left before it takes a word (0 while it has none), the generated
    /// clock's phase in half cycles, and the cycles until EN takes effect.</summary>
    uint output;
    int shiftsLeft, clockPhase, startCyclesLeft;

    /// <summary>The expander's command (with <see cref="outputsLeft"/> 0 for an endless one), its shift register with the
    /// word as it came, and the words left before a refill (0 while it is empty).</summary>
    uint opcode, expansion, expansionWord;
    int outputsLeft, consumesLeft;
    bool commandActive;

    uint firstHalf, secondHalf, coupledPins;

    public Hstx()
    {
        Control = new ControlRegisters(this);
        Fifo = new FifoRegisters(this);
        ShowPins(false);
    }

    /// <summary>HSTX_CTRL.</summary>
    public IRpDevice Control { get; }

    /// <summary>HSTX_FIFO.</summary>
    public IRpDevice Fifo { get; }

    /// <summary>Called with each word the output shift register takes.</summary>
    public Action<uint>? WordShifted { get; set; }

    /// <summary>The 8 outputs in the first and the second half of the present cycle of clk_hstx, GPIO 12's in bit 0.</summary>
    public (uint First, uint Second) Outputs => (firstHalf, secondHalf);

    /// <summary>The PIO block that coupled mode connects, or null with it off.</summary>
    public int? CoupledPio => 0 != (registers[0x00] & CoupledMode) ? (int)(registers[0x00] >> 5 & 3) : null;

    bool Enabled => 0 != (registers[0x00] & Enable);

    int ClockHalves => 2 * (int)(0 == registers[0x00] >> 28 ? 16 : registers[0x00] >> 28);

    static int CountOf32(uint field) => 0 == (field & 0x1F) ? 32 : (int)(field & 0x1F);

    /// <summary>DREQ_HSTX.</summary>
    public bool DreqReady => FifoDepth > fifo.Count;

    /// <summary>Whether words are on their way to the pins.</summary>
    public bool Busy => Enabled && (0 < shiftsLeft || 0 < fifo.Count || 0 < consumesLeft);

    /// <summary>Whether the outputs can change from one cycle of clk_hstx to the next.</summary>
    public bool Moving => Busy || firstHalf != secondHalf;

    public void Reset()
    {
        registers.Reset();
        fifo.Clear();
        overflow = false;
        coupledPins = opcode = 0;
        outputsLeft = 0;
        commandActive = false;
        coupledPipeline.Clear();
        Halt();
    }

    /// <summary>The state while EN is clear.</summary>
    void Halt()
    {
        output = 0;
        shiftsLeft = consumesLeft = 0;
        clockPhase = (int)(registers[0x00] >> 24 & 0xF);
        startCyclesLeft = StartCycles;
        Array.Clear(balances);
        ShowPins(false);
    }

    /// <summary>Runs <paramref name="cycles"/> cycles of clk_hstx, calling <paramref name="shown"/> after each with its
    /// number once <see cref="Outputs"/> has changed.</summary>
    public void Tick(ulong cycles, Action<ulong>? shown = null)
    {
        if (!Enabled) return;
        for (ulong cycle = 0; cycles > cycle; ++cycle)
        {
            if (0 < startCyclesLeft)
            {
                --startCyclesLeft;
                continue;
            }
            if (!Busy) return;
            uint before = output;
            bool shifted = 0 < shiftsLeft;
            if (shifted)
            {
                output = BitOperations.RotateRight(output, (int)(registers[0x00] >> 8 & 0x1F));
                clockPhase = (clockPhase + 2) % ClockHalves;
                --shiftsLeft;
            }
            if (0 != (registers[0x00] & ExpandEnable)) Expand();
            else if (0 == shiftsLeft && fifo.TryDequeue(out uint word)) Load(word);
            ShowPins(0 < shiftsLeft);
            shown?.Invoke(cycle);
        }
    }

    void Load(uint word)
    {
        output = word;
        shiftsLeft = CountOf32(registers[0x00] >> 16);
        WordShifted?.Invoke(word);
    }

    /// <summary>One cycle of the command expander: it gives the shift register a word if that is due, and takes at most one
    /// word from the FIFO.</summary>
    void Expand()
    {
        if (0 < consumesLeft && 0 == shiftsLeft)
        {
            uint shifts = registers[0x24] >> (2 > opcode ? 0 : 16);
            bool tmds = opcode is OpcodeTmds or OpcodeTmdsRepeat;
            Load(tmds ? EncodeTmds(expansion) : expansion);
            if (!tmds) Array.Clear(balances);
            expansion = BitOperations.RotateRight(expansion, (int)(shifts & 0x1F));
            --consumesLeft;
            if (0 != outputsLeft && 0 == --outputsLeft)
            {
                commandActive = false;
                consumesLeft = 0;
            }
            else if (0 == consumesLeft && opcode is OpcodeRawRepeat or OpcodeTmdsRepeat) Fill(expansionWord);
        }
        if (0 < consumesLeft || 0 == fifo.Count) return;
        uint word = fifo.Dequeue();
        if (commandActive)
        {
            Fill(word);
            return;
        }
        opcode = word >> 12 & 0xF;
        outputsLeft = (int)(word & 0xFFF);
        commandActive = OpcodeNone != opcode;
    }

    void Fill(uint word)
    {
        expansion = expansionWord = word;
        consumesLeft = CountOf32(registers[0x24] >> (2 > opcode ? 8 : 24));
    }

    uint EncodeTmds(uint color)
    {
        const int laneFields = 8, rotationBits = 5, symbolBits = 10;
        uint word = 0;
        for (int lane = 0; balances.Length > lane; ++lane)
        {
            uint fields = registers[0x28] >> (laneFields * lane);
            int bits = 1 + (int)(fields >> rotationBits & 7);
            uint data = BitOperations.RotateRight(color, (int)(fields & 0x1F)) & 0xFFu & 0xFFu << (8 - bits);
            (uint symbol, balances[lane]) = Tmds.Encode((byte)data, balances[lane]);
            word |= symbol << (symbolBits * lane);
        }
        return word;
    }

    /// <summary>Works out the outputs of the cycle that begins. The generated clock is low in the first half of its period,
    /// and moves on in the middle of a cycle only while the shift register <paramref name="shifting"/>.</summary>
    void ShowPins(bool shifting)
    {
        const uint clockBit = 1u << 17, invertBit = 1u << 16, coupledMask = 0xFF00_0000;
        int halves = ClockHalves, secondPhase = shifting ? (clockPhase + 1) % halves : clockPhase;
        uint source = 0 != (registers[0x00] & CoupledMode) ? output & ~coupledMask | coupledPins << 24 : output;
        firstHalf = secondHalf = 0;
        for (int pin = 0; Pins > pin; ++pin)
        {
            uint bit = registers[(uint)(4 + 4 * pin)], invert = 0 != (bit & invertBit) ? 1u : 0;
            bool clock = 0 != (bit & clockBit);
            uint first = clock ? (halves / 2 <= clockPhase ? 1u : 0) : source >> (int)(bit & 0x1F) & 1;
            uint second = clock ? (halves / 2 <= secondPhase ? 1u : 0) : source >> (int)(bit >> 8 & 0x1F) & 1;
            firstHalf |= (first ^ invert) << pin;
            secondHalf |= (second ^ invert) << pin;
        }
    }

    readonly Queue<uint> coupledPipeline = new();

    /// <summary>One cycle of clk_sys in coupled mode, whose PIO block puts <paramref name="pioPins"/> on outputs 12 to 19.
    /// </summary>
    public void Couple(uint pioPins)
    {
        coupledPipeline.Enqueue(pioPins);
        if (CoupledDelay >= coupledPipeline.Count) return;
        coupledPins = coupledPipeline.Dequeue();
        ShowPins(0 < shiftsLeft);
    }

    sealed class ControlRegisters(Hstx hstx) : IRpDevice
    {
        public uint Read(uint offset) => hstx.registers.Read(offset);

        public void Write(uint offset, uint value)
        {
            hstx.registers.Write(offset, value);
            if (!hstx.Enabled) hstx.Halt();
            else if (0x00 == offset && StartCycles == hstx.startCyclesLeft) hstx.Halt();
            else hstx.ShowPins(0 < hstx.shiftsLeft);
        }
    }

    sealed class FifoRegisters(Hstx hstx) : IRpDevice
    {
        // STAT: LEVEL (bits 0 to 7), FULL (8), EMPTY (9), WOF (10).
        public uint Read(uint offset) => 0x00 == offset
            ? (uint)hstx.fifo.Count | (FifoDepth == hstx.fifo.Count ? 1u << 8 : 0) | (0 == hstx.fifo.Count ? 1u << 9 : 0)
                | (hstx.overflow ? 1u << 10 : 0)
            : 0;

        public void Write(uint offset, uint value)
        {
            if (0x00 == offset)
            {
                if (0 != (value & (1u << 10))) hstx.overflow = false;
                return;
            }
            if (0x04 != offset) return;
            if (FifoDepth == hstx.fifo.Count) hstx.overflow = true;
            else hstx.fifo.Enqueue(value);
        }
    }
}
