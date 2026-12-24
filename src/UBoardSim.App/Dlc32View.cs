// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Components.Storage;
using UBoardSim.Core.Debugging;

namespace UBoardSim.App;

/// <summary>
/// The workspace of a Makerbase MKS DLC32 V2.1 (see <see cref="MksDlc32"/>) running a program compiled for its ESP32,
/// such as FluidNC (its release's <c>firmware.bin</c>, with the bootloader, partition table, and file system image
/// beside it) or a student's own Arduino, PlatformIO, or ESP-IDF build: the shift register's outputs, the three
/// stepper drivers' positions in steps, the limit switches and the probe (click to press them), the laser output,
/// the serial console on the board's USB port, the microSD card's files (kept between sessions), a file upload to FluidNC (its $Xmodem/Receive command, as fluidterm
/// sends files), a plot of the X and Y drivers' path with the laser's power, and a logic analyzer on the board's
/// signals. The board runs at up to real time
/// on the user-interface thread.
/// </summary>
public sealed class Dlc32View : UserControl
{
    private const double SliceSeconds = 0.002;
    private const int SerialLimit = 200_000;
    private const int PathLimit = 200_000;
    private const double PathSpacing = 0.1;
    private const int FlashSize = 4 << 20;

    /// <summary>The microSD card's size: 256 MB, formatted FAT32 as cards are.</summary>
    public const int CardSize = 256 << 20;

    private readonly FirmwareStore store;
    private readonly DriveStore cardStore;
    private readonly DriveStore flashStore;
    private readonly byte[] flash;
    private readonly MachineAxis[] machine = MksDlc32.DefaultMachine();
    private readonly CheckBox machineAttached = new() { Content = "Machine connected", IsChecked = true };
    private readonly TextBlock[] carriageTexts = new TextBlock[3];
    private readonly Button eraseFlashButton = new() { Content = "Erase flash" };
    private byte[] cardImage;
    private readonly CheckBox cardInserted = new() { Content = "Card in the socket", IsChecked = true };
    private readonly ListBox cardList = new();
    private readonly TextBlock cardText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly RunLoop timer;
    private readonly Stopwatch wall = new();
    private double owedSeconds, lastWall, measuredSince, simulatedSince;
    private byte[]? rom;
    private MksDlc32? board;
    private FlashPlan? program;
    private string? programPath;

    // The program's symbol table, which joins this computer to the board's Wi-Fi access point; and the ports it
    // forwards there.
    private FirmwareSymbols? symbols;
    private Esp32.Network.PortForwarder? forwarder;

    /// <summary>The board ports this computer can reach through the board's access point: FluidNC's web server, which
    /// also takes its WebSocket (80), and its telnet server (23).</summary>
    public static readonly ushort[] ForwardedPorts = [80, 23];

    /// <summary>The file in the flash store's folder that names the symbol table of the program in flash.</summary>
    public const string SymbolsFile = "symbols-path.txt";

    private readonly Button webButton = new() { Content = "Open WebUI", IsVisible = false };

    /// <summary>The address in this computer's browser of the board's web server, once the computer has joined the
    /// board's access point; null before.</summary>
    public string? WebAddress { get; private set; }

