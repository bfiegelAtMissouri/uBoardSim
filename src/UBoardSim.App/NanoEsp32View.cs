// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UBoardSim.Core.Debugging;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Usb;

namespace UBoardSim.App;

/// <summary>
/// An Arduino Nano ESP32 running a program compiled for it (an Arduino sketch built for the "Arduino Nano ESP32" board,
/// a PlatformIO project, or an ESP-IDF application; see <see cref="LoadProgram"/>): the Nano's two 15-pin headers with
/// the state of each GPIO, LED_BUILTIN and the RGB LED, the RESET button and the B1 pin, the console of the USB-C port
/// (the sketch's Serial through the chip's USB-OTG controller, and the USB Serial/JTAG port), which also sends to the
/// board, and what UART0 sends (Serial0 on D1, where the bootloader writes). The chip's mask ROM cannot ship with the app
/// and is downloaded on first use. The board runs at up to real time on the user-interface thread, and a GDB server
/// serves its chip while it runs.
/// </summary>
public sealed class NanoEsp32View : UserControl
{
    private const double SliceSeconds = 0.002;
    private const int ConsoleLimit = 200_000;

    private static readonly IBrush BoardBrush = new SolidColorBrush(Color.FromRgb(0x00, 0x5C, 0x5F));
    private static readonly IBrush HighBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xB1, 0x34));
    private static readonly IBrush LowBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30));
    private static readonly IBrush PowerBrush = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));

    private readonly FirmwareStore store;
    private readonly RunLoop timer;
    private readonly Stopwatch wall = new();
    private double owedSeconds, lastWall, measuredSince, simulatedSince;

    private readonly Button loadButton = new() { Content = "Load program..." };
    private readonly Button reloadButton = new() { Content = "Reload", IsEnabled = false };
    private readonly Button runButton = new() { Content = "Run", IsEnabled = false };
    private readonly Button resetButton = new() { Content = "Reset", IsEnabled = false };
    private readonly Button b1Button = new() { Content = "B1 to GND", IsEnabled = false };
    private readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap };
    private readonly Border firmwarePanel = new() { Padding = new Thickness(10), IsVisible = false };
    private readonly TextBlock firmwareText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button downloadButton = new() { Content = "Download" };
    private readonly TextBox usbBox = NewConsole();
    private readonly TextBox uartBox = NewConsole();
    private readonly TextBox sendBox = new() { PlaceholderText = "Text to send to the USB port (Enter sends it with a carriage return)" };
    private readonly StringBuilder usbText = new(), uartText = new();
    private bool consoleDirty;
    private readonly List<(ArduinoNanoEsp32.HeaderPin Pin, Ellipse Dot, TextBlock State)> pinViews = [];
    private readonly Ellipse builtinLed = new() { Width = 16, Height = 16, Stroke = Brushes.Silver, StrokeThickness = 1 };
    private readonly Ellipse rgbLed = new() { Width = 16, Height = 16, Stroke = Brushes.Silver, StrokeThickness = 1 };

    private byte[]? rom;
    private FlashPlan? program;
    private string? programPath;
    private UsbComputer? computer;
    private readonly Decoder usbDecoder = Encoding.UTF8.GetDecoder(), jtagDecoder = Encoding.UTF8.GetDecoder();

    /// <summary>The board, once the ROM and a program are loaded and the board has been started.</summary>
    public ArduinoNanoEsp32? Board { get; private set; }

    /// <summary>The GDB server for the board's ESP32-S3, while it runs.</summary>
    public WindowGdbServer Gdb { get; } = new();

    /// <summary>Whether the board is running.</summary>
    public bool Running => timer.IsEnabled;

    /// <summary>True once the ESP32-S3's mask ROM is at hand.</summary>
    public bool RomReady => null != rom;

    /// <summary>What to write into the flash, once a program is loaded.</summary>
    public FlashPlan? Program => program;

    /// <summary>What the USB port has sent since the program was loaded, up to the last 200,000 characters.</summary>
    public string UsbOutput => usbText.ToString();

    /// <summary>What UART0 has sent since the program was loaded, up to the last 200,000 characters.</summary>
    public string UartOutput => uartText.ToString();

    /// <summary>The emulated time since the board started.</summary>
    public double Seconds => null == Board ? 0 : (double)Board.Chip.Cycles / Esp32S3Peripherals.CpuHz;

    /// <param name="store">Where the mask ROM is kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    public NanoEsp32View(FirmwareStore? store = null)
    {
        this.store = store ?? new FirmwareStore();
        timer = new RunLoop(Tick, Draw);
        loadButton.Click += async (_, _) => await PickProgram();
        ToolTip.SetTip(loadButton, "Run a program compiled for the Arduino Nano ESP32: Arduino's .ino.merged.bin, .ino.bin, or .ino.elf (Sketch > Export Compiled Binary), PlatformIO's firmware.bin or firmware.elf, or ESP-IDF's application .bin or flasher_args.json");
        reloadButton.Click += (_, _) => ReloadProgram();
        ToolTip.SetTip(reloadButton, "Load the program's files again, as after compiling it again, and restart the board");
        runButton.Click += (_, _) => ToggleRun();
        resetButton.Click += (_, _) =>
        {
            Board?.PressReset();
            Draw();
        };
        ToolTip.SetTip(resetButton, "Press the RESET button");
        b1Button.AddHandler(PointerPressedEvent, (_, _) => Board?.SetB1Grounded(true), handledEventsToo: true);
        b1Button.AddHandler(PointerReleasedEvent, (_, _) => Board?.SetB1Grounded(false), handledEventsToo: true);
        ToolTip.SetTip(b1Button, "Hold to connect B1 (GPIO0) to GND. Holding it through a reset does not start the bootloader here.");
        downloadButton.Click += async (_, _) => await DownloadRom();

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10),
            Children = { loadButton, reloadButton, runButton, resetButton, b1Button, statusText },
        };
        firmwarePanel.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xD6));
        var firmwareRow = new DockPanel();
        DockPanel.SetDock(downloadButton, Dock.Right);
        firmwareRow.Children.Add(downloadButton);
        firmwareRow.Children.Add(firmwareText);
        firmwarePanel.Child = firmwareRow;

        var tabs = new TabControl { Padding = new Thickness(4) };
        tabs.Items.Add(new TabItem { Header = "USB (Serial)", Content = BuildUsbConsole() });
        tabs.Items.Add(new TabItem { Header = "UART0 (Serial0)", Content = uartBox });
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(10, 0, 10, 10) };
        body.Children.Add(BuildBoard());
        Grid.SetColumn(tabs, 1);
        body.Children.Add(tabs);

        var layout = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(firmwarePanel, Dock.Top);
        layout.Children.Add(toolbar);
        layout.Children.Add(firmwarePanel);
        layout.Children.Add(body);
        Content = layout;

        rom = this.store.TryLoad(FirmwareStore.Esp32S3Rom);
        UpdateFirmwarePanel();
        Draw();
        Status("Load a program compiled for the Arduino Nano ESP32.");
    }

    private static TextBox NewConsole() => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12,
    };

    /// <summary>The board as the Nano's two headers side by side, the USB connector's end at the top, with the LEDs
    /// between them.</summary>
    private Control BuildBoard()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto"), Margin = new Thickness(12) };
        var title = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 6) };
        title.Children.Add(new TextBlock { Text = "Arduino Nano ESP32", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold });
        title.Children.Add(new TextBlock { Text = "USB-C", Foreground = Brushes.Gainsboro, FontSize = 11 });
        var analog = BuildHeader(ArduinoNanoEsp32.AnalogHeader);
        var digital = BuildHeader(ArduinoNanoEsp32.DigitalHeader);
        var leds = new StackPanel { Spacing = 6, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Top };
        leds.Children.Add(LedRow(builtinLed, "LED_BUILTIN"));
        leds.Children.Add(LedRow(rgbLed, "RGB"));
        Grid.SetColumn(leds, 1);
        Grid.SetColumn(digital, 2);
        grid.Children.Add(analog);
        grid.Children.Add(leds);
        grid.Children.Add(digital);
        var panel = new StackPanel { Margin = new Thickness(12), Children = { title, grid } };
        return new Border
        {
            Background = BoardBrush, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 10, 0), Child = panel,
        };
    }

    private static StackPanel LedRow(Ellipse led, string label) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { led, new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 11, VerticalAlignment = VerticalAlignment.Center } },
    };

    private StackPanel BuildHeader(IReadOnlyList<ArduinoNanoEsp32.HeaderPin> header)
    {
        var rows = new StackPanel { Spacing = 2 };
        foreach (var pin in header)
        {
            var dot = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.Silver, StrokeThickness = 1, Fill = 0 > pin.Gpio ? PowerBrush : LowBrush };
            var state = new TextBlock { Foreground = Brushes.Gainsboro, FontSize = 11, Width = 44, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = pin.Text, Foreground = Brushes.White, Width = 96, VerticalAlignment = VerticalAlignment.Center };
            if (0 <= pin.Gpio) pinViews.Add((pin, dot, state));
            rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, label, state } });
        }
        return rows;
    }

    private Control BuildUsbConsole()
    {
        var send = new Button { Content = "Send", Margin = new Thickness(4, 0, 0, 0) };
        send.Click += (_, _) => SendLine();
        sendBox.KeyDown += (_, e) =>
        {
            if (Avalonia.Input.Key.Enter != e.Key) return;
            SendLine();
            e.Handled = true;
        };
        var clear = new Button { Content = "Clear", Margin = new Thickness(4, 0, 0, 0) };
        clear.Click += (_, _) =>
        {
            usbText.Clear();
            usbBox.Text = "";
        };
        var bar = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(send, Dock.Right);
        bar.Children.Add(clear);
        bar.Children.Add(send);
        bar.Children.Add(sendBox);
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        panel.Children.Add(bar);
        panel.Children.Add(usbBox);
        return panel;
    }

    private void UpdateFirmwarePanel()
    {
        firmwarePanel.IsVisible = null == rom;
        runButton.IsEnabled = null != rom && null != program;
        if (null == rom)
            firmwareText.Text = $"To run, uBoardSim needs {FirmwareStore.Esp32S3Rom.Description}, which it downloads once from {FirmwareStore.Esp32S3Rom.Source.Host} and keeps in {store.Folder}.";
    }

    private async Task DownloadRom()
    {
        downloadButton.IsEnabled = false;
        try
        {
            using var client = new HttpClient();
            firmwareText.Text = "Downloading " + FirmwareStore.Esp32S3Rom.Description + "...";
            rom = await store.GetAsync(FirmwareStore.Esp32S3Rom, client);
            UpdateFirmwarePanel();
            Status(null == program ? "The ROM is ready. Load a program." : "The ROM is ready. Press Run.");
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

    private async Task PickProgram()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load a program compiled for the Arduino Nano ESP32",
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
        if (LoadProgram(path) && null != rom) ToggleRun();
    }

    /// <summary>
    /// Loads a program compiled for the board, with the bootloader and partition table its build made, as
    /// <see cref="FlashLoader"/> finds them (Arduino's merged image holds them), and starts the board again from reset
    /// with it. Returns false, and changes nothing, if the file cannot run on the ESP32-S3 or the ROM is missing.
    /// </summary>
    public bool LoadProgram(string path)
    {
        if (null == rom)
        {
            Status("Download the ROM first: the board needs the ESP32-S3 mask ROM.");
            return false;
        }
        FlashPlan plan;
        try
        {
            plan = FlashLoader.FromFile(path, EspChip.Esp32S3, ArduinoNanoEsp32.FlashSize);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            Status($"{System.IO.Path.GetFileName(path)} cannot run: {exception.Message}");
            return false;
        }
        Stop();
        Board = null;
        computer = null;
        Gdb.Stop();
        program = plan;
        programPath = path;
        usbText.Clear();
        uartText.Clear();
        consoleDirty = true;
        reloadButton.IsEnabled = true;
        UpdateFirmwarePanel();
        Draw();
        Status($"Loaded {plan.Description}. Press Run.");
        return true;
    }

    /// <summary>Loads the program's files again (after it is compiled again) and runs it.</summary>
    public void ReloadProgram()
    {
        if (null == programPath) return;
        if (LoadProgram(programPath)) ToggleRun();
    }

    private ArduinoNanoEsp32? CreateBoard()
    {
        if (null != Board) return Board;
        if (null == rom || null == program) return null;
        var board = new ArduinoNanoEsp32(rom);
        foreach (var part in program.Parts) board.LoadFlash(part.Offset, part.Data);
        board.Chip.UsbConsoleWritten += packet => Decode(jtagDecoder, packet);
        board.Chip.ConsoleWritten += value => Append(uartText, ((char)value).ToString());
        computer = new UsbComputer { Received = bytes => Decode(usbDecoder, bytes) };
        board.PlugIn(computer);
        Board = board;
        return board;
    }

    private void Decode(Decoder decoder, byte[] bytes)
    {
        var chars = new char[decoder.GetCharCount(bytes, false)];
        decoder.GetChars(bytes, chars, false);
        if (0 < chars.Length) Append(usbText, new string(chars));
    }

    private void Append(StringBuilder text, string received)
    {
        foreach (char character in received)
        {
            if ('\r' != character) text.Append(character);
        }
        if (ConsoleLimit < text.Length) text.Remove(0, text.Length - ConsoleLimit);
        consoleDirty = true;
    }

    /// <summary>Runs the board, or pauses it if it runs.</summary>
    public void ToggleRun()
    {
        if (Running)
        {
            Stop();
            return;
        }
        if (CreateBoard() is not { } board) return;
        var chip = board.Chip;
        Gdb.Serve(chip, () => new XtensaGdbStub(chip, XtensaGdbRegisters.Esp32S3));
        wall.Restart();
        lastWall = measuredSince = 0;
        simulatedSince = Seconds;
        owedSeconds = 0;
        timer.Start();
        runButton.Content = "Pause";
        resetButton.IsEnabled = b1Button.IsEnabled = true;
        Status("Running.");
    }

    /// <summary>Pauses the board, which Run continues.</summary>
    public void Stop()
    {
        timer.Stop();
        runButton.Content = "Run";
        resetButton.IsEnabled = b1Button.IsEnabled = false;
        if (null != Board) Status($"Paused at {Seconds:0.0} s of emulated time.");
    }

    /// <summary>Sends text to the board's USB port, as typing it into the send box and pressing Enter does without the
    /// carriage return: to the sketch's USB serial device, and to the USB Serial/JTAG port, whichever it reads.</summary>
    public void Type(string text)
    {
        if (CreateBoard() is not { } board) return;
        computer?.Type(text);
        board.Chip.Bus.Peripherals.UsbSerialJtag.HostInput(Encoding.UTF8.GetBytes(text));
        board.Chip.Bus.InterruptsDirty = true;
    }

    private void SendLine()
    {
        Type((sendBox.Text ?? "") + "\r");
        sendBox.Text = "";
    }

    /// <summary>Runs the board for a turn of the window's loop; returns whether it is behind real time.</summary>
    private bool Tick()
    {
        if (Board is not { } board) return false;
        Gdb.Poll();
        double now = wall.Elapsed.TotalMilliseconds;
        owedSeconds = Math.Min(owedSeconds + (now - lastWall) / 1000, RunLoop.LongestCatchUpMilliseconds / 1000);
        lastWall = now;
        var budget = Stopwatch.StartNew();
        while (SliceSeconds <= owedSeconds && RunLoop.BudgetMilliseconds > budget.Elapsed.TotalMilliseconds)
        {
            board.RunSeconds(SliceSeconds);
            owedSeconds -= SliceSeconds;
            Gdb.Poll();
        }
        if (1000 <= now - measuredSince)
        {
            double speed = (Seconds - simulatedSince) * 1000 / (now - measuredSince);
            measuredSince = now;
            simulatedSince = Seconds;
            string state = board.Chip.Execution.Halted ? "Core halted by the debugger; " : "";
            statusText.Text = $"{state}{Seconds:0.0} s emulated, {100 * speed:0}% of real time{Gdb.Text}";
        }
        return SliceSeconds <= owedSeconds;
    }

    /// <summary>Runs <paramref name="seconds"/> of emulated time at once and redraws, as tests do.</summary>
    public void Advance(double seconds)
    {
        if (CreateBoard() is not { } board) return;
        board.RunSeconds(seconds);
        Draw();
    }

    private static IBrush LedBrush(double red, double green, double blue) => new SolidColorBrush(Color.FromRgb(
        (byte)(0x30 + 0xCF * Math.Clamp(red, 0, 1)), (byte)(0x30 + 0xCF * Math.Clamp(green, 0, 1)),
        (byte)(0x30 + 0xCF * Math.Clamp(blue, 0, 1))));

    private void Draw()
    {
        if (consoleDirty)
        {
            consoleDirty = false;
            usbBox.Text = usbText.ToString();
            usbBox.CaretIndex = usbBox.Text.Length;
            uartBox.Text = uartText.ToString();
            uartBox.CaretIndex = uartBox.Text.Length;
        }
        if (Board is not { } board)
        {
            builtinLed.Fill = rgbLed.Fill = LowBrush;
            foreach (var (_, dot, state) in pinViews)
            {
                dot.Fill = LowBrush;
                state.Text = "";
            }
            return;
        }
        // LED_BUILTIN is amber.
        double builtin = board.BuiltinLed;
        builtinLed.Fill = LedBrush(builtin, 0.75 * builtin, 0);
        var (red, green, blue) = board.RgbLed;
        rgbLed.Fill = LedBrush(red, green, blue);
        foreach (var (pin, dot, state) in pinViews)
        {
            bool? output = board.OutputLevel(pin.Gpio);
            bool level = output ?? board.Chip.Bus.Peripherals.Gpio.Level(pin.Gpio);
            dot.Fill = level ? HighBrush : LowBrush;
            state.Text = null != output ? $"out {(level ? 1 : 0)}" : $"in {(level ? 1 : 0)}";
        }
    }

    private void Status(string text) => statusText.Text = text;
}
