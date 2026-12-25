// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Network;

/// <summary>A radio on an <see cref="Ieee802154Air"/>.</summary>
public interface IIeee802154Radio
{
    /// <summary>Another radio's frame begins, with the first bit of its preamble.</summary>
    void FrameBegins(Ieee802154Transmission transmission);
}

/// <summary>A frame while it is on the air.</summary>
/// <param name="Sender">The radio that sends it.</param>
/// <param name="Frequency">The channel's frequency in MHz above 2400.</param>
/// <param name="PowerDbm">The power it is sent with.</param>
/// <param name="Frame">Its bytes, the check sequence included.</param>
public sealed record Ieee802154Transmission(IIeee802154Radio Sender, int Frequency, int PowerDbm, byte[] Frame)
{
    /// <summary>The time a byte takes at 250 kbit/s, and the preamble and the start-of-frame delimiter before the length byte, in
    /// microseconds.</summary>
    public const int ByteMicroseconds = 32, PreambleMicroseconds = 5 * ByteMicroseconds;

    /// <summary>Whether its sender stopped it before its end.</summary>
    public bool Cut { get; internal set; }
}

/// <summary>
/// The 2.4 GHz band the boards' 802.15.4 radios share. A frame reaches every radio that listens on its channel, which takes the time
/// of its bytes on its own clock: the boards of a design run within microseconds of one another. All on one air run on one thread.
/// </summary>
public sealed class Ieee802154Air
{
    readonly List<IIeee802154Radio> radios = [];
    readonly List<Ieee802154Transmission> onAir = [];

    /// <summary>What a frame loses on its way between boards on one desk, in dB.</summary>
    public int PathLossDb { get; set; } = 50;

    /// <summary>The noise a radio measures on a quiet channel, as an ESP32-C6 did (tools/measurements/c6_radio154).</summary>
    public const int NoiseDbm = -102;

    /// <summary>Called with each frame that begins (for debugging and tests).</summary>
    public event Action<Ieee802154Transmission>? Began;

    public void Add(IIeee802154Radio radio) => radios.Add(radio);

    /// <summary>Takes a radio off the air, with the frame it may be sending.</summary>
    public void Remove(IIeee802154Radio radio)
    {
        radios.Remove(radio);
        foreach (var transmission in onAir.Where(transmission => radio == transmission.Sender)) transmission.Cut = true;
        onAir.RemoveAll(transmission => radio == transmission.Sender);
    }

    /// <summary>The frames other radios are sending on a channel.</summary>
    public IEnumerable<Ieee802154Transmission> Heard(IIeee802154Radio by, int frequency) =>
        onAir.Where(transmission => by != transmission.Sender && frequency == transmission.Frequency);

    /// <summary>The strength at which a frame is received.</summary>
    public int StrengthOf(Ieee802154Transmission transmission) => transmission.PowerDbm - PathLossDb;

    public void Begin(Ieee802154Transmission transmission)
    {
        Began?.Invoke(transmission);
        foreach (var radio in radios.ToArray())
            if (transmission.Sender != radio) radio.FrameBegins(transmission);
        onAir.Add(transmission);
    }

    /// <summary>The frame's end, or, with <paramref name="cut"/>, its sender's stop before it.</summary>
    public void End(Ieee802154Transmission transmission, bool cut = false)
    {
        transmission.Cut = cut;
        onAir.Remove(transmission);
    }
}
