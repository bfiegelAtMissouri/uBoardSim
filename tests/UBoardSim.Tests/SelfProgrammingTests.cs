// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// Self-programming with SPM from the boot loader section, BOOTRST, IVSEL, and PUD on the Uno. References: ATmega328P
/// datasheet sections "BTLDR - Boot Loader Support" (SPMCSR, the page buffer, RWW and NRWW, reading the fuses and
/// signature), "Interrupts" (reset and vector placement, IVSEL and IVCE), and "I/O-Ports" (PUD).
/// </summary>
public class SelfProgrammingTests
{
    /// <summary>The Uno's fuses with BOOTRST programmed: reset starts at the boot loader section, word 0x3F00.</summary>
    private static readonly AvrFuses BootFuses = new() { High = 0xDE };

    /// <summary>SPMCSR: r20, then SPM at once; then waits for SPMEN to clear.</summary>
    private const string SpmRoutine = """
        spm_do:
              out 0x37, r20       ; SPMCSR
              spm
        spm_wait:
              in r16, 0x37
              sbrc r16, 0         ; SPMEN
              rjmp spm_wait
              ret
        """;

    private static ArduinoUno Load(string source, AvrFuses? fuses = null)
    {
        var uno = new ArduinoUno(fuses: fuses ?? BootFuses);
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        uno.PressReset(); // the program is loaded after the power-on reset: start it at the reset address
        uno.RunCycles(uno.ResetTimeout);
        Assert.False(uno.HeldInReset);
        return uno;
    }

    /// <summary>The cycles since the program started, at the end of the reset time-out that <see cref="Load"/>
    /// starts at cycle 0.</summary>
    private static long ProgramCycles(ArduinoUno uno) => uno.Cpu.Cycles - uno.ResetTimeout;

    /// <summary>Runs until BREAK, or for <paramref name="maxCycles"/>.</summary>
    private static void Run(ArduinoUno uno, long maxCycles = 400_000)
    {
        long end = uno.Cpu.Cycles + maxCycles;
        while (TestUtilities.BreakOpcode != uno.Cpu.ProgramWord(uno.Cpu.PC) && uno.Cpu.Cycles < end)
        {
            uno.Step();
        }
        Assert.Equal(TestUtilities.BreakOpcode, uno.Cpu.ProgramWord(uno.Cpu.PC));
    }

    /// <summary>Erases the page at byte address 0x0200 (word 0x0100), loads 0x1234 and 0x5678 into its first two words,
    /// writes it, stores SPMCSR in r21, re-enables the RWW section, and stores SPMCSR in r22.</summary>
    private const string ProgramPage = """
              ldi r30, 0x00
              ldi r31, 0x02       ; Z: byte address 0x0200, page 4
              ldi r20, 0x03       ; PGERS | SPMEN
              rcall spm_do
              ldi r16, 0x34
              mov r0, r16
              ldi r16, 0x12
              mov r1, r16
              ldi r20, 0x01       ; SPMEN: load the buffer
              rcall spm_do
              adiw r30, 2
              ldi r16, 0x78
              mov r0, r16
              ldi r16, 0x56
              mov r1, r16
              rcall spm_do
              ldi r30, 0x00
              ldi r20, 0x05       ; PGWRT | SPMEN
              rcall spm_do
              in r21, 0x37
              ldi r20, 0x11       ; RWWSRE | SPMEN
              rcall spm_do
              in r22, 0x37
              break
        """;

    [Fact(DisplayName = "SPM: the boot loader erases a page, loads the buffer, and writes the page; RWWSB is set until RWWSRE")]
    public void ErasesAndWritesPage()
    {
        var uno = Load($"""
              .org 0x7E00
              {ProgramPage}
              {SpmRoutine}
        """);
        uno.Cpu.ProgramMemory[0x100 + 2] = 0x0000; // a word that the erase sets to 0xFFFF
        Run(uno);
        Assert.Equal(0x1234, uno.Cpu.ProgramMemory[0x100]);
        Assert.Equal(0x5678, uno.Cpu.ProgramMemory[0x101]);
        Assert.Equal(0xFFFF, uno.Cpu.ProgramMemory[0x102]);
        Assert.Equal(0x40, uno.Cpu.Data[21] & 0x40); // RWWSB after the write
        Assert.Equal(0, uno.Cpu.Data[22] & 0x40); // cleared by RWWSRE
        // Two operations of 3.4 ms each.
        Assert.InRange(ProgramCycles(uno), 2 * 54_400, 2 * 54_400 + 2000);
    }

