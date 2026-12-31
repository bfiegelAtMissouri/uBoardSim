// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>The voltages applied to the chip's analog pins from outside, and what the pipeline did in the last instruction.</summary>
public abstract partial class ReplayedProcessor<TSelf>
{
    /// <summary>The voltage on each analog pin, or null for a pin that nothing has been connected to.</summary>
    private double?[] volts = [];

    public virtual IReadOnlyList<AnalogInput> AnalogInputs => [];

    public double AnalogVoltage(int input) => volts[input] ?? 0;

    public void SetAnalogVoltage(int input, double value)
    {
        double limited = Math.Clamp(value, 0, AnalogInputs[input].HighestVolts);
        Change(processor => processor.ApplyVoltage(input, limited));
        ClearHistory();
    }

    /// <summary>Puts a voltage on a pin of the chip, for its analog and its digital input.</summary>
    protected virtual void PutVoltage(int input, double value)
    {
    }

    protected void ApplyVoltage(int input, double value)
    {
        volts[input] = value;
        PutVoltage(input, value);
    }

    /// <summary>What is connected to the chip from outside and stays when the program starts again.</summary>
    private IEnumerable<Action<TSelf>> AppliedFromOutside() => volts.Select((value, input) => (value, input)).Where(one => one.value is not null)
        .Select(one => (Action<TSelf>)(processor => processor.ApplyVoltage(one.input, one.value!.Value)));

    /// <summary>The clock cycles of an instruction, and what the pipeline, which fetches ahead, did in them;
    /// <paramref name="severalFetched"/> for a pipeline with more than one stage before the execution, and
    /// <paramref name="flashWaitFrom"/> the cycles that no instruction takes unless the flash cache misses.</summary>
    protected static string PipelineText(long cycles, bool wentElsewhere, bool severalFetched = false, long flashWaitFrom = long.MaxValue)
    {
        string count = 1 == cycles ? " 1 cycle" : $" {cycles} cycles";
        if (flashWaitFrom <= cycles) return count + ": most of them went by waiting for flash, for the cache did not have what the CPU needed.";
        return count + (wentElsewhere ? severalFetched ? ": the instructions after it, already fetched, were dropped, and others were fetched." : ": the instruction after it, already fetched, was dropped, and another was fetched."
            : 1 == cycles ? ": the next instruction was fetched while this one executed."
            : ": the next instruction, already fetched, waited for this one to finish.");
    }
}
