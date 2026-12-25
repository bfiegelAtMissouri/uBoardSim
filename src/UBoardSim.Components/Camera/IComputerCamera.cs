// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Camera;

/// <summary>A picture as a camera sees it: three bytes (red, green, blue) for each pixel, from the top left, row by row.</summary>
public sealed record CameraPicture(int Width, int Height, byte[] Rgb);

/// <summary>The computer's own cameras.</summary>
public interface IComputerCameras
{
    /// <summary>The cameras that are connected now. Can take a while; callable from any thread.</summary>
    IReadOnlyList<ComputerDevice> Cameras();

    /// <summary>Opens a camera. The system may ask the user first; until the user agrees, there is no picture.</summary>
    /// <param name="id">Which of <see cref="Cameras"/>; null for the system's first.</param>
    /// <exception cref="IOException">The computer has none, or refuses.</exception>
    IComputerCamera Open(string? id);
}

public interface IComputerCamera : IDisposable
{
    /// <summary>The newest picture; null until there is one. The same object is returned until there is a newer one.</summary>
    /// <exception cref="IOException">The user or the system refused the camera after all.</exception>
    CameraPicture? Latest { get; }
}
