// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>
/// The workspace of a Feather ESP32-S3 TFT running CircuitPython: the board with its screen, NeoPixel, red LED, and
/// BOOT and RESET buttons; an editor for the program on the CIRCUITPY drive (code.py unless another program file is
/// opened from the drive); the serial console; and controls for the
/// sensors on the STEMMA QT connector, the analog pins, and the battery. The board runs at up to real time on the
/// user-interface thread, as the breadboard's simulation does.
/// </summary>
public sealed class FeatherView : UserControl
{
    private const double SliceSeconds = 0.002;
    private const double BudgetMilliseconds = 12;
    private const int ScreenScale = 2;
    private const int SerialLimit = 200_000;

    private readonly FirmwareStore store;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch wall = new();
    private double owedSeconds, lastWall, measuredSince, simulatedSince;
    private CircuitPythonFeather? feather;
    private byte[]? rom, firmware;

    private readonly WriteableBitmap screen = new(
        new PixelSize(FeatherEsp32S3Tft.ScreenWidth, FeatherEsp32S3Tft.ScreenHeight), new Vector(96, 96),
        PixelFormat.Bgra8888, AlphaFormat.Opaque);
    private readonly int[] screenPixels = new int[FeatherEsp32S3Tft.ScreenWidth * FeatherEsp32S3Tft.ScreenHeight];
    private readonly Image screenImage;
    private readonly Ellipse neoPixel = new() { Width = 22, Height = 22, Stroke = Brushes.Gray, StrokeThickness = 1 };
    private readonly Ellipse redLed = new() { Width = 12, Height = 12, Stroke = Brushes.Gray, StrokeThickness = 1 };
    private readonly Button runButton = new() { Content = "Run" };
    private readonly Button resetButton = new() { Content = "Reset", IsEnabled = false };
    private readonly Button bootButton = new() { Content = "BOOT", IsEnabled = false };
    private readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray };
    private readonly TextBox codeBox = new()
    {
        AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 13,
        Text = CircuitPythonFeather.StarterCode,
    };
    private readonly TextBox serialBox = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12,
    };
    private readonly TextBox sendBox = new() { Watermark = "Text to type at the console (Enter sends it with a return)" };
    private readonly StringBuilder serialText = new();
    private readonly Border firmwarePanel = new();
    private readonly TextBlock firmwareText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button downloadButton = new() { Content = "Download" };

    // Sensor and pin settings, applied to each new board.
    private readonly Dictionary<string, double> settings = new()
    {
        ["temperature"] = 22, ["pressure"] = 1013.25, ["humidity"] = 45, ["distance"] = 500,
        ["ax"] = 0, ["ay"] = 0, ["az"] = 9.80665, ["gx"] = 0, ["gy"] = 0, ["gz"] = 0,
        ["cell"] = 3.9, ["charge"] = 80, ["die"] = 30,
        ["A0"] = 0, ["A1"] = 0, ["A2"] = 0, ["A3"] = 0, ["A4"] = 0, ["A5"] = 0,
    };

    private static readonly (string Name, int Gpio)[] AnalogPins =
        [("A0", 18), ("A1", 17), ("A2", 16), ("A3", 15), ("A4", 14), ("A5", 8)];

    /// <summary>Raised with a sentence for the window's status bar.</summary>
    public event Action<string>? StatusChanged;

    public CircuitPythonFeather? Feather => feather;

    /// <summary>Whether the ROM and the firmware are at hand, so the board can run.</summary>
    public bool FirmwareReady => null != rom && null != firmware;

    /// <summary>The program file the editor saves to on CIRCUITPY.</summary>
    public string EditedFile { get; private set; } = "code.py";

    private readonly TabItem editorTab = new() { Header = "code.py" };

    /// <summary>The text in the program editor.</summary>
    public string Code
    {
        get => codeBox.Text ?? "";
        set => codeBox.Text = value;
    }

    /// <summary>What the serial console shows.</summary>
    public string SerialOutput => serialText.ToString();

    /// <summary>The screen as drawn, 0xAARRGGBB a pixel, row by row.</summary>
    public IReadOnlyList<int> ScreenPixels => screenPixels;

    public bool Running => timer.IsEnabled;

    /// <summary>Simulated time over real time, measured over about the last second.</summary>
    public double Speed { get; private set; } = 1;

    public FeatherView(FirmwareStore? store = null)
    {
        this.store = store ?? new FirmwareStore();
        timer.Tick += (_, _) => Tick();
        screenImage = new Image
        {
            Source = screen,
            Width = FeatherEsp32S3Tft.ScreenWidth * ScreenScale,
            Height = FeatherEsp32S3Tft.ScreenHeight * ScreenScale,
        };
        RenderOptions.SetBitmapInterpolationMode(screenImage, BitmapInterpolationMode.None);

        runButton.Click += (_, _) => ToggleRun();
        resetButton.Click += (_, _) => feather?.Board.PressReset();
        bootButton.AddHandler(PointerPressedEvent, (_, _) => feather?.Board.SetBootButton(true), handledEventsToo: true);
        bootButton.AddHandler(PointerReleasedEvent, (_, _) => feather?.Board.SetBootButton(false), handledEventsToo: true);
        ToolTip.SetTip(bootButton, "Hold to press the BOOT button (GPIO0, board.BUTTON)");
        ToolTip.SetTip(resetButton, "Press the RESET button");
        downloadButton.Click += async (_, _) => await DownloadFirmware();

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(runButton);
        toolbar.Children.Add(resetButton);
        toolbar.Children.Add(bootButton);
        toolbar.Children.Add(statusText);

        var board = BuildBoardPanel();
        var tabs = new TabControl { Padding = new Thickness(4) };
        editorTab.Content = BuildEditor();
        tabs.Items.Add(editorTab);
        tabs.Items.Add(new TabItem { Header = "Serial", Content = BuildSerial() });
        tabs.Items.Add(new TabItem { Header = "Sensors and pins", Content = new ScrollViewer { Content = BuildSensors() } });

        firmwarePanel.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xD6));
        firmwarePanel.Padding = new Thickness(8);
        firmwarePanel.Child = new DockPanel
        {
            Children = { new StackPanel { [DockPanel.DockProperty] = Dock.Right, Children = { downloadButton } }, firmwareText },
        };

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,4,*") };
        Grid.SetColumn(board, 0);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.WhiteSmoke };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(tabs, 2);
        body.Children.Add(board);
        body.Children.Add(splitter);
        body.Children.Add(tabs);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(firmwarePanel, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(firmwarePanel);
        root.Children.Add(body);
        Content = root;

        rom = this.store.TryLoad(FirmwareStore.Esp32S3Rom);
        firmware = this.store.TryLoad(FirmwareStore.CircuitPythonFeatherS3Tft);
        UpdateFirmwarePanel();
        DrawIdle();
    }

    private Control BuildBoardPanel()
    {
        var screenFrame = new Border
        {
            Background = Brushes.Black, Padding = new Thickness(6), CornerRadius = new CornerRadius(3),
            Child = screenImage, HorizontalAlignment = HorizontalAlignment.Center,
        };
        Label(out var neoLabel, "NeoPixel");
        Label(out var ledLabel, "LED (D13)");
        var indicators = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
            Children = { neoPixel, neoLabel, redLed, ledLabel },
        };
        var title = new TextBlock
        {
            Text = "Adafruit Feather ESP32-S3 TFT", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x24, 0x2B)), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16), Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Children = { title, screenFrame, indicators } },
        };

        static void Label(out TextBlock label, string text) => label = new TextBlock
        {
            Text = text, Foreground = Brushes.Gainsboro, VerticalAlignment = VerticalAlignment.Center, FontSize = 12,
        };
    }

    private Control BuildEditor()
    {
        var save = new Button { Content = "Save to CIRCUITPY" };
        save.Click += (_, _) => SaveCode();
        ToolTip.SetTip(save, "Write the program to the board's drive; CircuitPython restarts the program");
        var openDrive = new Button { Content = "Open from CIRCUITPY" };
        openDrive.Click += (_, _) => OpenProgramFromDrive();
        ToolTip.SetTip(openDrive, "Open the file CircuitPython runs: the first of code.txt, code.py, main.txt, and main.py on the drive");
        var open = new Button { Content = "Open from computer..." };
        open.Click += async (_, _) => await OpenCode();
        var export = new Button { Content = "Save to computer..." };
        export.Click += async (_, _) => await ExportCode();
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 4),
            Children = { save, openDrive, open, export },
        };
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(codeBox);
        return panel;
    }

    private Control BuildSerial()
    {
        var send = new Button { Content = "Send" };
        send.Click += (_, _) => SendLine();
        sendBox.KeyDown += (_, e) =>
        {
            if (Avalonia.Input.Key.Enter != e.Key) return;
            SendLine();
            e.Handled = true;
        };
        var interrupt = new Button { Content = "Ctrl-C" };
        interrupt.Click += (_, _) => feather?.Type("\x03");
        ToolTip.SetTip(interrupt, "Stop the program and enter the REPL");
        var reload = new Button { Content = "Ctrl-D" };
        reload.Click += (_, _) => feather?.Type("\x04");
        ToolTip.SetTip(reload, "Leave the REPL and run the program again");
        var clear = new Button { Content = "Clear" };
        clear.Click += (_, _) =>
        {
            serialText.Clear();
            serialBox.Text = "";
        };
        var bar = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var button in new[] { clear, reload, interrupt, send })
        {
            DockPanel.SetDock(button, Dock.Right);
            button.Margin = new Thickness(4, 0, 0, 0);
            bar.Children.Add(button);
        }
        bar.Children.Add(sendBox);
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        panel.Children.Add(bar);
        panel.Children.Add(serialBox);
        return panel;
    }

    private Control BuildSensors()
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(8) };
        void Heading(string text) => panel.Children.Add(new TextBlock
        {
            Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0),
        });
        void Slider(string key, string label, double minimum, double maximum, string format)
        {
            var value = new TextBlock { Width = 90, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = minimum, Maximum = maximum, Value = settings[key], MinWidth = 220 };
            value.Text = settings[key].ToString(format);
            slider.PropertyChanged += (_, e) =>
            {
                if (RangeBase.ValueProperty != e.Property) return;
                settings[key] = slider.Value;
                value.Text = slider.Value.ToString(format);
                Apply();
            };
            var row = new DockPanel();
            var name = new TextBlock { Text = label, Width = 190, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(name, Dock.Left);
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(name);
            row.Children.Add(value);
            row.Children.Add(slider);
            panel.Children.Add(row);
        }
        Heading("BME280 (0x77): temperature, pressure, humidity");
        Slider("temperature", "Temperature (°C)", -40, 85, "0.0");
        Slider("pressure", "Pressure (hPa)", 300, 1100, "0.0");
        Slider("humidity", "Relative humidity (%)", 0, 100, "0.0");
        Heading("VL53L1X (0x29): time-of-flight distance");
        Slider("distance", "Distance (mm)", 40, 4000, "0");
        Heading("LSM6DSOX (0x6A): accelerometer and gyroscope");
        Slider("ax", "Acceleration X (m/s²)", -40, 40, "0.00");
        Slider("ay", "Acceleration Y (m/s²)", -40, 40, "0.00");
        Slider("az", "Acceleration Z (m/s²)", -40, 40, "0.00");
        Slider("gx", "Rotation X (°/s)", -500, 500, "0");
        Slider("gy", "Rotation Y (°/s)", -500, 500, "0");
        Slider("gz", "Rotation Z (°/s)", -500, 500, "0");
        Heading("Analog pins (0 to 3.3 V)");
        foreach (var (name, gpio) in AnalogPins) Slider(name, $"{name} (GPIO{gpio}) (V)", 0, 3.3, "0.000");
        Heading("Chip and battery");
        Slider("die", "CPU temperature (°C)", -20, 110, "0.0");
        Slider("cell", "Battery voltage (V)", 3.0, 4.2, "0.000");
        Slider("charge", "Battery charge (%)", 0, 100, "0.0");
        return panel;
    }

    /// <summary>Gives the board the settings of the sensor and pin controls.</summary>
    private void Apply()
    {
        if (null == feather) return;
        feather.Environment.Temperature = settings["temperature"];
        feather.Environment.Pressure = settings["pressure"];
        feather.Environment.Humidity = settings["humidity"];
        feather.Distance.Distance = settings["distance"];
        feather.Motion.Acceleration = (settings["ax"], settings["ay"], settings["az"]);
        feather.Motion.AngularRate = (settings["gx"], settings["gy"], settings["gz"]);
        feather.Board.Battery.CellVoltage = settings["cell"];
        feather.Board.Battery.StateOfCharge = settings["charge"];
        feather.Board.DieTemperature = settings["die"];
        foreach (var (name, gpio) in AnalogPins) feather.Board.SetVoltage(gpio, settings[name]);
    }

    private void UpdateFirmwarePanel()
    {
        var missing = new List<FirmwareFile>();
        if (null == rom) missing.Add(FirmwareStore.Esp32S3Rom);
        if (null == firmware) missing.Add(FirmwareStore.CircuitPythonFeatherS3Tft);
        firmwarePanel.IsVisible = 0 < missing.Count;
        runButton.IsEnabled = 0 == missing.Count;
        if (0 < missing.Count)
            firmwareText.Text = "To run, uBoardSim needs " + string.Join(" and ", missing.Select(f => f.Description))
                + ", which it downloads once from " + string.Join(" and ", missing.Select(f => f.Source.Host))
                + " and keeps in " + store.Folder + ".";
    }

    private async Task DownloadFirmware()
    {
        downloadButton.IsEnabled = false;
        try
        {
            using var client = new HttpClient();
            firmwareText.Text = "Downloading " + FirmwareStore.Esp32S3Rom.Description + "...";
            rom ??= await store.GetAsync(FirmwareStore.Esp32S3Rom, client);
            firmwareText.Text = "Downloading " + FirmwareStore.CircuitPythonFeatherS3Tft.Description + "...";
            firmware ??= await store.GetAsync(FirmwareStore.CircuitPythonFeatherS3Tft, client);
            UpdateFirmwarePanel();
            Status("The firmware is ready. Press Run.");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or IOException
            or TaskCanceledException or PlatformNotSupportedException)
        {
            UpdateFirmwarePanel();
            firmwareText.Text += " The download failed: " + exception.Message;
        }
        finally
        {
            downloadButton.IsEnabled = true;
        }
    }

    private void ToggleRun()
    {
        if (Running)
        {
            Stop();
            return;
        }
        if (null == rom || null == firmware) return;
        if (null == feather)
        {
            feather = new CircuitPythonFeather(rom, firmware,
                new Dictionary<string, byte[]> { [EditedFile] = Encoding.UTF8.GetBytes(codeBox.Text ?? "") });
            feather.SerialReceived += AppendSerial;
            Apply();
        }
        wall.Restart();
        lastWall = measuredSince = 0;
        simulatedSince = feather.Seconds;
        owedSeconds = 0;
        timer.Start();
        runButton.Content = "Stop";
        resetButton.IsEnabled = bootButton.IsEnabled = true;
        Status("Running. CircuitPython takes a few seconds of emulated time to start.");
    }

    /// <summary>Pauses the board; Run continues it.</summary>
    public void Stop()
    {
        timer.Stop();
        runButton.Content = "Run";
        resetButton.IsEnabled = bootButton.IsEnabled = false;
        if (null != feather) Status($"Paused at {feather.Seconds:0.0} s of emulated time.");
    }

    private void Tick()
    {
        if (null == feather) return;
        double now = wall.Elapsed.TotalMilliseconds;
        owedSeconds = Math.Min(owedSeconds + (now - lastWall) / 1000, 0.05);
        lastWall = now;
        var budget = Stopwatch.StartNew();
        while (SliceSeconds <= owedSeconds && BudgetMilliseconds > budget.Elapsed.TotalMilliseconds)
        {
            feather.Run(SliceSeconds);
            owedSeconds -= SliceSeconds;
        }
        if (1000 <= now - measuredSince)
        {
            Speed = (feather.Seconds - simulatedSince) * 1000 / (now - measuredSince);
            measuredSince = now;
            simulatedSince = feather.Seconds;
            statusText.Text = $"{feather.Seconds:0.0} s emulated, {100 * Speed:0}% of real time";
        }
        Draw();
    }

    /// <summary>Runs <paramref name="seconds"/> of emulated time at once and redraws, as tests do.</summary>
    public void Advance(double seconds)
    {
        if (null == feather)
        {
            ToggleRun();
            Stop();
        }
        for (double done = 0; seconds > done + 1e-9; done += SliceSeconds) feather!.Run(SliceSeconds);
        Draw();
    }

    private void Draw()
    {
        if (null == feather) return;
        var board = feather.Board;
        int width = FeatherEsp32S3Tft.ScreenWidth;
        double backlight = board.Backlight;
        for (int y = 0; FeatherEsp32S3Tft.ScreenHeight > y; ++y)
            for (int x = 0; width > x; ++x)
                screenPixels[y * width + x] = unchecked((int)0xFF000000u) | Dim(board.GetScreenPixel(x, y), backlight);
        using (var frame = screen.Lock()) Marshal.Copy(screenPixels, 0, frame.Address, screenPixels.Length);
        screenImage.InvalidateVisual();
        int color = board.NeoPixel;
        neoPixel.Fill = 0 == color ? Brushes.DimGray
            : new SolidColorBrush(Color.FromRgb(Brighten(color >> 16), Brighten(color >> 8), Brighten(color)));
        double led = board.DutyCycle(FeatherEsp32S3Tft.RedLed);
        redLed.Fill = new SolidColorBrush(Color.FromRgb((byte)(80 + 175 * led), (byte)(20 * (1 - led)), (byte)(20 * (1 - led))));
    }

    /// <summary>A NeoPixel channel brightened for the screen, so dim colors still show.</summary>
    private static byte Brighten(int channel) => (byte)(0 == (channel & 0xFF) ? 0 : 64 + (channel & 0xFF) * 191 / 255);

    private static int Dim(int rgb, double level)
    {
        if (1 <= level) return rgb;
        int r = (int)(((rgb >> 16) & 0xFF) * level), g = (int)(((rgb >> 8) & 0xFF) * level), b = (int)((rgb & 0xFF) * level);
        return r << 16 | g << 8 | b;
    }

    private void DrawIdle()
    {
        Array.Fill(screenPixels, unchecked((int)0xFF000000u));
        using (var frame = screen.Lock()) Marshal.Copy(screenPixels, 0, frame.Address, screenPixels.Length);
        neoPixel.Fill = Brushes.DimGray;
        redLed.Fill = new SolidColorBrush(Color.FromRgb(80, 20, 20));
    }

    private void AppendSerial(string text)
    {
        serialText.Append(text);
        if (SerialLimit < serialText.Length) serialText.Remove(0, serialText.Length - SerialLimit);
        serialBox.Text = serialText.ToString();
        serialBox.CaretIndex = serialBox.Text.Length;
    }

    private void SendLine()
    {
        feather?.Type((sendBox.Text ?? "") + "\r");
        sendBox.Text = "";
    }

    /// <summary>
    /// Saves the editor's text as <see cref="EditedFile"/> on the CIRCUITPY drive. CircuitPython runs the first of
    /// code.txt, code.py, main.txt, and main.py it finds, so when another program file comes first the status says
    /// which file runs instead.
    /// </summary>
    public void SaveCode()
    {
        string text = codeBox.Text ?? "";
        string file = EditedFile;
        if (null == feather)
        {
            Status($"{file} saved; the board runs it when it starts.");
            return;
        }
        var board = feather;
        Status($"Saving {file} to CIRCUITPY...");
        board.SaveFile(file, text, ok =>
        {
            if (!ok)
            {
                Status($"Saving {file} failed.");
                return;
            }
            board.FindPrograms(programs => Status(ProgramNote(programs, file, $"Saved {file}; CircuitPython restarts the program.")));
        });
    }

    /// <summary>The status after saving or opening <paramref name="file"/>: <paramref name="ok"/>, or a warning when
    /// CircuitPython runs another program file that comes first in its order.</summary>
    private static string ProgramNote(IReadOnlyList<string> programs, string file, string ok)
    {
        string? runs = programs.FirstOrDefault();
        if (null == runs || string.Equals(runs, file, StringComparison.OrdinalIgnoreCase)) return ok;
        return $"Saved {file}, but CircuitPython runs {runs}, which comes first in its order (code.txt, code.py, "
            + $"main.txt, main.py). Rename or delete {runs}, or use Open from CIRCUITPY to edit it.";
    }

    /// <summary>Opens the program CircuitPython runs from the CIRCUITPY drive into the editor.</summary>
    public void OpenProgramFromDrive()
    {
        if (null == feather)
        {
            Status("Press Run first: the drive is made when the board starts.");
            return;
        }
        var board = feather;
        board.FindPrograms(programs =>
        {
            if (0 == programs.Count)
            {
                Status("CIRCUITPY has no code.txt, code.py, main.txt, or main.py.");
                return;
            }
            string file = programs[0];
            board.ReadFile(file, text => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                codeBox.Text = text ?? "";
                EditedFile = file;
                editorTab.Header = file;
                string others = 1 < programs.Count ? $" Also on the drive, not run: {string.Join(", ", programs.Skip(1))}." : "";
                Status($"Opened {file}, the file CircuitPython runs.{others}");
            }));
        });
    }

    private async Task OpenCode()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a CircuitPython program",
            FileTypeFilter = [new FilePickerFileType("Python") { Patterns = ["*.py"] }, FilePickerFileTypes.All],
        });
        if (0 == files.Count) return;
        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        codeBox.Text = await reader.ReadToEndAsync();
        Status($"Opened {files[0].Name}. Save to CIRCUITPY to run it.");
    }

    private async Task ExportCode()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Save {EditedFile}", SuggestedFileName = EditedFile, DefaultExtension = System.IO.Path.GetExtension(EditedFile).TrimStart('.'),
        });
        if (null == file) return;
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(codeBox.Text ?? "");
        Status($"Saved {file.Name}.");
    }

    private void Status(string text)
    {
        statusText.Text = text;
        StatusChanged?.Invoke(text);
    }
}
