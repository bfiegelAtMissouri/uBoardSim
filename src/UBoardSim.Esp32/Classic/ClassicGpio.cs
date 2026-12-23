// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32/src/periph.rs ClassicGpio), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia
// Fiumara, MIT License. Register layouts from ESP-IDF v4.4.7 components/soc/esp32/include/soc gpio_reg.h and
// io_mux_reg.h.

using System.Numerics;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's GPIO matrix (0x3FF44000) and IO_MUX (0x3FF49000), one device mounted at both blocks: 40 pads
/// (34 to 39 input only), each in GPIO mode when its IO_MUX function selects the GPIO matrix (function 2, or 0 on
/// the pads where function 0 is GPIO), the output and enable registers, FUNCn_IN_SEL_CFG routing pads to peripheral
/// input signals and FUNCn_OUT_SEL_CFG routing peripheral output signals (or the GPIO output register, signal 256) to
/// pads, and the pin interrupts (PINn INT_TYPE and INT_ENA, STATUS for edges, levels while they hold), shown to the
/// APP and PRO CPUs separately. An edge interrupt sees the pad's level whatever drives it: a part outside, GPIO_OUT, a pull
/// resistor, or a peripheral's signal. Pull-ups and pull-downs set the level of a pad nothing drives. A peripheral
/// output signal's level comes from <see cref="ConnectSignal"/>'s source when one is connected, else from
/// <see cref="SetSignal"/> (low until set); GPIO_PINn's PAD_DRIVER (bit 2) makes the pad open drain, releasing it
/// instead of driving it high.
/// </summary>
public sealed partial class ClassicGpio : EspDevice
{
    public const int Pins = 40;
    public const uint IoMuxOffset = 0x1000;
    const uint GpioSignal = 256;

    /// <summary>Each pad's IO_MUX register offset (ESP-IDF io_mux_reg.h); 0 for GPIO20 and 24 and 28 to 31, which the
    /// chip does not have.</summary>
    static readonly uint[] PadOffsets =
    [
        0x44, 0x88, 0x40, 0x84, 0x48, 0x6C, 0x60, 0x64, 0x68, 0x54, 0x58, 0x5C, 0x34, 0x38, 0x30, 0x3C,
        0x4C, 0x50, 0x70, 0x74, 0x78, 0x7C, 0x80, 0x8C, 0, 0x24, 0x28, 0x2C, 0, 0, 0, 0,
        0x1C, 0x20, 0x14, 0x18, 0x04, 0x08, 0x0C, 0x10,
    ];

    /// <summary>The pads whose IO_MUX function 0 is GPIO, as function 2 is.</summary>
    const ulong GpioAtFunction0 = 1 | 1 << 2 | 0b11 << 4 | 0xFFFul << 16 | 0xFFul << 32;

    /// <summary>The pads' configurations at reset (TRM Table 6.10-1): the input on with a pull-up (3), on with a pull-down (2),
    /// on (1), or off (0).</summary>
    static readonly int[] PadsAtReset =
    [
        3, 3, 2, 3, 2, 3, 3, 3, 3, 3, 3, 3, 2, 2, 3, 3,
        1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0,
    ];

    /// <summary>IO_MUX's reset values: FUN_IE, FUN_WPU, or FUN_WPD by the pad's configuration, and the middle drive strength on
    /// the pads that have an output.</summary>
    static readonly (uint, uint)[] IoMuxResetValues = Enumerable.Range(0, Pins).Where(pin => 0 != PadOffsets[pin]).Select(pin =>
        (PadOffsets[pin], (34 > pin ? 2u << 10 : 0)
            | PadsAtReset[pin] switch { 3 => 1u << 9 | 1u << 8, 2 => 1u << 9 | 1u << 7, 1 => 1u << 9, _ => 0 })).ToArray();

    /// <summary>The sigma-delta modulators' reset values (ESP-IDF gpio_sd_reg.h): GPIO_SIGMADELTA0 to 7 with a prescaler of
    /// 255, and the version.</summary>
    static readonly (uint, uint)[] SigmaDeltaResetValues =
        [.. Enumerable.Range(0, 8).Select(channel => (0xF00 + 4 * (uint)channel, 0xFF00u)), (0xF28, 0x0150_6190)];

