// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel

using UBoardSim.Core.Peripherals;
using UBoardSim.Avr;

namespace UBoardSim.Tests;

/// <summary>
/// SREG results where avr8js differs from the AVR Instruction Set Manual (Atmel document 0856), section "Status
/// Register (SREG) and Boolean Formula" of each instruction. uBoardSim follows the manual. docs/reference/avr.md lists each
/// difference.
/// </summary>
public class ManualFlagTests
{
    private const int SREG = 0x5F;
    private const int SREG_C = 0x01, SREG_Z = 0x02, SREG_N = 0x04, SREG_V = 0x08, SREG_S = 0x10, SREG_H = 0x20;

    private readonly AvrCpu cpu = new(new ushort[0x4000], new AvrDataSpace(0x800));

    /// <summary>Assembles and runs one instruction after <paramref name="setup"/>, and returns SREG.</summary>
    private byte Run(string instruction, Action<AvrDataView> setup)
    {
        var result = TestAssembler.Assemble(instruction);
        Assert.Empty(result.Errors);
        cpu.LoadProgramBytes(result.Bytes);
        setup(cpu.Data);
        AvrInstruction.Execute(cpu);
        return cpu.SREG;
    }

    // H: the manual computes the half carry from bit 3 (Rd3, Rr3, R3). avr8js used bit 0.

    [Fact(DisplayName = "manual flags: ADD sets H on a carry out of bit 3 (0x08 + 0x08)")]
    public void AddHalfCarry() =>
        Assert.Equal(SREG_H, Run("ADD r16, r17", d => { d[16] = 0x08; d[17] = 0x08; }));

    [Fact(DisplayName = "manual flags: ADD leaves H clear with a carry out of bit 0 only (0x01 + 0x01)")]
    public void AddNoHalfCarry() =>
        Assert.Equal(0, Run("ADD r16, r17", d => { d[16] = 0x01; d[17] = 0x01; }));

    [Fact(DisplayName = "manual flags: ADC sets H on a carry out of bit 3 (0x0F + 0x00 + C)")]
    public void AdcHalfCarry() =>
        Assert.Equal(SREG_H, Run("ADC r16, r17", d => { d[16] = 0x0F; d[17] = 0x00; d[SREG] = SREG_C; }));

    [Fact(DisplayName = "manual flags: SUB sets H on a borrow from bit 3 (0x10 - 0x01)")]
    public void SubHalfBorrow() =>
        Assert.Equal(SREG_H, Run("SUB r16, r17", d => { d[16] = 0x10; d[17] = 0x01; }));

    [Fact(DisplayName = "manual flags: SUBI sets H on a borrow from bit 3 (0x10 - 0x01)")]
    public void SubiHalfBorrow() =>
        Assert.Equal(SREG_H, Run("SUBI r16, 1", d => { d[16] = 0x10; }));

    [Fact(DisplayName = "manual flags: CP sets H on a borrow from bit 3 (0x10 - 0x01)")]
    public void CpHalfBorrow() =>
        Assert.Equal(SREG_H, Run("CP r16, r17", d => { d[16] = 0x10; d[17] = 0x01; }));

    [Fact(DisplayName = "manual flags: CPI sets H on a borrow from bit 3 (0x10 - 0x01)")]
    public void CpiHalfBorrow() =>
        Assert.Equal(SREG_H, Run("CPI r16, 1", d => { d[16] = 0x10; }));

    [Fact(DisplayName = "manual flags: SUB leaves H clear with a borrow from bit 0 only (0x02 - 0x01)")]
    public void SubNoHalfBorrow() =>
        Assert.Equal(0, Run("SUB r16, r17", d => { d[16] = 0x02; d[17] = 0x01; }));

    // NEG: V is set if and only if the result is 0x80; H = R3 + Rd3.

    [Fact(DisplayName = "manual flags: NEG of 0x80 sets V (result 0x80), N, and C, and leaves H clear")]
    public void NegOverflow()
    {
        Assert.Equal(SREG_V | SREG_N | SREG_C, Run("NEG r16", d => { d[16] = 0x80; }));
        Assert.Equal(0x80, cpu.Data[16]);
    }

    [Fact(DisplayName = "manual flags: NEG of 0x10 leaves H clear (R3 and Rd3 are both 0)")]
    public void NegNoHalfBorrow() =>
        Assert.Equal(SREG_S | SREG_N | SREG_C, Run("NEG r16", d => { d[16] = 0x10; }));

    // FMULSU: Z is set if the result is 0x0000, as for FMUL and FMULS.

    [Fact(DisplayName = "manual flags: FMULSU sets Z when the result is zero")]
    public void FmulsuZeroResult() =>
        Assert.Equal(SREG_Z, Run("FMULSU r16, r17", d => { d[16] = 0; d[17] = 5; }));

    [Fact(DisplayName = "manual flags: FMULSU leaves Z clear when the result is not zero")]
    public void FmulsuNonzeroResult() =>
        Assert.Equal(0, Run("FMULSU r16, r17", d => { d[16] = 1; d[17] = 1; }));

    // SBIW: H is not affected.

    [Fact(DisplayName = "manual flags: SBIW keeps H set")]
    public void SbiwKeepsHalfCarrySet() =>
        Assert.Equal(SREG_H, Run("SBIW r24, 1", d => { d[24] = 5; d[SREG] = SREG_H; }));

    [Fact(DisplayName = "manual flags: SBIW keeps H clear (0x0010 - 1)")]
    public void SbiwKeepsHalfCarryClear() =>
        Assert.Equal(0, Run("SBIW r24, 1", d => { d[24] = 0x10; }));

    // SBC, SBCI, CPC: Z keeps its previous value when the 8-bit result is zero, and is cleared otherwise.
    // 0x00 - 0xFF - C is 0x00 in 8 bits (avr8js tested the 9-bit value, -256, and cleared Z).

    [Fact(DisplayName = "manual flags: SBC keeps Z when the 8-bit result is zero (0x00 - 0xFF - C)")]
    public void SbcZeroResultKeepsZ()
    {
        Assert.Equal(SREG_H | SREG_Z | SREG_C,
            Run("SBC r16, r17", d => { d[16] = 0x00; d[17] = 0xFF; d[SREG] = SREG_Z | SREG_C; }));
        Assert.Equal(0x00, cpu.Data[16]);
    }

    [Fact(DisplayName = "manual flags: SBCI keeps Z when the 8-bit result is zero (0x00 - 0xFF - C)")]
    public void SbciZeroResultKeepsZ() =>
        Assert.Equal(SREG_H | SREG_Z | SREG_C,
            Run("SBCI r16, 0xFF", d => { d[16] = 0x00; d[SREG] = SREG_Z | SREG_C; }));

    [Fact(DisplayName = "manual flags: CPC keeps Z when the 8-bit result is zero (0x00 - 0xFF - C)")]
    public void CpcZeroResultKeepsZ() =>
        Assert.Equal(SREG_H | SREG_Z | SREG_C,
            Run("CPC r16, r17", d => { d[16] = 0x00; d[17] = 0xFF; d[SREG] = SREG_Z | SREG_C; }));

    [Fact(DisplayName = "manual flags: SBC leaves Z clear when it was clear, even for a zero result")]
    public void SbcZeroResultKeepsZClear() =>
        Assert.Equal(SREG_H | SREG_C,
            Run("SBC r16, r17", d => { d[16] = 0x00; d[17] = 0xFF; d[SREG] = SREG_C; }));
}
