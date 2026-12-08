// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: IEEE Std 1364-2005, section 18 (Value change dump (VCD) files).

using System.Globalization;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Debugging;

/// <summary>A change of level on a recorded pin.</summary>
/// <param name="Cycle">The CPU cycle of the change.</param>
/// <param name="Pin">The pin's index in <see cref="PinRecorder.Pins"/>.</param>
/// <param name="High">The new level.</param>
public readonly record struct PinTransition(long Cycle, int Pin, bool High);

/// <summary>
/// A logic analyzer on board pins: records each change of level (the level on the wire, as the PINx register reads
/// it, whether the microcontroller or a part drives it) with its CPU cycle, and writes the recording as a VCD file,
/// which GTKWave and other waveform viewers open.
/// </summary>
public sealed class PinRecorder
{
    private readonly AvrCpu cpu;
    private readonly long clockHz;
    private readonly List<PinTransition> transitions = [];

    /// <summary>The time of each transition, in nanoseconds of the board's clock.</summary>
    private readonly List<double> transitionNanos = [];

    private readonly Func<double> nanos;
    private double startNanos;
    private readonly bool[] startLevels;
    private long startCycle;

    /// <param name="cpu">The board's CPU, for the cycle count.</param>
    /// <param name="clockHz">The CPU clock frequency, for the times in the VCD file.</param>
    /// <param name="pins">The pins to record.</param>
    /// <param name="timeNanos">The board's time in nanoseconds (<see cref="Peripherals.AvrClock.TimeNanos"/>), which
    /// follows CLKPR; null to time the changes at <paramref name="clockHz"/>.</param>
    public PinRecorder(AvrCpu cpu, long clockHz, IEnumerable<AvrDigitalPin> pins, Func<double>? timeNanos = null)
    {
        this.cpu = cpu;
        this.clockHz = clockHz;
        nanos = timeNanos ?? (() => cpu.Cycles * 1e9 / clockHz);
        Pins = pins.ToArray();
        startLevels = new bool[Pins.Count];
        for (int index = 0; Pins.Count > index; ++index)
        {
            int pinIndex = index;
            var pin = Pins[index];
            pin.Port.PinChanged += (bit, high) =>
            {
                if (pin.Bit == bit)
                {
                    transitions.Add(new PinTransition(cpu.Cycles, pinIndex, high));
                    transitionNanos.Add(nanos());
                }
            };
        }
        Clear();
    }

    /// <summary>The recorded pins.</summary>
    public IReadOnlyList<AvrDigitalPin> Pins { get; }

    /// <summary>The changes of level since the start of the recording, in order.</summary>
    public IReadOnlyList<PinTransition> Transitions => transitions;

    /// <summary>The level of each pin at the start of the recording.</summary>
    public IReadOnlyList<bool> StartLevels => startLevels;

    /// <summary>The cycle at the start of the recording.</summary>
    public long StartCycle => startCycle;

    /// <summary>Starts the recording again from now.</summary>
    public void Clear()
    {
        transitions.Clear();
        transitionNanos.Clear();
        startCycle = cpu.Cycles;
        startNanos = nanos();
        for (int index = 0; Pins.Count > index; ++index)
        {
            startLevels[index] = Pins[index].Port.PinLevel(Pins[index].Bit);
        }
    }

    /// <summary>
    /// Writes the recording as a value change dump (VCD): one 1-bit wire per pin, named as the board names it, with
    /// times in picoseconds from the start of the recording.
    /// </summary>
    public void WriteVcd(TextWriter writer, string moduleName = "board")
    {
        writer.Write("$version uBoardSim $end\n");
        writer.Write("$timescale 1 ps $end\n");
        writer.Write($"$scope module {moduleName} $end\n");
        for (int index = 0; Pins.Count > index; ++index)
        {
            writer.Write($"$var wire 1 {Code(index)} {Pins[index].Name} $end\n");
        }
        writer.Write("$upscope $end\n");
        writer.Write("$enddefinitions $end\n");
        writer.Write("#0\n$dumpvars\n");
        for (int index = 0; Pins.Count > index; ++index)
        {
            writer.Write($"{(startLevels[index] ? '1' : '0')}{Code(index)}\n");
        }
        writer.Write("$end\n");
        long lastTime = 0;
        for (int index = 0; transitions.Count > index; ++index)
        {
            var transition = transitions[index];
            long time = (long)Math.Round((transitionNanos[index] - startNanos) * 1e3);
            if (time != lastTime)
            {
                writer.Write($"#{time.ToString(CultureInfo.InvariantCulture)}\n");
                lastTime = time;
            }
            writer.Write($"{(transition.High ? '1' : '0')}{Code(transition.Pin)}\n");
        }
    }

    /// <summary>The time of <paramref name="cycles"/> CPU cycles in picoseconds at the clock frequency given to the
    /// constructor.</summary>
    public long Picoseconds(long cycles) => (long)Math.Round(cycles * 1e12 / clockHz);

    /// <summary>The VCD identifier of pin <paramref name="index"/>: printable characters from '!', then two of them.</summary>
    private static string Code(int index)
    {
        const int First = '!', Count = '~' - '!' + 1;
        return Count > index
            ? ((char)(First + index)).ToString()
            : $"{(char)(First + index / Count - 1)}{(char)(First + index % Count)}";
    }
}