    readonly RegRam ioMux = new() { ResetValues = IoMuxResetValues };
    readonly RegRam ram = new() { ResetValues = SigmaDeltaResetValues };
    public ulong Out, Enable, Status;
    public readonly uint[] PinConfig = new uint[Pins];
    public readonly uint[] InSelect = new uint[256];
    public readonly uint[] OutSelect = new uint[Pins];
    ulong external, externalLevel;
    readonly bool[] signalOut = new bool[512];
    /// <summary>Each output signal's enable from its peripheral, which most peripherals hold on.</summary>
    readonly bool[] signalEnable = Enumerable.Repeat(true, 512).ToArray();
    readonly bool?[] lastDriven = new bool?[Pins];
    readonly Func<bool>?[] signalSource = new Func<bool>?[512];
    readonly Func<ulong?>?[] ticksToEdge = new Func<ulong?>?[512];

    /// <summary>Called when a pad's driven level changes: the pin and its level, or null when nothing on the chip
    /// drives it.</summary>
    public Action<int, bool?>? PadChanged;

    /// <summary>Called after each register write, which may have routed a pad to another signal.</summary>
    public Action? Written;

    /// <summary>The strapping pins, GPIO_STRAP's bit 0 first, and the level each one's own pull resistor gives it: GPIO5
    /// up, MTDO (GPIO15) up, GPIO4 down, GPIO2 down, GPIO0 up, and MTDI (GPIO12) down.</summary>
    static readonly (int Pin, bool Pull)[] StrapPins = [(5, true), (15, true), (4, false), (2, false), (0, true), (12, false)];

    uint? strap;

    /// <summary>The strapping pins as sampled at a power-on or another reset of the whole chip (GPIO_STRAP), which later
    /// resets keep. The sample is taken when it is first asked for, so that a board can connect its parts first. With nothing
    /// on the pins it is 0x13: a boot from SPI flash with the ROM's messages on.</summary>
    public uint Strap => strap ??= SampleStraps();

    uint SampleStraps()
    {
        uint sample = 0;
        for (int bit = 0; StrapPins.Length > bit; ++bit)
        {
            var (pin, pull) = StrapPins[bit];
            bool level = 0 != (external & (1ul << pin)) ? 0 != (externalLevel & (1ul << pin)) : pull;
            if (level) sample |= 1u << bit;
        }
        return sample;
    }

    /// <summary>Whether the strapping pins choose a boot from flash (ESP-IDF soc/esp32/include/soc/boot_mode.h
    /// ETS_IS_FLASH_BOOT): GPIO0 high, or GPIO0 low, GPIO2 high, and GPIO4 low (HSPI), or 0x0C (the older boot).</summary>
    public bool FlashBoot => 0 != (Strap & 0x10) || 0x08 == (Strap & 0x1C) || 0x0C == (Strap & 0x1F);

    public ClassicGpio()
    {
        ioMux.ModuleReset();
        ram.ModuleReset();
        for (int pin = 0; Pins > pin; ++pin) OutSelect[pin] = GpioSignal;
    }

    /// <summary>Keeps across a reset the levels that parts outside the chip drive, what the pads on hold keep, and the
    /// strapping pins' sample unless <paramref name="samplesStraps"/>.</summary>
    public void ContinueFrom(ClassicGpio old, bool samplesStraps)
    {
        (external, externalLevel) = (old.external, old.externalLevel);
        if (samplesStraps) return;
        strap = old.Strap;
        old.heldPads.CopyTo(heldPads, 0);
    }

    uint Mux(int pin) => 0 == PadOffsets[pin] ? 0 : ioMux.Read(PadOffsets[pin]);

    int Function(int pin)
    {
        int f = (int)((Mux(pin) >> 12) & 7);
        return 0 == f && 0 != (GpioAtFunction0 & (1ul << pin)) ? 2 : f;
    }

    bool MatrixPad(int pin) => 2 == Function(pin);

    bool InputEnabled(int pin) => 0 != (Mux(pin) & (1u << 9)) && !OnRtcMux(pin);

