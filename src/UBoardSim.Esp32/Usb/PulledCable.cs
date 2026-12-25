// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Usb;

/// <summary>What the device sees of a cable just pulled out: no more frames, and then no VBUS. Its routine runs on the link the computer had.</summary>
internal sealed class PulledCable : UsbHostPort
{
    /// <summary>Past the controller's early suspend (3 ms) and suspend (3.125 ms).</summary>
    private const ulong SuspendedNs = 4_000_000;

    protected override IEnumerable<Wait> Routine()
    {
        Link!.Cancel();
        Link.TakeCompletion();
        yield return Submit(new UsbRequest(UsbRequestKind.Suspend));
        yield return Sleep(SuspendedNs);
        yield return Submit(new UsbRequest(UsbRequestKind.Detach));
        while (true) yield return new Wait(null, false);
    }
}
