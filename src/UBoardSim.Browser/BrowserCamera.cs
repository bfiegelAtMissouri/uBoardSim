// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices.JavaScript;
using UBoardSim.Components;
using UBoardSim.Components.Camera;

namespace UBoardSim.Browser;

/// <summary>The browser's camera, through the page's camera module in main.js.</summary>
internal sealed partial class BrowserCamera : IComputerCameras
{
    [JSImport("camera.open", "main.js")]
    private static partial void OpenCamera(string id);

    /// <summary>The picture's pixels (red, green, blue, and one without use for each) if there is a newer one, or nothing.</summary>
    [JSImport("camera.newest", "main.js")]
    [return: JSMarshalAs<JSType.Array<JSType.Number>>]
    private static partial byte[] Newest();

    [JSImport("camera.width", "main.js")]
    private static partial int Width();

    /// <summary>Why there is no camera, or an empty text.</summary>
    [JSImport("camera.refusal", "main.js")]
    private static partial string Refusal();

    [JSImport("camera.close", "main.js")]
    private static partial void Close();

    public IReadOnlyList<ComputerDevice> Cameras() => BrowserDevices.List("videoinput");

    public IComputerCamera Open(string? id) => new Camera(id ?? "");

    private sealed class Camera : IComputerCamera
    {
        private CameraPicture? latest;

        public Camera(string id) => OpenCamera(id);

        public CameraPicture? Latest
        {
            get
            {
                if (Refusal() is { Length: > 0 } refusal) throw new IOException(refusal);
                byte[] pixels = Newest();
                int width = Width();
                if (0 == pixels.Length || 0 == width) return latest;
                byte[] rgb = new byte[pixels.Length / 4 * 3];
                for (int from = 0, into = 0; pixels.Length > from; from += 4, into += 3)
                    (rgb[into], rgb[into + 1], rgb[into + 2]) = (pixels[from], pixels[from + 1], pixels[from + 2]);
                return latest = new CameraPicture(width, pixels.Length / 4 / width, rgb);
            }
        }

        public void Dispose() => Close();
    }
}