    /// <summary>The level the chip drives on <paramref name="pin"/>, or null.</summary>
    public bool? Driven(int pin)
    {
        if (heldPads[pin] is { } held) return held.Drive;
        if (OnRtcMux(pin)) return RtcDriven(pin);
        if (34 <= pin || !MatrixPad(pin) || DigitalDomainOff()) return null;
        uint config = OutSelect[pin];
        uint signal = config & 0x1FF;
        bool gpioEnable = 0 != (Enable & (1ul << pin));
        bool level, enable;
        if (GpioSignal == signal) (level, enable) = (0 != (Out & (1ul << pin)), gpioEnable);
        else
            (level, enable) = (signalSource[signal]?.Invoke() ?? signalOut[signal],
                0 != (config & (1u << 10)) ? gpioEnable : signalEnable[signal]);
        level ^= 0 != (config & (1u << 9));
        enable ^= 0 != (config & (1u << 11));
        // PAD_DRIVER: an open-drain pad drives only low.
        if (level && 0 != (PinConfig[pin] & (1u << 2))) return null;
        return enable ? level : null;
    }

    /// <summary>The level on a pad: what the chip drives, else what a part outside drives, else its pull resistor
    /// (high without one, as an open input reads).</summary>
    public bool Level(int pin)
    {
        if (Driven(pin) is bool driven) return driven;
        if (0 != (external & (1ul << pin))) return 0 != (externalLevel & (1ul << pin));
        var (up, down) = heldPads[pin] is { } held ? (held.PullUp, held.PullDown) : Pulls(pin);
        return up || !down;
    }

    /// <summary>A part outside the chip drives <paramref name="pin"/>.</summary>
    public void SetInput(int pin, bool level)
    {
        external |= 1ul << pin;
        if (level) externalLevel |= 1ul << pin;
        else externalLevel &= ~(1ul << pin);
        NoteEdges();
    }

    /// <summary>The part outside stops driving <paramref name="pin"/>.</summary>
    public void ReleaseInput(int pin)
    {
        external &= ~(1ul << pin);
        NoteEdges();
    }

    // The pins with an edge interrupt type, and the input levels last seen on them.
    ulong edgePins, seenLevels;

    uint InterruptType(int pin) => (PinConfig[pin] >> 7) & 7;

    bool InputLevel(int pin) => InputEnabled(pin) && Level(pin);

    /// <summary>A pin's interrupt type was written: one that gets an edge type starts from its level, which is no edge.
    /// </summary>
    void FollowEdges(int pin)
    {
        ulong bit = 1ul << pin;
        bool followed = 0 != (edgePins & bit), follow = InterruptType(pin) is >= 1 and <= 3;
        if (follow == followed) return;
        edgePins ^= bit;
        seenLevels = follow && InputLevel(pin) ? seenLevels | bit : seenLevels & ~bit;
    }

    /// <summary>A peripheral's input signal that a pad or a constant is routed to, and what to tell of its level.</summary>
    sealed class Listener(int signal, Action<bool> changed)
    {
        public int Signal => signal;
        public Action<bool> Changed => changed;
        public bool Level;
    }

    readonly List<Listener> listeners = [];
    Listener[] routedListeners = [];

    /// <summary>Calls <paramref name="changed"/> with each new level of peripheral input signal <paramref name="signal"/>,
    /// which starts low and is low while nothing is routed to it.</summary>
    public void ListenOn(int signal, Action<bool> changed) => listeners.Add(new(signal, changed));

    /// <summary>FUNCn_IN_SEL_CFG of <paramref name="signal"/> was written.</summary>
    void RouteInput(int signal)
    {
        if (listeners.Find(listener => signal == listener.Signal) is not { } written) return;
        routedListeners = listeners.Where(listener => null != SignalInput(listener.Signal)).ToArray();
        if (null == SignalInput(signal)) Hear(written, false);
    }

    static void Hear(Listener listener, bool level)
    {
        if (level == listener.Level) return;
        listener.Level = level;
        listener.Changed(level);
    }

    /// <summary>Sets GPIO_STATUS for the edges since the levels last seen, and tells the peripherals of their input signals'.
    /// </summary>
    public void NoteEdges()
    {
        foreach (var listener in routedListeners) Hear(listener, SignalInput(listener.Signal) ?? false);
        for (ulong pins = edgePins; 0 != pins; pins &= pins - 1)
        {
            int pin = BitOperations.TrailingZeroCount(pins);
            ulong bit = 1ul << pin;
            bool now = InputLevel(pin);
            if (now == (0 != (seenLevels & bit))) continue;
            seenLevels ^= bit;
            if (InterruptType(pin) is var type && (3 == type || (1 == type) == now)) Status |= bit;
        }
    }