    [Fact(DisplayName = "SPM: while RWWSB is set, LPM reads the RWW section as 0xFF, during the erase and until RWWSRE, and reads the boot section, as an ATmega328P measured")]
    public void RwwSectionReadsFfWhileBusy()
    {
        var uno = Load("""
              .org 0x7E00
        boot: ldi r30, 0x00
              ldi r31, 0x02       ; the page at byte address 0x0200
              ldi r20, 0x03       ; PGERS | SPMEN
              out 0x37, r20
              spm
              lpm r2, Z           ; the page being erased
              ldi r31, 0x08
              lpm r3, Z           ; another page of the RWW section
              ldi r31, 0x7E
              lpm r4, Z           ; the boot section: the first byte of ldi r30, 0x00
        wait: in r16, 0x37
              sbrc r16, 0         ; SPMEN
              rjmp wait
              ldi r31, 0x08
              lpm r5, Z           ; the erase is over, RWWSB still set
              ldi r20, 0x11       ; RWWSRE | SPMEN
              rcall spm_do
              lpm r6, Z
              break
        """ + "\n" + SpmRoutine);
        uno.Cpu.ProgramMemory[0x100] = 0xA55A;
        uno.Cpu.ProgramMemory[0x400] = 0x0011;
        Run(uno);
        Assert.Equal(0xFF, uno.Cpu.Data[2]);
        Assert.Equal(0xFF, uno.Cpu.Data[3]);
        Assert.Equal(0xE0, uno.Cpu.Data[4]);
        Assert.Equal(0xFF, uno.Cpu.Data[5]);
        Assert.Equal(0x11, uno.Cpu.Data[6]);
        Assert.Equal(0xFFFF, uno.Cpu.ProgramMemory[0x100]);
    }

    [Fact(DisplayName = "SPM: without an erase, a page write can only clear bits")]
    public void WriteWithoutErase()
    {
        var uno = Load("""
              .org 0x7E00
              ldi r30, 0x00
              ldi r31, 0x02
              ldi r16, 0x0F
              mov r0, r16
              ldi r16, 0xF0
              mov r1, r16
              ldi r20, 0x01
              rcall spm_do
              ldi r20, 0x05
              rcall spm_do
              break
        """ + "\n" + SpmRoutine);
        uno.Cpu.ProgramMemory[0x100] = 0x3C3C;
        Run(uno);
        Assert.Equal(0x3C3C & 0xF00F, uno.Cpu.ProgramMemory[0x100]);
    }

    [Fact(DisplayName = "SPM: in the application section, SPM does nothing")]
    public void IgnoredInApplicationSection()
    {
        var uno = Load(ProgramPage + "\n" + SpmRoutine, new AvrFuses()); // BOOTRST unprogrammed: starts at 0
        uno.Cpu.ProgramMemory[0x100] = 0xAAAA;
        Run(uno);
        Assert.Equal(0xAAAA, uno.Cpu.ProgramMemory[0x100]);
        Assert.InRange(ProgramCycles(uno), 0, 1000);
    }

    [Fact(DisplayName = "SPM: erasing a page of the NRWW section halts the CPU for the operation, without RWWSB")]
    public void NrwwHaltsCpu()
    {
        var uno = Load("""
              .org 0x7E00
              ldi r30, 0x00
              ldi r31, 0x70       ; byte address 0x7000: word 0x3800, the first NRWW page
              ldi r20, 0x03
              out 0x37, r20
              spm
              in r21, 0x37        ; runs only after the erase
              break
        """);
        uno.Cpu.ProgramMemory[0x3800] = 0x1111;
        Run(uno);
        Assert.Equal(0xFFFF, uno.Cpu.ProgramMemory[0x3800]);
        Assert.Equal(0, uno.Cpu.Data[21]); // SPMEN clear, and no RWWSB
        Assert.InRange(ProgramCycles(uno), 54_400, 54_400 + 50);
    }

    [Fact(DisplayName = "SPM: a buffer word loads once until the buffer is erased")]
    public void BufferWordLoadsOnce()
    {
        var uno = Load("""
              .org 0x7E00
              ldi r30, 0x00
              ldi r31, 0x02
              ldi r20, 0x03
              rcall spm_do        ; erase
              ldi r16, 0x11
              mov r0, r16
              mov r1, r16
              ldi r20, 0x01
              rcall spm_do        ; 0x1111
              ldi r16, 0x22
              mov r0, r16
              mov r1, r16
              rcall spm_do        ; 0x2222 to the same word: ignored
              ldi r20, 0x05
              rcall spm_do
              break
        """ + "\n" + SpmRoutine);
        Run(uno);
        Assert.Equal(0x1111, uno.Cpu.ProgramMemory[0x100]);
    }

