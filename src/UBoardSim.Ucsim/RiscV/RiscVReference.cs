// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>The RISC-V instruction reference (<see cref="RiscVInstructionHelp"/>). RISC-V has no flags.</summary>
public sealed class RiscVReference : GnuReference
{
    public static RiscVReference Instance { get; } = new();

    private RiscVReference() : base(RiscVInstructionHelp.Docs, RiscVInstructionHelp.Directives)
    {
    }

    public override IReadOnlyList<GuideTopic> Guide => RiscVGuide.Topics;

    public override IReadOnlyList<ReferenceTopic> Syntax => RiscVInstructionHelp.Syntax;

    public override IReadOnlyList<ReferenceTopic> AddressingModes => RiscVInstructionHelp.AddressingModes;

    public override string SearchHint => "Search: LW, .data, branch, stack...";

    protected override string? KeyOf(string mnemonic) => RiscVInstructionHelp.KeyOf(mnemonic);

    protected override string AliasesOf(string name) => name switch { "LA" => "LLA", "MV" => "MOVE", _ => "" };

    protected override byte[] Code(string example)
    {
        string? label = LabelOf(example) is { } word && null == RiscVAssembler.CsrNumber(word) ? word : null;
        var result = RiscVAssembler.Assemble($" {example}\n{(null != label ? label + ":" : "")}\n", RiscVProcessor.Layout);
        return result.Succeeded ? result.Listing[0].Bytes : [];
    }

    protected override string OpcodeText(byte[] code) => RiscVProcessor.OpcodeText(code);
}
