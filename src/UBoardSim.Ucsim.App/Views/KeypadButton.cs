// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;

namespace UBoardSim.Ucsim.App.Views;

/// <summary>
/// A keypad key: <see cref="IsHeld"/> is true from the moment the pointer presses it until the pointer is released or
/// the press is lost, so a program sees the key down for as long as it is held (a key in Wookie's Keypad window is
/// momentary).
/// </summary>
public sealed class KeypadButton : Button
{
    public static readonly StyledProperty<bool> IsHeldProperty =
        AvaloniaProperty.Register<KeypadButton, bool>(nameof(IsHeld), defaultBindingMode: BindingMode.TwoWay);

    public bool IsHeld
    {
        get => GetValue(IsHeldProperty);
        set => SetValue(IsHeldProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) IsHeld = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        IsHeld = false;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        IsHeld = false;
    }
}