    [Fact(DisplayName = "SPM: more than 4 cycles after writing SPMCSR, SPM does nothing and SPMEN has cleared")]
    public void WindowExpires()
    {
        var uno = Load("""
              .org 0x7E00
              ldi r30, 0x00
              ldi r31, 0x02
              ldi r20, 0x03
              out 0x37, r20
              nop
              nop
              nop
              nop
              spm
              in r21, 0x37
              break
        """);
        uno.Cpu.ProgramMemory[0x100] = 0x1111;
        Run(uno);
        Assert.Equal(0x1111, uno.Cpu.ProgramMemory[0x100]);
        Assert.Equal(0, uno.Cpu.Data[21]);
    }

    [Fact(DisplayName = "SPM: while an EEPROM write is in progress, SPM does nothing")]
    public void BlockedByEepromWrite()
    {
        var uno = Load("""
              .org 0x7E00
              ldi r16, 0x04
              out 0x1F, r16       ; EECR: EEMPE
              sbi 0x1F, 1         ; EECR: EEPE, an EEPROM write starts
              ldi r30, 0x00
              ldi r31, 0x02
              ldi r20, 0x03
              out 0x37, r20
              spm
              break
        """);
        uno.Cpu.ProgramMemory[0x100] = 0x1111;
        Run(uno);
        Assert.Equal(0x1111, uno.Cpu.ProgramMemory[0x100]);
        Assert.False(uno.SelfProgramming!.Busy);
    }

    /// <summary>
    /// Runs LPM from the application section (word 0) reading byte 0x7E00 of the boot loader section, and from the boot
    /// loader section (BOOTRST) reading byte 0x0000 of the application section, with lock byte <paramref name="lockByte"/>.
    /// Returns (application reading boot, boot reading application).
    /// </summary>
    private static (byte FromApplication, byte FromBoot) LpmAcrossSections(byte lockByte)
    {
        const string Program = """
              ldi r30, 0x00
              ldi r31, 0x7E
              lpm r20, Z          ; the boot loader section's first byte
              break
              .org 0x7E00
              ldi r30, 0x00
              ldi r31, 0x00
              lpm r21, Z          ; the application section's first byte
              break
        """;
        var fromApplication = Load(Program, new AvrFuses { Lock = lockByte });
        Run(fromApplication);
        var fromBoot = Load(Program, new AvrFuses { High = 0xDE, Lock = lockByte });
        Run(fromBoot);
        return (fromApplication.Cpu.Data[20], fromBoot.Cpu.Data[21]);
    }

    // LPM reads where the lock bits forbid it return 0x01: measured on an ATmega2560 locked with 0x0F
    // (tests/Sketches/HardwareProbe); the datasheet does not say what a forbidden read returns.
    [Theory(DisplayName = "Lock bits: modes 3 and 4 forbid LPM across sections, which then reads 0x01 (measured)")]
    [InlineData(0xFF, false, false)] // no locks
    [InlineData(0xEF, false, false)] // BLB12:11 mode 2: SPM only
    [InlineData(0xCF, true, false)] // BLB12:11 mode 3: the application cannot read the boot loader section
    [InlineData(0xDF, true, false)] // BLB12:11 mode 4
    [InlineData(0xF3, false, true)] // BLB02:01 mode 3: the boot loader section cannot read the application section
    [InlineData(0xF7, false, true)] // BLB02:01 mode 4
    [InlineData(0xFB, false, false)] // BLB02:01 mode 2
    public void LpmReadRestrictions(byte lockByte, bool bootProtected, bool applicationProtected)
    {
        var (fromApplication, fromBoot) = LpmAcrossSections(lockByte);
        // Both sections start with ldi r30, 0x00 (0xE0E0): the first byte is 0xE0.
        Assert.Equal(bootProtected ? AvrSelfProgramming.ForbiddenReadValue : 0xE0, fromApplication);
        Assert.Equal(applicationProtected ? AvrSelfProgramming.ForbiddenReadValue : 0xE0, fromBoot);
    }

