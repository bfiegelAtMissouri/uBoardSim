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
using UBoardSim.Components.Storage;
using UBoardSim.Core.Debugging;

namespace UBoardSim.App;

/// <summary>What a Feather window is for: CircuitPython with its CIRCUITPY drive, or programs compiled for the board
/// (Arduino sketches, PlatformIO projects, and ESP-IDF applications) and nothing else.</summary>
public enum FeatherMode
{
    CircuitPython,
    Compiled,
}

/// <summary>
/// The workspace of a Feather ESP32-S3 TFT running CircuitPython, or a program compiled for it (an Arduino sketch, a
/// PlatformIO project, or an ESP-IDF application; see <see cref="LoadProgram"/>): the board with its screen, NeoPixel, red LED, and
/// BOOT and RESET buttons; an editor for the program on the CIRCUITPY drive (code.py unless another program file is
/// opened from the drive); the CIRCUITPY drive's files, for adding libraries and other files; the serial console; and
/// controls for the sensors on the STEMMA QT connector, the analog pins, and the battery. The drive is kept between
/// sessions (<see cref="DriveStore"/>). The board runs at up to real time on the user-interface thread, as the
/// breadboard's simulation does.
/// </summary>
public sealed class FeatherView : UserControl
{
    private const double SliceSeconds = 0.002;
    private const int ScreenScale = 2;
    private const int SerialLimit = 200_000;

    private readonly FirmwareStore store;
    private readonly DriveStore drives;
    private readonly FeatherMode mode;
    private readonly FeatherLayout layout;

    /// <summary>The file in the drive store's folder that names the last compiled program a compiled-program window
    /// loaded, which the next one loads.</summary>
    public const string LastProgramFile = "last-program.txt";
    private byte[]? savedDrive;
    private readonly RunLoop timer;
    private readonly Stopwatch wall = new();
    private double owedSeconds, lastWall, measuredSince, simulatedSince;
    private FeatherSession? feather;
    private byte[]? rom, firmware;

