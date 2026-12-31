// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

internal static class UcsimExplanations
{
    /// <summary>What uCSim says about the last step, or "".</summary>
    public static string ExplainLastStepText(this IProcessor processor) => processor.ExplainLastStep()?.Text ?? "";

    /// <summary>The same without the last sentence, which tells the cycles and the pipeline's part (UcsimAnalogTests checks it).</summary>
    public static string ExplainLastOperation(this IProcessor processor) =>
        System.Text.RegularExpressions.Regex.Replace(processor.ExplainLastStepText(), @" \d+ cycles?: [^.]*\.$", "");
}