    [Fact(DisplayName = "LPM after BLBSET reads the fuse and lock bytes, and after SIGRD the signature row")]
    public void ReadsFusesAndSignature()
    {
        var fuses = BootFuses with { Lock = 0x0F }; // the unused bits 7:6 read 1, as on a Mega locked with 0x0F
        var uno = Load("""
              .org 0x7E00
              ldi r31, 0
              ldi r20, 0x09       ; BLBSET | SPMEN
              ldi r30, 0
              out 0x37, r20
              lpm r2, Z           ; low fuse
              ldi r30, 1
              out 0x37, r20
              lpm r3, Z           ; lock bits
              ldi r30, 2
              out 0x37, r20
              lpm r4, Z           ; extended fuse
              ldi r30, 3
              out 0x37, r20
              lpm r5, Z           ; high fuse
              ldi r20, 0x21       ; SIGRD | SPMEN
              ldi r30, 0
              out 0x37, r20
              lpm r6, Z           ; signature byte 1
              ldi r30, 2
              out 0x37, r20
              lpm r7, Z           ; signature byte 2
              ldi r30, 4
              out 0x37, r20
              lpm r8, Z           ; signature byte 3
              ldi r30, 1
              out 0x37, r20
              lpm r9, Z           ; calibration byte
              ldi r30, 0
              lpm r10, Z          ; no BLBSET or SIGRD: flash
              break
        """, fuses);
        Run(uno);
        var data = uno.Cpu.Data;
        Assert.Equal([0xFF, 0xCF, 0xFD, 0xDE], new[] { data[2], data[3], data[4], data[5] });
        Assert.Equal([0x1E, 0x95, 0x0F, 0x80], new[] { data[6], data[7], data[8], data[9] });
        Assert.Equal(uno.Cpu.ReadProgramByte(0), data[10]);
    }

    [Fact(DisplayName = "SPM: BLBSET programs lock bits, and BLB12:11 = 10 then forbids writes to the boot loader section")]
    public void BootLockBits()
    {
        var uno = Load("""
              .org 0x7E00
              ldi r16, 0x2F       ; BLB11 programmed: BLB12:11 = 10 (bits 7:6 are not lock bits)
              mov r0, r16
              ldi r20, 0x09
              rcall spm_do
              ldi r30, 1
              ldi r31, 0
              out 0x37, r20
              lpm r23, Z          ; the lock bits as programmed
              ldi r30, 0x00
              ldi r31, 0x7F       ; byte address 0x7F00: word 0x3F80, a boot loader page
              ldi r20, 0x03
              rcall spm_do
              ldi r30, 0x00
              ldi r31, 0x02       ; an application page: still allowed
              rcall spm_do
              break
        """ + "\n" + SpmRoutine);
        uno.Cpu.ProgramMemory[0x3F80] = 0x1111;
        uno.Cpu.ProgramMemory[0x100] = 0x2222;
        Run(uno);
        Assert.Equal(0xEF, uno.SelfProgramming!.LockBits);
        Assert.Equal(0xEF, uno.Cpu.Data[23]);
        Assert.Equal(0x1111, uno.Cpu.ProgramMemory[0x3F80]);
        Assert.Equal(0xFFFF, uno.Cpu.ProgramMemory[0x100]);
    }

    [Fact(DisplayName = "SPM: BLB02:01 = 00 forbids writes to the application section")]
    public void ApplicationLockBits()
    {
        var uno = Load("""
              .org 0x7E00
              ldi r30, 0x00
              ldi r31, 0x02
              ldi r20, 0x03
              rcall spm_do
              break
        """ + "\n" + SpmRoutine, BootFuses with { Lock = 0xF3 });
        uno.Cpu.ProgramMemory[0x100] = 0x2222;
        Run(uno);
        Assert.Equal(0x2222, uno.Cpu.ProgramMemory[0x100]);
    }

    [Fact(DisplayName = "BOOTRST: reset starts at the boot loader section; unprogrammed, at 0")]
    public void BootReset()
    {
        var uno = new ArduinoUno(fuses: BootFuses);
        Assert.Equal(0x3F00, (int)uno.Cpu.PC);
        Assert.Equal(0x3800, (int)new ArduinoUno(fuses: new AvrFuses { High = 0xD8 }).Cpu.PC);
        Assert.Equal(0, (int)new ArduinoUno().Cpu.PC);
    }

