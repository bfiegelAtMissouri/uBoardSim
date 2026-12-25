// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components.Camera;

namespace UBoardSim.ComputerDevices;

internal static unsafe class Pictures
{
    /// <summary>A picture from pixels of four bytes: blue, green, red, and one without use.</summary>
    /// <param name="top">Its first line, from which each next one is <paramref name="stride"/> bytes further, or back.</param>
    public static CameraPicture FromBgra(byte* top, int stride, int width, int height)
    {
        byte[] rgb = new byte[3 * width * height];
        fixed (byte* start = rgb)
        {
            byte* into = start;
            for (int y = 0; height > y; ++y)
            {
                byte* from = top + (long)y * stride;
                for (int x = 0; width > x; ++x, from += 4, into += 3) (into[0], into[1], into[2]) = (from[2], from[1], from[0]);
            }
        }
        return new CameraPicture(width, height, rgb);
    }
}
