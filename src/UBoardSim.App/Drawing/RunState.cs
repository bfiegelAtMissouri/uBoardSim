// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.App.Drawing;

/// <summary>What the canvas draws from a running design: LEDs, digits, keys, screens, and net voltages.</summary>
public sealed class RunState(CircuitSimulation simulation)
{
    private readonly Dictionary<string, (WriteableBitmap Image, int[] Pixels, bool Stale)> screens = [];

    public CircuitSimulation Simulation { get; } = simulation;

    public double Volts(PinRef pin) => Simulation.Volts(pin);

    public Keypad? Keypad(string id) => Behavior<Keypad>(id);

    public PotentiometerState? Potentiometer(string id) => Behavior<PotentiometerState>(id);

    public PushbuttonState? Pushbutton(string id) => Behavior<PushbuttonState>(id);

    public LedState? Led(string id) => Behavior<LedState>(id);

    public SevenSegmentState? Digit(string id) => Behavior<SevenSegmentState>(id);

    /// <summary>A module's controls (switches, sliders, buttons), when it has them.</summary>
    public IPartControls? Controls(string id) => Behavior<IPartControls>(id);

    /// <summary>A part's behavior as <typeparamref name="T"/>, or null when it is not one.</summary>
    public T? Part<T>(string id) where T : class => Behavior<T>(id);

    /// <summary>The screen's picture as the panel shows it, updated by <see cref="Refresh"/>.</summary>
    public WriteableBitmap? ScreenImage(string id)
    {
        var screen = Behavior<St7789Display>(id);
        if (null == screen)
        {
            return null;
        }
        if (!screens.ContainsKey(id))
        {
            var image = new WriteableBitmap(new PixelSize(screen.Width, screen.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
            screens[id] = (image, new int[screen.Width * screen.Height], true);
            screen.Changed += _ => screens[id] = screens[id] with { Stale = true };
            Copy(screen, screens[id].Image, screens[id].Pixels);
        }
        return screens[id].Image;
    }

    /// <summary>Copies the pictures of screens that changed since the last call.</summary>
    public void Refresh()
    {
        foreach (var (id, entry) in screens.ToList())
        {
            if (entry.Stale && Behavior<St7789Display>(id) is { } screen)
            {
                Copy(screen, entry.Image, entry.Pixels);
                screens[id] = entry with { Stale = false };
            }
        }
    }

    private static void Copy(St7789Display screen, WriteableBitmap image, int[] pixels)
    {
        for (int y = 0; screen.Height > y; ++y)
        {
            for (int x = 0; screen.Width > x; ++x)
            {
                pixels[y * screen.Width + x] = unchecked((int)0xFF000000) | screen.GetPixel(x, y);
            }
        }
        using var buffer = image.Lock();
        for (int y = 0; screen.Height > y; ++y)
        {
            Marshal.Copy(pixels, y * screen.Width, buffer.Address + y * buffer.RowBytes, screen.Width);
        }
    }

    private T? Behavior<T>(string id) where T : class
    {
        try
        {
            return Simulation.Part<T>(id);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
