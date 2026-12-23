// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Core.Debugging;

/// <summary>
/// GDB's protocol for a chip whose architecture its program decides, as the RP2350's does: each time a debugger attaches,
/// <paramref name="select"/> gives the stub for the cores the chip then runs. A debugger that attaches before the boot ROM
/// has changed the architecture sees the cores the chip started with, and has to connect again.
/// </summary>
public sealed class SelectedGdbStub(Func<IGdbStub> select) : IGdbStub
{
    private IGdbStub? selected;

    private IGdbStub Selected => selected ??= select();

    public void Attach()
    {
        selected = select();
        selected.Attach();
    }

    public void Detach() => Selected.Detach();

    public void Interrupt() => Selected.Interrupt();

    public string? Handle(string packet) => Selected.Handle(packet);

    public string? TakeStopReply() => Selected.TakeStopReply();
}
