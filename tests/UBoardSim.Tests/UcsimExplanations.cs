// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

internal static class UcsimExplanations
{
    /// <summary>What uCSim says about the last step, or "".</summary>
    public static string ExplainLastStepText(this IProcessor processor) => processor.ExplainLastStep()?.Text ?? "";
}
