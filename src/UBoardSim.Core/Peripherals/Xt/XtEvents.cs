// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "EVSYS - Event System".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>What a peripheral gives the event system: a level that others can follow.</summary>
/// <param name="synchronous">Whether the peripheral clock times it. The event system otherwise synchronizes it for the users
/// that need that.</param>
public sealed class XtEventSignal(AvrCpu cpu, bool synchronous)
{
    private bool level;

    public bool Synchronous => synchronous;

    public bool Level
    {
        get => level;
        set
        {
            if (level != value)
            {
                level = value;
                Changed?.Invoke(value);
            }
        }
    }

    /// <summary>Raised with the new level.</summary>
    public event Action<bool>? Changed;

    /// <summary>Raises the level for a number of cycles. Nothing happens while no one follows it.</summary>
    public void Pulse(long cycles = 1)
    {
        if (null == Changed)
        {
            return;
        }
        Level = false;
        Level = true;
        cpu.Events.Add(() => Level = false, cycles);
    }
}

/// <summary>
/// The event system (EVSYS): each channel carries the signal of the generator that its CHANNELn register selects to the users
/// whose USERn registers select the channel.
/// </summary>
public sealed class XtEvents : XtPeripheral
{
    private const int StrobeOffset = 0x00, ChannelOffset = 0x10, UserOffset = 0x20;

    /// <summary>The cycles that synchronizing a signal takes: the data sheet gives two to three.</summary>
    private const int SynchronizerCycles = 2;

    private readonly Channel[] channels;
    private readonly User[] users;

    /// <param name="generator">The signal that a channel gets for a value of its CHANNELn register, or null for none. Which
    /// generators a channel can have depends on the channel.</param>
    public XtEvents(XtSystem system, int address, int channelCount, int userCount, Func<int, byte, XtEventSignal?> generator)
        : base(system, address)
    {
        channels = [.. Enumerable.Range(0, channelCount).Select(_ => new Channel(Cpu))];
        users = [.. Enumerable.Range(0, userCount).Select(_ => new User())];
        var strobe = Register(StrobeOffset);
        strobe.OnWrite(value =>
        {
            for (int index = 0; channelCount > index; ++index)
            {
                if (0 != (value & 1 << index))
                {
                    channels[index].Strobe();
                }
            }
        });
        for (int index = 0; channelCount > index; ++index)
        {
            int number = index;
            var select = Register(ChannelOffset + index);
            select.Changed += () => channels[number].Follow(generator(number, select.Value));
        }
        for (int index = 0; userCount > index; ++index)
        {
            var user = users[index];
            var select = Register(UserOffset + index);
            select.Changed += () => user.Listen(0 < select.Value && channelCount >= select.Value ? channels[select.Value - 1] : null);
        }
    }

    /// <summary>Gives a user of the event system its signal: calls <paramref name="changed"/> with each new level.</summary>
    /// <param name="number">The user's USERn register.</param>
    /// <param name="asynchronous">Whether the user takes a signal as it comes, rather than synchronized to the peripheral
    /// clock.</param>
    public void Use(int number, bool asynchronous, Action<bool> changed) => users[number].Add(asynchronous, changed);

    /// <summary>The level that a user has now.</summary>
    public bool Level(int number) => users[number].Level;

    /// <summary>Whether a user listens to a channel.</summary>
    public bool Listens(int number) => users[number].Listens;

    public override void Reset()
    {
        foreach (var channel in channels)
        {
            channel.Reset();
        }
    }

    /// <summary>One channel, with its generator's signal as it is and synchronized.</summary>
    private sealed class Channel(AvrCpu cpu)
    {
        private XtEventSignal? source;
        private bool inverted;

        public bool Direct { get; private set; }

        public bool Synchronized { get; private set; }

        public event Action<bool>? DirectChanged, SynchronizedChanged;

        public void Follow(XtEventSignal? signal)
        {
            if (null != source)
            {
                source.Changed -= SourceChanged;
            }
            source = signal;
            if (null != source)
            {
                source.Changed += SourceChanged;
            }
            Update();
        }

        /// <summary>Inverts the signal for a cycle.</summary>
        public void Strobe()
        {
            inverted = true;
            Update();
            cpu.Events.Add(() =>
            {
                inverted = false;
                Update();
            }, 1);
        }

        public void Reset()
        {
            inverted = false;
            Direct = Synchronized = source?.Level ?? false;
        }

        private void SourceChanged(bool level) => Update();

        private void Update()
        {
            bool level = (source?.Level ?? false) != inverted;
            if (level == Direct)
            {
                return;
            }
            Direct = level;
            DirectChanged?.Invoke(level);
            if (inverted || false != source?.Synchronous)
            {
                SetSynchronized(level);
            }
            else if (null != SynchronizedChanged)
            {
                cpu.Events.Add(() => SetSynchronized(level), SynchronizerCycles, ClockDomain.Io);
            }
            else
            {
                Synchronized = level;
            }
        }

        private void SetSynchronized(bool level)
        {
            if (level != Synchronized)
            {
                Synchronized = level;
                SynchronizedChanged?.Invoke(level);
            }
        }
    }

    /// <summary>One user, and what it does with its channel's signal.</summary>
    private sealed class User
    {
        private Channel? channel;
        private bool asynchronous;
        private Action<bool>? changed;

        public bool Level => null != channel && (asynchronous ? channel.Direct : channel.Synchronized);

        public bool Listens => null != channel;

        public void Add(bool takesAsynchronous, Action<bool> action)
        {
            asynchronous = takesAsynchronous;
            changed = action;
        }

        public void Listen(Channel? selected)
        {
            bool before = Level;
            if (null != channel && null != changed)
            {
                channel.DirectChanged -= changed;
                channel.SynchronizedChanged -= changed;
            }
            channel = selected;
            if (null != channel && null != changed)
            {
                if (asynchronous)
                {
                    channel.DirectChanged += changed;
                }
                else
                {
                    channel.SynchronizedChanged += changed;
                }
            }
            if (before != Level)
            {
                changed?.Invoke(Level);
            }
        }
    }
}
