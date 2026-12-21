// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UBoardSim.Components.Instruments;

namespace UBoardSim.App;

/// <summary>
/// A logic analyzer: pick channels from a probe (<see cref="ILogicProbe"/>), record them while the simulation runs,
/// and read the waveforms with protocol decoders (UART, SPI, I2C, I2S) drawn under them and listed beside them. The
/// wheel zooms about the pointer and dragging pans. A recording can be saved as a Value Change Dump (.vcd) file for
/// PulseView or GTKWave. The probe comes from <c>source</c>, asked again a few times a second: a new probe (a new run
/// or a new board) ends the recording and lists its channels. With <c>idleChannels</c>, the channels are listed before a
/// run too, and Record then arms the analyzer: the recording starts with the next run, from its first step.
/// </summary>
public sealed class LogicAnalyzerView : UserControl
{
    private const int DecodedListLimit = 5000;
    private const double DefaultSpanSeconds = 0.01;

    private readonly Func<ILogicProbe?> source;
    private readonly Func<IReadOnlyList<string>>? idleChannels;
    private IReadOnlyList<string> idleNames = [];
    private bool armed;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly HashSet<string> selected = [];
    private readonly List<DecoderSpec> decoders = [];
    private readonly List<DecodedItem> decodedItems = [];
    private ILogicProbe? probe, recordingProbe;
    private LogicCapture? capture;

