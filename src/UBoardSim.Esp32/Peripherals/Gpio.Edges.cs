// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 6 (IO MUX and GPIO Matrix): a pad's input goes to the matrix and the
// GPIO interrupts whether its output is enabled or not, so what a peripheral drives on a pin reaches what listens to it.

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The edges of the peripherals' output signals. A peripheral reports each level change of a signal that is
/// <see cref="Watched"/> with its age, the time since it happened: what follows the pin outside the chip
/// (<see cref="FollowedPins"/>, <see cref="SignalEdge"/>) sees it at once, and what listens to it inside (the pin's interrupt,
/// and the inputs named with <see cref="ListenOn"/>) sees it once all devices have counted the same time
/// (<see cref="Collect"/> and <see cref="Deliver"/>), in the order of the edges' times.
/// </summary>
public sealed partial class Gpio
{
    readonly HashSet<int> listeningInputs = [], answeringInputs = [];
    ulong answeringPins;
    readonly List<(double Age, int Order, int Pin, bool Level, bool Carried)> edges = [];
    readonly ulong[] watchedSignals = new ulong[8];
    bool routesChanged = true, collecting;
    ulong followedPins, listenedPins, carriedLevels, delivering;

    // While edges are delivered: the pins something outside the chip changed in the stretch, and their levels at the edge's time.
    ulong replayedPins, replayedLevels;
    double? reportAge;
    int watchVersion;

    /// <summary>Counts the changes of what is watched, so that a peripheral can keep the answer.</summary>
    public int WatchVersion
    {
        get
        {
            Refresh();
            return watchVersion;
        }
    }

    /// <summary>The pins whose levels something outside the chip follows, such as a breadboard's nets.</summary>
    public ulong FollowedPins
    {
        get => followedPins;
        set
        {
            if (value == followedPins) return;
            followedPins = value;
            routesChanged = true;
        }
    }

    /// <summary>Called with a connected output signal that changed and how long ago, in seconds, it did, for what follows the
    /// pins outside the chip.</summary>
    public Action<uint, double>? SignalEdge { get; set; }

    /// <summary>While an edge reaches <see cref="InputChanged"/>, how long ago it happened, in seconds.</summary>
    public double EdgeAge { get; private set; }

    /// <summary>Names the matrix's input signals whose edges a peripheral counts or times.</summary>
    public void ListenOn(params IEnumerable<int> signals)
    {
        foreach (int signal in signals) listeningInputs.Add(signal);
        routesChanged = true;
    }

    /// <summary>Ends what <see cref="ListenOn"/> began for a signal.</summary>
    public void StopListening(int signal)
    {
        listeningInputs.Remove(signal);
        routesChanged = true;
    }

    /// <summary>Names the input signals of a peripheral that answers their edges by itself, as an SPI slave does (<see cref="AnswersOn"/>).
    /// </summary>
    public void AnswerOn(IEnumerable<int> signals)
    {
        foreach (int signal in signals)
        {
            listeningInputs.Add(signal);
            answeringInputs.Add(signal);
        }
        routesChanged = true;
    }

    /// <summary>Ends what <see cref="AnswerOn"/> began.</summary>
    public void StopAnswering(IEnumerable<int> signals)
    {
        foreach (int signal in signals)
        {
            listeningInputs.Remove(signal);
            answeringInputs.Remove(signal);
        }
        routesChanged = true;
    }

    /// <summary>Whether a pin's edges bring an answer from a peripheral without the program: another chip that makes them may need it
    /// before its next edge.</summary>
    public bool AnswersOn(int pin)
    {
        Refresh();
        return 0 != (answeringPins & 1ul << pin);
    }

    /// <summary>Whether a peripheral is to report the edges of its output signal <paramref name="signal"/>: a pin carries it
    /// that something listens to or follows.</summary>
    public bool Watched(uint signal)
    {
        Refresh();
        return 0 != (watchedSignals[signal >> 6 & 7] & 1ul << (int)(signal & 63));
    }

    /// <summary>Which of the signals from <paramref name="first"/> are watched, a bit for each.</summary>
    public uint WatchedFrom(uint first, int count)
    {
        uint mask = 0;
        for (int n = 0; count > n; ++n)
            if (Watched(first + (uint)n)) mask |= 1u << n;
        return mask;
    }

    /// <summary>The output signal a pin carries: its IO MUX function's, or the matrix's.</summary>
    public uint CarriedSignal(int pin) => DirectOutput?.Invoke(pin) ?? OutputSignal(pin);