    // The compiled program the board runs, and its file; null for CircuitPython.
    private FlashPlan? program;
    private string? programPath;
    private CircuitPythonFeather? Python => feather as CircuitPythonFeather;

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
    private readonly TextBox uartBox = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12,
    };
    private readonly StringBuilder uartText = new();
    private readonly Button loadButton = new() { Content = "Load program..." };
    private readonly Button reloadButton = new() { Content = "Reload", IsEnabled = false };
    private readonly Button pythonButton = new() { Content = "CircuitPython", IsEnabled = false };
    private readonly Button webButton = new() { Content = "Open in browser", IsVisible = false };
    private readonly CheckBox otherDevicesBox = new() { Name = "OtherDevices", Content = "Other devices", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox portsBox = new() { Text = "80", Width = 90, VerticalAlignment = VerticalAlignment.Center };
    private ushort[] forwardedPorts = [80];
    private Esp32.Network.PortForwarder? forwarder;
    private Esp32.Network.VirtualAccessPoint? accessPoint;
    private readonly TabControl tabs = new() { Padding = new Thickness(4) };
    private readonly TabItem driveTab = new() { Header = "CIRCUITPY" };
    private readonly TabItem serialTab = new() { Header = "Serial" };
    private readonly TextBox sendBox = new() { PlaceholderText = "Text to type at the console (Enter sends it with a return)" };
    private readonly StringBuilder serialText = new();
    private readonly Border firmwarePanel = new();
    private readonly TextBlock firmwareText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button downloadButton = new() { Content = "Download" };
    private readonly ListBox driveList = new();
    private readonly TextBlock driveText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox folderName = new() { PlaceholderText = "Folder name", Width = 140 };
    private IReadOnlyList<DriveItem> driveItems = [];

    // Sensor and pin settings, applied to each new board.
    private readonly Dictionary<string, double> settings = new()
    {
        ["temperature"] = 22, ["pressure"] = 1013.25, ["humidity"] = 45, ["distance"] = 500,
        ["ax"] = 0, ["ay"] = 0, ["az"] = 9.80665, ["gx"] = 0, ["gy"] = 0, ["gz"] = 0,
        ["pm1"] = 5, ["pm25"] = 8, ["pm10"] = 10, ["n03"] = 900, ["n05"] = 270, ["n10"] = 50, ["n25"] = 6,
        ["n50"] = 2, ["n100"] = 0, ["lux"] = 300, ["uvi"] = 1,
        ["cell"] = 3.9, ["charge"] = 80, ["die"] = 30,
        ["A0"] = 0, ["A1"] = 0, ["A2"] = 0, ["A3"] = 0, ["A4"] = 0, ["A5"] = 0,
    };

    private static readonly (string Name, int Gpio)[] AnalogPins =
        [("A0", 18), ("A1", 17), ("A2", 16), ("A3", 15), ("A4", 14), ("A5", 8)];

    /// <summary>Raised with a sentence for the window's status bar.</summary>
    public event Action<string>? StatusChanged;

    public FeatherSession? Feather => feather;

    /// <summary>The address of the board's port 80 (CircuitPython's web workflow, or a program's own web server) on
    /// this computer, once the board is on the network; null before.</summary>
    public string? WebAddress { get; private set; }

    /// <summary>The board's ports forwarded to this computer, as the Ports box lists them.</summary>
    public IReadOnlyList<ushort> ForwardedPorts => forwardedPorts;

    /// <summary>Where each forwarded port of the board is on this computer (the same port, or 8000 more if this
    /// computer will not give it); empty without Wi-Fi.</summary>
    public IReadOnlyDictionary<ushort, int> LocalPorts =>
        forwarder?.LocalPorts ?? (IReadOnlyDictionary<ushort, int>)new Dictionary<ushort, int>();

    /// <summary>The compiled program the board runs (see <see cref="LoadProgram"/>); null while it runs
    /// CircuitPython.</summary>
    public FlashPlan? Program => program;

    /// <summary>What UART0 has sent.</summary>
    public string UartOutput => uartText.ToString();

    /// <summary>Whether the ROM and, for CircuitPython, its firmware are at hand, so the board can run.</summary>
    public bool FirmwareReady => null != rom && (FeatherMode.Compiled == mode || null != firmware);

    /// <summary>What the window is for.</summary>
    public FeatherMode Mode => mode;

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

    /// <summary>The paths of the files and folders on the CIRCUITPY drive, as last listed.</summary>
    public IReadOnlyList<string> DriveFiles => driveItems.Select(item => item.Path).ToArray();

    /// <param name="store">Where the firmware is kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    /// <param name="drives">Where the CIRCUITPY drive is kept between sessions; null for
    /// <see cref="DriveStore.DefaultFolder"/>.</param>
    /// <param name="mode">CircuitPython, or compiled programs only.</param>
    /// <param name="layout">Which Feather; null for the Feather ESP32-S3 TFT. The Reverse TFT keeps its CIRCUITPY drive
    /// in a folder of its own (<see cref="ReverseTftDrives"/>) and has a button for each of D0, D1, and D2.</param>
    public FeatherView(FirmwareStore? store = null, DriveStore? drives = null, FeatherMode mode = FeatherMode.CircuitPython,
        FeatherLayout? layout = null)
    {
        this.layout = layout ?? FeatherLayout.Tft;
        this.store = store ?? new FirmwareStore();
        this.drives = drives ?? (FeatherLayout.ReverseTft == this.layout ? ReverseTftDrives() : new DriveStore());
        this.mode = mode;
        bool compiled = FeatherMode.Compiled == mode;
        timer = new RunLoop(Tick, Draw);
        screenImage = new Image
        {
            Source = screen,
            Width = FeatherEsp32S3Tft.ScreenWidth * ScreenScale,
            Height = FeatherEsp32S3Tft.ScreenHeight * ScreenScale,
        };
        RenderOptions.SetBitmapInterpolationMode(screenImage, BitmapInterpolationMode.None);

        runButton.Click += (_, _) => ToggleRun();
        resetButton.Click += (_, _) => feather?.Board.PressReset();
        var boardButtons = new List<Control>();
        foreach (var button in this.layout.Buttons)
        {
            var control = FeatherLayout.Tft == this.layout ? bootButton : new Button { Content = button.Label, IsEnabled = false };
            control.AddHandler(PointerPressedEvent, (_, _) => feather?.Board.SetButton(button, true), handledEventsToo: true);
            control.AddHandler(PointerReleasedEvent, (_, _) => feather?.Board.SetButton(button, false), handledEventsToo: true);
            ToolTip.SetTip(control, 0 == button.Gpio
                ? $"Hold to press the {button.Label} button (GPIO0, board.BUTTON): it reads low while pressed"
                : $"Hold to press the {button.Label} button (GPIO{button.Gpio}, board.{button.Label}): it connects the pin to 3.3 V, so it reads high while pressed only with the pin's pull-down on");
            boardButtons.Add(control);
            userButtons.Add(control);
        }
        ToolTip.SetTip(resetButton, "Press the RESET button");
        downloadButton.Click += async (_, _) => await DownloadFirmware();
        loadButton.Click += async (_, _) => await PickProgram();
        ToolTip.SetTip(loadButton, $"Run a program compiled for the {this.layout.Name}: Arduino's .ino.merged.bin, .ino.bin, or .ino.elf, PlatformIO's firmware.bin or firmware.elf, or ESP-IDF's application .bin or flasher_args.json");
        reloadButton.Click += (_, _) => ReloadProgram();
        ToolTip.SetTip(reloadButton, "Load the program's files again, as after compiling it again, and restart the board");
        pythonButton.Click += (_, _) => UseCircuitPython();
        ToolTip.SetTip(pythonButton, "Run CircuitPython again, with the CIRCUITPY drive");

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 4) };
        webButton.Click += async (_, _) =>
        {
            if (null != WebAddress && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri(WebAddress));
        };
        ToolTip.SetTip(webButton, "Open the board's port 80 in this computer's browser: CircuitPython's web workflow (with CIRCUITPY_WEB_API_PASSWORD in settings.toml) or a program's own web server");
        DetachedFromVisualTree += (_, _) => DropWifi();
        ToolTip.SetTip(otherDevicesBox, "Let phones and other computers on this computer's network reach the board's ports too: anyone on the network can. It is not saved.");
        otherDevicesBox.IsVisible = !OperatingSystem.IsBrowser();
        otherDevicesBox.IsCheckedChanged += (_, _) =>
        {
            if (null == accessPoint || feather is not { } session) return;
            Forward(session);
            Status(ForwardingNote().TrimStart());
        };
        portsBox.LostFocus += (_, _) => ApplyPorts();
        portsBox.KeyDown += (_, e) =>
        {
            if (Avalonia.Input.Key.Enter == e.Key) ApplyPorts();
        };
        ToolTip.SetTip(portsBox, "The board's TCP ports to forward to this computer, separated by commas, so a server on the board can be reached at localhost (a port this computer will not give is 8000 more)");
        var portsLabel = new TextBlock { Text = "Ports", VerticalAlignment = VerticalAlignment.Center };

        foreach (var control in new Control[] { runButton, resetButton }.Concat(boardButtons).Concat(new Control[] { loadButton, reloadButton, pythonButton, portsLabel, portsBox, otherDevicesBox, webButton, statusText }))
        {
            if (compiled && pythonButton == control) continue;
            toolbar.Children.Add(control);
        }

        var board = BuildBoardPanel();
        editorTab.Content = BuildEditor();
        driveTab.Content = BuildDrive();
        serialTab.Content = BuildSerial();
        if (!compiled)
        {
            tabs.Items.Add(editorTab);
            tabs.Items.Add(driveTab);
        }
        tabs.Items.Add(serialTab);
        tabs.Items.Add(new TabItem { Header = "UART0", Content = uartBox });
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
        firmware = this.store.TryLoad(CircuitPythonFile);
        UpdateFirmwarePanel();
        DrawIdle();
        if (compiled)
        {
            Status($"Load a program compiled for the {this.layout.Name}.");
            if (LastProgram() is { } last && null != rom) LoadProgram(last);
            return;
        }
        savedDrive = this.drives.Load();
        ShowSavedProgram();
    }

    /// <summary>The CircuitPython release for this board.</summary>
    private FirmwareFile CircuitPythonFile => FeatherLayout.ReverseTft == layout
        ? FirmwareStore.CircuitPythonFeatherS3ReverseTft
        : FirmwareStore.CircuitPythonFeatherS3Tft;

    /// <summary>Where the Reverse TFT's CIRCUITPY drive is kept: a folder of its own beside the TFT's, since its
    /// CircuitPython build and its programs' pins differ.</summary>
    public static DriveStore ReverseTftDrives() => new(System.IO.Path.Combine(DriveStore.DefaultFolder, "reverse-tft"));

    /// <summary>The board's own buttons, enabled while it runs.</summary>
    private readonly List<Control> userButtons = [];

    /// <summary>The program the last compiled-program window loaded, if its file is still there.</summary>
    private string? LastProgram()
    {
        try
        {
            string file = System.IO.Path.Combine(drives.Folder, LastProgramFile);
            if (!File.Exists(file)) return null;
            string path = File.ReadAllText(file).Trim();
            return File.Exists(path) ? path : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void RememberProgram(string path)
    {
        try
        {
            Directory.CreateDirectory(drives.Folder);
            File.WriteAllText(System.IO.Path.Combine(drives.Folder, LastProgramFile), System.IO.Path.GetFullPath(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status($"Could not remember the program in {drives.Folder}: {exception.Message}");
        }
    }

    /// <summary>Puts the program CircuitPython runs from the saved drive in the editor.</summary>
    private void ShowSavedProgram()
    {
        if (null == savedDrive) return;
        try
        {
            var drive = new FatVolume(savedDrive, 0, savedDrive.Length);
            if (!drive.IsFormatted) return;
            var programs = CircuitPythonFeather.Programs(drive);
            Describe(drive.ListAll(), drive.FreeBytes, savedDrive.Length, programs);
            if (0 == programs.Count) return;
            codeBox.Text = drive.ReadAllText(programs[0]);
            SetEditedFile(programs[0]);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException
            or IndexOutOfRangeException)
        {
            // Not a drive this version can read: the board starts with a new one.
            savedDrive = null;
        }
    }

    private void SetEditedFile(string path)
    {
        EditedFile = path;
        editorTab.Header = path;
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
            Text = "Adafruit " + layout.Name, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold,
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
        Heading("PMSA003I (0x12): air quality");
        Slider("pm1", "PM1.0 (µg/m³)", 0, 1000, "0");
        Slider("pm25", "PM2.5 (µg/m³)", 0, 1000, "0");
        Slider("pm10", "PM10 (µg/m³)", 0, 1000, "0");
        Slider("n03", "Over 0.3 µm (per 0.1 L)", 0, 65535, "0");
        Slider("n05", "Over 0.5 µm (per 0.1 L)", 0, 65535, "0");
        Slider("n10", "Over 1.0 µm (per 0.1 L)", 0, 65535, "0");
        Slider("n25", "Over 2.5 µm (per 0.1 L)", 0, 65535, "0");
        Slider("n50", "Over 5.0 µm (per 0.1 L)", 0, 65535, "0");
        Slider("n100", "Over 10 µm (per 0.1 L)", 0, 65535, "0");
        Heading("LTR-390UV (0x53): ambient light and UV");
        Slider("lux", "Illuminance (lx)", 0, 100_000, "0");
        Slider("uvi", "UV index", 0, 15, "0.0");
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
        feather.AirQuality.Concentration = (settings["pm1"], settings["pm25"], settings["pm10"]);
        string[] counts = ["n03", "n05", "n10", "n25", "n50", "n100"];
        for (int i = 0; counts.Length > i; ++i) feather.AirQuality.Counts[i] = settings[counts[i]];
        feather.Light.Lux = settings["lux"];
        feather.Light.UvIndex = settings["uvi"];
        feather.Board.Battery.CellVoltage = settings["cell"];
        feather.Board.Battery.StateOfCharge = settings["charge"];
        feather.Board.DieTemperature = settings["die"];
        foreach (var (name, gpio) in AnalogPins) feather.Board.SetVoltage(gpio, settings[name]);
    }

    private void UpdateFirmwarePanel()
    {
        var missing = new List<FirmwareFile>();
        if (null == rom) missing.Add(FirmwareStore.Esp32S3Rom);
        if (null == firmware && FeatherMode.CircuitPython == mode) missing.Add(CircuitPythonFile);
        firmwarePanel.IsVisible = 0 < missing.Count;
        runButton.IsEnabled = 0 == missing.Count && (FeatherMode.CircuitPython == mode || null != program);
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
            if (FeatherMode.CircuitPython == mode)
            {
                firmwareText.Text = "Downloading " + CircuitPythonFile.Description + "...";
                firmware ??= await store.GetAsync(CircuitPythonFile, client);
            }
            UpdateFirmwarePanel();
            Status(FeatherMode.CircuitPython == mode ? "The firmware is ready. Press Run." : "The ROM is ready. Load a program.");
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
        if (CreateBoard() is not { } board) return;
        wall.Restart();
        lastWall = measuredSince = 0;
        simulatedSince = board.Seconds;
        owedSeconds = 0;
        timer.Start();
        runButton.Content = "Stop";
        resetButton.IsEnabled = true;
        foreach (var control in userButtons) control.IsEnabled = true;
        Status(null == program ? "Running. CircuitPython takes a few seconds of emulated time to start." : "Running.");
    }

    /// <summary>The board, made if there is none yet: with the compiled program, or with CircuitPython, the saved drive
    /// (or a new one), and the editor's program; null without the firmware.</summary>
    private FeatherSession? CreateBoard()
    {
        if (null != feather) return feather;
        if (null == rom || (null == program && (null == firmware || FeatherMode.Compiled == mode))) return null;
        feather = null != program
            ? new FirmwareFeather(rom, program, layout)
            : new CircuitPythonFeather(rom, firmware,
                new Dictionary<string, byte[]> { [EditedFile] = Encoding.UTF8.GetBytes(codeBox.Text ?? "") }, savedDrive, layout);
        feather.SerialReceived += AppendSerial;
        feather.UartReceived += AppendUart;
        JoinWifi(feather);
        Apply();
        return feather;
    }

    /// <summary>Pauses the board, which Run continues, and saves the CIRCUITPY drive for the next session.</summary>
    public void Stop()
    {
        timer.Stop();
        runButton.Content = "Run";
        resetButton.IsEnabled = false;
        foreach (var control in userButtons) control.IsEnabled = false;
        if (null == feather) return;
        SaveDrive();
        Status($"Paused at {feather.Seconds:0.0} s of emulated time.");
    }

    /// <summary>Saves the CIRCUITPY drive as it is in flash for the next session. (A write CircuitPython has not
    /// finished, within about a second of a save, may not be in it.)</summary>
    private void SaveDrive()
    {
        if (Python is not { } python) return;
        savedDrive = python.DriveImage();
        if (!drives.Save(savedDrive)) Status($"The CIRCUITPY drive could not be saved in {drives.Folder}.");
    }

    /// <summary>The GDB server for the board's ESP32-S3, while it runs.</summary>
    public WindowGdbServer Gdb { get; } = new();

    /// <summary>Runs the board for a turn of the window's loop; returns whether it is behind real time.</summary>
    private bool Tick()
    {
        if (null == feather) return false;
        var chip = feather.Board.Chip;
        Gdb.Serve(chip, () => new XtensaGdbStub(chip, XtensaGdbRegisters.Esp32S3));
        Gdb.Poll();
        double now = wall.Elapsed.TotalMilliseconds;
        owedSeconds = Math.Min(owedSeconds + (now - lastWall) / 1000, RunLoop.LongestCatchUpMilliseconds / 1000);
        lastWall = now;
        var budget = Stopwatch.StartNew();
        while (SliceSeconds <= owedSeconds && RunLoop.BudgetMilliseconds > budget.Elapsed.TotalMilliseconds)
        {
            feather.Run(SliceSeconds);
            owedSeconds -= SliceSeconds;
            Gdb.Poll();
        }
        if (1000 <= now - measuredSince)
        {
            Speed = (feather.Seconds - simulatedSince) * 1000 / (now - measuredSince);
            measuredSince = now;
            simulatedSince = feather.Seconds;
            string state = chip.Execution.Halted ? "Cores halted by the debugger; " : "";
            statusText.Text = $"{state}{feather.Seconds:0.0} s emulated, {100 * Speed:0}% of real time{Gdb.Text}";
        }
        return SliceSeconds <= owedSeconds;
    }

    /// <summary>Runs <paramref name="seconds"/> of emulated time at once and redraws, as tests do.</summary>
    public void Advance(double seconds)
    {
        if (CreateBoard() is not { } board) return;
        for (double done = 0; seconds > done + 1e-9; done += SliceSeconds) board.Run(SliceSeconds);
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

    private void AppendUart(string text)
    {
        uartText.Append(text);
        if (SerialLimit < uartText.Length) uartText.Remove(0, uartText.Length - SerialLimit);
        uartBox.Text = uartText.ToString();
        uartBox.CaretIndex = uartBox.Text.Length;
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
        if (null != program)
        {
            Status("The board runs a compiled program: press CircuitPython to edit and run Python programs.");
            return;
        }
        if (Python is not { } board)
        {
            Status($"{file} saved; the board runs it when it starts.");
            return;
        }
        Status($"Saving {file} to CIRCUITPY...");
        board.SaveFile(file, text, ok =>
        {
            if (!ok)
            {
                Status($"Saving {file} failed.");
                return;
            }
            board.FindPrograms(programs => Status(ProgramNote(programs, file, $"Saved {file}; CircuitPython restarts the program.")));
            RefreshDrive();
        });
    }

    /// <summary>The status after saving or opening <paramref name="file"/>: <paramref name="ok"/>, or a warning when
    /// CircuitPython runs another program file that comes first in its order.</summary>
    private static string ProgramNote(IReadOnlyList<string> programs, string file, string ok)
    {
        string? runs = programs.FirstOrDefault();
        if (!CircuitPythonFeather.ProgramNames.Contains(file, StringComparer.OrdinalIgnoreCase)) return ok;
        if (null == runs || string.Equals(runs, file, StringComparison.OrdinalIgnoreCase)) return ok;
        return $"Saved {file}, but CircuitPython runs {runs}, which comes first in its order (code.txt, code.py, "
            + $"main.txt, main.py). Rename or delete {runs}, or use Open from CIRCUITPY to edit it.";
    }

    /// <summary>Opens the program CircuitPython runs from the CIRCUITPY drive into the editor.</summary>
    public void OpenProgramFromDrive()
    {
        if (CreateBoard() is not CircuitPythonFeather board)
        {
            Status(null == program ? "Download the firmware first." : "The board runs a compiled program, which has no CIRCUITPY drive.");
            return;
        }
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
                SetEditedFile(file);
                string others = 1 < programs.Count ? $" Also on the drive, not run: {string.Join(", ", programs.Skip(1))}." : "";
                Status($"Opened {file}, the file CircuitPython runs.{others}");
            }));
        });
    }

    /// <summary>A file or folder on the CIRCUITPY drive, as the drive tab lists it.</summary>
    private sealed record DriveItem(string Path, FatEntry Entry)
    {
        public string Folder => Entry.IsDirectory ? Path : Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : "";

        public override string ToString()
        {
            string indent = new(' ', 4 * Path.Count(c => '/' == c));
            return indent + (Entry.IsDirectory ? Entry.Name + "/" : $"{Entry.Name}    {Size(Entry.Size)}");
        }
    }

    private static string Size(long bytes) => 1024 > bytes ? $"{bytes} bytes" : $"{(bytes + 1023) / 1024} KB";

    private Control BuildDrive()
    {
        var refresh = new Button { Content = "Refresh" };
        refresh.Click += (_, _) => RefreshDrive();
        var addFiles = new Button { Content = "Add files..." };
        addFiles.Click += async (_, _) => await PickFilesToAdd();
        ToolTip.SetTip(addFiles, "Copy files from the computer into the selected folder, such as a library's .mpy file into lib");
        var addFolder = new Button { Content = "Add folder..." };
        addFolder.Click += async (_, _) => await PickFolderToAdd();
        ToolTip.SetTip(addFolder, "Copy a folder and everything in it into the selected folder, such as a library's folder into lib");
        var newFolder = new Button { Content = "New folder" };
        newFolder.Click += (_, _) => CreateFolder(TargetFolder(), folderName.Text ?? "");
        var edit = new Button { Content = "Open in editor" };
        edit.Click += (_, _) =>
        {
            if (Selected() is { Entry.IsDirectory: false } item) OpenFromDrive(item.Path);
        };
        var export = new Button { Content = "Save to computer..." };
        export.Click += async (_, _) => await ExportFromDrive();
        var delete = new Button { Content = "Delete" };
        Confirmed(delete, "Delete", () => Selected() is { } item ? $"Click again to delete {item.Path}" : null,
            () =>
            {
                if (Selected() is { } item) DeleteFromDrive(item.Path);
            });
        var reset = new Button { Content = "Erase drive" };
        ToolTip.SetTip(reset, "Start over with a new drive holding only the starting code.py and an empty lib folder");
        Confirmed(reset, "Erase drive", () => "Click again to erase every file", EraseDrive);
        driveList.SelectionChanged += (_, _) => DescribeTarget();

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (var control in new Control[] { refresh, addFiles, addFolder, folderName, newFolder, edit, export, delete, reset })
        {
            control.Margin = new Thickness(0, 0, 6, 4);
            bar.Children.Add(control);
        }
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(driveText, Dock.Bottom);
        panel.Children.Add(bar);
        panel.Children.Add(driveText);
        panel.Children.Add(driveList);
        driveText.Text = "Press Refresh to list the drive's files.";
        return panel;
    }

    /// <summary>Makes <paramref name="button"/> act only on a second click within a few seconds; the first shows
    /// what the second does (null for nothing to do).</summary>
    private static void Confirmed(Button button, string label, Func<string?> warning, Action act)
    {
        var expire = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        bool armed = false;
        void Disarm()
        {
            expire.Stop();
            armed = false;
            button.Content = label;
        }
        expire.Tick += (_, _) => Disarm();
        button.Click += (_, _) =>
        {
            if (armed)
            {
                Disarm();
                act();
                return;
            }
            if (warning() is not { } text) return;
            armed = true;
            button.Content = text;
            expire.Start();
        };
    }

    private DriveItem? Selected() => driveList.SelectedItem as DriveItem;

    /// <summary>The folder new files go in: the selected folder, the folder of the selected file, or the root.</summary>
    private string TargetFolder() => Selected()?.Folder ?? "";

    private void DescribeTarget()
    {
        string folder = TargetFolder();
        string text = driveText.Text ?? "";
        int at = text.IndexOf(" Files are added to ", StringComparison.Ordinal);
        if (0 <= at) text = text[..at];
        driveText.Text = text + " Files are added to " + (0 == folder.Length ? "the top folder." : folder + ".");
    }

    private void Describe(IReadOnlyList<(string Path, FatEntry Entry)> all, long free, long size, IReadOnlyList<string> programs)
    {
        var selected = Selected()?.Path;
        driveItems = all.Select(e => new DriveItem(e.Path, e.Entry)).ToArray();
        driveList.ItemsSource = driveItems;
        driveList.SelectedItem = driveItems.FirstOrDefault(item => item.Path == selected);
        string runs = 0 < programs.Count
            ? $"CircuitPython runs {programs[0]}."
            : "There is no code.txt, code.py, main.txt, or main.py to run.";
        driveText.Text = $"{Size(free)} free of {Size(size)}. {runs}";
        DescribeTarget();
    }

    /// <summary>Uses the drive (see <see cref="CircuitPythonFeather.UseDrive"/>), saying when the paused board holds
    /// the request back.</summary>
    private void UseDrive(Action<FatVolume> use, bool write, Action<bool> done)
    {
        if (CreateBoard() is not CircuitPythonFeather board)
        {
            Status(null == program ? "Download the firmware first." : "The board runs a compiled program, which has no CIRCUITPY drive.");
            return;
        }
        if (0 < board.Seconds && !Running) Status("The board is paused: press Run to finish using the drive.");
        board.UseDrive(use, write, done);
    }

    /// <summary>Lists the drive's files in the drive tab.</summary>
    public void RefreshDrive()
    {
        IReadOnlyList<(string, FatEntry)> all = [];
        IReadOnlyList<string> programs = [];
        long free = 0;
        UseDrive(drive =>
        {
            all = drive.ListAll();
            programs = CircuitPythonFeather.Programs(drive);
            free = drive.FreeBytes;
        }, false, ok =>
        {
            if (ok) Describe(all, free, Python?.DriveSize ?? 0, programs);
        });
    }

    /// <summary>Copies files to the drive by path (folders separated by "/"), making the folders they need.</summary>
    public void AddToDrive(IReadOnlyList<(string Path, byte[] Bytes)> files)
    {
        if (0 == files.Count) return;
        string? problem = null;
        UseDrive(drive =>
        {
            long need = files.Sum(f => (long)f.Bytes.Length);
            if (need > drive.FreeBytes)
            {
                problem = $"The files need {Size(need)}, but only {Size(drive.FreeBytes)} is free.";
                throw new IOException(problem);
            }
            foreach (var (path, bytes) in files)
            {
                int slash = path.LastIndexOf('/');
                if (0 < slash) drive.CreateDirectory(path[..slash]);
                drive.WriteAllBytes(path, bytes);
            }
        }, true, ok =>
        {
            string what = 1 == files.Count ? files[0].Path : $"{files.Count} files";
            Status(ok ? $"Added {what} to CIRCUITPY." : $"Adding {what} failed. {problem ?? "The drive is unchanged."}");
            RefreshDrive();
        });
    }

    /// <summary>Makes a folder on the drive inside <paramref name="parent"/> ("" for the top folder).</summary>
    public void CreateFolder(string parent, string name)
    {
        name = name.Trim().Trim('/');
        if (0 == name.Length || name.Contains('/') || name.Contains('\\'))
        {
            Status("Type a folder name (without slashes) first.");
            return;
        }
        string path = 0 == parent.Length ? name : parent + "/" + name;
        UseDrive(drive => drive.CreateDirectory(path), true, ok =>
        {
            Status(ok ? $"Made the folder {path}." : $"Making {path} failed.");
            if (ok) folderName.Text = "";
            RefreshDrive();
        });
    }

    /// <summary>Deletes a file, or a folder with everything in it, from the drive.</summary>
    public void DeleteFromDrive(string path) => UseDrive(drive => drive.Delete(path), true, ok =>
    {
        Status(ok ? $"Deleted {path}." : $"Deleting {path} failed.");
        RefreshDrive();
    });

    /// <summary>Opens a text file from the drive into the editor, which then saves to it.</summary>
    public void OpenFromDrive(string path)
    {
        byte[]? bytes = null;
        UseDrive(drive => bytes = drive.ReadAllBytes(path), false, ok =>
        {
            if (!ok || null == bytes)
            {
                Status($"Reading {path} failed.");
                return;
            }
            if (0 <= Array.IndexOf(bytes, (byte)0))
            {
                Status($"{path} is not a text file. (An .mpy file is compiled Python and cannot be edited.)");
                return;
            }
            codeBox.Text = Encoding.UTF8.GetString(bytes);
            SetEditedFile(path);
            Status($"Opened {path}. Save to CIRCUITPY writes it back.");
        });
    }

    /// <summary>Erases the drive: the board starts over with a new drive holding the starting code.py, and the saved
    /// drive is deleted.</summary>
    public void EraseDrive()
    {
        if (null != program) return;
        timer.Stop();
        runButton.Content = "Run";
        resetButton.IsEnabled = false;
        foreach (var control in userButtons) control.IsEnabled = false;
        feather = null;
        DropWifi();
        savedDrive = null;
        drives.Delete();
        codeBox.Text = CircuitPythonFeather.StarterCode;
        SetEditedFile("code.py");
        serialText.Clear();
        serialBox.Text = "";
        DrawIdle();
        driveItems = [];
        driveList.ItemsSource = driveItems;
        driveText.Text = "The drive was erased. Press Run or Refresh to make the new one.";
        Status("Erased the CIRCUITPY drive.");
    }

    /// <summary>
    /// Runs a program compiled for the Feather ESP32-S3 TFT instead of CircuitPython: the file a build made (see
    /// <see cref="FlashLoader"/>), with the files beside it. An application without its bootloader and partition table
    /// uses CircuitPython's. The board starts over, paused. Returns whether the file can run; if not, the status says
    /// why.
    /// </summary>
    public bool LoadProgram(string path)
    {
        if (null == rom)
        {
            Status("Download the ROM first: the board needs the ESP32-S3 ROM.");
            return false;
        }
        FlashPlan plan;
        try
        {
            // A compiled-program window never borrows CircuitPython's bootloader and partition table.
            plan = FlashLoader.FromFile(path, EspChip.Esp32S3, FeatherEsp32S3Tft.FlashSize,
                FeatherMode.Compiled == mode ? null : firmware);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            Status($"{System.IO.Path.GetFileName(path)} cannot run: {exception.Message}");
            return false;
        }
        Stop();
        feather = null;
        DropWifi();
        program = plan;
        programPath = path;
        if (FeatherMode.Compiled == mode) RememberProgram(path);
        UpdateFirmwarePanel();
        ClearConsoles();
        DrawIdle();
        editorTab.IsEnabled = driveTab.IsEnabled = false;
        tabs.SelectedItem = serialTab;
        reloadButton.IsEnabled = pythonButton.IsEnabled = true;
        Status($"Loaded {plan.Description}. Press Run.");
        return true;
    }

    /// <summary>Loads the program's file again (after it is compiled again) and runs it.</summary>
    public void ReloadProgram()
    {
        if (null == programPath) return;
        if (LoadProgram(programPath)) ToggleRun();
    }

    /// <summary>Runs CircuitPython again, with the saved CIRCUITPY drive.</summary>
    public void UseCircuitPython()
    {
        if (null == program) return;
        Stop();
        feather = null;
        DropWifi();
        program = null;
        programPath = null;
        ClearConsoles();
        DrawIdle();
        editorTab.IsEnabled = driveTab.IsEnabled = true;
        tabs.SelectedItem = editorTab;
        reloadButton.IsEnabled = pythonButton.IsEnabled = false;
        Status("CircuitPython. Press Run.");
    }

    private void ClearConsoles()
    {
        serialText.Clear();
        serialBox.Text = "";
        uartText.Clear();
        uartBox.Text = "";
    }

    private async Task PickProgram()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Load a program compiled for the {layout.Name}",
            FileTypeFilter =
            [
                new FilePickerFileType("Compiled programs") { Patterns = ["*.bin", "*.elf", "flasher_args.json"] },
                FilePickerFileTypes.All,
            ],
        });
        if (0 == picked.Count) return;
        if (picked[0].TryGetLocalPath() is not { } path)
        {
            Status("Choose a file on this computer.");
            return;
        }
        if (LoadProgram(path)) ToggleRun();
    }

    private async Task PickFilesToAdd()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        string folder = TargetFolder();
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add files to CIRCUITPY" + (0 == folder.Length ? "" : "/" + folder), AllowMultiple = true,
        });
        var files = new List<(string, byte[])>();
        foreach (var file in picked)
            files.Add((Join(folder, file.Name), await ReadAll(file)));
        AddToDrive(files);
    }

    private async Task PickFolderToAdd()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        string folder = TargetFolder();
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Add a folder to CIRCUITPY" + (0 == folder.Length ? "" : "/" + folder),
        });
        if (0 == picked.Count) return;
        var files = new List<(string, byte[])>();
        await Gather(picked[0], Join(folder, picked[0].Name), files);
        if (0 == files.Count)
        {
            Status($"{picked[0].Name} has no files to add.");
            return;
        }
        AddToDrive(files);
    }

    /// <summary>The files in a folder and its subfolders, leaving out hidden files (such as .DS_Store), which a
    /// student does not mean to copy.</summary>
    private static async Task Gather(IStorageFolder folder, string path, List<(string, byte[])> files)
    {
        await foreach (var item in folder.GetItemsAsync())
        {
            if (item.Name.StartsWith('.')) continue;
            if (item is IStorageFile file) files.Add((path + "/" + file.Name, await ReadAll(file)));
            else if (item is IStorageFolder child) await Gather(child, path + "/" + child.Name, files);
        }
    }

    private static string Join(string folder, string name) => 0 == folder.Length ? name : folder + "/" + name;

    private static async Task<byte[]> ReadAll(IStorageFile file)
    {
        await using var stream = await file.OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }

    private async Task ExportFromDrive()
    {
        if (Selected() is not { Entry.IsDirectory: false } item)
        {
            Status("Select a file first.");
            return;
        }
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var done = new TaskCompletionSource<byte[]?>();
        byte[]? bytes = null;
        UseDrive(drive => bytes = drive.ReadAllBytes(item.Path), false, ok => done.TrySetResult(ok ? bytes : null));
        if (await done.Task is not { } contents)
        {
            Status($"Reading {item.Path} failed.");
            return;
        }
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Save {item.Path}", SuggestedFileName = item.Entry.Name,
        });
        if (null == file) return;
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(contents);
        Status($"Saved {file.Name}.");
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

    /// <summary>Puts up the access point the board joins (any network name and password), through which it reaches
    /// this computer and the internet, and a computer to join the board's own access point if it starts one; and
    /// forwards the board's ports to this computer. CircuitPython needs the image the app ships; a compiled program
    /// needs its symbol table beside it (sketch.ino.elf, firmware.elf, or ESP-IDF's application .elf).</summary>
    private void JoinWifi(FeatherSession session)
    {
        DropWifi();
        var created = new Esp32.Network.VirtualAccessPoint();
        if (session is CircuitPythonFeather python)
        {
            if (!python.EnableWifi(created)) return;
        }
        else
        {
            if (null == programPath || FirmwareSymbols.Beside(programPath) is not { } symbols) return;
            if (0 < session.Radio.EnableWifi(symbols, created).Count) return;
        }
        accessPoint = created;
        Forward(session);
        void Joined(string text) => Dispatcher.UIThread.Post(() =>
        {
            if (created != accessPoint) return;
            Status(text + ForwardingNote());
        });
        created.Log += Joined;
        session.Radio.Station!.Log += Joined;
    }

    /// <summary>Forwards <see cref="ForwardedPorts"/> to the board, replacing any forwarding before.</summary>
    private void Forward(FeatherSession session)
    {
        forwarder?.Dispose();
        forwarder = null;
        try
        {
            forwarder = new Esp32.Network.PortForwarder(session.Radio.ConnectToBoard, forwardedPorts, true == otherDevicesBox.IsChecked);
        }
        catch (PlatformNotSupportedException)
        {
            forwarder = null;
        }
        WebAddress = null;
        if (null != forwarder && forwarder.LocalPorts.TryGetValue(80, out int port))
            WebAddress = 80 == port ? "http://localhost/" : $"http://localhost:{port}/";
        webButton.IsVisible = null != WebAddress;
    }

    /// <summary>Where the forwarded ports are, for the status line.</summary>
    private string ForwardingNote()
    {
        return forwarder is { } current ? MainView.WhereForwarded(current, true == otherDevicesBox.IsChecked) : "";
    }

    /// <summary>Reads the Ports box and forwards those ports.</summary>
    private void ApplyPorts()
    {
        var ports = new List<ushort>();
        foreach (string part in (portsBox.Text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!ushort.TryParse(part, out ushort port) || 0 == port)
            {
                Status($"\"{part}\" is not a port: give numbers from 1 to 65535, separated by commas.");
                return;
            }
            if (!ports.Contains(port)) ports.Add(port);
        }
        if (ports.SequenceEqual(forwardedPorts)) return;
        forwardedPorts = [.. ports];
        portsBox.Text = string.Join(", ", forwardedPorts);
        if (null != accessPoint && feather is { } session)
        {
            Forward(session);
            Status(0 == forwardedPorts.Length ? "No board ports are forwarded." : ForwardingNote().TrimStart());
        }
    }

    private void DropWifi()
    {
        forwarder?.Dispose();
        forwarder = null;
        accessPoint?.Dispose();
        accessPoint = null;
        WebAddress = null;
        webButton.IsVisible = false;
    }
}
