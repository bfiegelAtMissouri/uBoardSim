// SPDX-License-Identifier: MIT
// Ported from avr8js, src/utils/assembler.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace ATMegaSim.Tests;

public class TestAssemblerTests
{
    private static byte[] Bytes(string hex)
    {
        var result = new byte[hex.Length / 2];
        for (int i = 0; i < hex.Length; i += 2)
        {
            result[i / 2] = byte.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        return result;
    }

    [Fact(DisplayName = "AVR assembler: should assemble ADD instruction")]
    public void ShouldAssembleAddInstruction()
    {
        var result = TestAssembler.Assemble("ADD r16, r11");
        Assert.Equal(Bytes("0b0d"), result.Bytes);
        Assert.Empty(result.Errors);
        var line = Assert.Single(result.Lines);
        Assert.Equal(new AssembledLine(1, "ADD r16, r11", 0, line.Words), line);
        Assert.Equal(["0d0b"], line.Words);
        Assert.Empty(result.Labels);
    }

    [Fact(DisplayName = "AVR assembler: should support labels")]
    public void ShouldSupportLabels()
    {
        Assert.Equal(Bytes("0c940000"), TestAssembler.Assemble("loop: JMP loop").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should support mutli-line programs")]
    public void ShouldSupportMutliLinePrograms()
    {
        string input = """

              start: 
              LDI r16, 15
              EOR r16, r0
              BREQ start

            """;
        Assert.Equal(Bytes("0fe00025e9f3"), TestAssembler.Assemble(input).Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should successfully assemble an empty program")]
    public void ShouldSuccessfullyAssembleAnEmptyProgram()
    {
        var result = TestAssembler.Assemble("");
        Assert.Empty(result.Bytes);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Lines);
        Assert.Empty(result.Labels);
    }

    [Fact(DisplayName = "AVR assembler: should return an empty byte array in case of program error")]
    public void ShouldReturnAnEmptyByteArrayInCaseOfProgramError()
    {
        var result = TestAssembler.Assemble("LDI r15, 20");
        Assert.Empty(result.Bytes);
        Assert.Equal(["Line 0: Rd out of range: 16<>31"], result.Errors);
        Assert.Empty(result.Lines);
        Assert.Empty(result.Labels);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ADC r0, r1`")]
    public void ShouldCorrectlyAssembleAdcR0R1()
    {
        Assert.Equal(Bytes("011c"), TestAssembler.Assemble("ADC r0, r1").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `BCLR 2`")]
    public void ShouldCorrectlyAssembleBclr2()
    {
        Assert.Equal(Bytes("a894"), TestAssembler.Assemble("BCLR 2").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `BLD r4, 7`")]
    public void ShouldCorrectlyAssembleBldR47()
    {
        Assert.Equal(Bytes("47f8"), TestAssembler.Assemble("BLD r4, 7").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `BRBC 0, +8`")]
    public void ShouldCorrectlyAssembleBrbc08()
    {
        Assert.Equal(Bytes("20f4"), TestAssembler.Assemble("BRBC 0, +8").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `BRBS 3, 92`")]
    public void ShouldCorrectlyAssembleBrbs392()
    {
        Assert.Equal(Bytes("73f1"), TestAssembler.Assemble("BRBS 3, 92").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `BRBS 3, -4`")]
    public void ShouldCorrectlyAssembleBrbs34()
    {
        Assert.Equal(Bytes("f3f3"), TestAssembler.Assemble("BRBS 3, -4").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble BREQ with forward label target")]
    public void ShouldCorrectlyAssembleBreqWithForwardLabelTarget()
    {
        Assert.Equal(Bytes("01f0"), TestAssembler.Assemble("BREQ next \n next:").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble BRNE with forward label target")]
    public void ShouldCorrectlyAssembleBrneWithForwardLabelTarget()
    {
        Assert.Equal(Bytes("01f4"), TestAssembler.Assemble("BRNE next \n next:").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `CBI 0xc, 5`")]
    public void ShouldCorrectlyAssembleCbi0Xc5()
    {
        Assert.Equal(Bytes("6598"), TestAssembler.Assemble("CBI 0xc, 5").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `CALL 0xb8`")]
    public void ShouldCorrectlyAssembleCall0Xb8()
    {
        Assert.Equal(Bytes("0e945c00"), TestAssembler.Assemble("CALL 0xb8").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `CPC r27, r18`")]
    public void ShouldCorrectlyAssembleCpcR27R18()
    {
        Assert.Equal(Bytes("b207"), TestAssembler.Assemble("CPC r27, r18").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `CPC r24, r1`")]
    public void ShouldCorrectlyAssembleCpcR24R1()
    {
        Assert.Equal(Bytes("8105"), TestAssembler.Assemble("CPC r24, r1").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `CPI r26, 0x9`")]
    public void ShouldCorrectlyAssembleCpiR260X9()
    {
        Assert.Equal(Bytes("a930"), TestAssembler.Assemble("CPI r26, 0x9").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `CPSE r2, r3`")]
    public void ShouldCorrectlyAssembleCpseR2R3()
    {
        Assert.Equal(Bytes("2310"), TestAssembler.Assemble("CPSE r2, r3`").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ICALL`")]
    public void ShouldCorrectlyAssembleIcall()
    {
        Assert.Equal(Bytes("0995"), TestAssembler.Assemble("ICALL").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `IJMP`")]
    public void ShouldCorrectlyAssembleIjmp()
    {
        Assert.Equal(Bytes("0994"), TestAssembler.Assemble("IJMP").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `IN r5, 0xb`")]
    public void ShouldCorrectlyAssembleInR50Xb()
    {
        Assert.Equal(Bytes("5bb0"), TestAssembler.Assemble("IN r5, 0xb").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `INC r5`")]
    public void ShouldCorrectlyAssembleIncR5()
    {
        Assert.Equal(Bytes("5394"), TestAssembler.Assemble("INC r5").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `JMP 0xb8`")]
    public void ShouldCorrectlyAssembleJmp0Xb8()
    {
        Assert.Equal(Bytes("0c945c00"), TestAssembler.Assemble("JMP 0xb8").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LAC r19`")]
    public void ShouldCorrectlyAssembleLacR19()
    {
        Assert.Equal(Bytes("3693"), TestAssembler.Assemble("LAC Z, r19").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LAS Z, r17`")]
    public void ShouldCorrectlyAssembleLasZR17()
    {
        Assert.Equal(Bytes("1593"), TestAssembler.Assemble("LAS Z, r17").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LAT Z, r0`")]
    public void ShouldCorrectlyAssembleLatZR0()
    {
        Assert.Equal(Bytes("0792"), TestAssembler.Assemble("LAT Z, r0").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LDI r28, 0xff`")]
    public void ShouldCorrectlyAssembleLdiR280Xff()
    {
        Assert.Equal(Bytes("cfef"), TestAssembler.Assemble("LDI r28, 0xff").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LDS r5, 0x150`")]
    public void ShouldCorrectlyAssembleLdsR50X150()
    {
        Assert.Equal(Bytes("50905001"), TestAssembler.Assemble("LDS r5, 0x150").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r1, X`")]
    public void ShouldCorrectlyAssembleLdR1X()
    {
        Assert.Equal(Bytes("1c90"), TestAssembler.Assemble("LD r1, X").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r17, X+`")]
    public void ShouldCorrectlyAssembleLdR17X()
    {
        Assert.Equal(Bytes("1d91"), TestAssembler.Assemble("LD r17, X+").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r1, -X`")]
    public void ShouldCorrectlyAssembleLdR1X2()
    {
        Assert.Equal(Bytes("1e90"), TestAssembler.Assemble("LD r1, -X").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r8, Y`")]
    public void ShouldCorrectlyAssembleLdR8Y()
    {
        Assert.Equal(Bytes("8880"), TestAssembler.Assemble("LD r8, Y").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r3, Y+`")]
    public void ShouldCorrectlyAssembleLdR3Y()
    {
        Assert.Equal(Bytes("3990"), TestAssembler.Assemble("LD r3, Y+").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r0, -Y`")]
    public void ShouldCorrectlyAssembleLdR0Y()
    {
        Assert.Equal(Bytes("0a90"), TestAssembler.Assemble("LD r0, -Y").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LDD r4, Y+2`")]
    public void ShouldCorrectlyAssembleLddR4Y2()
    {
        Assert.Equal(Bytes("4a80"), TestAssembler.Assemble("LDD r4, Y+2").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r5, Z`")]
    public void ShouldCorrectlyAssembleLdR5Z()
    {
        Assert.Equal(Bytes("5080"), TestAssembler.Assemble("LD r5, Z").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r7, Z+`")]
    public void ShouldCorrectlyAssembleLdR7Z()
    {
        Assert.Equal(Bytes("7190"), TestAssembler.Assemble("LD r7, Z+").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LD r0, -Z`")]
    public void ShouldCorrectlyAssembleLdR0Z()
    {
        Assert.Equal(Bytes("0290"), TestAssembler.Assemble("LD r0, -Z").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LDD r15, Z+31`")]
    public void ShouldCorrectlyAssembleLddR15Z31()
    {
        Assert.Equal(Bytes("f78c"), TestAssembler.Assemble("LDD r15, Z+31").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LPM`")]
    public void ShouldCorrectlyAssembleLpm()
    {
        Assert.Equal(Bytes("c895"), TestAssembler.Assemble("LPM").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LPM r2, Z`")]
    public void ShouldCorrectlyAssembleLpmR2Z()
    {
        Assert.Equal(Bytes("2490"), TestAssembler.Assemble("LPM r2, Z").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LPM r1, Z+`")]
    public void ShouldCorrectlyAssembleLpmR1Z()
    {
        Assert.Equal(Bytes("1590"), TestAssembler.Assemble("LPM r1, Z+").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `LSR r7`")]
    public void ShouldCorrectlyAssembleLsrR7()
    {
        Assert.Equal(Bytes("7694"), TestAssembler.Assemble("LSR r7").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `MOV r7, r8`")]
    public void ShouldCorrectlyAssembleMovR7R8()
    {
        Assert.Equal(Bytes("782c"), TestAssembler.Assemble("MOV r7, r8").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `MOVW r26, r22`")]
    public void ShouldCorrectlyAssembleMovwR26R22()
    {
        Assert.Equal(Bytes("db01"), TestAssembler.Assemble("MOVW r26, r22").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `MUL r5, r6`")]
    public void ShouldCorrectlyAssembleMulR5R6()
    {
        Assert.Equal(Bytes("569c"), TestAssembler.Assemble("MUL r5, r6").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `MULS r18, r19`")]
    public void ShouldCorrectlyAssembleMulsR18R19()
    {
        Assert.Equal(Bytes("2302"), TestAssembler.Assemble("MULS r18, r19").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `MULSU r16, r17`")]
    public void ShouldCorrectlyAssembleMulsuR16R17()
    {
        Assert.Equal(Bytes("0103"), TestAssembler.Assemble("MULSU r16, r17").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `NEG r20`")]
    public void ShouldCorrectlyAssembleNegR20()
    {
        Assert.Equal(Bytes("4195"), TestAssembler.Assemble("NEG r20").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `NOP`")]
    public void ShouldCorrectlyAssembleNop()
    {
        Assert.Equal(Bytes("0000"), TestAssembler.Assemble("NOP").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `OR r5, r2`")]
    public void ShouldCorrectlyAssembleOrR5R2()
    {
        Assert.Equal(Bytes("5228"), TestAssembler.Assemble("OR r5, r2").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ORI r22, 0x81`")]
    public void ShouldCorrectlyAssembleOriR220X81()
    {
        Assert.Equal(Bytes("6168"), TestAssembler.Assemble("ORI r22, 0x81").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `OUT 0x3f, r1`")]
    public void ShouldCorrectlyAssembleOut0X3FR1()
    {
        Assert.Equal(Bytes("1fbe"), TestAssembler.Assemble("OUT 0x3f, r1").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `POP r26`")]
    public void ShouldCorrectlyAssemblePopR26()
    {
        Assert.Equal(Bytes("af91"), TestAssembler.Assemble("POP r26").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `PUSH r11`")]
    public void ShouldCorrectlyAssemblePushR11()
    {
        Assert.Equal(Bytes("bf92"), TestAssembler.Assemble("PUSH r11").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `RCALL +6`")]
    public void ShouldCorrectlyAssembleRcall6()
    {
        Assert.Equal(Bytes("03d0"), TestAssembler.Assemble("RCALL +6").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `RCALL -4`")]
    public void ShouldCorrectlyAssembleRcall4()
    {
        Assert.Equal(Bytes("fedf"), TestAssembler.Assemble("RCALL -4").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `RET`")]
    public void ShouldCorrectlyAssembleRet()
    {
        Assert.Equal(Bytes("0895"), TestAssembler.Assemble("RET").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `RETI`")]
    public void ShouldCorrectlyAssembleReti()
    {
        Assert.Equal(Bytes("1895"), TestAssembler.Assemble("RETI").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `RJMP 2`")]
    public void ShouldCorrectlyAssembleRjmp2()
    {
        Assert.Equal(Bytes("01c0"), TestAssembler.Assemble("RJMP 2").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ROR r0`")]
    public void ShouldCorrectlyAssembleRorR0()
    {
        Assert.Equal(Bytes("0794"), TestAssembler.Assemble("ROR r0").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `SBCI r23, 3`")]
    public void ShouldCorrectlyAssembleSbciR233()
    {
        Assert.Equal(Bytes("7340"), TestAssembler.Assemble("SBCI r23, 3").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `SBI 0x0c, 5`")]
    public void ShouldCorrectlyAssembleSbi0X0C5()
    {
        Assert.Equal(Bytes("659a"), TestAssembler.Assemble("SBI 0x0c, 5").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `SBIS 0x0c, 5`")]
    public void ShouldCorrectlyAssembleSbis0X0C5()
    {
        Assert.Equal(Bytes("659b"), TestAssembler.Assemble("SBIS 0x0c, 5").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `SBIW r28, 2`")]
    public void ShouldCorrectlyAssembleSbiwR282()
    {
        Assert.Equal(Bytes("2297"), TestAssembler.Assemble("SBIW r28, 2").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `SLEEP`")]
    public void ShouldCorrectlyAssembleSleep()
    {
        Assert.Equal(Bytes("8895"), TestAssembler.Assemble("SLEEP").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `SPM`")]
    public void ShouldCorrectlyAssembleSpm()
    {
        Assert.Equal(Bytes("e895"), TestAssembler.Assemble("SPM").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `SPM Z+`")]
    public void ShouldCorrectlyAssembleSpmZ()
    {
        Assert.Equal(Bytes("f895"), TestAssembler.Assemble("SPM Z+").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `STS 0x151, r31`")]
    public void ShouldCorrectlyAssembleSts0X151R31()
    {
        Assert.Equal(Bytes("f0935101"), TestAssembler.Assemble("STS 0x151, r31").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST X, r1`")]
    public void ShouldCorrectlyAssembleStXR1()
    {
        Assert.Equal(Bytes("1c92"), TestAssembler.Assemble("ST X, r1").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST X+, r1`")]
    public void ShouldCorrectlyAssembleStXR12()
    {
        Assert.Equal(Bytes("1d92"), TestAssembler.Assemble("ST X+, r1").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST -X, r17`")]
    public void ShouldCorrectlyAssembleStXR17()
    {
        Assert.Equal(Bytes("1e93"), TestAssembler.Assemble("ST -X, r17").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST Y, r2`")]
    public void ShouldCorrectlyAssembleStYR2()
    {
        Assert.Equal(Bytes("2882"), TestAssembler.Assemble("ST Y, r2").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST Y+, r1`")]
    public void ShouldCorrectlyAssembleStYR1()
    {
        Assert.Equal(Bytes("1992"), TestAssembler.Assemble("ST Y+, r1").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST -Y, r1`")]
    public void ShouldCorrectlyAssembleStYR12()
    {
        Assert.Equal(Bytes("1a92"), TestAssembler.Assemble("ST -Y, r1").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `STD Y+17, r0`")]
    public void ShouldCorrectlyAssembleStdY17R0()
    {
        Assert.Equal(Bytes("098a"), TestAssembler.Assemble("STD Y+17, r0").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST Z, r16`")]
    public void ShouldCorrectlyAssembleStZR16()
    {
        Assert.Equal(Bytes("0083"), TestAssembler.Assemble("ST Z, r16").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST Z+, r0`")]
    public void ShouldCorrectlyAssembleStZR0()
    {
        Assert.Equal(Bytes("0192"), TestAssembler.Assemble("ST Z+, r0").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `ST -Z, r16`")]
    public void ShouldCorrectlyAssembleStZR162()
    {
        Assert.Equal(Bytes("0293"), TestAssembler.Assemble("ST -Z, r16").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `STD Z+1, r0`")]
    public void ShouldCorrectlyAssembleStdZ1R0()
    {
        Assert.Equal(Bytes("0182"), TestAssembler.Assemble("STD Z+1, r0").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `SWAP r1`")]
    public void ShouldCorrectlyAssembleSwapR1()
    {
        Assert.Equal(Bytes("1294"), TestAssembler.Assemble("SWAP r1").Bytes);
    }

    [Fact(DisplayName = "AVR assembler: should correctly assemble `XCH Z, r21`")]
    public void ShouldCorrectlyAssembleXchZR21()
    {
        Assert.Equal(Bytes("5493"), TestAssembler.Assemble("XCH Z, r21").Bytes);
    }
}
