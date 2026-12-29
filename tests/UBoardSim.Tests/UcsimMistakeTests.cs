// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>
/// Common mistakes in uCSim's programs for the ATmega328P, the ESP32-C3, and the RP2040: each stops with an error, a note, or an assembler
/// message that names its cause, and correct programs that look similar run without one. The 68HC11's are in Hc11MistakeTests.
/// </summary>
public class UcsimMistakeTests
{
    private const string Avr = "avr", RiscV = "rv32imc", Arm = "cortex-m0plus";

    private static string Head(string chip, string source) => chip switch
    {
        Avr => "#include <avr/io.h>\n .global __do_copy_data\n .global main\n",
        // .thumb_func is about the next label.
        Arm => " .syntax unified\n .global main\n" + (source.StartsWith("main:", StringComparison.Ordinal) ? " .thumb_func\n" : ""),
        _ => " .global main\n",
    };

    private static IProcessor Load(string chip, string source, bool whole = false)
    {
        var processor = ProcessorCatalog.Create(chip)!;
        processor.PeripheralsRunOn = false;
        var program = processor.Assemble((whole ? "" : Head(chip, source)) + source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => message.Text)));
        processor.Load(program);
        return processor;
    }

    private static string ErrorOf(string chip, string source)
    {
        var processor = Load(chip, source);
        Assert.Equal(RunOutcome.Error, processor.Run(100_000));
        long count = processor.InstructionCount;
        string error = processor.LastError!;
        if (0 == count) return error;
        // Step Back goes before the mistake, and the same step finds it again.
        Assert.True(processor.StepBack());
        Assert.Null(processor.LastError);
        if (RunOutcome.Error != processor.Step()) processor.Step();
        Assert.Equal(error, processor.LastError);
        return error;
    }

    private static string Messages(string chip, string source) =>
        string.Join("; ", ProcessorCatalog.Create(chip)!.Assemble(Head(chip, source) + source).Messages.Select(message => message.Text));

    [Theory(DisplayName = "uCSim's mistakes: a register or flag used before it has a value stops the program")]
    [InlineData(Avr, "main: add r16, r17\n ret\n", "ADD uses r16", "ldi r16, 0")]
    [InlineData(Avr, "main: inc r5\n ret\n", "INC uses r5", "clr r5")]
    [InlineData(Avr, "main: ldi r16, 1\n adc r16, r16\n ret\n", "ADC uses the carry flag", "clc")]
    [InlineData(Avr, "main: breq main\n ret\n", "BREQ uses the zero flag", "Compare or test")]
    [InlineData(Avr, "main: ldi XL, 0\n ld r16, X\n ret\n", "LD uses r27", "ldi r26, lo8(table) and ldi r27, hi8(table)")]
    [InlineData(Avr, "main: lds r16, 5\n ret\n", "LDS uses r5", "")]
    [InlineData(Avr, "main: mov r16, r17\n inc r16\n ret\n", "INC uses r16", "")]
    [InlineData(Avr, "main: push r17\n pop r16\n inc r16\n ret\n", "INC uses r16", "")]
    [InlineData(Avr, "main: out _SFR_IO_ADDR(PORTB), r20\n ret\n", "OUT uses r20", "")]
    [InlineData(RiscV, "main: add a0, t0, t1\n ret\n", "ADD uses t0", "li t0, 0")]
    [InlineData(RiscV, "main: lw a0, 0(s1)\n ret\n", "LW uses s1", "la s1, table")]
    [InlineData(RiscV, "main: mv a0, a1\n addi a0, a0, 1\n ret\n", "ADDI uses a0", "")]
    [InlineData(RiscV, "main: beqz a5, main\n ret\n", "uses a5", "")]
    [InlineData(RiscV, "main: addi sp, sp, -16\n sw s0, 0(sp)\n lw a0, 0(sp)\n addi a0, a0, 1\n ret\n", "uses a0", "")]
    [InlineData(Arm, "main: adds r0, r1, r2\n bx lr\n", "ADDS uses r1", "movs r1, #0")]
    [InlineData(Arm, "main: movs r0, #1\n adcs r0, r0\n bx lr\n", "ADCS uses the carry flag", "adds or subs first")]
    [InlineData(Arm, "main: ldr r0, [r4]\n bx lr\n", "LDR uses r4", "ldr r4, =table")]
    [InlineData(Arm, "main: beq main\n bx lr\n", "BEQ uses the zero flag", "")]
    [InlineData(Arm, "main: push {r5}\n pop {r0}\n adds r0, #1\n bx lr\n", "ADDS uses r0", "")]
    public void NoValue(string chip, string source, string message, string advice)
    {
        string error = ErrorOf(chip, source);
        Assert.Contains(message + ", which has no value yet", error);
        Assert.Contains(advice, error);
    }

    [Theory(DisplayName = "uCSim's mistakes: a lost return address, an uneven stack, and running into data or a subroutine stop the program")]
    [InlineData(Avr, "main: ldi r16, 1\n rcall f\n ret\nf: push r16\n ret\n", "RET went to 0x", "1 byte pushed and not popped is still on the stack")]
    [InlineData(Avr, "main: rcall f\n ret\nf: pop r16\n ret\n", "RET went to 0x", "1 byte of the return address is popped already")]
    [InlineData(Avr, "main: ldi r16, 1\n push r16\n ret\n", "RET went to 0x", "Pop everything before ret")]
    [InlineData(Avr, "main: ldi r16, 1\n", "The program ran past its end", "end it with ret")]
    [InlineData(Avr, "main: ldi r16, 1\nt: .byte 1, 2\n", "The program ran into its data", "(line 5)")]
    [InlineData(Avr, "main: ldi r16, 1\n rcall f\nf: inc r16\n ret\n", "The program ran on into the subroutine f", "End the main program with ret")]
    [InlineData(Avr, "main: ldi r16, 1\n rcall f\n nop\nf: inc r16\n ret\n", "The program ran on into the subroutine f", "")]
    [InlineData(Avr, "main: ldi XL, 0\n ldi XH, 0x10\n ld r16, X\n ret\n", "There is nothing at 0x1000", "X holds 0x1000")]
    [InlineData(RiscV, "main: call f\n ret\nf: ret\n", "RET returns to 0x4200002", "a call puts its own return address in ra")]
    [InlineData(RiscV, "main: li a0, 1\nt: .word 1, 2\n", "The program ran into its data", "")]
    [InlineData(RiscV, "main: addi sp, sp, -16\n sw ra, 12(sp)\n li a0, 1\n call f\nf: addi a0, a0, 1\n ret\n", "The program ran on into the subroutine f", "")]
    [InlineData(RiscV, "main: sw ra, 12(sp)\n ret\n", "Stack underflow", "addi sp, sp, -16")]
    [InlineData(RiscV, "main: li t0, 7\n lw t1, 0(t0)\n ret\n", "There is nothing to read at 0x00000007", "la t0, table")]
    [InlineData(Arm, "main: bl f\n bx lr\n .thumb_func\nf: bx lr\n", "BX returns to 0x1000020", "push {lr}")]
    [InlineData(Arm, "main: movs r0, #1\nt: .word 1, 2\n", "The program ran into its data", "")]
    [InlineData(Arm, "main: push {lr}\n movs r0, #1\n bl f\n .thumb_func\nf: adds r0, #1\n bx lr\n", "The program ran on into the subroutine f", "")]
    [InlineData(Arm, "main: push {r4, lr}\n pop {pc}\n", "The program branched to 0x", "pop and push must name the same registers")]
    public void Astray(string chip, string source, string message, string advice)
    {
        string error = ErrorOf(chip, source);
        Assert.StartsWith(message, error);
        Assert.Contains(advice, error);
    }

    [Theory(DisplayName = "uCSim's mistakes: a read just past a table stops the program, though the start-up code fills the room up to the next word")]
    [InlineData(Avr, " .data\nt: .byte 1, 2, 3\n .text\nmain: lds r16, t + 2\n lds r16, t + 3\n ret\n")]
    [InlineData(RiscV, " .data\nt: .byte 1, 2, 3\n .text\nmain: la t0, t\n lbu a0, 2(t0)\n lbu a0, 3(t0)\n ret\n")]
    [InlineData(RiscV, " .data\nt: .word 1, 2, 3\n .text\nmain: la t0, t\n lw a0, 8(t0)\n lw a0, 12(t0)\n ret\n")]
    [InlineData(Arm, " .data\nt: .byte 1, 2, 3\n .text\n .thumb_func\nmain: ldr r0, =t\n ldrb r1, [r0, #2]\n ldrb r1, [r0, #3]\n bx lr\n")]
    public void PastTable(string chip, string source)
    {
        string error = ErrorOf(chip, source);
        Assert.StartsWith("Reading from uninitialized memory", error);
        Assert.Contains("just past the end of t", error);
    }

    [Fact(DisplayName = "uCSim's mistakes: bytes left on the stack at the end, and a table without the code that fills it, are explained")]
    public void Notes()
    {
        var processor = Load(RiscV, "main: addi sp, sp, -16\n ret\n");
        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        Assert.Contains("16 bytes are left on the stack", processor.RunNote);
        processor = Load(RiscV, "main: addi sp, sp, -16\n addi sp, sp, 16\n ret\n");
        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        Assert.Equal("", processor.RunNote);
        processor = Load(Avr, " .global main\n .data\nt: .byte 1\n .text\nmain: lds r16, t\n ret\n", whole: true);
        Assert.Equal(RunOutcome.Error, processor.Run(100));
        Assert.Contains("Add the line .global __do_copy_data", processor.LastError);
        processor = Load(Avr, "start: ldi r16, 1\n ret\n", whole: true);
        Assert.Equal(RunOutcome.Error, processor.Run(100));
        Assert.Contains("A program starts at main", processor.LastError);
    }

    [Theory(DisplayName = "uCSim's mistakes: the ATmega328P's assembler explains I/O addresses, addresses of two bytes, and labels in flash")]
    [InlineData("main: ldi r16, 1\n out PORTB, r16\n ret\n", "write _SFR_IO_ADDR(PORTB)")]
    [InlineData("main: in r16, PINB\n ret\n", "write _SFR_IO_ADDR(PINB)")]
    [InlineData("main: sbi PORTB, 5\n ret\n", "sbi I/O address 37 is out of range (0 to 31): write _SFR_IO_ADDR(PORTB)")]
    [InlineData("#define LED PORTB\nmain: sbi LED, 5\n ret\n", "write _SFR_IO_ADDR(PORTB)")]
    [InlineData("main: sbi _SFR_IO_ADDR(TIMSK1), 0\n ret\n", "use lds and sts")]
    [InlineData("main: sbi _SFR_IO_ADDR(SREG), 0\n ret\n", "use in and out")]
    [InlineData("main: out TIMSK1, r16\n ret\n", "TIMSK1 is above the I/O addresses: use lds or sts")]
    [InlineData(" .data\nx: .byte 1\n .text\nmain: ldi r16, x\n ret\n", "lo8(x) is its low byte, and hi8(x) its high byte")]
    [InlineData("main: lds r16, v\n ret\nv: .byte 1\n", "v is in .text, which is in flash")]
    [InlineData("main: ldi r16, 1\n sts v, r16\n ret\nv: .byte 1\n", "v is in .text, which is in flash")]
    public void AssemblerHints(string source, string message) => Assert.Contains(message, Messages(Avr, source));

    [Theory(DisplayName = "uCSim's mistakes: right uses of I/O addresses and labels get no message")]
    [InlineData("#define LED _SFR_IO_ADDR(PORTB)\nmain: sbi LED, PORTB5\n in r16, _SFR_IO_ADDR(PINB)\n out 0x05, r16\n sts PORTB, r16\n ret\n")]
    [InlineData("#undef __SFR_OFFSET\n#define __SFR_OFFSET 0\nmain: sbi PORTB, 5\n ret\n")]
    [InlineData(" .data\nx: .byte 1\n .text\nmain: ldi r16, lo8(x)\n ldi r17, hi8(x)\n lds r18, x\n ldi ZL, lo8(v)\n ldi r19, PORTB5\n ret\nv: .byte 1\n")]
    public void NoHints(string source) => Assert.Equal("", Messages(Avr, source));

    [Fact(DisplayName = "uCSim's mistakes: XL without avr/io.h is explained")]
    public void NeedsInclude() =>
        Assert.Contains("start the program with #include <avr/io.h>", ProcessorCatalog.Create(Avr)!.Assemble(" .global main\nmain: ldi XL, 0\n ret\n").Messages.First().Text);

    [Theory(DisplayName = "uCSim's mistakes: correct programs that look like mistakes run to their end")]
    // Saving registers that the caller never set, and clearing them by themselves.
    [InlineData(Avr, "main: push r28\n push r29\n eor r16, r16\n sub r17, r17\n ser r18\n clr r2\n com r2\n pop r29\n pop r28\n ret\n")]
    [InlineData(RiscV, "main: addi sp, sp, -16\n sw ra, 12(sp)\n sw s0, 8(sp)\n xor s0, s0, s0\n sub a0, a0, a0\n lw s0, 8(sp)\n lw ra, 12(sp)\n addi sp, sp, 16\n ret\n")]
    [InlineData(Arm, "main: mov r3, r8\n push {r3, r4, lr}\n eors r4, r4\n movs r0, #2\n mov r8, r0\n subs r1, r1, r1\n pop {r3, r4}\n mov r8, r3\n pop {pc}\n")]
    // Recursion.
    [InlineData(Avr, "main: ldi r16, 5\n clr r17\n rcall f\n ret\nf: add r17, r16\n dec r16\n breq 1f\n rcall f\n1: ret\n")]
    [InlineData(RiscV, "main: addi sp, sp, -16\n sw ra, 0(sp)\n li a0, 5\n call f\n lw ra, 0(sp)\n addi sp, sp, 16\n ret\nf: addi sp, sp, -16\n sw ra, 0(sp)\n addi a0, a0, -1\n beqz a0, 1f\n call f\n1: lw ra, 0(sp)\n addi sp, sp, 16\n ret\n")]
    [InlineData(Arm, "main: push {r4, lr}\n movs r0, #5\n bl f\n pop {r4, pc}\n .thumb_func\nf: push {r4, lr}\n subs r0, #1\n beq 1f\n bl f\n1: pop {r4, pc}\n")]
    // A jump to an address the program pushes or computes, from a subroutine called twice.
    [InlineData(Avr, "main: rcall f\n rcall f\n ret\nf: ldi r16, lo8(gs(g))\n push r16\n ldi r16, hi8(gs(g))\n push r16\n ret\ng: ldi r17, 1\n ret\n")]
    [InlineData(RiscV, "main: mv s1, ra\n call f\n call f\n mv ra, s1\n ret\nf: la t0, g\n jr t0\ng: li a1, 1\n ret\n")]
    [InlineData(Arm, "main: push {lr}\n bl f\n bl f\n pop {pc}\n .thumb_func\nf: ldr r0, =g\n bx r0\n .thumb_func\ng: movs r1, #1\n bx lr\n")]
    // A call from a loop, and a subroutine that ends in another.
    [InlineData(RiscV, "main: mv s1, ra\n li s0, 3\n1: call f\n addi s0, s0, -1\n bnez s0, 1b\n jr s1\nf: li a0, 1\n tail g\ng: ret\n")]
    [InlineData(Avr, "main: ldi r20, 3\n1: rcall f\n dec r20\n brne 1b\n ret\nf: ldi r16, 1\ng: rcall h\n ret\nh: ret\n")]
    // Arguments on the stack, and .bss.
    [InlineData(Avr, " .global __do_clear_bss\n .section .bss\nb: .space 3\n .text\nmain: lds r16, b + 2\n push r16\n rcall f\n pop r16\n ret\nf: in ZL, _SFR_IO_ADDR(SPL)\n in ZH, _SFR_IO_ADDR(SPH)\n ldd r18, Z+3\n inc r18\n ret\n")]
    [InlineData(RiscV, " .bss\nb: .space 3\n .text\nmain: la t0, b\n lbu a0, 2(t0)\n beqz a0, 1f\n nop\n1: ret\n")]
    // Bytes, half-words, and words of one table.
    [InlineData(RiscV, " .data\nt: .byte 1\n .balign 4\nu: .word 2\n .text\nmain: la t0, u\n lw a0, 0(t0)\n lbu a1, 3(t0)\n lhu a2, 2(t0)\n ret\n")]
    [InlineData(Arm, " .data\nt: .byte 1, 2, 3, 4\n .text\n .thumb_func\nmain: ldr r0, =t\n ldr r1, [r0]\n ldrh r2, [r0, #2]\n bx lr\n")]
    public void NoMistake(string chip, string source)
    {
        var processor = Load(chip, source);
        var outcome = processor.Run(100_000);
        Assert.Null(processor.LastError);
        Assert.Equal(RunOutcome.Stopped, outcome);
        Assert.Equal("", processor.RunNote);
    }

    [Fact(DisplayName = "uCSim's mistakes: an interrupt between a compare and its branch, and routines that save what main never set, are no mistakes")]
    public void Interrupts()
    {
        const string Avrs = """
            #include <avr/io.h>
                    .global main, TIMER0_OVF_vect
            main:   ldi  r16, 1
                    sts  TIMSK0, r16
                    out  _SFR_IO_ADDR(TCCR0B), r16
                    clr  r2
                    sei
            loop:   rcall sub
                    ldi  r18, 20
                    cp   r2, r18
                    brlo loop
                    cli
                    ret
            sub:    push r17
                    pop  r17
                    ret
            TIMER0_OVF_vect:
                    push r24
                    in   r24, _SFR_IO_ADDR(SREG)
                    push r24
                    push r30
                    inc  r2
                    rcall sub
                    pop  r30
                    pop  r24
                    out  _SFR_IO_ADDR(SREG), r24
                    pop  r24
                    reti
            """;
        const string Arms = """
            #include "hardware/regs/addressmap.h"
            #include "hardware/regs/m0plus.h"
                    .syntax unified
                    .global main, isr_systick
                    .thumb_func
            main:   push {r4, r5, lr}
                    ldr  r2, =PPB_BASE + M0PLUS_SYST_CSR_OFFSET
                    ldr  r1, =97
                    str  r1, [r2, #4]
                    movs r4, #0
                    movs r1, #7
                    str  r1, [r2]
            loop:   bl   sub
                    cmp  r4, #20
                    blo  loop
                    movs r1, #0
                    str  r1, [r2]
                    pop  {r4, r5, pc}
                    .thumb_func
            sub:    push {r7, lr}
                    pop  {r7, pc}
                    .thumb_func
            isr_systick:
                    push {r5, lr}
                    adds r4, #1
                    movs r0, #9
                    bl   sub
                    pop  {r5, pc}
            """;
        foreach (var (chip, source) in new[] { (Avr, Avrs), (Arm, Arms) })
        {
            var processor = Load(chip, source, whole: true);
            processor.PeripheralsRunOn = true;
            RunOutcome outcome;
            int turns = 0;
            do outcome = processor.Run(1000); while (RunOutcome.Running == outcome && 200 > ++turns);
            Assert.Null(processor.LastError);
            Assert.Equal(RunOutcome.Stopped, outcome);
        }
    }

    [Fact(DisplayName = "uCSim's mistakes: a register set by hand has a value")]
    public void SetByHand()
    {
        foreach (var (chip, register, source) in new[] { (Avr, "R16", "main: inc r16\n ret\n"), (RiscV, "a0", "main: addi a0, a0, 1\n ret\n"), (Arm, "r1", "main: adds r1, #1\n bx lr\n") })
        {
            var processor = Load(chip, source);
            int index = processor.Registers.ToList().FindIndex(entry => register.Equals(entry.ShortName, StringComparison.OrdinalIgnoreCase));
            Assert.True(0 <= index, $"{chip}: {string.Join(" ", processor.Registers.Select(entry => entry.ShortName))}");
            processor.WriteRegister(index, 5);
            Assert.Equal(RunOutcome.Stopped, processor.Run(100));
            Assert.Equal(6, processor.ReadRegister(index));
        }
    }
}