    private readonly TextBox filterBox = new() { PlaceholderText = "Filter channels" };
    private readonly StackPanel channelPanel = new() { Spacing = 0 };
    private readonly Button recordButton = new() { Content = "Record" };
    private readonly Button fitButton = new() { Content = "Fit" };
    private readonly Button zoomInButton = new() { Content = "Zoom in" };
    private readonly Button zoomOutButton = new() { Content = "Zoom out" };
    private readonly Button exportButton = new() { Content = "Save .vcd...", IsEnabled = false };
    private readonly Button clearButton = new() { Content = "Clear" };
    private readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray };
    private readonly WaveformControl waves = new();
    private readonly ListBox decodedList = new() { FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12 };
    private readonly ComboBox decoderKind = new() { ItemsSource = new[] { "UART", "SPI", "I2C", "I2S" }, SelectedIndex = 0, MinWidth = 80 };
    private readonly WrapPanel decoderFields = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel decoderListPanel = new() { Spacing = 2 };
    private readonly List<(string Role, ComboBox Box, bool Optional)> roleBoxes = [];
    private readonly TextBox baudBox = new() { Text = "115200", Width = 90 };
    private readonly ComboBox modeBox = new() { ItemsSource = new[] { "Mode 0", "Mode 1", "Mode 2", "Mode 3" }, SelectedIndex = 0 };
    private readonly CheckBox philipsBox = new() { Content = "Philips (data one BCK after WS)", IsChecked = true };
    private readonly CheckBox invertedBox = new() { Content = "Idles low", IsChecked = false };

    /// <summary>A decoder the user added: its kind, the channels by name for each role, and its settings.</summary>
    private sealed record DecoderSpec(string Kind, string[] Channels, double Baud, int Mode, bool Philips, bool Inverted)
    {
    }

    /// <param name="source">The probe of the running simulation, or null when nothing runs. It should return the same
    /// object while the same simulation runs.</param>
    /// <param name="idleChannels">The channels the next run's probe will offer, listed while nothing runs; null when
    /// they are known only from a running probe.</param>
    public LogicAnalyzerView(Func<ILogicProbe?> source, Func<IReadOnlyList<string>>? idleChannels = null)
    {
        this.source = source;
        this.idleChannels = idleChannels;
        timer.Tick += (_, _) => Poll();
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            StopRecording();
        };

        recordButton.Click += (_, _) =>
        {
            if (null != recordingProbe) StopRecording();
            else if (armed) Disarm();
            else StartRecording();
        };
        ToolTip.SetTip(recordButton, null == idleChannels
            ? "Record the checked channels from now on, while the simulation runs"
            : "Record the checked channels from now on; before a run, record from the run's start");
        fitButton.Click += (_, _) => waves.Fit();
        zoomInButton.Click += (_, _) => waves.Zoom(0.5, 0.5);
        zoomOutButton.Click += (_, _) => waves.Zoom(2, 0.5);
        exportButton.Click += async (_, _) => await SaveVcd();
        clearButton.Click += (_, _) => Clear();
        ToolTip.SetTip(clearButton, "Discard the recording and its decoded data; while recording, start again from now");
        ToolTip.SetTip(exportButton, "Save the recording as a Value Change Dump file, which PulseView and GTKWave open");
        filterBox.TextChanged += (_, _) => ListChannels();
        decoderKind.SelectionChanged += (_, _) => BuildDecoderFields();
        decodedList.SelectionChanged += (_, _) =>
        {
            int index = decodedList.SelectedIndex;
            if (0 <= index && decodedItems.Count > index) waves.CenterOn(decodedItems[index]);
        };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(4) };
        foreach (var control in new Control[] { recordButton, clearButton, fitButton, zoomInButton, zoomOutButton, exportButton,
                     statusText })
            toolbar.Children.Add(control);

        var channels = new DockPanel { Margin = new Thickness(4) };
        DockPanel.SetDock(filterBox, Dock.Top);
        channels.Children.Add(filterBox);
        channels.Children.Add(new ScrollViewer { Content = channelPanel, Margin = new Thickness(0, 4, 0, 0) });

        var add = new Button { Content = "Add decoder" };
        add.Click += (_, _) => AddDecoderFromFields();
        var decoderBar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(4),
            Children = { new TextBlock { Text = "Decoder", VerticalAlignment = VerticalAlignment.Center }, decoderKind, decoderFields, add },
        };
        var decoderPane = new DockPanel { Margin = new Thickness(4) };
        DockPanel.SetDock(decoderBar, Dock.Top);
        DockPanel.SetDock(decoderListPanel, Dock.Top);
        decoderPane.Children.Add(decoderBar);
        decoderPane.Children.Add(decoderListPanel);
        decoderPane.Children.Add(decodedList);

        var right = new Grid { RowDefinitions = new RowDefinitions("2*,4,*") };
        var waveScroller = new ScrollViewer
        {
            Content = waves, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(waveScroller, 0);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = Brushes.WhiteSmoke };
        Grid.SetRow(splitter, 1);
        Grid.SetRow(decoderPane, 2);
        right.Children.Add(waveScroller);
        right.Children.Add(splitter);
        right.Children.Add(decoderPane);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("220,4,*") };
        Grid.SetColumn(channels, 0);
        var columnSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.WhiteSmoke };
        Grid.SetColumn(columnSplitter, 1);
        Grid.SetColumn(right, 2);
        body.Children.Add(channels);
        body.Children.Add(columnSplitter);
        body.Children.Add(right);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(body);
        Content = root;

        BuildDecoderFields();
        Poll();
    }

    /// <summary>The recording shown, or null.</summary>
    public LogicCapture? Capture => capture;

    public bool Recording => null != recordingProbe;

    /// <summary>Whether the next run starts a recording.</summary>
    public bool Armed => armed;

    /// <summary>The decoders' results, in the order of the decoders and then of time.</summary>
    public IReadOnlyList<DecodedItem> Decoded => decodedItems;

    /// <summary>Checks or unchecks a channel by name, as clicking it does.</summary>
    public void Select(string channel, bool check = true)
    {
        if (check) selected.Add(channel);
        else selected.Remove(channel);
        ListChannels();
        BuildDecoderFields();
    }

    /// <summary>Asks the source for its probe again; the view does this a few times a second.</summary>
    public void Poll()
    {
        var current = source();
        if (!ReferenceEquals(current, probe))
        {
            if (null != recordingProbe)
            {
                StopRecording();
                Status("The simulation stopped, which ended the recording.");
            }
            probe = current;
            ListChannels();
            if (null != probe && armed)
            {
                armed = false;
                StartRecording();
            }
            else if (null == probe && null == capture) Status(IdleText);
        }
        else if (null == probe && null != idleChannels)
        {
            var names = idleChannels();
            if (!names.SequenceEqual(idleNames)) ListChannels();
        }
        if (null != recordingProbe && null != capture)
        {
            waves.Follow(recordingProbe.Now);
            Status($"Recording: {FormatChanges(capture)}, {WaveformControl.FormatTime(recordingProbe.Now - capture.StartSeconds)}");
        }
    }

    public void StartRecording()
    {
        if (null == probe)
        {
            if (null == idleChannels)
            {
                Status("Run the simulation first.");
            }
            else if (!idleNames.Any(selected.Contains))
            {
                Status("Check the channels to record.");
            }
            else
            {
                armed = true;
                recordButton.Content = "Cancel";
                Status("Armed: the recording starts when the simulation runs.");
            }
            return;
        }
        var indices = new List<int>();
        for (int channel = 0; probe.ChannelNames.Count > channel; ++channel)
            if (selected.Contains(probe.ChannelNames[channel])) indices.Add(channel);
        if (0 == indices.Count)
        {
            Status("Check the channels to record.");
            return;
        }
        capture = probe.Start(indices);
        recordingProbe = probe;
        decodedItems.Clear();
        decodedList.ItemsSource = null;
        waves.Show(capture, [], DefaultSpanSeconds);
        recordButton.Content = "Stop";
        exportButton.IsEnabled = false;
        ListChannels();
        BuildDecoderFields();
    }

    /// <summary>Takes back a recording armed for the next run.</summary>
    public void Disarm()
    {
        if (!armed) return;
        armed = false;
        recordButton.Content = "Record";
        Status(IdleText);
    }

    private string IdleText => null == idleChannels
        ? "Run the simulation to record its signals."
        : "Check channels and press Record to record from the start of the next run.";

    public void StopRecording()
    {
        if (null == recordingProbe || null == capture) return;
        recordingProbe.Stop();
        recordingProbe = null;
        recordButton.Content = "Record";
        exportButton.IsEnabled = true;
        ListChannels();
        Decode();
        waves.Fit();
        Status($"{FormatChanges(capture)} in {WaveformControl.FormatTime(capture.EndSeconds - capture.StartSeconds)}"
            + (capture.Truncated ? $"; the recording stopped taking changes at {capture.MaxEdges:N0}" : ""));
    }

    /// <summary>Discards the recording and what was decoded from it. While recording, a new recording of the same
    /// channels starts from now.</summary>
    public void Clear()
    {
        armed = false;
        if (null != recordingProbe)
        {
            recordingProbe.Stop();
            recordingProbe = null;
            capture = null;
            StartRecording();
            return;
        }
        capture = null;
        decodedItems.Clear();
        decodedList.ItemsSource = null;
        waves.Clear();
        recordButton.Content = "Record";
        exportButton.IsEnabled = false;
        ListChannels();
        Status(null == probe ? IdleText : "Cleared. Check channels and press Record.");
    }

    private static string FormatChanges(LogicCapture recording) =>
        1 == recording.EdgeCount ? "1 change" : $"{recording.EdgeCount:N0} changes";

    private void Status(string text) => statusText.Text = text;

    private void ListChannels()
    {
        channelPanel.Children.Clear();
        if (null == probe && null != idleChannels) idleNames = idleChannels();
        var names = probe?.ChannelNames ?? (null != idleChannels ? idleNames : capture?.Channels) ?? [];
        string filter = filterBox.Text ?? "";
        foreach (string name in names)
        {
            if (0 < filter.Length && !name.Contains(filter, StringComparison.OrdinalIgnoreCase) && !selected.Contains(name)) continue;
            // A TextBlock, not the string: a check box takes "_" in a string as an access key and hides it.
            var box = new CheckBox { Content = new TextBlock { Text = name }, IsChecked = selected.Contains(name), IsEnabled = null == recordingProbe };
            box.IsCheckedChanged += (_, _) =>
            {
                if (true == box.IsChecked) selected.Add(name);
                else selected.Remove(name);
                BuildDecoderFields();
            };
            channelPanel.Children.Add(box);
        }
    }

    /// <summary>The channels a decoder can read: the recording's, or the checked ones before a recording.</summary>
    private IReadOnlyList<string> DecoderChannels() =>
        capture?.Channels ?? (probe?.ChannelNames ?? idleNames).Where(selected.Contains).ToArray();

    private void BuildDecoderFields()
    {
        decoderFields.Children.Clear();
        roleBoxes.Clear();
        var channels = DecoderChannels();
        void Role(string role, bool optional = false)
        {
            var items = optional ? new[] { "(none)" }.Concat(channels).ToArray() : channels.ToArray();
            var box = new ComboBox { ItemsSource = items, MinWidth = 110, SelectedIndex = optional ? 0 : Math.Min(roleBoxes.Count, items.Length - 1) };
            roleBoxes.Add((role, box, optional));
            decoderFields.Children.Add(new TextBlock { Text = role, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) });
            decoderFields.Children.Add(box);
        }
        // The settings' controls are kept across rebuilds, so each leaves its old panel first.
        foreach (var kept in new Control[] { baudBox, modeBox, philipsBox, invertedBox })
            if (kept.Parent is Panel old) old.Children.Remove(kept);
        Control Labeled(string label, Control control) => new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(6, 0, 0, 0),
            Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, control },
        };
        switch (decoderKind.SelectedItem as string)
        {
            case "UART":
                Role("Line");
                decoderFields.Children.Add(Labeled("Baud", baudBox));
                decoderFields.Children.Add(invertedBox);
                break;
            case "SPI":
                Role("SCK");
                Role("MOSI");
                Role("MISO", optional: true);
                Role("CS", optional: true);
                decoderFields.Children.Add(modeBox);
                break;
            case "I2C":
                Role("SCL");
                Role("SDA");
                break;
            default:
                Role("BCK");
                Role("WS");
                Role("DATA");
                decoderFields.Children.Add(philipsBox);
                break;
        }
    }

    private void AddDecoderFromFields()
    {
        string kind = decoderKind.SelectedItem as string ?? "UART";
        var names = new List<string>();
        foreach (var (role, box, optional) in roleBoxes)
        {
            string? name = box.SelectedItem as string;
            if (optional && (null == name || "(none)" == name))
            {
                names.Add("");
                continue;
            }
            if (null == name)
            {
                Status($"Choose the {role} channel. Check the channels first; a decoder reads checked channels.");
                return;
            }
            names.Add(name);
        }
        double baud = 115200;
        if ("UART" == kind && (!double.TryParse(baudBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out baud) || 0 >= baud))
        {
            Status("The baud rate must be a positive number.");
            return;
        }
        AddDecoder(kind, names.ToArray(), baud, Math.Max(0, modeBox.SelectedIndex), true == philipsBox.IsChecked,
            true == invertedBox.IsChecked);
    }

    /// <summary>Adds a decoder, as the decoder bar does: <paramref name="kind"/> is UART, SPI, I2C, or I2S, and
    /// <paramref name="channels"/> names its channels in the bar's order (UART: the line; SPI: SCK, MOSI, MISO, CS, the
    /// last two "" when not used; I2C: SCL, SDA; I2S: BCK, WS, DATA).</summary>
    public void AddDecoder(string kind, string[] channels, double baud = 115200, int mode = 0, bool philips = true,
        bool inverted = false)
    {
        decoders.Add(new DecoderSpec(kind, channels, baud, mode, philips, inverted));
        ListDecoders();
        if (null == recordingProbe) Decode();
    }

    private void ListDecoders()
    {
        decoderListPanel.Children.Clear();
        foreach (var spec in decoders)
        {
            var remove = new Button { Content = "Remove", Padding = new Thickness(6, 1) };
            remove.Click += (_, _) =>
            {
                decoders.Remove(spec);
                ListDecoders();
                if (null == recordingProbe) Decode();
            };
            string detail = spec.Kind switch
            {
                "UART" => $", {spec.Baud.ToString(CultureInfo.InvariantCulture)} baud" + (spec.Inverted ? ", idles low" : ""),
                "SPI" => $", mode {spec.Mode}",
                "I2S" => spec.Philips ? ", Philips" : ", MSB-aligned",
                _ => "",
            };
            decoderListPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { remove, new TextBlock { Text = Name(spec) + ": " + string.Join(", ", spec.Channels.Where(c => 0 < c.Length)) + detail, VerticalAlignment = VerticalAlignment.Center } },
            });
        }
    }

    /// <summary>The decoder's name in the rows: its kind, numbered when there are several of that kind.</summary>
    private string Name(DecoderSpec spec)
    {
        var same = decoders.Where(d => d.Kind == spec.Kind).ToList();
        return 1 < same.Count ? $"{spec.Kind} {same.IndexOf(spec) + 1}" : spec.Kind;
    }

    /// <summary>Runs the decoders over the recording.</summary>
    private void Decode()
    {
        decodedItems.Clear();
        if (null != capture)
        {
            foreach (var spec in decoders)
            {
                int[] channels = spec.Channels.Select(name => 0 == name.Length ? -1 : capture.IndexOf(name)).ToArray();
                bool missing = spec.Channels.Where((name, i) => 0 < name.Length && 0 > channels[i]).Any();
                if (missing) continue;
                var items = spec.Kind switch
                {
                    "UART" => LogicDecoders.Uart(capture, channels[0], spec.Baud, inverted: spec.Inverted),
                    "SPI" => LogicDecoders.Spi(capture, channels[0], channels[1], channels[2], channels[3], spec.Mode),
                    "I2C" => LogicDecoders.I2c(capture, channels[0], channels[1]),
                    _ => LogicDecoders.I2s(capture, channels[0], channels[1], channels[2], spec.Philips),
                };
                string label = Name(spec);
                foreach (var item in items)
                    decodedItems.Add(item with { Row = "UART" == spec.Kind ? label : $"{label} {item.Row}" });
            }
        }
        var lines = new List<string>();
        foreach (var item in decodedItems.Take(DecodedListLimit))
        {
            double start = item.Start - (capture?.StartSeconds ?? 0);
            lines.Add($"{WaveformControl.FormatTime(start),12}  {item.Row}  {item.Text}" + (null == item.Problem ? "" : $"  ({item.Problem})"));
        }
        if (DecodedListLimit < decodedItems.Count) lines.Add($"... and {decodedItems.Count - DecodedListLimit:N0} more");
        decodedList.ItemsSource = lines;
        waves.SetDecoded(decodedItems);
    }

    private async Task SaveVcd()
    {
        if (null == capture || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the recording",
            SuggestedFileName = "recording.vcd",
            DefaultExtension = "vcd",
            FileTypeChoices = [new FilePickerFileType("Value Change Dump") { Patterns = ["*.vcd"] }],
        });
        if (null == target) return;
        await using var stream = await target.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(capture.ToVcd());
        Status($"Saved {target.Name}.");
    }

    /// <summary>The waveforms: a time axis, one row per channel, and one row per decoder row.</summary>
    private sealed class WaveformControl : Control
    {
        private const double Gutter = 150, AxisHeight = 22, ChannelHeight = 26, DecodedHeight = 22;

        private LogicCapture? capture;
        private IReadOnlyList<DecodedItem> decoded = [];
        private List<string> decodedRows = [];
        private double viewStart, viewSpan = DefaultSpanSeconds;
        private double? liveEnd;
        private double? cursorX;
        private Point? dragFrom;
        private double dragStart;

        private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x24, 0x2B));
        private static readonly IBrush GutterBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x31, 0x3A));
        private static readonly Pen WavePen = new(new SolidColorBrush(Color.FromRgb(0x5C, 0xE0, 0x8A)), 1.2);
        private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 1);
        private static readonly Pen CursorPen = new(Brushes.Orange, 1);
        private static readonly IBrush ItemBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x5C, 0x8A));
        private static readonly IBrush ProblemBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0x30, 0x30));
        private static readonly IBrush Faint = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));

        public WaveformControl()
        {
            ClipToBounds = true;
            Focusable = true;
        }

        public void Show(LogicCapture recording, IReadOnlyList<DecodedItem> items, double span)
        {
            capture = recording;
            viewSpan = span;
            viewStart = recording.StartSeconds;
            liveEnd = recording.StartSeconds;
            SetDecoded(items);
        }

        /// <summary>Shows no recording.</summary>
        public void Clear()
        {
            capture = null;
            liveEnd = null;
            cursorX = null;
            SetDecoded([]);
        }

        public void SetDecoded(IReadOnlyList<DecodedItem> items)
        {
            decoded = items;
            decodedRows = items.Select(i => i.Row).Distinct().ToList();
            InvalidateMeasure();
            InvalidateVisual();
        }

        /// <summary>While recording: shows the span ending at <paramref name="now"/>.</summary>
        public void Follow(double now)
        {
            liveEnd = now;
            if (null != capture) viewStart = Math.Max(capture.StartSeconds, now - viewSpan);
            InvalidateVisual();
        }

        public void Fit()
        {
            liveEnd = null;
            if (null == capture) return;
            viewStart = capture.StartSeconds;
            viewSpan = Math.Max(1e-9, capture.EndSeconds - capture.StartSeconds);
            InvalidateVisual();
        }

        /// <summary>Scales the span by <paramref name="factor"/> about the point <paramref name="fraction"/> of the
        /// way across the plot.</summary>
        public void Zoom(double factor, double fraction)
        {
            double pivot = viewStart + fraction * viewSpan;
            viewSpan = Math.Clamp(viewSpan * factor, 1e-9, 1e4);
            viewStart = pivot - fraction * viewSpan;
            InvalidateVisual();
        }

        public void CenterOn(DecodedItem item)
        {
            double length = Math.Max(item.End - item.Start, 1e-9);
            if (viewSpan < 2 * length || viewSpan > 50 * length) viewSpan = 8 * length;
            viewStart = (item.Start + item.End) / 2 - viewSpan / 2;
            InvalidateVisual();
        }

        private double PlotWidth => Math.Max(1, Bounds.Width - Gutter);

        private double X(double seconds) => Gutter + (seconds - viewStart) / viewSpan * PlotWidth;

        protected override Size MeasureOverride(Size availableSize)
        {
            int channels = capture?.Channels.Count ?? 0;
            return new Size(0, AxisHeight + channels * ChannelHeight + decodedRows.Count * DecodedHeight + 8);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            double fraction = Math.Clamp((e.GetPosition(this).X - Gutter) / PlotWidth, 0, 1);
            Zoom(0 < e.Delta.Y ? 0.8 : 1.25, fraction);
            e.Handled = true;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            dragFrom = e.GetPosition(this);
            dragStart = viewStart;
            e.Pointer.Capture(this);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            var at = e.GetPosition(this);
            cursorX = Gutter <= at.X ? at.X : null;
            if (dragFrom is { } from)
            {
                liveEnd = null;
                viewStart = dragStart - (at.X - from.X) / PlotWidth * viewSpan;
            }
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            dragFrom = null;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            cursorX = null;
            InvalidateVisual();
        }

        /// <summary>A time with a unit that keeps it between 1 and 1000, to four significant digits.</summary>
        public static string FormatTime(double seconds)
        {
            double size = Math.Abs(seconds);
            var (scale, unit) = size >= 1 || 0 == size ? (1.0, "s") : size >= 1e-3 ? (1e3, "ms") : size >= 1e-6 ? (1e6, "µs") : (1e9, "ns");
            return (seconds * scale).ToString("0.###", CultureInfo.InvariantCulture) + " " + unit;
        }

        private static double NiceStep(double rough)
        {
            double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double mantissa = rough / power;
            return (mantissa <= 1 ? 1 : mantissa <= 2 ? 2 : mantissa <= 5 ? 5 : 10) * power;
        }

        private static FormattedText Text(string text, IBrush brush, double size = 11) =>
            new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            context.FillRectangle(Background, bounds);
            context.FillRectangle(GutterBrush, new Rect(0, 0, Gutter, Bounds.Height));
            if (null == capture)
            {
                context.DrawText(Text("Check channels and press Record while the simulation runs.", Brushes.Gainsboro, 12),
                    new Point(Gutter + 10, AxisHeight + 6));
                return;
            }
            double origin = capture.StartSeconds;
            double dataEnd = liveEnd ?? capture.EndSeconds;
            var plot = new Rect(Gutter, 0, PlotWidth, Bounds.Height);

            // The time axis, from the recording's start.
            double step = NiceStep(viewSpan / Math.Max(2, PlotWidth / 110));
            using (context.PushClip(plot))
            {
                double first = Math.Ceiling((viewStart - origin) / step) * step;
                for (double t = first; viewStart + viewSpan > origin + t; t += step)
                {
                    double x = X(origin + t);
                    context.DrawLine(GridPen, new Point(x, AxisHeight - 4), new Point(x, Bounds.Height));
                    context.DrawText(Text(FormatTime(t), Brushes.Gainsboro), new Point(x + 3, 3));
                }
                // Outside the recording.
                double left = X(origin), right = X(dataEnd);
                if (left > Gutter) context.FillRectangle(Faint, new Rect(Gutter, AxisHeight, left - Gutter, Bounds.Height));
                if (right < Bounds.Width) context.FillRectangle(Faint, new Rect(right, AxisHeight, Bounds.Width - right, Bounds.Height));
            }

            double y = AxisHeight;
            for (int channel = 0; capture.Channels.Count > channel; ++channel, y += ChannelHeight)
            {
                context.DrawText(Text(capture.Channels[channel], Brushes.White), new Point(6, y + 6));
                using (context.PushClip(plot)) DrawChannel(context, channel, y + 5, y + ChannelHeight - 5, dataEnd);
            }
            foreach (string row in decodedRows)
            {
                context.DrawText(Text(row, Brushes.LightSkyBlue, 10), new Point(6, y + 5));
                using (context.PushClip(plot)) DrawDecodedRow(context, row, y + 2, y + DecodedHeight - 2);
                y += DecodedHeight;
            }

            if (cursorX is double cursor)
            {
                context.DrawLine(CursorPen, new Point(cursor, AxisHeight), new Point(cursor, Bounds.Height));
                double seconds = viewStart + (cursor - Gutter) / PlotWidth * viewSpan;
                var label = Text(FormatTime(seconds - origin), Brushes.Orange);
                context.FillRectangle(Background, new Rect(cursor + 2, AxisHeight, label.Width + 4, label.Height));
                context.DrawText(label, new Point(cursor + 4, AxisHeight));
            }
        }

        private void DrawChannel(DrawingContext context, int channel, double high, double low, double dataEnd)
        {
            var recording = capture!;
            double start = Math.Max(viewStart, recording.StartSeconds);
            double end = Math.Min(viewStart + viewSpan, dataEnd);
            if (end <= start) return;
            var edges = recording.EdgesOf(channel);
            int first = recording.CountThrough(channel, start), last = recording.CountThrough(channel, end);
            double width = X(end) - X(start);
            if (last - first > 4 * width)
            {
                // More changes than pixels: each column shows its level, or a full-height bar where it changes.
                double perPixel = viewSpan / PlotWidth;
                for (double x = X(start); X(end) > x; ++x)
                {
                    double t = viewStart + (x - Gutter) * perPixel;
                    int a = recording.CountThrough(channel, t), b = recording.CountThrough(channel, t + perPixel);
                    if (b > a) context.DrawLine(WavePen, new Point(x, high), new Point(x, low));
                    else
                    {
                        double level = recording.LevelAt(channel, t) ? high : low;
                        context.DrawLine(WavePen, new Point(x, level), new Point(x + 1, level));
                    }
                }
                return;
            }
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                bool level = recording.LevelAt(channel, start);
                g.BeginFigure(new Point(X(start), level ? high : low), false);
                for (int i = first; last > i; ++i)
                {
                    double x = X(edges[i].Seconds);
                    g.LineTo(new Point(x, level ? high : low));
                    level = edges[i].Level;
                    g.LineTo(new Point(x, level ? high : low));
                }
                g.LineTo(new Point(X(end), level ? high : low));
                g.EndFigure(false);
            }
            context.DrawGeometry(null, WavePen, geometry);
        }

        private void DrawDecodedRow(DrawingContext context, string row, double top, double bottom)
        {
            double viewEnd = viewStart + viewSpan;
            double lastRight = double.NegativeInfinity;
            foreach (var item in decoded)
            {
                if (row != item.Row || item.End < viewStart || item.Start > viewEnd) continue;
                double left = X(item.Start), right = Math.Max(X(item.End), left + 1);
                if (right <= lastRight + 0.5) continue;
                lastRight = right;
                var box = new Rect(left, top, right - left, bottom - top);
                context.FillRectangle(null == item.Problem ? ItemBrush : ProblemBrush, box, 3);
                var text = Text(item.Text, Brushes.White, 10);
                if (text.Width + 4 < box.Width)
                    context.DrawText(text, new Point(left + (box.Width - text.Width) / 2, top + (box.Height - text.Height) / 2));
            }
        }
    }
}