    private readonly Button runButton = new() { Content = "Run", IsEnabled = false };
    private readonly Button resetButton = new() { Content = "Reset", IsEnabled = false };
    private readonly Button loadButton = new() { Content = "Load program..." };
    private readonly Button reloadButton = new() { Content = "Reload", IsEnabled = false };
    private readonly Button uploadButton = new() { Content = "Upload file...", IsEnabled = false };
    private readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray };
    private readonly Border firmwarePanel = new();
    private readonly TextBlock firmwareText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button downloadButton = new() { Content = "Download" };
    private readonly TabControl tabs = new() { Padding = new Thickness(4) };
    private readonly TextBox serialBox = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12,
    };
    private readonly TextBox sendBox = new() { PlaceholderText = "G-code or a $ command (Enter sends it with a return)" };
    private readonly StringBuilder serialText = new();
    private readonly StringBuilder serialPending = new();

    private readonly Ellipse[] outputLeds = new Ellipse[8];
    private readonly TextBlock[] positionTexts = new TextBlock[3];
    private readonly TextBlock[] directionTexts = new TextBlock[3];
    private readonly ToggleButton[] limitButtons = new ToggleButton[3];
    private readonly ToggleButton probeButton = new() { Content = "Probe (GPIO22)" };
    private readonly TextBlock enableText = new();
    private readonly TextBlock laserText = new();
    private readonly Ellipse laserLed = new() { Width = 16, Height = 16, Stroke = Brushes.Gray, StrokeThickness = 1 };
    private readonly Ellipse beeperLed = new() { Width = 12, Height = 12, Stroke = Brushes.Gray, StrokeThickness = 1 };
    private readonly PathPlot plot = new();

    private static readonly IBrush InputBackground = new SolidColorBrush(Color.FromRgb(0x3A, 0x44, 0x4F));
    private static readonly string[] OutputNames = ["Enable", "X step", "X dir", "Z step", "Z dir", "Y step", "Y dir", "Beeper"];

    private MksDlc32? probedBoard;
    private UBoardSim.Components.Instruments.ILogicProbe? boardProbe;

    /// <summary>The logic analyzer on the board's signals (see <see cref="MksDlc32.CreateLogicProbe"/>).</summary>
    public LogicAnalyzerView Analyzer { get; }

    /// <summary>Shows the logic analyzer's tab.</summary>
    public void ShowAnalyzer() => tabs.SelectedIndex = tabs.ItemCount - 1;

    /// <summary>Raised with a sentence for the window's status bar.</summary>
    public event Action<string>? StatusChanged;

    public MksDlc32? Board => board;

    /// <summary>The program the board runs; null before one is loaded.</summary>
    public FlashPlan? Program => program;

    /// <summary>What the serial console shows.</summary>
    public string SerialOutput
    {
        get
        {
            FlushSerial();
            return serialText.ToString();
        }
    }

    /// <summary>The path's points: the X and Y carriages in millimeters from their switches and the laser's duty,
    /// oldest first.</summary>
    public IReadOnlyList<(double X, double Y, double Laser)> PathPoints => plot.Points;

    public bool Running => timer.IsEnabled;

    /// <summary>Simulated time over real time, measured over about the last second.</summary>
    public double Speed { get; private set; } = 1;

    /// <summary>The files on the microSD card, with their sizes in bytes.</summary>
    public IReadOnlyList<(string Path, int Size)> CardFiles =>
        Card().ListAll().Where(f => !f.Entry.IsDirectory).Select(f => (f.Path, f.Entry.Size)).ToArray();

    /// <summary>The microSD card's disk image.</summary>
    public byte[] CardImage => cardImage;

    /// <summary>The flash as kept between sessions (the running board's flash is copied here when it stops).</summary>
    public byte[] FlashImage => flash;

    /// <summary>Whether the flash holds a bootloader, so the board can start.</summary>
    public bool HasProgram => AppImage.Magic == flash[Esp32.Classic.Esp32.BootloaderOffset];

    /// <summary>The machine the drivers move, kept across boards and resets.</summary>
    public IReadOnlyList<MachineAxis> Machine => machine;

    /// <param name="store">Where the ESP32 ROM is kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    /// <param name="cards">Where the microSD card is kept between sessions; null for <see cref="DriveStore.Dlc32Card"/>.
    /// </param>
    /// <param name="flashes">Where the flash is kept between sessions; null for <see cref="DriveStore.Dlc32Flash"/>.
    /// </param>
    public Dlc32View(FirmwareStore? store = null, DriveStore? cards = null, DriveStore? flashes = null)
    {
        this.store = store ?? new FirmwareStore();
        cardStore = cards ?? DriveStore.Dlc32Card();
        cardImage = LoadCard();
        flashStore = flashes ?? DriveStore.Dlc32Flash();
        flash = flashStore.Load() is { Length: FlashSize } saved ? saved : Erased();
        timer = new RunLoop(Tick, Show);

        runButton.Click += (_, _) => ToggleRun();
        resetButton.Click += (_, _) => board?.Reset();
        ToolTip.SetTip(resetButton, "Press the board's reset button");
        downloadButton.Click += async (_, _) => await DownloadRom();
        loadButton.Click += async (_, _) => await PickProgram();
        ToolTip.SetTip(loadButton, "Run a program compiled for the ESP32: FluidNC's firmware.bin (with bootloader.bin, partitions.bin, and littlefs.bin beside it), Arduino's .ino.merged.bin, .ino.bin, or .ino.elf, PlatformIO's firmware.bin or firmware.elf, or ESP-IDF's application .bin or flasher_args.json");
        reloadButton.Click += (_, _) => ReloadProgram();
        ToolTip.SetTip(reloadButton, "Load the program's files again, as after compiling it again, and restart the board");
        uploadButton.Click += async (_, _) => await PickUpload();
        eraseFlashButton.Click += (_, _) => EraseFlash();
        ToolTip.SetTip(eraseFlashButton, "Erase the whole flash, as esptool's erase_flash does: the program, FluidNC's settings, and its files");
        ToolTip.SetTip(uploadButton, "Send a file, such as config.yaml, to FluidNC's file system with $Xmodem/Receive");

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 4) };
        foreach (var control in new Control[] { runButton, resetButton, loadButton, reloadButton, uploadButton, eraseFlashButton, webButton, statusText })
            toolbar.Children.Add(control);
        webButton.Click += async (_, _) =>
        {
            if (null != WebAddress && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri(WebAddress));
        };
        ToolTip.SetTip(webButton, "Open the board's web page (FluidNC's WebUI) in this computer's browser, through the board's Wi-Fi");
        DetachedFromVisualTree += (_, _) => DropForwarder();

        firmwarePanel.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xD6));
        firmwarePanel.Padding = new Thickness(8);
        firmwarePanel.Child = new DockPanel
        {
            Children = { new StackPanel { [DockPanel.DockProperty] = Dock.Right, Children = { downloadButton } }, firmwareText },
        };

        tabs.Items.Add(new TabItem { Header = "Serial", Content = BuildSerial() });
        tabs.Items.Add(new TabItem { Header = "Path", Content = BuildPath() });
        tabs.Items.Add(new TabItem { Header = "SD card", Content = BuildCard() });
        tabs.Items.Add(new TabItem { Header = "Machine", Content = new ScrollViewer { Content = BuildMachine() } });
        Analyzer = new LogicAnalyzerView(() =>
        {
            if (!ReferenceEquals(probedBoard, board))
            {
                probedBoard = board;
                boardProbe = board?.CreateLogicProbe();
            }
            return boardProbe;
        });
        tabs.Items.Add(new TabItem { Header = "Logic analyzer", Content = Analyzer });

        var boardPanel = new ScrollViewer { Content = BuildBoardPanel() };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,4,*") };
        Grid.SetColumn(boardPanel, 0);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.WhiteSmoke };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(tabs, 2);
        body.Children.Add(boardPanel);
        body.Children.Add(splitter);
        body.Children.Add(tabs);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(firmwarePanel, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(firmwarePanel);
        root.Children.Add(body);
        Content = root;

        ListCard();
        symbols = RememberedSymbols();
        rom = this.store.TryLoad(FirmwareStore.Esp32Rom);
        UpdateFirmwarePanel();
        Status(HasProgram ? "The flash holds the program from last time. Press Run, or load another program."
            : "Load a program compiled for the ESP32, such as FluidNC's firmware.bin.");
        DrawBoard();
    }

    private Control BuildBoardPanel()
    {
        var light = Brushes.Gainsboro;
        TextBlock Text(string text, double width = double.NaN) => new()
        {
            Text = text, Foreground = light, FontSize = 12, Width = width, VerticalAlignment = VerticalAlignment.Center,
        };
        TextBlock Heading(string text) => new()
        {
            Text = text, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 4),
        };

        var outputs = new StackPanel { Spacing = 3 };
        for (int bit = 0; 8 > bit; ++bit)
        {
            outputLeds[bit] = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.Gray, StrokeThickness = 1 };
            outputs.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { outputLeds[bit], Text($"I2SO.{bit}", 52), Text(OutputNames[bit]) },
            });
        }

        var drivers = new StackPanel { Spacing = 3 };
        for (int axis = 0; 3 > axis; ++axis)
        {
            positionTexts[axis] = Text("0", 90);
            directionTexts[axis] = Text("", 70);
            drivers.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Text(MksDlc32.AxisNames[axis], 20), positionTexts[axis], directionTexts[axis] },
            });
        }
        enableText.Foreground = light;
        enableText.FontSize = 12;
        drivers.Children.Add(enableText);

        var inputs = new WrapPanel();
        for (int axis = 0; 3 > axis; ++axis)
        {
            int which = axis;
            limitButtons[axis] = new ToggleButton
            {
                Content = $"{MksDlc32.AxisNames[axis]} limit (GPIO{MksDlc32.LimitPins[axis]})", Margin = new Thickness(0, 0, 4, 4),
                Foreground = Brushes.White, Background = InputBackground,
            };
            limitButtons[axis].IsCheckedChanged += (_, _) => board?.SetLimit(which, true == limitButtons[which].IsChecked);
            ToolTip.SetTip(limitButtons[axis], "Pressed: the switch connects the input to ground");
            inputs.Children.Add(limitButtons[axis]);
        }
        probeButton.Margin = new Thickness(0, 0, 4, 4);
        probeButton.Foreground = Brushes.White;
        probeButton.Background = InputBackground;
        probeButton.IsCheckedChanged += (_, _) =>
        {
            if (null != board) board.Probe = true == probeButton.IsChecked;
        };
        ToolTip.SetTip(probeButton, "Pressed: the probe touches its plate, connecting GPIO22 to ground");
        inputs.Children.Add(probeButton);

        laserText.Foreground = light;
        laserText.FontSize = 12;
        var laser = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { laserLed, laserText } };
        var beeper = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { beeperLed, Text("Beeper (I2SO.7)") } };

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x24, 0x2B)), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16), Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Top, Width = 300,
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "MKS DLC32 V2.1", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold },
                    Heading("Shift register (74HC595)"), outputs,
                    Heading("Stepper drivers (A4988), steps"), drivers,
                    Heading("Inputs"), inputs,
                    Heading("Laser (GPIO32)"), laser, beeper,
                },
            },
        };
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
        var status = new Button { Content = "?" };
        status.Click += (_, _) => board?.Type("?");
        ToolTip.SetTip(status, "Ask for the machine's status report");
        var hold = new Button { Content = "!" };
        hold.Click += (_, _) => board?.Type("!");
        ToolTip.SetTip(hold, "Feed hold");
        var resume = new Button { Content = "~" };
        resume.Click += (_, _) => board?.Type("~");
        ToolTip.SetTip(resume, "Cycle start: resume after a feed hold");
        var softReset = new Button { Content = "Ctrl-X" };
        softReset.Click += (_, _) => board?.Type("\x18");
        ToolTip.SetTip(softReset, "Soft reset: stop motion and clear the planner");
        var clear = new Button { Content = "Clear" };
        clear.Click += (_, _) =>
        {
            serialText.Clear();
            serialPending.Clear();
            serialBox.Text = "";
        };
        var bar = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var button in new[] { clear, softReset, resume, hold, status, send })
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

    private Control BuildPath()
    {
        var clear = new Button { Content = "Clear path" };
        clear.Click += (_, _) => plot.Clear();
        var note = new TextBlock
        {
            Text = "The X and Y carriages, in millimeters from their limit switches (see the Machine tab). Red: the laser is on, darker for more power. Gray: travel with the laser off.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(clear, Dock.Left);
        bar.Children.Add(clear);
        bar.Children.Add(note);
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = plot });
        return panel;
    }

    private Control BuildMachine()
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(8) };
        machineAttached.IsCheckedChanged += (_, _) =>
        {
            if (null != board) board.MachineAttached = true == machineAttached.IsChecked;
        };
        ToolTip.SetTip(machineAttached, "Connected: the carriages move with the drivers' steps and close the limit switches when they reach them. Not connected: only the limit buttons press the switches.");
        panel.Children.Add(machineAttached);
        panel.Children.Add(new TextBlock
        {
            Text = "Each axis is a carriage on a rail with its limit switch at one end. A step moves the carriage toward the switch or away from it, as the DIR level and the motor's wiring say; the switch closes when the carriage reaches it, and steps against the hard stops (1 mm past the switch, and the travel from it) are lost. The settings match FluidNC's MKS_DLC32_v21_laser.yaml.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray,
        });
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("40,130,130,220,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
        };
        void Cell(Control control, int row, int column)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            control.Margin = new Thickness(0, 2, 8, 2);
            control.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(control);
        }
        string[] headings = ["Axis", "Steps per mm", "Travel (mm)", "Motor wiring", "Carriage"];
        for (int column = 0; headings.Length > column; ++column)
            Cell(new TextBlock { Text = headings[column], FontWeight = FontWeight.SemiBold }, 0, column);
        for (int axis = 0; 3 > axis; ++axis)
        {
            var settings = machine[axis];
            int row = axis + 1;
            Cell(new TextBlock { Text = MksDlc32.AxisNames[axis] }, row, 0);
            var steps = new NumericUpDown { Minimum = 1, Maximum = 10000, Increment = 1, Value = (decimal)settings.StepsPerMm, FormatString = "0.###" };
            steps.ValueChanged += (_, e) =>
            {
                if (e.NewValue is decimal value) settings.StepsPerMm = (double)value;
            };
            Cell(steps, row, 1);
            var travel = new NumericUpDown { Minimum = 1, Maximum = 5000, Increment = 10, Value = (decimal)settings.TravelMm, FormatString = "0.#" };
            travel.ValueChanged += (_, e) =>
            {
                if (e.NewValue is decimal value) settings.TravelMm = (double)value;
            };
            Cell(travel, row, 2);
            var toward = new CheckBox { Content = "DIR high moves toward the switch", IsChecked = settings.DirectionHighTowardSwitch };
            toward.IsCheckedChanged += (_, _) => settings.DirectionHighTowardSwitch = true == toward.IsChecked;
            Cell(toward, row, 3);
            carriageTexts[axis] = new TextBlock();
            Cell(carriageTexts[axis], row, 4);
        }
        panel.Children.Add(grid);
        var center = new Button { Content = "Move the carriages to the middle" };
        center.Click += (_, _) =>
        {
            foreach (var axis in machine) axis.PlaceAt(axis.TravelMm / 2);
            if (null != board) board.Machine = machine;
            DrawBoard();
        };
        ToolTip.SetTip(center, "Push the carriages by hand to the middle of their travel, as with the motors off");
        panel.Children.Add(center);
        return panel;
    }

    private static byte[] Erased()
    {
        var image = new byte[FlashSize];
        Array.Fill(image, (byte)0xFF);
        return image;
    }

    /// <summary>Copies the running board's flash into the kept flash and saves it.</summary>
    private void SaveFlash()
    {
        board?.Flash.CopyTo(flash, 0);
        if (!flashStore.Save(flash)) Status($"The flash could not be saved in {flashStore.Folder}.");
    }

    /// <summary>Erases the whole flash, as esptool's erase_flash does. The board starts over, paused.</summary>
    public void EraseFlash()
    {
        Stop();
        board = null;
        Array.Fill(flash, (byte)0xFF);
        SaveFlash();
        program = null;
        RememberSymbols(null);
        UpdateFirmwarePanel();
        Status("Erased the flash. Load a program.");
        DrawBoard();
    }

    /// <summary>The saved card, or a new formatted one.</summary>
    private byte[] LoadCard()
    {
        if (cardStore.Load() is { Length: CardSize } saved && new FatVolume(saved, 0, saved.Length).IsFormatted) return saved;
        return NewCard();
    }

    private static byte[] NewCard()
    {
        var image = new byte[CardSize];
        new FatVolume(image, 0, image.Length).FormatFat32("DLC32");
        return image;
    }

    private FatVolume Card() => new(cardImage, 0, cardImage.Length);

    private Control BuildCard()
    {
        cardInserted.IsCheckedChanged += (_, _) => PlaceCard();
        ToolTip.SetTip(cardInserted, "Clear to take the card out of the socket, as before carrying it to a computer");
        var add = new Button { Content = "Add files..." };
        add.Click += async (_, _) => await PickCardFiles();
        var save = new Button { Content = "Save to computer..." };
        save.Click += async (_, _) => await SaveCardFile();
        var delete = new Button { Content = "Delete" };
        delete.Click += (_, _) =>
        {
            if (cardList.SelectedItem is string path && DeleteCardFile(path)) cardText.Text = $"Deleted {path}. " + cardText.Text;
        };
        var erase = new Button { Content = "Erase card" };
        erase.Click += (_, _) => EraseCard();
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 4),
            Children = { cardInserted, add, save, delete, erase },
        };
        var note = new TextBlock
        {
            Text = "FluidNC finds these files in /sd ($SD/List, $SD/Run=file.gcode). Change the files while FluidNC is not reading the card. The card is kept for the next session.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4),
        };
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(note, Dock.Top);
        DockPanel.SetDock(cardText, Dock.Bottom);
        panel.Children.Add(bar);
        panel.Children.Add(note);
        panel.Children.Add(cardText);
        panel.Children.Add(cardList);
        return panel;
    }

    /// <summary>Puts the card in the board's socket or takes it out, as the check box says.</summary>
    private void PlaceCard()
    {
        if (null == board) return;
        if (true == cardInserted.IsChecked) board.InsertCard(cardImage);
        else board.RemoveCard();
    }

    private void ListCard()
    {
        var files = CardFiles;
        cardList.ItemsSource = files.Select(f => f.Path).ToArray();
        cardText.Text = $"{files.Count} {(1 == files.Count ? "file" : "files")}, {Card().FreeBytes / 1024.0 / 1024:0.00} MB free of {CardSize >> 20} MB.";
    }

    /// <summary>Writes a file onto the card. Returns whether it fit; if not, the card is unchanged.</summary>
    public bool AddCardFile(string path, byte[] data)
    {
        try
        {
            Card().WriteAllBytes(path, data);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException)
        {
            Status($"{path} could not be written to the card: {exception.Message}");
            return false;
        }
        ListCard();
        SaveCard();
        return true;
    }

    public bool DeleteCardFile(string path)
    {
        bool deleted = Card().Delete(path);
        ListCard();
        SaveCard();
        return deleted;
    }

    /// <summary>Replaces the card's contents with an empty FAT32 file system.</summary>
    public void EraseCard()
    {
        cardImage = NewCard();
        PlaceCard();
        ListCard();
        SaveCard();
    }

    private void SaveCard()
    {
        if (!cardStore.Save(cardImage)) Status($"The SD card could not be saved in {cardStore.Folder}.");
    }

    private async Task PickCardFiles()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Add files to the SD card", AllowMultiple = true });
        foreach (var file in picked)
        {
            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            if (!AddCardFile(file.Name, memory.ToArray())) return;
        }
    }

    private async Task SaveCardFile()
    {
        if (cardList.SelectedItem is not string path) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save a file from the SD card", SuggestedFileName = System.IO.Path.GetFileName(path),
        });
        if (null == target) return;
        await using var stream = await target.OpenWriteAsync();
        await stream.WriteAsync(Card().ReadAllBytes(path));
    }

    private void UpdateFirmwarePanel()
    {
        firmwarePanel.IsVisible = null == rom;
        runButton.IsEnabled = null != rom && HasProgram;
        if (null == rom)
            firmwareText.Text = $"To run, uBoardSim needs {FirmwareStore.Esp32Rom.Description}, which it downloads once from {FirmwareStore.Esp32Rom.Source.Host} and keeps in {store.Folder}.";
    }

    private async Task DownloadRom()
    {
        downloadButton.IsEnabled = false;
        try
        {
            using var client = new HttpClient();
            firmwareText.Text = $"Downloading {FirmwareStore.Esp32Rom.Description}...";
            rom = await store.GetAsync(FirmwareStore.Esp32Rom, client);
            UpdateFirmwarePanel();
            Status(HasProgram ? "The ROM is ready. Press Run." : "The ROM is ready. Load a program.");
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

    /// <summary>
    /// Writes a program compiled for the ESP32 into the flash, as a flashing tool does: the file a build made (see
    /// <see cref="FlashLoader"/>), with the files beside it, each over the 4 KB flash sectors it covers; the rest of
    /// the flash keeps what it held, such as FluidNC's settings. A file system image beside the program (FluidNC's
    /// littlefs.bin) is written only into an erased partition, so that loading FluidNC again keeps its config.yaml;
    /// Erase flash starts over. The board starts over, paused. Returns whether the file can run; if not, the status
    /// says why.
    /// </summary>
    public bool LoadProgram(string path)
    {
        FlashPlan plan;
        try
        {
            plan = FlashLoader.FromFile(path, EspChip.Esp32, FlashSize);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            Status($"{System.IO.Path.GetFileName(path)} cannot run: {exception.Message}");
            return false;
        }
        Stop();
        board = null;
        var kept = new List<string>();
        foreach (var part in plan.Parts)
        {
            if (part.FileSystem && 0 <= flash.AsSpan((int)part.Offset, part.Data.Length).IndexOfAnyExcept((byte)0xFF))
            {
                kept.Add(part.Source);
                continue;
            }
            int start = (int)(part.Offset & ~0xFFFu), end = Math.Min(FlashSize, (int)((part.Offset + part.Data.Length + 0xFFF) & ~0xFFFu));
            flash.AsSpan(start, end - start).Fill(0xFF);
            part.Data.CopyTo(flash, (int)part.Offset);
        }
        SaveFlash();
        program = plan;
        programPath = path;
        RememberSymbols(path);
        serialText.Clear();
        serialPending.Clear();
        serialBox.Text = "";
        plot.Clear();
        reloadButton.IsEnabled = true;
        UpdateFirmwarePanel();
        string keptNote = 0 == kept.Count ? "" : $" The file system already in flash was kept, so {string.Join(" and ", kept)} was not written.";
        Status((null == rom ? $"Loaded {plan.Description}. Download the ROM to run it." : $"Loaded {plan.Description}. Press Run.") + keptNote);
        DrawBoard();
        return true;
    }

    /// <summary>Loads the program's file again (after it is compiled again) and runs it.</summary>
    public void ReloadProgram()
    {
        if (null != programPath && LoadProgram(programPath)) ToggleRun();
    }

    private async Task PickProgram()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load a program compiled for the ESP32",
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

    /// <summary>Sends a file to FluidNC's file system under its own name, as fluidterm's upload does. Returns whether
    /// the upload started; <see cref="MksDlc32.Uploading"/> says when it is over, and the console shows FluidNC's
    /// answer.</summary>
    public bool Upload(string name, byte[] data)
    {
        if (null == board || board.Uploading) return false;
        board.Upload(name, data, done => Dispatcher.UIThread.Post(() => Status(done
            ? $"Sent {name}. FluidNC reads a new config.yaml when it restarts ($Bye or Reset)."
            : $"FluidNC cancelled the upload of {name}.")));
        Status($"Sending {name}...");
        return true;
    }

    private async Task PickUpload()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Send a file to FluidNC" });
        if (0 == picked.Count) return;
        await using var stream = await picked[0].OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        if (!Upload(picked[0].Name, memory.ToArray())) Status("Run the board first, and wait for an upload in progress to finish.");
    }

    private void ToggleRun()
    {
        if (Running)
        {
            Stop();
            return;
        }
        if (CreateBoard() is not { } created) return;
        wall.Restart();
        lastWall = measuredSince = 0;
        simulatedSince = created.Seconds;
        owedSeconds = 0;
        timer.Start();
        runButton.Content = "Stop";
        resetButton.IsEnabled = uploadButton.IsEnabled = true;
        Status("Running.");
    }

    private MksDlc32? CreateBoard()
    {
        if (null != board) return board;
        if (null == rom || !HasProgram) return null;
        board = new MksDlc32(rom, flash) { Machine = machine, MachineAttached = true == machineAttached.IsChecked };
        JoinWifi(board);
        board.SerialReceived += text => serialPending.Append(text);
        board.Stepped += _ => plot.Step(machine[0].CarriageMm, machine[1].CarriageMm, board.Laser.Duty);
        for (int axis = 0; 3 > axis; ++axis) board.SetLimit(axis, true == limitButtons[axis].IsChecked);
        board.Probe = true == probeButton.IsChecked;
        PlaceCard();
        return board;
    }

    /// <summary>Pauses the board, which Run continues, and saves the flash and the SD card for the next session.
    /// </summary>
    public void Stop()
    {
        timer.Stop();
        SaveCard();
        if (null != board) SaveFlash();
        runButton.Content = "Run";
        resetButton.IsEnabled = uploadButton.IsEnabled = false;
        if (null != board) Status($"Paused at {board.Seconds:0.0} s of emulated time.");
    }

    /// <summary>The GDB server for the board's ESP32, while it runs.</summary>
    public WindowGdbServer Gdb { get; } = new();

    /// <summary>Runs the board for a turn of the window's loop; returns whether it is behind real time.</summary>
    private bool Tick()
    {
        if (null == board) return false;
        var chip = board.Chip;
        Gdb.Serve(chip, () => new XtensaGdbStub(chip, XtensaGdbRegisters.Esp32));
        Gdb.Poll();
        double now = wall.Elapsed.TotalMilliseconds;
        owedSeconds = Math.Min(owedSeconds + (now - lastWall) / 1000, RunLoop.LongestCatchUpMilliseconds / 1000);
        lastWall = now;
        var budget = Stopwatch.StartNew();
        while (SliceSeconds <= owedSeconds && RunLoop.BudgetMilliseconds > budget.Elapsed.TotalMilliseconds)
        {
            board.Run(SliceSeconds);
            owedSeconds -= SliceSeconds;
            Gdb.Poll();
        }
        if (1000 <= now - measuredSince)
        {
            Speed = (board.Seconds - simulatedSince) * 1000 / (now - measuredSince);
            measuredSince = now;
            simulatedSince = board.Seconds;
            string state = chip.Execution.Halted ? "Cores halted by the debugger; " : "";
            statusText.Text = $"{state}{board.Seconds:0.0} s emulated, {100 * Speed:0}% of real time{Gdb.Text}";
        }
        return SliceSeconds <= owedSeconds;
    }

    private void Show()
    {
        FlushSerial();
        DrawBoard();
    }

    /// <summary>Runs <paramref name="seconds"/> of emulated time at once and redraws, as tests do.</summary>
    public void Advance(double seconds)
    {
        if (CreateBoard() is not { } created) return;
        for (double done = 0; seconds > done + 1e-9; done += SliceSeconds) created.Run(SliceSeconds);
        FlushSerial();
        DrawBoard();
    }

    /// <summary>Types text at the serial console.</summary>
    public void Type(string text) => board?.Type(text);

    private void SendLine()
    {
        if (null == board) return;
        board.Type((sendBox.Text ?? "") + "\n");
        sendBox.Text = "";
    }

    private void FlushSerial()
    {
        if (0 == serialPending.Length) return;
        serialText.Append(serialPending);
        serialPending.Clear();
        if (SerialLimit < serialText.Length) serialText.Remove(0, serialText.Length - SerialLimit);
        serialBox.Text = serialText.ToString();
        serialBox.CaretIndex = serialBox.Text.Length;
    }

    private void DrawBoard()
    {
        byte outputs = board?.Outputs ?? 0;
        for (int bit = 0; 8 > bit; ++bit)
            outputLeds[bit].Fill = 0 != (outputs & (1 << bit)) ? Brushes.LimeGreen : Brushes.DimGray;
        for (int axis = 0; 3 > axis; ++axis)
        {
            positionTexts[axis].Text = (board?.Position[axis] ?? 0).ToString("N0");
            directionTexts[axis].Text = null == board ? "" : board.DirectionHigh(axis) ? "DIR high" : "DIR low";
        }
        enableText.Text = null == board ? "" : board.DriversEnabled ? "Drivers enabled (I2SO.0 low)" : "Drivers disabled (I2SO.0 high)";
        var (hz, duty) = board?.Laser ?? (0, 0);
        laserText.Text = 0 == hz ? (0 < duty ? "On (no PWM)" : "Off") : $"{100 * duty:0.0}% at {hz:0} Hz";
        laserLed.Fill = 0 < duty ? new SolidColorBrush(Color.FromRgb((byte)(120 + 135 * duty), 30, 30)) : Brushes.DimGray;
        beeperLed.Fill = true == board?.BeeperOn ? Brushes.Gold : Brushes.DimGray;
        for (int axis = 0; 3 > axis; ++axis)
        {
            var carriage = machine[axis];
            string switchText = carriage.SwitchClosed ? ", switch closed" : "";
            string lost = 0 < carriage.LostSteps ? $", {carriage.LostSteps:N0} steps lost" : "";
            if (null != carriageTexts[axis]) carriageTexts[axis].Text = $"{carriage.CarriageMm:0.00} mm from the switch{switchText}{lost}";
        }
        plot.InvalidateVisual();
    }

    private void Status(string text)
    {
        statusText.Text = text;
        StatusChanged?.Invoke(text);
    }

    /// <summary>The X and Y path: a point every 0.1 mm and wherever the laser's power changes, scaled to fit, with the
    /// distance across the plot labeled.</summary>
    private sealed class PathPlot : Control
    {
        private readonly List<(double X, double Y, double Laser)> points = [];
        private (double X, double Y, double Laser) current;
        private double lastX, lastY;
        private double lastLaser;

        /// <summary>The recorded points and the carriages' current position.</summary>
        public IReadOnlyList<(double X, double Y, double Laser)> Points =>
            0 == points.Count || points[^1] == current ? points : [.. points, current];

        public void Clear()
        {
            points.Clear();
            InvalidateVisual();
        }

        public void Step(double x, double y, double laser)
        {
            current = (x, y, laser);
            if (0 < points.Count && laser == lastLaser && PathSpacing > Math.Abs(x - lastX) + Math.Abs(y - lastY)) return;
            if (PathLimit <= points.Count) points.RemoveRange(0, PathLimit / 10);
            // Where the power changes, the segment so far keeps the old power.
            if (0 < points.Count && laser != lastLaser) points.Add((x, y, lastLaser));
            points.Add((x, y, laser));
            (lastX, lastY, lastLaser) = (x, y, laser);
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
            var points = Points;
            if (2 > points.Count) return;
            double minX = points.Min(p => p.X), maxX = points.Max(p => p.X);
            double minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
            double span = Math.Max(0.1, Math.Max(maxX - minX, maxY - minY));
            double margin = 12, size = Math.Min(Bounds.Width, Bounds.Height) - 2 * margin;
            if (0 >= size) return;
            double scale = size / span;
            Point Map((double X, double Y, double Laser) p) =>
                new(margin + (p.X - minX) * scale, margin + size - (p.Y - minY) * scale);
            var travel = new Pen(Brushes.Silver, 1);
            for (int i = 1; points.Count > i; ++i)
            {
                double laser = points[i].Laser;
                var pen = 0 < laser
                    ? new Pen(new SolidColorBrush(Color.FromRgb((byte)(255 - 105 * laser), 40, 40)), 2)
                    : travel;
                context.DrawLine(pen, Map(points[i - 1]), Map(points[i]));
            }
            var label = new FormattedText($"{span:0.##} mm across", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.DimGray);
            context.DrawText(label, new Point(margin, Bounds.Height - margin - label.Height));
        }
    }

    // ---- Wi-Fi --------------------------------------------------------------------------------------------------

    /// <summary>Notes the symbol table beside <paramref name="programPath"/> (FluidNC's firmware.addrinfo, or an ELF
    /// file with the program's name) for this board and the next session; null forgets it.</summary>
    private void RememberSymbols(string? programPath)
    {
        string file = System.IO.Path.Combine(flashStore.Folder, SymbolsFile);
        string? tablePath = null == programPath ? null : FirmwareSymbols.PathBeside(programPath);
        symbols = null == tablePath ? null : FirmwareSymbols.Beside(programPath!);
        try
        {
            if (null == tablePath || null == symbols)
            {
                if (File.Exists(file)) File.WriteAllText(file, "");
                return;
            }
            Directory.CreateDirectory(flashStore.Folder);
            File.WriteAllText(file, tablePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private FirmwareSymbols? RememberedSymbols()
    {
        try
        {
            string file = System.IO.Path.Combine(flashStore.Folder, SymbolsFile);
            if (!HasProgram || !File.Exists(file)) return null;
            string path = File.ReadAllText(file).Trim();
            return File.Exists(path) ? FirmwareSymbols.FromFile(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Joins this computer to the access point the program starts, and forwards the board's ports to this
    /// computer, if the program's symbol table is at hand.</summary>
    private void JoinWifi(MksDlc32 created)
    {
        DropForwarder();
        WebAddress = null;
        webButton.IsVisible = false;
        if (null == symbols) return;
        if (0 < created.EnableWifi(symbols).Count || created.Station is not { } station ||
            created.AccessPoint is not { } accessPoint) return;
        try
        {
            forwarder = new Esp32.Network.PortForwarder(created.ConnectToBoard, ForwardedPorts);
        }
        catch (PlatformNotSupportedException)
        {
            return;
        }
        void Joined(string text) => Dispatcher.UIThread.Post(() =>
        {
            if (forwarder is not { } current || !current.LocalPorts.TryGetValue(80, out int port)) return;
            WebAddress = 80 == port ? "http://localhost/" : $"http://localhost:{port}/";
            webButton.IsVisible = true;
            string moved = string.Join(", ", current.LocalPorts.Where(p => p.Key != p.Value).Select(p => $"{p.Key} at {p.Value}"));
            Status(text + $" Its web server is at {WebAddress}" + (0 == moved.Length ? "." : $" (board ports {moved}, which the WebUI may not find)."));
        });
        // FluidNC either starts its own access point, which this computer joins, or joins the simulated one as a
        // station ($WiFi/Mode=STA, with $Sta/SSID and $Sta/Password).
        station.Log += Joined;
        accessPoint.Log += Joined;
    }

    private void DropForwarder()
    {
        forwarder?.Dispose();
        forwarder = null;
    }
}
