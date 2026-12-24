// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Peripherals;
using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Core.Boards;

/// <summary>A board's header pin on a chip with the AVRxt core. The board can join it to more than one of the chip's pins, which
/// then see one another's levels.</summary>
public sealed class XtBoardPin : IDigitalPin
{
    private bool? outside;

    public XtBoardPin(string name, params XtPin[] chipPins)
    {
        Name = name;
        ChipPins = chipPins;
        Drive = Combined;
        foreach (var pin in chipPins)
        {
            pin.StateChanged += Update;
        }
    }

    public string Name { get; }

    /// <summary>The chip's pins on this header pin.</summary>
    public IReadOnlyList<XtPin> ChipPins { get; }

    public PinDrive Drive { get; private set; }

    /// <summary>The level on the pin.</summary>
    public bool Level => outside ?? Drive switch
    {
        PinDrive.Low => false,
        PinDrive.High or PinDrive.InputPullUp => true,
        _ => ChipPins[0].Level,
    };

    public event Action<IDigitalPin>? DriveChanged;

    public void Apply(bool high) => SetExternal(high);

    /// <summary>Puts a level on the pin from outside, or none (null).</summary>
    public void SetExternal(bool? high)
    {
        outside = high;
        ShareLevels();
    }

    /// <summary>Puts a voltage on the pin from outside, for the chip's analog inputs; null where only a level is known.</summary>
    public void SetVolts(double? volts)
    {
        foreach (var pin in ChipPins)
        {
            pin.Volts = volts;
        }
    }

    private PinDrive Combined => Others(null);

    /// <summary>What the chip's pins, all but one, drive the header pin with together. A low output has it over a high one.</summary>
    private PinDrive Others(XtPin? except)
    {
        var together = PinDrive.Input;
        foreach (var pin in ChipPins)
        {
            if (pin == except)
            {
                continue;
            }
            switch (pin.State)
            {
                case PinState.Low:
                    return PinDrive.Low;
                case PinState.High:
                    together = PinDrive.High;
                    break;
                case PinState.InputPullUp when PinDrive.Input == together:
                    together = PinDrive.InputPullUp;
                    break;
            }
        }
        return together;
    }

    private void Update()
    {
        var drive = Combined;
        bool changed = drive != Drive;
        Drive = drive;
        if (1 < ChipPins.Count)
        {
            ShareLevels();
        }
        if (changed)
        {
            DriveChanged?.Invoke(this);
        }
    }

    private void ShareLevels()
    {
        foreach (var pin in ChipPins)
        {
            pin.SetExternal(outside ?? Others(pin) switch
            {
                PinDrive.Low => false,
                PinDrive.High or PinDrive.InputPullUp => true,
                _ => null,
            });
        }
    }
}
