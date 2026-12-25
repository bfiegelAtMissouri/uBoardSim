// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Camera;

/// <summary>A picture as a camera sees it: three bytes (red, green, blue) for each pixel, from the top left, row by row.</summary>
public sealed record CameraPicture(int Width, int Height, byte[] Rgb);

/// <summary>The computer's own cameras.</summary>
public interface IComputerCameras
{
    /// <summary>Opens the computer's first camera. The system may ask the user first; until the user agrees, there is no picture.</summary>
    /// <exception cref="IOException">The computer has none, or refuses.</exception>
    IComputerCamera Open();
}

public interface IComputerCamera : IDisposable
{
    /// <summary>The newest picture; null until there is one. The same object is returned until there is a newer one.</summary>
    /// <exception cref="IOException">The user or the system refused the camera after all.</exception>
    CameraPicture? Latest { get; }
}