    /// <summary>Whether a pin has an edge interrupt or a peripheral listens to one.</summary>
    public bool FollowsLevels => 0 != edgePins || 0 < routedListeners.Length;

    /// <summary>The pads whose level changes matter: those with an edge interrupt and those a peripheral listens to.</summary>
    ulong FollowedPins()
    {
        ulong pins = edgePins;
        foreach (var listener in routedListeners)
            if ((InSelect[listener.Signal] & 0x3F) is var pin && Pins > pin) pins |= 1ul << (int)pin;
        return pins;
    }

    /// <summary>APB ticks until the next level change of a signal that varies with time on a followed pin, or null.</summary>
    public ulong? TicksToEdge()
    {
        ulong? soonest = null;
        for (ulong pins = FollowedPins(); 0 != pins; pins &= pins - 1)
        {
            int pin = BitOperations.TrailingZeroCount(pins);
            int signal = (int)(OutSelect[pin] & 0x1FF);
            if (MatrixPad(pin) && ticksToEdge[signal]?.Invoke() is ulong ticks && !(soonest <= ticks)) soonest = ticks;
        }
        return soonest;
    }

    ulong InputWord()
    {
        ulong word = 0;
        for (int pin = 0; Pins > pin; ++pin)
            if (InputEnabled(pin) && Level(pin)) word |= 1ul << pin;
        return word;
    }

    ulong RawStatus()
    {
        ulong status = Status;
        for (int pin = 0; Pins > pin; ++pin)
        {
            uint type = InterruptType(pin);
            if ((4 == type || 5 == type) && InputEnabled(pin) && (5 == type) == Level(pin)) status |= 1ul << pin;
        }
        return status;
    }

    /// <summary>The pins whose interrupt is routed to a core: <paramref name="core"/> 0 the PRO CPU, 1 the APP CPU;
    /// <paramref name="nmi"/> its non-maskable interrupt.</summary>
    ulong InterruptStatus(int core, bool nmi)
    {
        int bit = 13 + (0 == core ? 2 : 0) + (nmi ? 1 : 0);
        ulong routed = 0;
        for (int pin = 0; Pins > pin; ++pin)
            if (0 != (PinConfig[pin] & (1u << bit))) routed |= 1ul << pin;
        return RawStatus() & routed;
    }

    /// <summary>A pad with PIN_WAKEUP_ENABLE (GPIO_PINn bit 10) is at the level its level interrupt type (4 low, 5
    /// high) names, which wakes the chip from light sleep.</summary>
    public bool WakeupPending()
    {
        for (int pin = 0; Pins > pin; ++pin)
        {
            uint config = PinConfig[pin], type = (config >> 7) & 7;
            if (0 != (config & (1u << 10)) && (4 == type || 5 == type) && (5 == type) == Level(pin)) return true;
        }
        return false;
    }

    /// <summary>The GPIO interrupt to <paramref name="core"/>.</summary>
    public bool Interrupt(int core, bool nmi) => 0 != InterruptStatus(core, nmi);

    /// <summary>A peripheral's input signal: the pad routed to it, if its input is on (inverted if so
    /// configured), a constant, or null when the signal is not routed through the matrix.</summary>
    public bool? SignalInput(int signal)
    {
        uint config = InSelect[signal];
        if (0 == (config & (1u << 7))) return null;
        uint source = config & 0x3F;
        bool level = source switch
        {
            0x30 => false,
            0x38 => true,
            < Pins => InputLevel((int)source),
            _ => false,
        };
        return level ^ (0 != (config & (1u << 6)));
    }

    /// <summary>The pads a peripheral's output signal is routed to.</summary>
    public IEnumerable<int> SignalPins(int signal)
    {
        for (int pin = 0; 34 > pin; ++pin)
            if (MatrixPad(pin) && signal == (OutSelect[pin] & 0x1FF)) yield return pin;
    }

    /// <summary>Takes output signal <paramref name="signal"/>'s level from <paramref name="level"/>, asked whenever a
    /// pad's level is read. A source that varies with time (a PWM wave, a frame being sent) comes with
    /// <paramref name="untilEdge"/>, the APB ticks until its level next changes or null while it does not;
    /// <see cref="PadChanged"/> does not report its changes.</summary>
    public void ConnectSignal(int signal, Func<bool> level, Func<ulong?>? untilEdge = null)
    {
        signalSource[signal] = level;
        ticksToEdge[signal] = untilEdge;
    }