    void Refresh()
    {
        if (!routesChanged) return;
        routesChanged = false;
        ulong listened = typedPins | filteredPins, carriers = 0;
        foreach (int signal in listeningInputs)
        {
            if (InputPin(signal) is int pin and >= 0) listened |= 1ul << pin;
        }
        answeringPins = 0;
        foreach (int signal in answeringInputs)
            if (InputPin(signal) is int pin and >= 0) answeringPins |= 1ul << pin;
        Array.Clear(watchedSignals);
        for (int pin = 0; Matrix.PinCount > pin; ++pin)
        {
            uint signal = CarriedSignal(pin);
            if (!signalSources.ContainsKey(signal)) continue;
            ulong bit = 1ul << pin;
            carriers |= bit;
            if (0 != ((listened | followedPins) & bit)) watchedSignals[signal >> 6 & 7] |= 1ul << (int)(signal & 63);
        }
        ulong now = listened & carriers;
        // A pin that begins to be listened to starts from its level: that is no edge.
        for (ulong added = now & ~listenedPins; 0 != added; added &= added - 1) Carry(BitOperations.TrailingZeroCount(added));
        listenedPins = now;
        ++watchVersion;
    }

    void Carry(int pin)
    {
        ulong bit = 1ul << pin;
        carriedLevels = CarriedLevel(pin) ? carriedLevels | bit : carriedLevels & ~bit;
    }

    /// <summary>The level on a pin that carries a peripheral's signal and that nothing outside drives.</summary>
    bool CarriedLevel(int pin)
    {
        if (DrivenLevel(pin) is bool driven) return driven;
        ulong bit = 1ul << pin;
        // An open-drain output that releases the pin leaves it to the pulls, whatever GPIO_OUT holds.
        return OpenDrain(pin) ? 0 != ((PullUps | boardPullUps | heldPins | (FloatingHigh ? ~PullDowns : 0)) & bit) : Level(pin);
    }

    /// <summary>A peripheral's output signal may have changed its level, <paramref name="age"/> seconds ago.</summary>
    public void Report(uint signal, double age)
    {
        if (null != SignalEdge)
        {
            double? outer = reportAge;
            reportAge = age;
            SignalEdge(signal, age);
            reportAge = outer;
        }
        Refresh();
        for (ulong pins = listenedPins & ~externalMask; 0 != pins; pins &= pins - 1)
        {
            int pin = BitOperations.TrailingZeroCount(pins);
            if (signal != CarriedSignal(pin)) continue;
            // Driving a floating pin low takes its charge.
            if (0 != (heldPins & 1ul << pin) && false == DrivenLevel(pin))
            {
                heldPins &= ~(1ul << pin);
                Input &= ~(1ul << pin);
            }
            Enqueue(age, pin, CarriedLevel(pin), true);
        }
        if (!collecting) Deliver();
    }

    void Enqueue(double age, int pin, bool level, bool carried) => edges.Add((age, edges.Count, pin, level, carried));

    /// <summary>The devices begin to count a stretch of time: the edges they report wait until all have counted it.</summary>
    public void Collect() => collecting = true;

    /// <summary>All devices have counted the stretch: its edges reach what listens to them, the oldest first.</summary>
    public void Deliver()
    {
        collecting = false;
        DeliverEdges();
        if (0 != unsettledPins) SettleFilters();
    }

    void DeliverEdges()
    {
        if (0 == edges.Count) return;
        var due = edges.OrderByDescending(edge => edge.Age).ThenBy(edge => edge.Order).ToArray();
        edges.Clear();
        delivering = listenedPins;
        foreach (var (_, _, pin, level, carried) in due)
        {
            ulong bit = 1ul << pin;
            if (carried || 0 != (replayedPins & bit)) continue;
            replayedPins |= bit;
            if (!level) replayedLevels |= bit; // before its first edge it was the other level
        }
        foreach (var (age, _, pin, level, carried) in due)
        {
            ulong bit = 1ul << pin;
            if (!carried) replayedLevels = level ? replayedLevels | bit : replayedLevels & ~bit;
            if (carried)
            {
                if (level == (0 != (carriedLevels & bit))) continue;
                carriedLevels ^= bit;
            }
            PassEdge(pin, level, age, carried);
        }
        delivering = replayedPins = replayedLevels = 0;
    }

    /// <summary>Sets a pin's interrupt status for an edge of its GPIO_PINn_INT_TYPE: 1 rising, 2 falling, 3 either. The status of
    /// a level interrupt (4 low, 5 high) stays set when its level ends.</summary>
    void NoteEdge(int pin, bool level)
    {
        if (!InputEnabled(pin)) return;
        uint type = (PinConfig[pin] >> 7) & 7;
        if (level ? type is 1 or 3 or 4 : type is 2 or 3 or 5) Status |= 1ul << pin;
    }

    /// <summary>A pin's input level, with the level a peripheral's signal gives it where something listens to it.</summary>
    bool InterruptLevel(int pin) => InputEnabled(pin) && (0 != (filteredPins & 1ul << pin) ? 0 != (filteredLevels & 1ul << pin) : 0 != (listenedPins & ~externalMask & 1ul << pin) ? 0 != (carriedLevels & 1ul << pin) : Level(pin));
}
