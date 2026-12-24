// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32;

namespace UBoardSim.Circuit.Simulation;

/// <summary>Fingers on the pins that ESP32-S3 boards use as touch pads.</summary>
public sealed partial class CircuitSimulation
{
    private readonly Dictionary<PinRef, (Esp32S3 Chip, int Gpio)> touchPads = [];

    private void AddTouchPad(PinRef pin, Esp32S3 chip, int gpio)
    {
        if (Esp32S3.IsTouchPad(gpio))
        {
            touchPads[pin] = (chip, gpio);
        }
    }

    /// <summary>
    /// Puts a finger on <paramref name="pin"/>, or takes it away: every touch pad on the pin's net feels it, as through a wire
    /// to a piece of foil. False when the net has none.
    /// </summary>
    public bool Touch(PinRef pin, bool touching)
    {
        bool felt = false;
        foreach (var onNet in Netlist.FindNet(pin)?.Pins ?? [])
        {
            if (touchPads.TryGetValue(onNet, out var pad))
            {
                pad.Chip.SetTouch(pad.Gpio, touching);
                felt = true;
            }
        }
        return felt;
    }
}