    /// <summary>A peripheral drives its output signal.</summary>
    public void SetSignal(int signal, bool level, bool enable = true)
    {
        signalOut[signal] = level;
        signalEnable[signal] = enable;
        NoteChanges();
    }

    void NoteChanges()
    {
        for (int pin = 0; Pins > pin; ++pin)
        {
            if (34 > pin && MatrixPad(pin) && null != ticksToEdge[OutSelect[pin] & 0x1FF])
                continue;
            bool? now = Driven(pin);
            if (now == lastDriven[pin]) continue;
            lastDriven[pin] = now;
            PadChanged?.Invoke(pin, now);
        }
        NoteEdges();
    }

    public override uint Read(uint offset)
    {
        if (IoMuxOffset <= offset) return ioMux.Read(offset - IoMuxOffset);
        return offset switch
        {
            0x04 => (uint)Out,
            0x10 => (uint)(Out >> 32),
            0x20 => (uint)Enable,
            0x2C => (uint)(Enable >> 32),
            0x38 => Strap,
            0x3C => (uint)InputWord(),
            0x40 => (uint)(InputWord() >> 32),
            0x44 => (uint)RawStatus(),
            0x50 => (uint)(RawStatus() >> 32),
            0x60 => (uint)InterruptStatus(1, false),
            0x64 => (uint)InterruptStatus(1, true),
            0x68 => (uint)InterruptStatus(0, false),
            0x6C => (uint)InterruptStatus(0, true),
            0x74 => (uint)(InterruptStatus(1, false) >> 32),
            0x78 => (uint)(InterruptStatus(1, true) >> 32),
            0x7C => (uint)(InterruptStatus(0, false) >> 32),
            0x80 => (uint)(InterruptStatus(0, true) >> 32),
            >= 0x88 and <= 0x124 => PinConfig[(offset - 0x88) / 4],
            >= 0x130 and <= 0x52C => InSelect[(offset - 0x130) / 4],
            >= 0x530 and <= 0x5CC => OutSelect[(offset - 0x530) / 4],
            _ => ram.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (IoMuxOffset <= offset)
        {
            ioMux.Set(offset - IoMuxOffset, value);
            NoteChanges();
            Written?.Invoke();
            return WriteEffect.None;
        }
        const ulong Low = 0xFFFF_FFFF;
        switch (offset)
        {
            case 0x04: Out = (Out & ~Low) | value; break;
            case 0x08: Out |= value; break;
            case 0x0C: Out &= ~(ulong)value; break;
            case 0x10: Out = (Out & Low) | ((ulong)(value & 0xFF) << 32); break;
            case 0x14: Out |= (ulong)(value & 0xFF) << 32; break;
            case 0x18: Out &= ~((ulong)(value & 0xFF) << 32); break;
            case 0x20: Enable = (Enable & ~Low) | value; break;
            case 0x24: Enable |= value; break;
            case 0x28: Enable &= ~(ulong)value; break;
            case 0x2C: Enable = (Enable & Low) | ((ulong)(value & 0x3) << 32); break;
            case 0x30: Enable |= (ulong)(value & 0x3) << 32; break;
            case 0x34: Enable &= ~((ulong)(value & 0x3) << 32); break;
            case 0x44: Status = (Status & ~Low) | value; break;
            case 0x48: Status |= value; break;
            case 0x4C: Status &= ~(ulong)value; break;
            case 0x50: Status = (Status & Low) | ((ulong)(value & 0xFF) << 32); break;
            case 0x54: Status |= (ulong)(value & 0xFF) << 32; break;
            case 0x58: Status &= ~((ulong)(value & 0xFF) << 32); break;
            case >= 0x88 and <= 0x124:
                PinConfig[(offset - 0x88) / 4] = value;
                FollowEdges((int)(offset - 0x88) / 4);
                break;
            case >= 0x130 and <= 0x52C:
                InSelect[(offset - 0x130) / 4] = value;
                RouteInput((int)(offset - 0x130) / 4);
                break;
            case >= 0x530 and <= 0x5CC: OutSelect[(offset - 0x530) / 4] = value; break;
            default: ram.Set(offset, value); break;
        }
        Enable &= (1ul << 34) - 1;
        NoteChanges();
        Written?.Invoke();
        return WriteEffect.None;
    }
}
