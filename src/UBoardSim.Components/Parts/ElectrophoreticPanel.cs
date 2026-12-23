// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: 2.9inch e-Paper V2 specification, rev. 2.1 (Waveshare), section 6 (reflectance and contrast).

namespace UBoardSim.Components;

/// <summary>
/// An e-paper glass: capsules of black and white particles, which move while there is a voltage across them and stay where they are
/// without one, with or without power. Each pixel is 0 (white) to 1 (black).
/// <para>No document gives the particles' speed. Here a pixel at 15 V goes toward a point a tenth past its end with a time constant of
/// 120 ms, so it crosses in 0.29 s, and its speed is proportional to the voltage. That is set from Waveshare's waveforms, whose
/// four grays come from white by 40 ms and 140 ms toward black: about a third and three quarters of the way. Ghosts of earlier
/// pictures that build up over partial updates, temperature, and wear are not modeled.</para>
/// </summary>
public sealed class ElectrophoreticPanel(int width, int height)
{
    private const double TimeConstant = 0.120, Overshoot = 0.1, ReferenceVolts = 15;

    /// <summary>The specification's typical white reflectance and contrast ratio.</summary>
    private const double WhiteReflectance = 0.35, ContrastRatio = 10;

    private readonly float[] pixels = new float[width * height];

    public int Width { get; } = width;

    public int Height { get; } = height;

    /// <summary>The frame around the pixels, 0 (white) to 1 (black).</summary>
    public float Border { get; private set; }

    /// <summary>How black a pixel is, 0 to 1.</summary>
    public float Blackness(int x, int y) => pixels[y * Width + x];

    /// <summary>The part of the light that a surface so black reflects.</summary>
    public static double Reflectance(double blackness) => WhiteReflectance * (1 - blackness * (1 - 1 / ContrastRatio));

    /// <summary>Holds a voltage across the particles for a time.</summary>
    /// <param name="kinds">Each pixel's kind.</param>
    /// <param name="volts">The voltage on the pixels of each kind; above 0 they turn black.</param>
    /// <param name="borderVolts">The voltage on the border.</param>
    public void Drive(byte[] kinds, double[] volts, double borderVolts, double seconds)
    {
        var targets = new float[volts.Length];
        var keeps = new float[volts.Length];
        for (int kind = 0; volts.Length > kind; ++kind)
        {
            (targets[kind], keeps[kind]) = Motion(volts[kind], seconds);
        }
        if (volts.Any(level => 0 != level))
        {
            for (int i = 0; pixels.Length > i; ++i)
            {
                int kind = kinds[i];
                pixels[i] = Moved(pixels[i], targets[kind], keeps[kind]);
            }
        }
        var (target, keep) = Motion(borderVolts, seconds);
        Border = Moved(Border, target, keep);
    }

    private static (float Target, float Keep) Motion(double volts, double seconds) =>
        ((float)(0 < volts ? 1 + Overshoot : -Overshoot), (float)Math.Exp(-seconds * Math.Abs(volts) / ReferenceVolts / TimeConstant));

    private static float Moved(float blackness, float target, float keep) =>
        1 == keep ? blackness : Math.Clamp(target + (blackness - target) * keep, 0, 1);

    /// <summary>What the glass shows, a byte a pixel and one for the border, for <see cref="Restore"/>.</summary>
    public byte[] Save() => [.. pixels.Append(Border).Select(blackness => (byte)Math.Round(blackness * byte.MaxValue))];

    /// <summary>The length of what <see cref="Save"/> gives.</summary>
    public int SavedBytes => pixels.Length + 1;

    /// <summary>Shows what <see cref="Save"/> gave.</summary>
    public void Restore(byte[] saved)
    {
        for (int i = 0; pixels.Length > i; ++i)
        {
            pixels[i] = saved[i] / (float)byte.MaxValue;
        }
        Border = saved[^1] / (float)byte.MaxValue;
    }
}