    [Fact(DisplayName = "IVSEL: the timed sequence moves the vectors to the boot loader section, and the SPM ready interrupt runs there")]
    public void VectorsInBootSection()
    {
        var uno = Load("""
              .org 0x7E00
              rjmp start
              .org 0x7E64         ; the SPM ready vector, 0x3F00 + 0x32 words
              rjmp spm_ready
        start:
              ldi r16, 0x01
              out 0x35, r16       ; MCUCR: IVCE
              ldi r16, 0x02
              out 0x35, r16       ; MCUCR: IVSEL
              clr r23
              sei
              ldi r20, 0x80       ; SPMIE
              out 0x37, r20
        wait:
              tst r23
              breq wait
              break
        spm_ready:
              ldi r23, 1
              clr r20
              out 0x37, r20       ; SPMIE off, so the interrupt is not taken again
              reti
        """);
        Run(uno, 1000);
        Assert.Equal(0x3F00, uno.Cpu.InterruptVectorBase);
        Assert.Equal(1, uno.Cpu.Data[23]);
    }

    [Fact(DisplayName = "IVSEL: written without IVCE, or more than 4 cycles after it, IVSEL does not change; IVCE blocks interrupts")]
    public void IvselNeedsSequence()
    {
        var uno = new ArduinoUno();
        var cpu = uno.Cpu;
        cpu.WriteData(0x55, 0x02);
        Assert.Equal(0, cpu.Data[0x55] & 0x02);
        cpu.WriteData(0x55, 0x01);
        Assert.Equal(0x01, cpu.Data[0x55] & 0x01);
        Assert.True(cpu.InterruptsBlockedUntil > cpu.Cycles);
        cpu.Cycles += 5;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[0x55] & 0x01); // IVCE clears itself
        cpu.WriteData(0x55, 0x02);
        Assert.Equal(0, cpu.Data[0x55] & 0x02);
        Assert.Equal(0, cpu.InterruptVectorBase);
    }

    [Fact(DisplayName = "PUD: disables every pull-up, even with DDxn = 0 and PORTxn = 1")]
    public void PullUpDisable()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        var pin = board.Pin("D4");
        var changes = new List<PinDrive>();
        pin.DriveChanged += changed => changes.Add(changed.Drive);
        uno.Cpu.WriteData(0x2B, 0x10); // PORTD4: pull-up
        Assert.Equal(PinDrive.InputPullUp, pin.Drive);
        uno.Cpu.WriteData(0x55, 0x10); // MCUCR: PUD
        Assert.Equal(PinDrive.Input, pin.Drive);
        Assert.Equal(PinDrive.Input, changes[^1]);
        uno.Cpu.WriteData(0x2A, 0x10); // DDRD4: an output, high
        Assert.Equal(PinDrive.High, pin.Drive);
        uno.Cpu.WriteData(0x2A, 0);
        uno.Cpu.WriteData(0x55, 0);
        Assert.Equal(PinDrive.InputPullUp, pin.Drive);
    }

    [Fact(DisplayName = "SPM: a page write erases the buffer, so writing another page without loading it changes nothing")]
    public void WriteErasesBuffer()
    {
        var uno = Load("""
              .org 0x7E00
              ldi r30, 0x00
              ldi r31, 0x02
              clr r0
              clr r1
              ldi r20, 0x01
              rcall spm_do        ; 0x0000 into word 0
              ldi r20, 0x05
              rcall spm_do        ; write page 4
              ldi r31, 0x03       ; byte address 0x0300: page 6
              rcall spm_do        ; write page 6 with the erased buffer
              break
        """ + "\n" + SpmRoutine);
        uno.Cpu.ProgramMemory[0x100] = 0x1234;
        uno.Cpu.ProgramMemory[0x180] = 0x5678;
        Run(uno);
        Assert.Equal(0x0000, uno.Cpu.ProgramMemory[0x100]);
        Assert.Equal(0x5678, uno.Cpu.ProgramMemory[0x180]);
    }

    [Fact(DisplayName = "IVSEL: interrupts wait until after the instruction that follows the IVSEL write")]
    public void InterruptsWaitAfterIvsel()
    {
        var uno = new ArduinoUno();
        var cpu = uno.Cpu;
        cpu.Data[0x5F] = 0x80; // SREG: I
        cpu.Data[0x6E] = 0x01; // TIMSK0: TOIE0
        cpu.Data[0x35] = 0x01; // TIFR0: TOV0
        cpu.QueueInterrupt(new UBoardSim.Core.Cpu.AvrInterruptConfig
        {
            Address = 0x20, FlagRegister = 0x35, FlagMask = 0x01, EnableRegister = 0x6E, EnableMask = 0x01,
        }); // the Timer0 overflow interrupt, pending
        cpu.WriteData(0x55, 0x01); // MCUCR: IVCE
        cpu.Cycles += 1;
        cpu.WriteData(0x55, 0x00); // MCUCR: IVSEL = 0, within the window: the sequence ends here
        long pc = cpu.PC;
        cpu.Cycles += 1; // the end of the IVSEL write instruction
        cpu.Tick();
        Assert.Equal(pc, cpu.PC);
        cpu.Cycles += 1; // the end of the next instruction
        cpu.Tick();
        Assert.Equal(0x20, (int)cpu.PC);
    }

    /// <summary>A program in the application section that moves the vectors to the boot loader section (IVSEL) and
    /// takes the Timer0 overflow interrupt there, counting it in r20.</summary>
    private const string ApplicationWithBootVectors = """
              rjmp start
        start:
              clr r20
              ldi r16, 0x01
              out 0x35, r16       ; MCUCR: IVCE
              ldi r16, 0x02
              out 0x35, r16       ; MCUCR: IVSEL
              ldi r16, 0x01
              sts 0x6E, r16       ; TIMSK0: TOIE0
              out 0x25, r16       ; TCCR0B: no prescaling
              sei
        loop:
              rjmp loop
              .org 0x7E40         ; the Timer0 overflow vector in the boot loader section, 0x3F00 + 0x20 words
              inc r20
              reti
        """;

    [Theory(DisplayName = "Lock bits: BLB02:01 modes 3 and 4 disable interrupts in the application section with the vectors in the boot loader section")]
    [InlineData(0xFF, true)] // mode 1
    [InlineData(0xFB, true)] // mode 2: SPM writes forbidden, interrupts allowed
    [InlineData(0xF3, false)] // mode 3
    [InlineData(0xF7, false)] // mode 4
    public void ApplicationLockDisablesInterrupts(int lockByte, bool taken)
    {
        var uno = Load(ApplicationWithBootVectors, new AvrFuses { Lock = (byte)lockByte });
        uno.RunCycles(2000);
        Assert.Equal(taken, 0 < uno.Cpu.Data[20]);
    }

    [Theory(DisplayName = "Lock bits: BLB12:11 modes 3 and 4 disable interrupts in the boot loader section with the vectors in the application section")]
    [InlineData(0xFF, true)] // mode 1
    [InlineData(0xEF, true)] // mode 2
    [InlineData(0xCF, false)] // mode 3
    [InlineData(0xDF, false)] // mode 4
    public void BootLockDisablesInterrupts(int lockByte, bool taken)
    {
        var uno = Load("""
              jmp 0x7E00          ; not used: BOOTRST starts the program at 0x7E00
              .org 0x40           ; the Timer0 overflow vector in the application section
              inc r20
              reti
              .org 0x7E00
              clr r20
              ldi r16, 0x01
              sts 0x6E, r16       ; TIMSK0: TOIE0
              out 0x25, r16       ; TCCR0B: no prescaling
              sei
        loop:
              rjmp loop
        """, new AvrFuses { High = 0xDE, Lock = (byte)lockByte }); // BOOTRST: reset to 0x3F00
        uno.RunCycles(2000);
        Assert.Equal(taken, 0 < uno.Cpu.Data[20]);
    }

    /// <summary>Erases the page at byte address 0x0100, loads 0x1234 into its first word, writes it, and reads the low
    /// fuse with RFLB (into r23) and signature byte 1 with RSIG (into r24); SPM runs from address 0, as a part without
    /// a boot loader section allows.</summary>
    private const string NoBootSectionProgram = """
              ldi r30, 0x00
              ldi r31, 0x01       ; Z: byte address 0x0100
              ldi r20, 0x03       ; PGERS | SPMEN
              rcall spm_do
              ldi r16, 0x34
              mov r0, r16
              ldi r16, 0x12
              mov r1, r16
              ldi r20, 0x01       ; SPMEN: load the buffer
              rcall spm_do
              ldi r20, 0x05       ; PGWRT | SPMEN
              rcall spm_do
              ldi r30, 0x00
              ldi r31, 0x00
              ldi r20, 0x09       ; RFLB (BLBSET) | SPMEN
              out 0x37, r20
              lpm r23, Z          ; Z = 0: the low fuse
              ldi r30, 0x02
              ldi r20, 0x21       ; RSIG (SIGRD) | SPMEN
              out 0x37, r20
              lpm r24, Z          ; Z = 2: signature byte 1
              break
        """;

    [Fact(DisplayName = "SPM on the ATtiny85 with SELFPRGEN programmed: SPM runs from address 0, a page erase and write halt the CPU for up to 4.5 ms, and RFLB and RSIG read the fuses and signature")]
    public void Attiny85()
    {
        var tiny = new AttinyX5Chip(fuses: AvrChipConfigs.Attiny85.DefaultFuses with { Low = 0xE2, Extended = 0xFE });
        var result = AvrAssembler.Assemble(NoBootSectionProgram + "\n" + SpmRoutine);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        tiny.LoadProgram(result.ToBinary());
        long start = tiny.Cpu.Cycles;
        long end = start + 400_000;
        while (TestUtilities.BreakOpcode != tiny.Cpu.ProgramWord(tiny.Cpu.PC) && tiny.Cpu.Cycles < end)
        {
            tiny.Step();
        }
        Assert.Equal(TestUtilities.BreakOpcode, tiny.Cpu.ProgramWord(tiny.Cpu.PC));
        Assert.Equal(0x1234, tiny.Cpu.ProgramMemory[0x80]);
        Assert.True(tiny.Cpu.Cycles - start >= 2 * (long)(4.5e-3 * 8e6)); // the erase and the write halted the CPU
        Assert.Equal(tiny.Fuses.Low, tiny.Cpu.Data[23]);
        Assert.Equal(0x93, tiny.Cpu.Data[24]);
        Assert.Equal(0, tiny.Cpu.Data[0x57] & 0x80); // no SPMIE: bit 7 is reserved
    }

    [Fact(DisplayName = "SPM on the ATmega48PA with SELFPRGEN programmed: with no boot loader section, SPM runs from address 0 and halts the CPU; BLBSET only reads")]
    public void Atmega48pa()
    {
        var chip = new Atmega328pChip(16_000_000, AvrChipConfigs.Atmega48,
            AvrChipConfigs.Atmega48.DefaultFuses with { Extended = 0xFE });
        var result = AvrAssembler.Assemble(NoBootSectionProgram + "\n" + SpmRoutine);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        long end = chip.Cpu.Cycles + 400_000;
        while (TestUtilities.BreakOpcode != chip.Cpu.ProgramWord(chip.Cpu.PC) && chip.Cpu.Cycles < end)
        {
            chip.Step();
        }
        Assert.Equal(TestUtilities.BreakOpcode, chip.Cpu.ProgramWord(chip.Cpu.PC));
        Assert.Equal(0x1234, chip.Cpu.ProgramMemory[0x80]);
        Assert.Equal(chip.Fuses.Low, chip.Cpu.Data[23]);
        Assert.Equal(0x92, chip.Cpu.Data[24]);
        Assert.Equal(0xFF, chip.SelfProgramming!.LockBits);
    }

    [Theory(DisplayName = "SPM with RFLB on the ATtiny25/45/85 writes the lock bits as the ATtiny85 measured: the CPU runs on, SPMEN stays set for the write, and LPM then reads LB2 with LB1")]
    [InlineData(nameof(AvrChipConfigs.Attiny85))]
    [InlineData(nameof(AvrChipConfigs.Attiny45))]
    [InlineData(nameof(AvrChipConfigs.Attiny25))]
    public void AttinyX5LockBits(string chipName)
    {
        var config = (AvrChipConfig)typeof(AvrChipConfigs).GetField(chipName)!.GetValue(null)!;
        RunLockBits(new AttinyX5Chip(config));
    }

    [Theory(DisplayName = "SPM with RFLB on the ATtiny2313A and ATtiny4313 writes the lock bits as an ATtiny2313A measured, with SELFPRGEN unprogrammed: the CPU runs on, SPMEN stays set for the write, and LPM then reads LB2 with LB1")]
    [InlineData(nameof(AvrChipConfigs.Attiny2313))]
    [InlineData(nameof(AvrChipConfigs.Attiny4313))]
    public void AttinyX313LockBits(string chipName)
    {
        var config = (AvrChipConfig)typeof(AvrChipConfigs).GetField(chipName)!.GetValue(null)!;
        RunLockBits(new AttinyX313Chip(config));
    }

    /// <summary>Writes lock mode 2 with SPM and RFLB on <paramref name="tiny"/>, and checks the lock bits before and
    /// after, and SPMCSR right after the SPM.</summary>
    private static void RunLockBits(AvrBoard tiny)
    {
        var result = AvrAssembler.Assemble("""
              ldi r30, 0x01
              ldi r31, 0x00
              ldi r20, 0x09       ; RFLB | SPMEN
              out 0x37, r20
              lpm r21, Z          ; the lock bits before
              ldi r16, 0xFE       ; LB1 programmed: lock mode 2
              mov r0, r16
              out 0x37, r20
              spm
              in r22, 0x37        ; SPMCSR right after
            wait:
              in r16, 0x37
              sbrc r16, 0
              rjmp wait
              out 0x37, r20
              lpm r23, Z          ; the lock bits after
              break
            """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        tiny.LoadProgram(result.ToBinary());
        long start = tiny.Cpu.Cycles;
        while (TestUtilities.BreakOpcode != tiny.Cpu.ProgramWord(tiny.Cpu.PC) && tiny.Cpu.Cycles < start + 100_000)
        {
            tiny.Step();
        }
        Assert.Equal(TestUtilities.BreakOpcode, tiny.Cpu.ProgramWord(tiny.Cpu.PC));
        Assert.Equal(0xFF, tiny.Cpu.Data[21]);
        Assert.Equal(0x09, tiny.Cpu.Data[22]);
        Assert.Equal(0xFC, tiny.Cpu.Data[23]);
        Assert.Equal(0xFE, tiny.SelfProgramming!.LockBits); // what a programmer reads
    }

    /// <summary>Erases the page at byte address 0x0780 of an ATtiny2313A whose first word holds 0x2211, loads 0xA5F0
    /// into the buffer, and writes the page, timing each step in r18:r17 (erase) and r20:r19 (write) with
    /// Timer/Counter1 at the CPU clock / 8.</summary>
    private const string Attiny2313aPageProgram = """
              ldi r16, 0x02
              out 0x2E, r16       ; TCCR1B: CK/8
              ldi r30, 0x80
              ldi r31, 0x07       ; Z: byte address 0x0780
              in r21, 0x2C        ; TCNT1L
              in r22, 0x2D
              ldi r20, 0x03       ; PGERS | SPMEN
              out 0x37, r20
              spm
              in r17, 0x2C
              in r18, 0x2D
              sub r17, r21
              sbc r18, r22
              ldi r16, 0xF0
              mov r0, r16
              ldi r16, 0xA5
              mov r1, r16
              ldi r20, 0x01       ; SPMEN: load the buffer
              out 0x37, r20
              spm
              in r21, 0x2C
              in r22, 0x2D
              ldi r20, 0x05       ; PGWRT | SPMEN
              out 0x37, r20
              spm
              in r19, 0x2C
              in r20, 0x2D
              sub r19, r21
              sbc r20, r22
              break
        """;

    [Theory(DisplayName = "SPM on the ATtiny2313A, as measured: with SELFPRGEN unprogrammed a page erase and write do nothing and the CPU runs on; programmed, each halts the CPU for 34168 cycles at 8 MHz (4.271 ms)")]
    [InlineData(0xFF)]
    [InlineData(0xFE)]
    public void Attiny2313aPageTimes(int extended)
    {
        var config = AvrChipConfigs.Attiny2313;
        var tiny = new AttinyX313Chip(config, 8_000_000, config.DefaultFuses with { Extended = (byte)extended });
        var result = AvrAssembler.Assemble(Attiny2313aPageProgram);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        tiny.LoadProgram(result.ToBinary());
        tiny.Cpu.ProgramMemory[0x3C0] = 0x2211;
        long end = tiny.Cpu.Cycles + 200_000;
        while (TestUtilities.BreakOpcode != tiny.Cpu.ProgramWord(tiny.Cpu.PC) && tiny.Cpu.Cycles < end)
        {
            tiny.Step();
        }
        Assert.Equal(TestUtilities.BreakOpcode, tiny.Cpu.ProgramWord(tiny.Cpu.PC));
        int erase = tiny.Cpu.Data[17] | (tiny.Cpu.Data[18] << 8);
        int write = tiny.Cpu.Data[19] | (tiny.Cpu.Data[20] << 8);
        if (0xFF == extended)
        {
            Assert.Equal(0x2211, tiny.Cpu.ProgramMemory[0x3C0]);
            Assert.True(10 > erase && 10 > write, $"erase {erase}, write {write}");
        }
        else
        {
            Assert.Equal(0xA5F0, tiny.Cpu.ProgramMemory[0x3C0]);
            Assert.InRange(erase, 34168 / 8, 34168 / 8 + 2);
            Assert.InRange(write, 34168 / 8, 34168 / 8 + 2);
        }
    }
}
