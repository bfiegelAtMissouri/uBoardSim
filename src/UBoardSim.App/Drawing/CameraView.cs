// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Drawing;

/// <summary>What a camera sees, small, to show on the part.</summary>
internal static class CameraView
{
    private const int Width = 80, Height = 60;

    private static readonly ConditionalWeakTable<CameraModule, WriteableBitmap> views = [];

    public static unsafe WriteableBitmap Of(CameraModule camera)
    {
        var view = views.GetValue(camera, _ => new WriteableBitmap(new PixelSize(Width, Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque));
        var seen = camera.Seen;
        // The middle of what is seen, 4 to 3, as the lens throws it on the sensor.
        double each = Math.Min((double)seen.Width / Width, (double)seen.Height / Height);
        double left = (seen.Width - each * Width) / 2, top = (seen.Height - each * Height) / 2;
        using var pixels = view.Lock();
        for (int y = 0; Height > y; ++y)
        {
            byte* into = (byte*)pixels.Address + y * pixels.RowBytes;
            int row = Math.Min(seen.Height - 1, (int)(top + (y + 0.5) * each)) * seen.Width;
            for (int x = 0; Width > x; ++x, into += 4)
            {
                int from = 3 * (row + Math.Min(seen.Width - 1, (int)(left + (x + 0.5) * each)));
                (into[0], into[1], into[2], into[3]) = (seen.Rgb[from + 2], seen.Rgb[from + 1], seen.Rgb[from], 255);
            }
        }
        return view;
    }
}
