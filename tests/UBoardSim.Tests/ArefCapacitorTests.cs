// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The capacitor on the AREF pin of the Uno and the Mega, checked against readings from real boards
/// (tests/Sketches/HardwareProbe): the bandgap channel converted right after changing the reference from AVCC to the
/// internal 1.1 V and back. The datasheet says only that the first conversion after a reference change may be
/// inaccurate; on the boards, the capacitor takes milliseconds to settle.
/// </summary>
public class ArefCapacitorTests
{
    private const int ADCL = 0x78, ADCSRA = 0x7A, ADMUX = 0x7C;
    private const byte AdcOn = 0x87; // ADEN, prescaler 128: a 125 kHz ADC clock

    // (microseconds after the change, the board's result), every other reading of HardwareProbe's output.
    private static readonly (int Micros, int Result)[] UnoTo1V1 =
    [
        (8, 210), (228, 224), (452, 240), (676, 258), (900, 280), (1128, 304), (1356, 324), (1580, 348), (1808, 377),
        (2036, 404), (2260, 433), (2488, 468), (2716, 500), (2940, 537), (3164, 575), (3388, 615), (3612, 659),
        (3836, 707), (4060, 757), (4284, 810), (4508, 863), (4732, 927), (4956, 991), (5180, 1023), (5404, 1023),
    ];

    private static readonly (int Micros, int Result)[] UnoToAvcc =
        [(4, 451), (236, 266), (464, 225), (688, 219), (912, 218)];

    private static readonly (int Micros, int Result)[] MegaTo1V1 =
    [
        (12, 208), (240, 224), (464, 248), (692, 278), (920, 304), (1144, 333), (1372, 368), (1600, 398), (1824, 433),
        (2052, 472), (2280, 510), (2504, 552), (2728, 597), (2952, 645), (3176, 697), (3400, 751), (3624, 811),
        (3848, 875), (4072, 943), (4296, 1015), (4520, 1023),
    ];

    private static readonly (int Micros, int Result)[] MegaToAvcc =
        [(4, 446), (232, 262), (456, 220), (680, 217), (904, 216)];

    /// <summary>
    /// Converts the bandgap channel at each of <paramref name="readings"/>' times after selecting reference
    /// <paramref name="refs"/>, after AVCC or 1.1 V (<paramref name="before"/>) has settled, and checks each result
    /// against the board's, scaled by the settled readings (the simulator's bandgap is 1.1 V and AVCC 5 V exactly).
    /// </summary>
    private static void Check(AvrBoard board, byte bandgapMux, byte before, byte refs, (int Micros, int Result)[] readings,
        int boardSettled)
    {
        long cyclesPerMicro = board.CpuFrequencyHz / 1_000_000;
        board.Cpu.WriteData(ADMUX, (byte)(before | bandgapMux));
        board.Cpu.WriteData(ADCSRA, AdcOn);
        board.RunMilliseconds(30);
        Convert(board); // the first conversion (25 ADC clocks)
        long start = board.Cpu.Cycles;
        board.Cpu.WriteData(ADMUX, (byte)(refs | bandgapMux));
        foreach (var (micros, result) in readings)
        {
            board.RunCycles(start + micros * cyclesPerMicro - board.Cpu.Cycles);
            int simulated = Convert(board);
            double expected = Math.Min(1023, result * 225.0 / boardSettled);
            Assert.True(Math.Abs(simulated - expected) <= 25,
                $"{micros} us: simulated {simulated}, board {result} (scaled {expected:F0})");
        }
    }

    private static int Convert(AvrBoard board)
    {
        board.Cpu.WriteData(ADCSRA, (byte)(AdcOn | 0x40)); // ADSC
        while (0 != (board.Cpu.Data[ADCSRA] & 0x40))
        {
            board.RunCycles(16);
        }
        return board.Cpu.Data[ADCL] | (board.Cpu.Data[ADCL + 1] << 8);
    }

    [Fact(DisplayName = "AREF capacitor: on the Uno, AVCC to 1.1 V reads as the board did, rising to 1023 after about 5 ms")]
    public void UnoToInternal() => Check(new ArduinoUno(), 0x0E, 0x40, 0xC0, UnoTo1V1, 218);

    [Fact(DisplayName = "AREF capacitor: on the Uno, 1.1 V to AVCC reads as the board did, settling within 1 ms")]
    public void UnoToAvccReference() => Check(new ArduinoUno(), 0x0E, 0xC0, 0x40, UnoToAvcc, 218);

    [Fact(DisplayName = "AREF capacitor: on the Mega, AVCC to 1.1 V reads as the board did, rising to 1023 after about 4.4 ms")]
    public void MegaToInternal() => Check(new ArduinoMega2560(), 0x1E, 0x40, 0x80, MegaTo1V1, 215);

    [Fact(DisplayName = "AREF capacitor: on the Mega, 1.1 V to AVCC reads as the board did, settling within 1 ms")]
    public void MegaToAvccReference() => Check(new ArduinoMega2560(), 0x1E, 0x80, 0x40, MegaToAvcc, 215);

    [Fact(DisplayName = "AREF capacitor: without one (ArefCapacitor null), the first conversion after the change is exact")]
    public void IdealReference()
    {
        var uno = new ArduinoUno();
        uno.Adc!.ArefCapacitor = null;
        uno.Cpu.WriteData(ADMUX, 0x4E);
        uno.Cpu.WriteData(ADCSRA, AdcOn);
        Convert(uno);
        uno.Cpu.WriteData(ADMUX, 0xCE);
        Assert.Equal(1023, Convert(uno));
    }

    [Fact(DisplayName = "AREF capacitor: an external reference (REFS = 00) is the AREF voltage at once")]
    public void ExternalReference()
    {
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(ADMUX, 0xCE); // 1.1 V
        uno.Cpu.WriteData(ADCSRA, AdcOn);
        uno.RunMilliseconds(30);
        uno.Adc!.Aref = 2.2;
        uno.Cpu.WriteData(ADMUX, 0x0E); // AREF
        Convert(uno);
        Assert.Equal(512, Convert(uno));
    }
}
