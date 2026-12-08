// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UBoardSim.Core.Debugging;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>
/// A Raspberry Pi Pico or Pico 2 running a program from a UF2 file: the board's 40 pins with the state of each GPIO,
/// which a click drives high, low, or not at all; the LED on GP25, dimmed by PWM; the BOOTSEL button; the voltages on
/// the ADC pins and the chip's temperature; and the serial console, which shows what UART0 (GP0 and GP1) and the
/// board's USB serial port send, and sends to both. The chip's boot ROM cannot ship with the app: the Pico 2's
/// is downloaded on first use, and the Pico's is a file the user chooses.
/// </summary>
public sealed class PicoView : UserControl
{
    private const double SliceSeconds = 0.002;
    private const double BudgetMilliseconds = 12;
    private const int ConsoleLimit = 64 << 10;

    /// <summary>The Pico's header pins from pin 1 (top left) down to 20, then 21 (bottom right) up to 40: a GPIO
    /// number, or -1 with the pin's name.</summary>
    private static readonly (int Gpio, string Name)[] HeaderPins =
    [
        (0, ""), (1, ""), (-1, "GND"), (2, ""), (3, ""), (4, ""), (5, ""), (-1, "GND"), (6, ""), (7, ""),
        (8, ""), (9, ""), (-1, "GND"), (10, ""), (11, ""), (12, ""), (13, ""), (-1, "GND"), (14, ""), (15, ""),
        (16, ""), (17, ""), (-1, "GND"), (18, ""), (19, ""), (20, ""), (21, ""), (-1, "GND"), (22, ""), (-1, "RUN"),
        (26, ""), (27, ""), (-1, "AGND"), (28, ""), (-1, "ADC_VREF"), (-1, "3V3(OUT)"), (-1, "3V3_EN"), (-1, "GND"),
        (-1, "VSYS"), (-1, "VBUS"),
    ];

