// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Enumeration follows esp32sim (esp-soc/src/usb_host.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia
// Fiumara, MIT License.

namespace UBoardSim.Esp32.Usb;

/// <summary>
/// A USB host on the far side of the cable, written as a routine that runs inside the simulation: it waits for time to
/// pass or for the link to finish a request, so the program on the chip runs while the host waits. The controller
/// calls <see cref="Poll"/> whenever the link or the host has work.
/// </summary>
public abstract class UsbHostPort
{
    /// <summary>What the routine waits for: a tick, or the completion of the request it submitted (cancelled at the
    /// deadline if one is given).</summary>
    protected readonly record struct Wait(ulong? Until, bool ForCompletion, ulong? Deadline = null);

    IEnumerator<Wait>? routine;
    Wait current;

    /// <summary>The cable the host is plugged into, or null.</summary>
    public UsbLink? Link { get; private set; }

    /// <summary>Plugs the host into a cable, where its routine starts from its beginning.</summary>
    public void PlugInto(UsbLink link)
    {
        Link = link;
        Last = null;
        routine = null;
        current = default;
    }

    /// <summary>The cable was pulled out, in the middle of whatever the host was doing.</summary>
    public virtual void Unplugged() => Link = null;

    /// <summary>The completion that resumed the routine.</summary>
    protected UsbCompletion? Last { get; private set; }

    public Action<string>? Log { get; set; }

    protected abstract IEnumerable<Wait> Routine();

    protected void Say(string message) => Log?.Invoke($"[usb-host] {Link!.TicksToNs(Link.Now) / 1e9:F3}s {message}");

    protected ulong Ticks(ulong ns) => Link!.NsToTicks(ns);

    protected Wait Sleep(ulong ns) => new(Link!.Now + Ticks(ns), false);

    protected Wait Submit(UsbRequest request, ulong? timeoutNs = null)
    {
        Link!.Submit(request);
        return new Wait(null, true, null == timeoutNs ? null : Link.Now + Ticks(timeoutNs.Value));
    }

    /// <summary>The routine's next wake-up tick, or null if it waits only for a completion.</summary>
    public ulong? WakeAt => current.ForCompletion ? current.Deadline : current.Until;

    public bool Due(ulong now) => null == routine || (WakeAt is ulong t && t <= now);

    /// <summary>Resumes the routine as far as it can go now. True if it submitted work for the link.</summary>
    public bool Poll(ulong now)
    {
        routine ??= Routine().GetEnumerator();
        bool submitted = false;
        for (int guard = 0; 1000 > guard; ++guard)
        {
            if (current.ForCompletion)
            {
                if (Link!.TakeCompletion() is not { } completion)
                {
                    if (current.Deadline is ulong d && d <= now) { Link.Cancel(); continue; }
                    return submitted;
                }
                Last = completion;
            }
            else if (current.Until is ulong until && until > now) return submitted;
            if (!routine.MoveNext()) { current = new Wait(null, false); return submitted; }
            current = routine.Current;
            submitted |= current.ForCompletion;
        }
        return submitted;
    }

    protected static byte[] SetupPacket(byte requestType, byte request, int value, int index, int length) =>
        [requestType, request, (byte)value, (byte)(value >> 8), (byte)index, (byte)(index >> 8), (byte)length, (byte)(length >> 8)];
}
