// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual, chapter 6 (IO_MUX and GPIO Matrix): sections 6.2 and 6.3 for the matrix, section
// 6.4 and Table 6.10-1 for the signals that reach a pad through IO_MUX alone. Signal numbers and pads from ESP-IDF v4.4.7
// components/soc/esp32 gpio_sig_map.h, uart_periph.c, and spi_periph.c.

using System.Numerics;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The edges of the peripherals' signals. A peripheral reports each level change of an output signal that is
/// <see cref="Watched"/> with its age, the time since it happened. Once all devices have counted the same time
/// (<see cref="Collect"/> and <see cref="Deliver"/>), the edges reach what follows the pads, the oldest first: the board outside
/// (<see cref="FollowedPins"/>, through <see cref="PadChanged"/>), the pins' interrupts, and the peripherals that listen to
/// them, with <see cref="EdgeAge"/>. A signal connected with the time of its next edge (a PWM wave) is looked at instead at the
/// end of each stretch.
/// </summary>
public sealed partial class ClassicGpio
{
    /// <summary>The UART and SPI signals that reach a pad through its IO_MUX function without the matrix: the pad, the function,
    /// and the signal, whose input and output have the same number.</summary>
    static readonly (int Pin, int Function, int Signal, bool Out, bool In)[] DirectSignals =
    [
        // UART0, UART1, and UART2: TXD, RXD, CTS, and RTS.
        (1, 0, 14, true, false), (3, 0, 14, false, true), (19, 3, 15, false, true), (22, 3, 15, true, false),
        (10, 4, 17, true, false), (9, 4, 17, false, true), (6, 4, 18, false, true), (11, 4, 18, true, false),
        (17, 4, 198, true, false), (16, 4, 198, false, true), (8, 4, 199, false, true), (7, 4, 199, true, false),
        // SPI2 (HSPI) and SPI3 (VSPI): CLK, Q, D, HD, WP, and CS0.
        (14, 1, 8, true, true), (12, 1, 9, true, true), (13, 1, 10, true, true), (4, 1, 12, true, true), (2, 1, 13, true, true),
        (15, 1, 11, true, true),
        (18, 1, 63, true, true), (19, 1, 64, true, true), (23, 1, 65, true, true), (21, 1, 66, true, true), (22, 1, 67, true, true),
        (5, 1, 68, true, true),
    ];

    const int Functions = 8;
    static readonly int?[] DirectOutputs = new int?[Pins * Functions];
    static readonly (int Pin, int Function)?[] DirectInputs = new (int, int)?[256];

    static ClassicGpio()
    {
        foreach (var (pin, function, signal, isOutput, isInput) in DirectSignals)
        {
            if (isOutput) DirectOutputs[pin * Functions + function] = signal;
            if (isInput) DirectInputs[signal] = (pin, function);
        }
    }

    readonly Func<bool>?[] signalDrives = new Func<bool>?[512];
    readonly List<(double Age, int Order, int Pin, bool? Driven, bool Level)> edges = [];
    readonly ulong[] watchedSignals = new ulong[8];
    bool routesChanged = true, collecting, looksAtSignals, missedLook;
    // The pads whose edges are being handed over, and those that carry a signal whose edges are reported or looked at.
    ulong followedPins, delivering, carrying;

    /// <summary>The pads whose levels a board follows: <see cref="PadChanged"/> tells of each edge a peripheral makes on them, from
    /// their levels now.</summary>
    public ulong FollowedPins
    {
        get => followedPins;
        set
        {
            for (ulong added = value & ~followedPins; 0 != added; added &= added - 1)
            {
                int pin = BitOperations.TrailingZeroCount(added);
                lastDriven[pin] = Driven(pin);
            }
            (followedPins, routesChanged) = (value, true);
        }
    }

    /// <summary>While an edge reaches <see cref="PadChanged"/> or a listener, how long ago it happened, in seconds.</summary>
    public double EdgeAge { get; private set; }

