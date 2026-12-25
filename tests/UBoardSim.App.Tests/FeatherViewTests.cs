// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App.Tests;

public class FeatherViewTests
{
    const string RomVariable = "UBOARDSIM_ESP32S3_ROM_ELF";
    const string CircuitPythonVariable = "UBOARDSIM_ESP32S3_CIRCUITPYTHON";

    static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-firmware-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact(DisplayName = "App: the Feather window asks to download the firmware it lacks and cannot run without it")]
    public void AsksForFirmware() => Gui.RunFeather(new FirmwareStore(NewFolder(), ""), window =>
    {
        Assert.False(window.View.FirmwareReady);
        Gui.Screenshot(window, "feather-no-firmware");
    });

    [Fact(DisplayName = "App: the Reverse TFT's window names the board, asks for its own CircuitPython, and has its D0, D1, and D2 buttons")]
    public void ReverseTftWindow() => Gui.RunFeather(new FirmwareStore(NewFolder(), ""), window =>
    {
        Assert.StartsWith("Feather ESP32-S3 Reverse TFT (CircuitPython)", window.Title);
        Assert.False(window.View.FirmwareReady);
        var labels = window.GetVisualDescendants().OfType<Button>().Select(button => button.Content as string).ToList();
        Assert.Contains("D0", labels);
        Assert.Contains("D1", labels);
        Assert.Contains("D2", labels);
        Assert.DoesNotContain("BOOT", labels);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
            text => (text.Text ?? "").Contains(FirmwareStore.CircuitPythonFeatherS3ReverseTft.Description, StringComparison.Ordinal));
        Gui.Screenshot(window, "feather-reverse-no-firmware");
    }, layout: FeatherLayout.ReverseTft);

    [Theory(DisplayName = "App: a Feather's, a XIAO's, or a Nano ESP32's properties set the design's Wi-Fi network, password, and board ports, which are saved, and whether other devices may connect, which is off and is not")]
    [InlineData(UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft)]
    [InlineData(UBoardSim.Circuit.Boards.EspParts.XiaoEsp32C3)]
    [InlineData(UBoardSim.Circuit.Boards.EspParts.NanoEsp32)]
    public void WifiProperties(string type) => Gui.Run(window =>
    {
        var view = window.View;
        var part = new UBoardSim.Circuit.PartInstance { Id = "board", Type = type, X = 60, Y = 0 };
        view.Board.Project.Parts.Add(part);
        view.Board.Select(part);
        Gui.Settle();
        TextBox Box(string name) => window.GetVisualDescendants().OfType<TextBox>().First(box => name == box.Name);
        void Enter(string name, string text)
        {
            var box = Box(name);
            box.Focus();
            box.Text = text;
            box.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Gui.Settle();
        }
        Assert.Equal("80", Box("WifiPorts").Text);
        Enter("WifiName", "Lab");
        Enter("WifiPassword", "secret123");
        Enter("WifiPorts", "80, 5000");
        var share = window.GetVisualDescendants().OfType<CheckBox>().First(box => "WifiOtherDevices" == box.Name);
        Assert.False(share.IsChecked);
        share.IsChecked = true;
        Gui.Screenshot(window, $"{type}-wifi-properties");
        var saved = UBoardSim.Circuit.Project.FromJson(view.Board.Project.ToJson()).Wifi!;
        Assert.Equal(("Lab", "secret123"), (saved.Name, saved.Password));
        Assert.Equal([80, 5000], saved.Ports!);
        Enter("WifiPorts", "80, x");
        Assert.Equal([80, 5000], view.Board.Project.Wifi!.Ports!);
    });

    [Fact(DisplayName = "App: a Feather's properties offer phones the ways to reach it that the computer has, none until asked for")]
    public void BluetoothPhones() => Gui.Run(window =>
    {
        var part = new UBoardSim.Circuit.PartInstance { Id = "feather", Type = UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft, X = 60, Y = 0 };
        window.View.Board.Project.Parts.Add(part);
        ComboBox? Box() => window.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(box => "BluetoothPhones" == box.Name);
        window.View.Board.Select(part);
        Gui.Settle();
        Assert.Null(Box());
        MainView.ComputerBluetooth = () => throw new InvalidOperationException("not in this test");
        MainView.SerialPorts = (() => ["COM5"], _ => throw new InvalidOperationException("not in this test"));
        try
        {
            window.View.Board.Select(null);
            window.View.Board.Select(part);
            Gui.Settle();
            Assert.Equal(["No phones", "This computer's Bluetooth", "Radio board on COM5"], Box()!.Items.Select(item => item!.ToString()));
            Assert.Equal(0, Box()!.SelectedIndex);
            Gui.Screenshot(window, "feather-bluetooth-properties");
        }
        finally
        {
            MainView.ComputerBluetooth = null;
            MainView.SerialPorts = null;
        }
    });

    [Fact(DisplayName = "App: the CIRCUITPY drive store saves, loads, replaces, and deletes the drive image")]
    public void DriveStoreRoundTrip()
    {
        var drives = new DriveStore(Path.Combine(NewFolder(), "feather"));
        Assert.Null(drives.Load());
        Assert.True(drives.Save([1, 2, 3]));
        Assert.Equal(new byte[] { 1, 2, 3 }, drives.Load());
        Assert.True(drives.Save([4, 5]));
        Assert.Equal(new byte[] { 4, 5 }, drives.Load());
        Assert.False(File.Exists(drives.FilePath + ".partial"));
        drives.Delete();
        Assert.Null(drives.Load());
    }

    [Fact(DisplayName = "App: a sparse store keeps only the chunks that are not zeros and gives the whole image back")]
    public void SparseStoreRoundTrip()
    {
        var cards = new DriveStore(NewFolder(), "sdcard.sparse", true);
        var image = new byte[8 << 20];
        image[5] = 1;
        image[(3 << 20) + 70_000] = 2;
        image[^1] = 3;
        Assert.True(cards.Save(image));
        Assert.InRange(new FileInfo(cards.FilePath).Length, 3 * 64 * 1024, 4 * 64 * 1024);
        Assert.Equal(image, cards.Load());
    }

    /// <summary>A firmware folder with the ROM and CircuitPython, or null to skip.</summary>
    static FirmwareStore? FirmwareOrSkip()
    {
        string rom = Environment.GetEnvironmentVariable(RomVariable)
            ?? Path.Combine(FirmwareStore.DefaultFolder, FirmwareStore.Esp32S3Rom.Name);
        Assert.SkipUnless(File.Exists(rom), $"{RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        string folder = NewFolder();
        File.Copy(rom, Path.Combine(folder, FirmwareStore.Esp32S3Rom.Name));
        if (Environment.GetEnvironmentVariable(CircuitPythonVariable) is string image)
            File.Copy(image, Path.Combine(folder, FirmwareStore.CircuitPythonFeatherS3Tft.Name));
        var store = new FirmwareStore(folder);
        Assert.SkipUnless(null != store.TryLoad(FirmwareStore.CircuitPythonFeatherS3Tft),
            "The firmware image is not CircuitPython 10.3.2 for the Feather ESP32-S3 TFT.");
        return store;
    }

    static void RunUntil(FeatherView view, Func<bool> done, double seconds = 15)
    {
        for (double t = 0; seconds > t && !done(); t += 0.25) view.Advance(0.25);
    }

    [Fact(DisplayName = "App: the Feather window adds a library to CIRCUITPY, keeps the drive for the next window, and erases it on request")]
    public void KeepsDriveBetweenSessions()
    {
        var store = FirmwareOrSkip()!;
        var drives = new DriveStore(Path.Combine(NewFolder(), "feather"));
        const string Program = "import time\nimport greeting\nwhile True:\n    print(greeting.text())\n    time.sleep(0.5)\n";
        Gui.RunFeather(store, window =>
        {
            var view = window.View;
            RunUntil(view, () => view.SerialOutput.Contains("CPU temperature"));
            view.AddToDrive([("lib/greeting.py", Encoding.UTF8.GetBytes("def text():\n    return 'hello from lib'\n"))]);
            RunUntil(view, () => view.DriveFiles.Contains("lib/greeting.py"));
            Assert.Contains("lib/greeting.py", view.DriveFiles);
            view.Code = Program;
            view.SaveCode();
            RunUntil(view, () => view.SerialOutput.Contains("hello from lib"));
            Assert.Contains("hello from lib", view.SerialOutput);
            // Give CircuitPython time to finish writing to flash.
            view.Advance(2);
            Gui.Screenshot(window, "feather-drive");
        }, drives);
        Assert.NotNull(drives.Load());

        Gui.RunFeather(store, window =>
        {
            var view = window.View;
            // The editor and the file list come from the saved drive before the board runs.
            Assert.Equal(Program, view.Code);
            Assert.Equal("code.py", view.EditedFile);
            Assert.Contains("lib/greeting.py", view.DriveFiles);
            RunUntil(view, () => view.SerialOutput.Contains("hello from lib"));
            Assert.Contains("hello from lib", view.SerialOutput);
            view.EraseDrive();
            Assert.Equal(CircuitPythonFeather.StarterCode, view.Code);
            Assert.Null(drives.Load());
            view.RefreshDrive();
            Assert.Equal(new[] { "lib", "sd", "sd/placeholder.txt", "code.py" }, view.DriveFiles);
        }, drives);
    }

    [Fact(DisplayName = "App: the Feather window runs a compiled program from its Arduino-named files, shows its UART0 output, and goes back to CircuitPython")]
    public void RunsCompiledProgram()
    {
        var store = FirmwareOrSkip()!;
        string? hello = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_HELLO");
        Assert.SkipUnless(null != hello && File.Exists(Path.Combine(hello, "hello_world.bin")),
            "UBOARDSIM_ESP32S3_HELLO does not name the folder with hello_world.bin.");
        string build = NewFolder();
        File.Copy(Path.Combine(hello, "hello_world.bin"), Path.Combine(build, "Hello.ino.bin"));
        File.Copy(Path.Combine(hello, "hello-bootloader.bin"), Path.Combine(build, "Hello.ino.bootloader.bin"));
        File.Copy(Path.Combine(hello, "hello-ptable.bin"), Path.Combine(build, "Hello.ino.partitions.bin"));
        File.WriteAllText(Path.Combine(build, "notes.txt"), "not a program");
        Gui.RunFeather(store, window =>
        {
            var view = window.View;
            Assert.False(view.LoadProgram(Path.Combine(build, "notes.txt")));
            Assert.Null(view.Program);
            Assert.True(view.LoadProgram(Path.Combine(build, "Hello.ino.bin")));
            Assert.NotNull(view.Program);
            RunUntil(view, () => view.UartOutput.Contains("Hello world!"), 5);
            Assert.Contains("Hello world!", view.UartOutput);
            Assert.Contains("2nd stage bootloader", view.UartOutput);
            Gui.Screenshot(window, "feather-compiled-program");
            view.UseCircuitPython();
            Assert.Null(view.Program);
            Assert.Equal("", view.UartOutput);
            RunUntil(view, () => view.SerialOutput.Contains("CPU temperature"));
            Assert.Contains("CPU temperature", view.SerialOutput);
        });
    }

    [Fact(DisplayName = "App: the compiled-program Feather window needs only the ROM, has no CircuitPython tabs, refuses an application without its bootloader, runs one with it, and the next window loads it again")]
    public void CompiledProgramWindow()
    {
        string rom = Environment.GetEnvironmentVariable(RomVariable)
            ?? Path.Combine(FirmwareStore.DefaultFolder, FirmwareStore.Esp32S3Rom.Name);
        Assert.SkipUnless(File.Exists(rom), $"{RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        string? hello = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_HELLO");
        Assert.SkipUnless(null != hello && File.Exists(Path.Combine(hello, "hello_world.bin")),
            "UBOARDSIM_ESP32S3_HELLO does not name the folder with hello_world.bin.");
        string folder = NewFolder();
        File.Copy(rom, Path.Combine(folder, FirmwareStore.Esp32S3Rom.Name));
        var store = new FirmwareStore(folder, "");
        string build = NewFolder();
        File.Copy(Path.Combine(hello, "hello_world.bin"), Path.Combine(build, "Hello.ino.bin"));
        var drives = new DriveStore(NewFolder());
        Gui.RunFeather(store, window =>
        {
            var view = window.View;
            Assert.True(view.FirmwareReady);
            Assert.Contains("Arduino", window.Title);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
            Assert.Equal(["Serial", "UART0", "Sensors and pins"], tabs.Items.OfType<TabItem>().Select(tab => (string)tab.Header!));
            Assert.False(view.LoadProgram(Path.Combine(build, "Hello.ino.bin")));
            File.Copy(Path.Combine(hello, "hello-bootloader.bin"), Path.Combine(build, "Hello.ino.bootloader.bin"));
            File.Copy(Path.Combine(hello, "hello-ptable.bin"), Path.Combine(build, "Hello.ino.partitions.bin"));
            Assert.True(view.LoadProgram(Path.Combine(build, "Hello.ino.bin")));
            RunUntil(view, () => view.UartOutput.Contains("Hello world!"), 5);
            Assert.Contains("Hello world!", view.UartOutput);
            Gui.Screenshot(window, "feather-compiled-window");
        }, drives, FeatherMode.Compiled);
        Gui.RunFeather(store, window =>
        {
            Assert.NotNull(window.View.Program);
            RunUntil(window.View, () => window.View.UartOutput.Contains("Hello world!"), 5);
        }, drives, FeatherMode.Compiled);
    }

    [Fact(DisplayName = "App: the Feather window runs CircuitPython, shows its console and screen, and reloads saved code")]
    public void RunsCircuitPython()
    {
        // The ROM from UBOARDSIM_ESP32S3_ROM_ELF or the app's cache; the CircuitPython image ships with the app.
        var store = FirmwareOrSkip()!;
        Gui.RunFeather(store, window =>
        {
            var view = window.View;
            Assert.True(view.FirmwareReady);
            for (double t = 0; 15 > t && !view.SerialOutput.Contains("CPU temperature"); t += 0.25) view.Advance(0.25);
            Assert.Contains("CPU temperature: 30.0", view.SerialOutput);
            // CircuitPython shows its console on the screen.
            Assert.Contains(view.ScreenPixels, pixel => 0 != (pixel & 0xFFFFFF));
            Gui.Screenshot(window, "feather-running");
            view.Code = "print('edited program')\nwhile True:\n    pass\n";
            view.SaveCode();
            for (double t = 0; 15 > t && !view.SerialOutput.Contains("edited program"); t += 0.25) view.Advance(0.25);
            Assert.Contains("edited program", view.SerialOutput);
        });
    }

    [Fact(DisplayName = "App: batteries cabled to both Feathers' JST sockets, whose USB cables a click pulls out and plugs in; without a battery the board goes dark")]
    public void Batteries() => Gui.Run(window =>
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable), image = Environment.GetEnvironmentVariable(CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the mask ROM.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonVariable} does not name CircuitPython.");
        string folder = NewFolder();
        File.Copy(rom!, Path.Combine(folder, FirmwareStore.Esp32S3Rom.Name));
        File.Copy(image!, Path.Combine(folder, FirmwareStore.CircuitPythonFeatherS3Tft.Name));
        File.Copy(image!, Path.Combine(folder, FirmwareStore.CircuitPythonFeatherS3ReverseTft.Name));
        try
        {
            var view = window.View;
            view.Firmware = new FirmwareStore(folder, "");
            var project = view.Board.Project;
            UBoardSim.Circuit.PartInstance Add(string id, string type, int x, int y)
            {
                var part = new UBoardSim.Circuit.PartInstance { Id = id, Type = type, X = x, Y = y };
                project.Parts.Add(part);
                return part;
            }
            var feather = Add("feather", UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft, 20, 0);
            var reverse = Add("reverse", UBoardSim.Circuit.Boards.EspParts.FeatherS3ReverseTft, 60, 0);
            Add("bat", "lipo-battery", 5, 20);
            Add("connector", "jst-ph-connector", 40, 20);
            project.Wires.Add(new UBoardSim.Circuit.Wire { From = "bat.JST", To = "feather.JST" });
            view.Board.FitToView();
            Gui.Settle();
            Gui.Screenshot(window, "feather-batteries");
            view.Run();
            view.Runner!.Advance(20);
            var run = view.Board.Run!;
            void ClickUsb(UBoardSim.Circuit.PartInstance board)
            {
                var middle = Drawing.PartArt.FeatherUsb.Center;
                var at = view.Board.TranslatePoint(view.Board.ToScreen(new Avalonia.Point(board.X + middle.X, board.Y + middle.Y)), window)!.Value;
                window.MouseMove(at);
                window.MouseDown(at, Avalonia.Input.MouseButton.Left);
                window.MouseUp(at, Avalonia.Input.MouseButton.Left);
                view.Runner!.Advance(20);
            }
            ClickUsb(feather);
            ClickUsb(reverse);
            Assert.True(run.Simulation.HasPower("feather"));
            Assert.False(run.Simulation.HasPower("reverse"));
            Gui.Settle();
            Gui.Screenshot(window, "feather-batteries-running");
            ClickUsb(reverse);
            Assert.True(run.Simulation.HasPower("reverse"));
            view.Stop();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    });

    [Fact(DisplayName = "App: a cable starts anywhere on a socket and goes into the socket it is let go near, not into one of the other kind or one in use")]
    public void Cables() => Gui.Run(window =>
    {
        var view = window.View;
        var project = view.Board.Project;
        void Add(string id, string type, int x, int y) => project.Parts.Add(new UBoardSim.Circuit.PartInstance { Id = id, Type = type, X = x, Y = y });
        Add("feather", UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft, 20, 0);
        Add("bat", "lipo-battery", 5, 20);
        Add("bat2", "lipo-battery", 40, 20);
        Add("sensor", "bme280", 60, 5);
        view.Board.FitToView();
        Gui.Settle();
        Point Socket(string id, string name)
        {
            var part = project.Part(id);
            var place = view.Board.Library.Definition(part.Type).Socket(name)!;
            return new Point(part.X + place.X, part.Y + place.Y);
        }
        void Drag(Point from, Point to, string? picture = null)
        {
            Point At(Point grid) => view.Board.TranslatePoint(view.Board.ToScreen(grid), window)!.Value;
            window.MouseMove(At(from));
            window.MouseDown(At(from), Avalonia.Input.MouseButton.Left);
            window.MouseMove(At(new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2)));
            window.MouseMove(At(to));
            if (null != picture)
            {
                Gui.Settle();
                Gui.Screenshot(window, picture);
            }
            window.MouseUp(At(to), Avalonia.Input.MouseButton.Left);
            Gui.Settle();
        }
        Drag(Socket("bat", "JST"), Socket("bat2", "JST"));
        Assert.Empty(project.Wires);
        Drag(Socket("bat", "JST") + new Vector(-0.7, 0.5), Socket("feather", "JST") + new Vector(-1.5, 1.2), "dragged-cable");
        var cable = Assert.Single(project.Wires);
        Assert.Equal(("bat.JST", "feather.JST"), (cable.From, cable.To));
        Drag(Socket("bat2", "JST"), Socket("feather", "JST")); // it has a cable
        Drag(Socket("bat2", "JST"), Socket("feather", "QT"));
        Assert.Single(project.Wires);
        Drag(Socket("sensor", "QT") + new Vector(0.3, -0.7), Socket("feather", "QT") + new Vector(0.8, 1.5));
        Assert.Equal(("sensor.QT", "feather.QT"), (project.Wires[1].From, project.Wires[1].To));
    });
}
