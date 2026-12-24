// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using UBoardSim.Reporting;

namespace UBoardSim.App;

/// <summary>Help > About uBoardSim: the build, the license, and where the manual and the source are. Close, Escape, or a click
/// beside it closes it. It is drawn in the window's overlay layer, so it works in the browser too.</summary>
public sealed class AboutPanel : Border
{
    private const string SourceAddress = "https://github.com/bfiegelAtMissouri/uBoardSim";

    private AboutPanel(TopLevel topLevel, Action openManual, string? performance)
    {
        Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0));
        var close = new Button { Content = "Close", IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        var manual = new Button { Content = "Manual" };
        manual.Click += (_, _) => openManual();
        var source = new Button { Content = "Source and licenses" };
        source.Click += async (_, _) => await topLevel.Launcher.LaunchUriAsync(new Uri(SourceAddress));
        using var icon = AssetLoader.Open(new Uri("avares://UBoardSim.App/Assets/uBoardSim.png"));
        static TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Black };
        var card = new Border
        {
            Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(20, 16), Margin = new Thickness(16),
            Width = 460, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 14,
                        Children =
                        {
                            new Image { Source = new Bitmap(icon), Width = 64, Height = 64 },
                            new StackPanel
                            {
                                VerticalAlignment = VerticalAlignment.Center,
                                Children =
                                {
                                    new TextBlock { Text = "uBoardSim", FontSize = 22, FontWeight = FontWeight.SemiBold, Foreground = Brushes.Black },
                                    new SelectableTextBlock { Text = $"Build {CrashLog.Build}", Foreground = Brushes.DimGray },
                                },
                            },
                        },
                    },
                    Line("A simulator of microcontroller boards and the circuits around them."),
                    Line("Copyright (c) 2026 Brian Fiegel. MIT License. Written in collaboration with the generative AI model Claude Opus 5.5 (Anthropic)."),
                    Speed(topLevel, performance),
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { manual, source, close },
                    },
                },
            },
        };
        Child = card;
        PointerPressed += (_, e) =>
        {
            if (!card.Bounds.Contains(e.GetPosition(this)))
            {
                Close();
            }
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (Key.Escape == e.Key)
            {
                Close();
                e.Handled = true;
            }
        };
        AttachedToVisualTree += (_, _) => close.Focus();
    }

    /// <summary>The run's speed and the computer it ran on, with a button that copies both; empty when nothing has run.</summary>
    private static StackPanel Speed(TopLevel topLevel, string? performance)
    {
        var section = new StackPanel { Spacing = 6, IsVisible = null != performance };
        string details = $"{performance}\n{Computer()}";
        section.Children.Add(new TextBlock { Text = "Speed of the design's run", FontWeight = FontWeight.SemiBold, Foreground = Brushes.Black });
        section.Children.Add(new SelectableTextBlock { Text = details, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Black });
        var copy = new Button { Content = "Copy speed details" };
        copy.Click += async (_, _) =>
        {
            if (topLevel.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync($"uBoardSim {CrashLog.Build}\n{details}");
                copy.Content = "Copied";
            }
        };
        section.Children.Add(copy);
        return section;
    }

    /// <summary>The processor and the system, without anything that names the computer or its user.</summary>
    private static string Computer()
    {
        string? processor = OperatingSystem.IsWindows()
            ? Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string
            : null;
        return $"{processor?.Trim() ?? RuntimeInformation.ProcessArchitecture.ToString()}, {Environment.ProcessorCount} threads, {RuntimeInformation.OSDescription}";
    }

    /// <summary>Shows the panel over <paramref name="visual"/>'s window; null when the visual is not in one.</summary>
    /// <param name="openManual">What the Manual button does.</param>
    /// <param name="performance">Where the time of the design's run went; null when none has run.</param>
    public static AboutPanel? Show(Visual visual, Action openManual, string? performance = null)
    {
        if (TopLevel.GetTopLevel(visual) is not { } topLevel || OverlayLayer.GetOverlayLayer(topLevel) is not { } layer)
        {
            return null;
        }
        var panel = new AboutPanel(topLevel, openManual, performance) { Width = layer.Bounds.Width, Height = layer.Bounds.Height };
        void Fit(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (BoundsProperty == e.Property)
            {
                panel.Width = layer.Bounds.Width;
                panel.Height = layer.Bounds.Height;
            }
        }
        layer.PropertyChanged += Fit;
        panel.DetachedFromVisualTree += (_, _) => layer.PropertyChanged -= Fit;
        layer.Children.Add(panel);
        return panel;
    }

    private void Close() => (Parent as Panel)?.Children.Remove(this);
}
