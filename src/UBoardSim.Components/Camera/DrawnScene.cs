// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Camera;

/// <summary>A scene for a camera that needs no hardware: a house on a meadow, and a sun that crosses the sky in 20 seconds, so that
/// one frame differs from the next.</summary>
public static class DrawnScene
{
    public const int Width = 640, Height = 480;

    private const double SunSeconds = 20;

    private static readonly byte[] still = Draw();

    /// <summary>The scene at a time, in seconds.</summary>
    public static CameraPicture At(double seconds)
    {
        byte[] rgb = [.. still];
        double turn = seconds / SunSeconds % 1;
        Disk(rgb, (int)(-40 + turn * (Width + 80)), (int)(190 - 130 * Math.Sin(Math.PI * turn)), 34, (0xFF, 0xD0, 0x30));
        return new CameraPicture(Width, Height, rgb);
    }

    private static byte[] Draw()
    {
        byte[] rgb = new byte[Width * Height * 3];
        for (int y = 0; Height > y; ++y)
        {
            for (int x = 0; Width > x; ++x)
            {
                bool meadow = 300 - 30 * Math.Sin(x / 130.0) < y;
                Set(rgb, x, y, meadow ? ((byte)(60 + (y - 260) / 6), (byte)(150 - (y - 260) / 4), (byte)50) : ((byte)(90 + y / 3), (byte)(160 + y / 5), (byte)235));
            }
        }
        Box(rgb, 380, 250, 170, 130, (0xE8, 0xE0, 0xD0));
        for (int row = 0; 70 > row; ++row) Box(rgb, 465 - (row * 105 / 70), 180 + row, row * 210 / 70, 1, (0xB0, 0x30, 0x28));
        Box(rgb, 445, 310, 40, 70, (0x60, 0x40, 0x28));
        Box(rgb, 400, 280, 30, 30, (0x40, 0x70, 0xC0));
        Box(rgb, 500, 280, 30, 30, (0x40, 0x70, 0xC0));
        Box(rgb, 138, 270, 20, 110, (0x60, 0x40, 0x28));
        Disk(rgb, 148, 230, 62, (0x20, 0x80, 0x30));
        return rgb;
    }

    private static void Set(byte[] rgb, int x, int y, (byte Red, byte Green, byte Blue) color)
    {
        if (0 > x || Width <= x || 0 > y || Height <= y) return;
        int at = 3 * (y * Width + x);
        (rgb[at], rgb[at + 1], rgb[at + 2]) = color;
    }

    private static void Box(byte[] rgb, int left, int top, int width, int height, (byte, byte, byte) color)
    {
        for (int y = top; top + height > y; ++y)
            for (int x = left; left + width > x; ++x) Set(rgb, x, y, color);
    }

    private static void Disk(byte[] rgb, int centerX, int centerY, int radius, (byte, byte, byte) color)
    {
        for (int y = -radius; radius >= y; ++y)
            for (int x = -radius; radius >= x; ++x)
                if (radius * radius >= x * x + y * y) Set(rgb, centerX + x, centerY + y, color);
    }
}