    private static readonly IBrush BoardBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x6B, 0x3A));
    private static readonly IBrush HighBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xB1, 0x34));
    private static readonly IBrush LowBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30));
    private static readonly IBrush DrivenBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x9B, 0xE8));
    private static readonly IBrush LedOnBrush = new SolidColorBrush(Color.FromRgb(0x6C, 0xF2, 0x5A));
    private static readonly IBrush LedOffBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xE6, 0xD4));

    private readonly FirmwareStore store;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch wall = new();
    private double lastWall, owedSeconds, measuredSince, simulatedSince;

    private readonly ComboBox modelBox = new() { ItemsSource = new[] { "Raspberry Pi Pico (RP2040)", "Raspberry Pi Pico 2 (RP2350)" }, SelectedIndex = 1 };
    private readonly Button loadButton = new() { Content = "Load UF2..." };
    private readonly Button runButton = new() { Content = "Run", IsEnabled = false };
    private readonly Button resetButton = new() { Content = "Reset", IsEnabled = false };
    private readonly Button bootselButton = new() { Content = "BOOTSEL" };
    private readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap };
    private readonly Border firmwarePanel = new() { Padding = new Thickness(10), IsVisible = false };
    private readonly TextBlock firmwareText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button downloadButton = new() { Content = "Download" };
    private readonly Button chooseRomButton = new() { Content = "Choose ROM file..." };
    private readonly TextBox console = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12,
    };
    private readonly TextBox sendBox = new() { Watermark = "Text to send (Enter sends it with a carriage return)" };
    private readonly Ellipse led = new() { Width = 14, Height = 14, Stroke = Brushes.Gray, StrokeThickness = 1, Fill = LedOffBrush };
    private readonly Dictionary<int, (Ellipse Dot, TextBlock State)> pinViews = [];
    private readonly StringBuilder consoleText = new();
    private bool consoleDirty;

    private byte[]? rom;
    private byte[]? program;
    private string? programName;

    /// <summary>The board, once a ROM and a program are loaded and the board has been started.</summary>
    public PicoBoard? Board
    {
        get => board;
        private set
        {
            if (board != value) StopGdbServer();
            board = value;
        }
    }

    private PicoBoard? board;

    /// <summary>The first TCP port the GDB server tries; the main window's circuit uses the ports from 3333 for its
    /// microcontrollers, and the next ports are tried when this one is taken.</summary>
    public const int GdbPort = 3333;

    private const int GdbPortsToTry = 8;

    /// <summary>The GDB server for the board, while it runs; null in the browser or before the board runs.</summary>
    public GdbServer? GdbServer { get; private set; }

    /// <summary>The board the window shows.</summary>
    public PicoModel Model { get; private set; } = PicoModel.Pico2;

    /// <summary>Whether the board is running.</summary>
    public bool Running => timer.IsEnabled;

    /// <summary>Everything UART0 has sent since the board started, up to the last 64 KB.</summary>
    public string ConsoleText => consoleText.ToString();

    /// <param name="store">Where the boot ROMs are kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    public PicoView(FirmwareStore? store = null)
    {
        this.store = store ?? new FirmwareStore();
        timer.Tick += (_, _) => Tick();
        modelBox.SelectionChanged += (_, _) => SelectModel(0 == modelBox.SelectedIndex ? PicoModel.Pico : PicoModel.Pico2);
        loadButton.Click += async (_, _) => await PickProgram();
        runButton.Click += (_, _) => ToggleRun();
        resetButton.Click += (_, _) => Reset();
        bootselButton.AddHandler(PointerPressedEvent, (_, _) => SetBootsel(true), handledEventsToo: true);
        bootselButton.AddHandler(PointerReleasedEvent, (_, _) => SetBootsel(false), handledEventsToo: true);
        ToolTip.SetTip(bootselButton, "Hold to press the BOOTSEL button. Holding it through a reset starts the boot ROM's USB mode, which uBoardSim does not have.");
        downloadButton.Click += async (_, _) => await DownloadRom();
        chooseRomButton.Click += async (_, _) => await PickRom();

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10),
            Children = { modelBox, loadButton, runButton, resetButton, bootselButton, statusText },
        };
        firmwarePanel.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xD6));
        var firmwareRow = new DockPanel();
        var firmwareButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0, 0, 0), Children = { downloadButton, chooseRomButton } };
        DockPanel.SetDock(firmwareButtons, Dock.Right);
        firmwareRow.Children.Add(firmwareButtons);
        firmwareRow.Children.Add(firmwareText);
        firmwarePanel.Child = firmwareRow;

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(10, 0, 10, 10) };
        var boardPanel = BuildBoard();
        body.Children.Add(boardPanel);
        var serial = BuildSerial();
        Grid.SetColumn(serial, 1);
        body.Children.Add(serial);

        var layout = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(firmwarePanel, Dock.Top);
        layout.Children.Add(toolbar);
        layout.Children.Add(firmwarePanel);
        layout.Children.Add(body);
        Content = layout;
        SelectModel(Model);
        Status("Load a UF2 file built for the board.");
    }

    private Control BuildBoard()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), Margin = new Thickness(12) };
        for (int row = 0; 20 > row; ++row) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int index = 0; HeaderPins.Length > index; ++index)
        {
            int number = index + 1;
            var (gpio, name) = HeaderPins[index];
            bool left = 20 >= number;
            var cell = BuildPin(number, gpio, name, left);
            Grid.SetRow(cell, left ? index : 39 - index);
            Grid.SetColumn(cell, left ? 0 : 1);
            grid.Children.Add(cell);
        }
        var ledRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0),
            Children = { led, new TextBlock { Text = "LED (GP25)", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center } },
        };
        var hint = new TextBlock
        {
            Text = "Click a GPIO to drive it high, then low, then not at all.", Foreground = Brushes.White, FontSize = 11,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new Thickness(12, 0, 12, 10),
        };
        return new Border
        {
            Background = BoardBrush, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Children = { ledRow, grid, hint, BuildAnalogInputs() } },
        };
    }

    private Control BuildPin(int number, int gpio, string name, bool left)
    {
        var dot = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.Silver, StrokeThickness = 1, Fill = LowBrush };
        var label = new TextBlock
        {
            Text = 0 <= gpio ? $"GP{gpio}" : name, Foreground = Brushes.White, Width = 70, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = left ? TextAlignment.Right : TextAlignment.Left,
        };
        var state = new TextBlock { Foreground = Brushes.Gainsboro, FontSize = 11, Width = 92, VerticalAlignment = VerticalAlignment.Center, TextAlignment = left ? TextAlignment.Right : TextAlignment.Left };
        var pinNumber = new TextBlock { Text = number.ToString(), Foreground = Brushes.Silver, FontSize = 10, Width = 18, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (left) { row.Children.Add(state); row.Children.Add(label); row.Children.Add(dot); row.Children.Add(pinNumber); }
        else { row.Children.Add(pinNumber); row.Children.Add(dot); row.Children.Add(label); row.Children.Add(state); }
        var cell = new Border { Child = row, Padding = new Thickness(4, 2), CornerRadius = new CornerRadius(3), Background = Brushes.Transparent };
        if (0 > gpio)
        {
            dot.Fill = Brushes.Gray;
            return cell;
        }
        cell.Cursor = new Cursor(StandardCursorType.Hand);
        cell.PointerPressed += (_, _) => CyclePin(gpio);
        ToolTip.SetTip(cell, $"GP{gpio}, header pin {number}");
        pinViews[gpio] = (dot, state);
        return cell;
    }

    private Control BuildSerial()
    {
        var send = new Button { Content = "Send" };
        send.Click += (_, _) => SendLine();
        sendBox.KeyDown += (_, e) =>
        {
            if (Key.Enter != e.Key) return;
            SendLine();
            e.Handled = true;
        };
        var clear = new Button { Content = "Clear" };
        clear.Click += (_, _) =>
        {
            consoleText.Clear();
            console.Text = "";
        };
        var title = new TextBlock { Text = "Serial console (UART0 on GP0 and GP1, and the USB serial port)", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        var sendRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 0, 0, 0), Children = { send, clear } };
        DockPanel.SetDock(buttons, Dock.Right);
        sendRow.Children.Add(buttons);
        sendRow.Children.Add(sendBox);
        var panel = new DockPanel { Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(sendRow, Dock.Bottom);
        panel.Children.Add(title);
        panel.Children.Add(sendRow);
        panel.Children.Add(console);
        return panel;
    }

    /// <summary>Shows another board. A running board stops, and the program must be loaded again.</summary>
    public void SelectModel(PicoModel model)
    {
        if (Model != model)
        {
            Stop();
            Board = null;
            program = null;
            programName = null;
            Model = model;
            Status("Load a UF2 file built for the board.");
        }
        int index = PicoModel.Pico == model ? 0 : 1;
        if (index != modelBox.SelectedIndex) modelBox.SelectedIndex = index;
        rom = LoadStoredRom(model);
        UpdateFirmwarePanel();
        Draw();
    }

    /// <summary>Whether <paramref name="image"/> looks like the boot ROM of the board's chip: the right size, and the
    /// ROM's "Mu" marker followed by the chip's number at offset 0x10.</summary>
    public static bool IsRom(PicoModel model, byte[] image) =>
        (PicoModel.Pico == model ? PicoBoard.Rp2040RomSize : 32 << 10) == image.Length
        && (byte)'M' == image[0x10] && (byte)'u' == image[0x11] && (PicoModel.Pico == model ? 1 : 2) == image[0x12];

    private string ChosenRomPath(PicoModel model) =>
        System.IO.Path.Combine(store.Folder, PicoModel.Pico == model ? PicoBoard.Rp2040RomName : "rp2350_rom.bin");

    private byte[]? LoadStoredRom(PicoModel model)
    {
        if (PicoModel.Pico2 == model && store.TryLoad(PicoBoard.Rp2350Rom) is { } official) return official;
        try
        {
            string path = ChosenRomPath(model);
            if (!File.Exists(path)) return null;
            byte[] image = File.ReadAllBytes(path);
            return IsRom(model, image) ? image : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Uses <paramref name="image"/> as the board's boot ROM and keeps it for later sessions. Returns false,
    /// and changes nothing, if it is not the ROM of the board's chip.</summary>
    public bool LoadRom(byte[] image)
    {
        if (!IsRom(Model, image))
        {
            Status(PicoModel.Pico == Model
                ? "That file is not an RP2040 boot ROM (16 KB, starting like the one in pico-bootrom-rp2040)."
                : "That file is not an RP2350 boot ROM (32 KB, starting like the one in pico-bootrom-rp2350).");
            return false;
        }
        rom = image;
        try
        {
            Directory.CreateDirectory(store.Folder);
            File.WriteAllBytes(ChosenRomPath(Model), image);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Status($"The ROM could not be kept in {store.Folder}; it is used for this session only.");
        }
        UpdateFirmwarePanel();
        return true;
    }

    private void UpdateFirmwarePanel()
    {
        firmwarePanel.IsVisible = null == rom;
        downloadButton.IsVisible = PicoModel.Pico2 == Model;
        runButton.IsEnabled = null != rom && null != program;
        if (null != rom) return;
        firmwareText.Text = PicoModel.Pico2 == Model
            ? $"To run, uBoardSim needs {PicoBoard.Rp2350Rom.Description}, which it downloads once from {PicoBoard.Rp2350Rom.Source.Host} and keeps in {store.Folder}."
            : "To run, uBoardSim needs the RP2040's boot ROM, a 16 KB file. Build it from Raspberry Pi's pico-bootrom-rp2040 "
              + $"or read it from a Pico, and choose the file; uBoardSim keeps it in {store.Folder}.";
    }

    private async Task DownloadRom()
    {
        downloadButton.IsEnabled = false;
        try
        {
            using var client = new System.Net.Http.HttpClient();
            firmwareText.Text = "Downloading " + PicoBoard.Rp2350Rom.Description + "...";
            rom = await store.GetAsync(PicoBoard.Rp2350Rom, client);
            UpdateFirmwarePanel();
            Status(null == program ? "The ROM is ready. Load a UF2 file." : "The ROM is ready. Press Run.");
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or InvalidDataException or IOException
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

    private async Task PickRom()
    {
        if (await PickFile("Choose the boot ROM", new FilePickerFileType("ROM images") { Patterns = ["*.bin"] }) is not { } image) return;
        if (LoadRom(image)) Status(null == program ? "The ROM is ready. Load a UF2 file." : "The ROM is ready. Press Run.");
    }

    private async Task PickProgram()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load a UF2 file",
            FileTypeFilter = [new FilePickerFileType("UF2 files") { Patterns = ["*.uf2"] }, FilePickerFileTypes.All],
        });
        if (0 == picked.Count) return;
        await using var stream = await picked[0].OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        if (LoadProgram(picked[0].Name, memory.ToArray()) && null != rom && !Running) ToggleRun();
    }

    private async Task<byte[]?> PickFile(string title, FilePickerFileType type)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = [type, FilePickerFileTypes.All] });
        if (0 == picked.Count) return null;
        await using var stream = await picked[0].OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }

    /// <summary>Loads a UF2 file and starts the board again from reset with it. Returns false, and changes nothing, if
    /// the file holds nothing for the board's chip.</summary>
    public bool LoadProgram(string name, byte[] file)
    {
        if (0 == CountBlocks(file))
        {
            Status($"{name} holds no UF2 blocks for the {(PicoModel.Pico == Model ? "RP2040" : "RP2350")}. Build it for the {(PicoModel.Pico == Model ? "pico" : "pico2")} board.");
            return false;
        }
        bool wasRunning = Running;
        Stop();
        program = file;
        programName = name;
        Board = null;
        consoleText.Clear();
        console.Text = "";
        UpdateFirmwarePanel();
        Status(null == rom ? $"Loaded {name}. The board needs its boot ROM." : $"Loaded {name}. Press Run.");
        if (wasRunning) ToggleRun();
        Draw();
        return true;
    }

    /// <summary>The number of blocks of <paramref name="file"/> that the board's chip takes, found by loading it into
    /// a blank chip's flash.</summary>
    private int CountBlocks(byte[] file) => PicoModel.Pico == Model
        ? new Rp2040.Rp2040Chip(2 << 20).LoadUf2(file)
        : new Rp2350.Rp2350Chip(4 << 20).LoadUf2(file);

    private PicoBoard? CreateBoard()
    {
        if (null != Board) return Board;
        if (null == rom || null == program) return null;
        var board = new PicoBoard(Model, rom);
        board.LoadUf2(program);
        board.UartWritten += AppendUart;
        board.Gp0Decoded += AppendUart;
        board.UsbWritten += data =>
        {
            foreach (byte value in data) AppendUart(value);
        };
        ApplyAnalogInputs(board);
        board.Reset();
        Board = board;
        return board;
    }

    private void AppendUart(byte value)
    {
        if ((byte)'\r' == value) return;
        consoleText.Append((char)value);
        if (ConsoleLimit < consoleText.Length) consoleText.Remove(0, consoleText.Length - ConsoleLimit / 2);
        consoleDirty = true;
    }

    private void ToggleRun()
    {
        if (Running)
        {
            Stop();
            return;
        }
        if (CreateBoard() is not { } board) return;
        StartGdbServer(board);
        wall.Restart();
        lastWall = measuredSince = 0;
        simulatedSince = board.Seconds;
        owedSeconds = 0;
        timer.Start();
        runButton.Content = "Pause";
        resetButton.IsEnabled = true;
        Status($"Running {programName}.");
    }

    /// <summary>
    /// Starts a GDB server for the board, so arm-none-eabi-gdb, VS Code, or the Arduino IDE can connect with "target
    /// remote localhost:3333" (or the next free port). Not in the browser, which has no TCP server.
    /// </summary>
    private void StartGdbServer(PicoBoard board)
    {
        if (null != GdbServer || OperatingSystem.IsBrowser()) return;
        for (int port = GdbPort; GdbPort + GdbPortsToTry > port; ++port)
        {
            try
            {
                GdbServer = new GdbServer(new ArmGdbStub(board.DebugTarget), port);
                return;
            }
            catch (System.Net.Sockets.SocketException)
            {
            }
        }
    }

    /// <summary>Closes the GDB server, which detaches a connected debugger and lets the chip run.</summary>
    public void StopGdbServer()
    {
        GdbServer?.Dispose();
        GdbServer = null;
    }

    /// <summary>"   GDB on 3333 (connected)": where the GDB server listens, for the status line.</summary>
    private string GdbText() => null == GdbServer
        ? ""
        : $"   GDB on {GdbServer.Port}{(GdbServer.Connected ? " (connected)" : "")}";

    /// <summary>Pauses the board, which Run continues.</summary>
    public void Stop()
    {
        timer.Stop();
        runButton.Content = "Run";
        if (null != Board) Status($"Paused at {Board.Seconds:0.000} s of emulated time.");
    }

    /// <summary>Resets the chip, as pressing a reset button on the RUN pin does. The console keeps its text.</summary>
    public void Reset()
    {
        if (null == Board) return;
        Board.Reset();
        Draw();
    }

    private void SetBootsel(bool pressed)
    {
        if (null != Board) Board.Bootsel = pressed;
    }

    /// <summary>Drives a GPIO from outside in turn: high, low, then not at all.</summary>
    public void CyclePin(int gpio)
    {
        if (CreateBoard() is not { } board) return;
        board.Drive(gpio, board.Driven(gpio) switch { null => true, true => false, false => null });
        Draw();
    }

    /// <summary>Sends text to UART0, as typing it into the send box and pressing Enter does without the carriage return.
    /// </summary>
    public void Type(string text) => CreateBoard()?.Type(text);

    private void SendLine()
    {
        if (CreateBoard() is not { } board) return;
        board.Type(sendBox.Text + "\r");
        sendBox.Text = "";
    }

    private void Tick()
    {
        if (null == Board) return;
        GdbServer?.Poll();
        double now = wall.Elapsed.TotalMilliseconds;
        owedSeconds = Math.Min(owedSeconds + (now - lastWall) / 1000, 0.05);
        lastWall = now;
        var budget = Stopwatch.StartNew();
        while (SliceSeconds <= owedSeconds && BudgetMilliseconds > budget.Elapsed.TotalMilliseconds && !Board.Halted)
        {
            Board.Run(SliceSeconds);
            owedSeconds -= SliceSeconds;
            GdbServer?.Poll();
        }
        if (Board.Halted)
        {
            owedSeconds = 0;
            measuredSince = now;
            simulatedSince = Board.Seconds;
            statusText.Text = $"Halted by the debugger at {Board.Seconds:0.000} s of emulated time.{GdbText()}";
        }
        else if (1000 <= now - measuredSince)
        {
            double speed = (Board.Seconds - simulatedSince) * 1000 / (now - measuredSince);
            measuredSince = now;
            simulatedSince = Board.Seconds;
            statusText.Text = $"{Board.Seconds:0.0} s emulated, {100 * speed:0}% of real time{GdbText()}";
        }
        Draw();
    }

    /// <summary>Runs <paramref name="seconds"/> of emulated time at once and redraws, as tests do.</summary>
    public void Advance(double seconds)
    {
        if (CreateBoard() is not { } board) return;
        board.Run(seconds);
        Draw();
    }

    private void Draw()
    {
        if (consoleDirty)
        {
            consoleDirty = false;
            console.Text = consoleText.ToString();
            console.CaretIndex = console.Text.Length;
        }
        var board = Board;
        double brightness = null != board ? board.LedBrightness : 0;
        led.Fill = 0 >= brightness ? LedOffBrush : 1 <= brightness ? LedOnBrush : new SolidColorBrush(Blend(brightness));
        foreach (var (gpio, (dot, state)) in pinViews)
        {
            if (null == board)
            {
                dot.Fill = LowBrush;
                dot.Stroke = Brushes.Silver;
                state.Text = "";
                continue;
            }
            bool level = board.Level(gpio);
            bool output = board.IsOutput(gpio);
            dot.Fill = level ? HighBrush : LowBrush;
            bool? driven = board.Driven(gpio);
            dot.Stroke = null != driven ? DrivenBrush : Brushes.Silver;
            dot.StrokeThickness = null != driven ? 3 : 1;
            string value = level ? "1" : "0";
            state.Text = output
                ? (null != driven ? $"out {value}, driven {(driven.Value ? 1 : 0)}" : $"out {value}")
                : (null != driven ? $"in {value}, driven" : $"in {value}");
        }
    }

    private void Status(string text) => statusText.Text = text;

    /// <summary>The LED's color at a brightness between off and fully on.</summary>
    private static Color Blend(double brightness)
    {
        var off = ((SolidColorBrush)LedOffBrush).Color;
        var on = ((SolidColorBrush)LedOnBrush).Color;
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * brightness);
        return Color.FromRgb(Mix(off.R, on.R), Mix(off.G, on.G), Mix(off.B, on.B));
    }

    private Control BuildAnalogInputs()
    {
        var panel = new WrapPanel { Margin = new Thickness(12, 0, 12, 10), MaxWidth = 400 };
        for (int channel = 0; 3 > channel; ++channel)
        {
            int index = channel;
            var box = new NumericUpDown
            {
                Minimum = 0, Maximum = 3.3m, Increment = 0.1m, FormatString = "0.00", Width = 120,
                Watermark = "logic", Value = null,
            };
            box.ValueChanged += (_, _) =>
            {
                analogVoltages[index] = null == box.Value ? null : (double)box.Value.Value;
                if (Board is { } board) board.SetAdcVoltage(index, analogVoltages[index]);
            };
            ToolTip.SetTip(box, $"The voltage on ADC{index} (GP{26 + index}); empty for the pin's digital level (3.3 V or 0 V).");
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 10, 4),
                Children = { new TextBlock { Text = $"GP{26 + index} V", Foreground = Brushes.White, Width = 56, VerticalAlignment = VerticalAlignment.Center }, box },
            });
        }
        var temperature = new NumericUpDown { Minimum = -40, Maximum = 125, Increment = 1, Value = 27, FormatString = "0", Width = 120 };
        temperature.ValueChanged += (_, _) =>
        {
            temperatureCelsius = (double)(temperature.Value ?? 27);
            if (Board is { } board) board.TemperatureCelsius = temperatureCelsius;
        };
        ToolTip.SetTip(temperature, "The chip's temperature, which its temperature sensor (the ADC's last input) reads.");
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 10, 4),
            Children = { new TextBlock { Text = "Chip °C", Foreground = Brushes.White, Width = 56, VerticalAlignment = VerticalAlignment.Center }, temperature },
        });
        return panel;
    }

    private readonly double?[] analogVoltages = new double?[3];
    private double temperatureCelsius = 27;

    private void ApplyAnalogInputs(PicoBoard board)
    {
        for (int channel = 0; 3 > channel; ++channel) board.SetAdcVoltage(channel, analogVoltages[channel]);
        board.TemperatureCelsius = temperatureCelsius;
    }
}