    /// <summary>Whether a peripheral is to report the edges of its output signal <paramref name="signal"/>: a pad carries it that
    /// something follows.</summary>
    public bool Watched(int signal)
    {
        Refresh();
        return 0 != (watchedSignals[signal >> 6] & 1ul << (signal & 63));
    }

    /// <summary>The output signal a pad carries, through its IO_MUX function or the matrix (<see cref="GpioSignal"/> for GPIO_OUT),
    /// or null.</summary>
    int? CarriedSignal(int pin)
    {
        int function = Function(pin);
        return MatrixFunction == function ? (int)(OutSelect[pin] & 0x1FF) : DirectOutputs[pin * Functions + function];
    }

    /// <summary>The pad routed to a peripheral's input signal, through the matrix or its IO_MUX function, or null.</summary>
    int? InputPad(int signal)
    {
        uint config = InSelect[signal];
        if (0 != (config & ThroughMatrix)) return (config & 0x3F) is var pin && Pins > pin ? (int)pin : null;
        return DirectInputs[signal] is var (direct, function) && function == Function(direct) ? direct : null;
    }

    /// <summary>Whether a peripheral's input signal is a constant or comes from a pad that the chip itself drives and nothing outside
    /// does.</summary>
    public bool ComesFromInside(int signal) =>
        InputPad(signal) is int pin ? null != Driven(pin) && 0 == (external & 1ul << pin) : 0 != (InSelect[signal] & ThroughMatrix);

    void Refresh()
    {
        if (!routesChanged) return;
        routesChanged = false;
        Array.Clear(watchedSignals);
        carrying = 0;
        looksAtSignals = false;
        ulong followed = followedPins | FollowedInside();
        for (int pin = 0; 34 > pin; ++pin)
        {
            if (CarriedSignal(pin) is not int signal || null == signalSource[signal]) continue;
            ulong bit = 1ul << pin;
            carrying |= bit;
            if (0 == (followed & bit)) continue;
            if (null == ticksToEdge[signal]) watchedSignals[signal >> 6] |= 1ul << (signal & 63);
            else looksAtSignals = true;
        }
    }

    /// <summary>A peripheral's output signal may have changed its level or its enable, <paramref name="age"/> seconds ago.</summary>
    public void Report(int signal, double age)
    {
        Refresh();
        for (ulong pins = carrying & (followedPins | FollowedInside()); 0 != pins; pins &= pins - 1)
        {
            int pin = BitOperations.TrailingZeroCount(pins);
            if (signal == CarriedSignal(pin)) edges.Add((age, edges.Count, pin, Driven(pin), Level(pin)));
        }
        if (!collecting && 0 == delivering) Deliver();
    }

    /// <summary>The devices begin to count a stretch of time: the edges they report wait until all have counted it.</summary>
    public void Collect() => collecting = true;

    /// <summary>All devices have counted the stretch: its edges reach what follows them, the oldest first, and the pads whose
    /// signals report no edges are looked at.</summary>
    public void Deliver()
    {
        collecting = false;
        while (0 < edges.Count)
        {
            var due = edges.OrderByDescending(edge => edge.Age).ThenBy(edge => edge.Order).ToArray();
            edges.Clear();
            foreach (var edge in due) delivering |= 1ul << edge.Pin;
            foreach (var (age, _, pin, driven, level) in due)
            {
                EdgeAge = age;
                if (0 != (followedPins & 1ul << pin)) NotePad(pin, driven);
                NoteEdge(pin, InputEnabled(pin) && level);
                foreach (var listener in routedListeners)
                    if (pin == InputPad(listener.Signal)) Hear(listener, InputEnabled(pin) && level ^ Inverted(listener.Signal));
            }
            EdgeAge = 0;
            delivering = 0;
        }
        Refresh();
        if (!looksAtSignals && !missedLook) return;
        missedLook = false;
        NoteEdges();
    }

    void NotePad(int pin, bool? driven)
    {
        if (driven == lastDriven[pin]) return;
        lastDriven[pin] = driven;
        PadChanged?.Invoke(pin, driven);
    }
}
