// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace UBoardSim.App;

/// <summary>Panels that cover the window's content, drawn in its overlay layer, so that they work in the browser too.</summary>
internal static class WindowOverlay
{
    /// <summary>Shows a panel over <paramref name="visual"/>'s window, as large as it; false when the visual is not in one.</summary>
    public static bool Show(Visual visual, Func<TopLevel, Border> make, out Border? panel)
    {
        panel = null;
        if (TopLevel.GetTopLevel(visual) is not { } topLevel || OverlayLayer.GetOverlayLayer(topLevel) is not { } layer) return false;
        var shown = panel = make(topLevel);
        (shown.Width, shown.Height) = (layer.Bounds.Width, layer.Bounds.Height);
        void Fit(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (Visual.BoundsProperty == e.Property) (shown.Width, shown.Height) = (layer.Bounds.Width, layer.Bounds.Height);
        }
        layer.PropertyChanged += Fit;
        shown.DetachedFromVisualTree += (_, _) => layer.PropertyChanged -= Fit;
        layer.Children.Add(shown);
        return true;
    }

    public static void Close(Control panel) => (panel.Parent as Panel)?.Children.Remove(panel);
}

/// <summary>A question with two answers, over the window.</summary>
public sealed class QuestionPanel : Border
{
    private QuestionPanel(string title, string text, string yes, string no, Action<bool> answered)
    {
        Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0));
        Yes = new Button { Content = yes, IsDefault = true };
        No = new Button { Content = no, IsCancel = true };
        void Answer(bool answer)
        {
            WindowOverlay.Close(this);
            answered(answer);
        }
        Yes.Click += (_, _) => Answer(true);
        No.Click += (_, _) => Answer(false);
        Child = new Border
        {
            Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(20, 16), Margin = new Thickness(16),
            Width = 420, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.Black, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = text, Foreground = Brushes.Black, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { No, Yes },
                    },
                },
            },
        };
        AttachedToVisualTree += (_, _) => No.Focus();
    }

    public Button Yes { get; }

    public Button No { get; }

    /// <summary>Asks over <paramref name="visual"/>'s window; null, and no answer, when the visual is not in one.</summary>
    public static QuestionPanel? Ask(Visual visual, string title, string text, string yes, string no, Action<bool> answered) =>
        WindowOverlay.Show(visual, _ => new QuestionPanel(title, text, yes, no, answered), out var panel) ? (QuestionPanel)panel! : null;
}
