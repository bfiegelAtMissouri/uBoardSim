// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using UBoardSim.App.Drawing;
using UBoardSim.Circuit;

namespace UBoardSim.App.Tests;

public class MainViewTests
{
    /// <summary>Moves the mouse to a grid point of the canvas, as window coordinates.</summary>
    private static Point WindowPoint(MainWindow window, Point grid)
    {
        var canvas = window.View.Board;
        return canvas.TranslatePoint(canvas.ToScreen(grid), window)!.Value;
    }

    private static void Drag(MainWindow window, Point fromGrid, Point toGrid)
    {
        var from = WindowPoint(window, fromGrid);
        var to = WindowPoint(window, toGrid);
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove((from + to) / 2, RawInputModifiers.LeftMouseButton);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left);
        Gui.Settle();
    }

    [Fact(DisplayName = "App: a new project is an Uno beside an 830-point breadboard, with every part in the list, in a window with the app's icon")]
    public void NewProject() => Gui.Run(window =>
    {
        var project = window.View.Board.Project;
        Assert.Equal(["breadboard-830", "arduino-uno-r3"], project.Parts.Select(part => part.Type));
        Assert.Empty(project.Wires);
        Assert.Equal("Untitled - uBoardSim", window.Title);
        Assert.NotNull(window.Icon);
        Gui.Screenshot(window, "new-project");
    });

    [Fact(DisplayName = "App: a part placed from the list drops at the click; undo removes it and redo restores it")]
    public void PlaceUndoRedo() => Gui.Run(window =>
    {
        var canvas = window.View.Board;
        canvas.BeginPlacing("resistor");
        var at = WindowPoint(window, new Point(10, 2));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Gui.Settle();
        var resistor = Assert.Single(canvas.Project.Parts, part => "resistor" == part.Type);
        Assert.Equal("r1", resistor.Id);
        Assert.Equal(new GridPoint(10, 2), resistor.Legs!["1"]);
        Assert.Equal(new GridPoint(14, 2), resistor.Legs!["2"]);
        Assert.StartsWith("*", window.Title);
        Assert.True(canvas.Nets!.Connected(new PinRef("r1", "1"), new PinRef("bb", "a11")));

        window.View.Undo();
        Assert.DoesNotContain(canvas.Project.Parts, part => "resistor" == part.Type);
        window.View.Redo();
        Assert.Contains(canvas.Project.Parts, part => "resistor" == part.Type);
    });

    [Fact(DisplayName = "App: dragging from a hole to a board socket adds a wire that joins their nets")]
    public void DrawWire() => Gui.Run(window =>
    {
        var canvas = window.View.Board;
        var socket = canvas.PinPoint(new PinRef("uno", "D13"))!.Value;
        Drag(window, new Point(30, 0), socket); // a31
        var wire = Assert.Single(canvas.Project.Wires);
        Assert.Equal("bb.a31", wire.From);
        Assert.Equal("uno.D13", wire.To);
        Assert.True(canvas.Nets!.Connected(new PinRef("bb", "e31"), new PinRef("uno", "D13")));

        // Moving a two-lead part's leg moves only that leg.
        canvas.BeginPlacing("led");
        var at = WindowPoint(window, new Point(40, 2));
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Drag(window, new Point(41, 2), new Point(43, 2));
        var led = canvas.Project.Part("led1");
        Assert.Equal(new GridPoint(40, 2), led.Legs!["A"]);
        Assert.Equal(new GridPoint(43, 2), led.Legs!["K"]);

        // Delete removes the selected part.
        canvas.Select(led);
        canvas.DeleteSelection();
        Assert.Null(canvas.Project.TryPart("led1"));
    });

    [Fact(DisplayName = "App: deleting a part while the mouse is over one of its pins leaves the canvas drawing")]
    public void DeleteUnderMouse() => Gui.Run(window =>
    {
        var canvas = window.View.Board;
        canvas.BeginPlacing("led");
        var at = WindowPoint(window, new Point(40, 2));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Gui.Settle();
        var led = canvas.Project.Part("led1");
        window.MouseMove(WindowPoint(window, new Point(40, 2)));
        Gui.Settle();
        var status = window.View.FindControl<TextBlock>("StatusText")!;
        Assert.StartsWith("led1.A", status.Text);
        canvas.Select(led);
        canvas.DeleteSelection();
        Assert.Null(canvas.Project.TryPart("led1"));
        Assert.DoesNotContain("led1", status.Text);
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(200, 200));
        bitmap.Render(canvas); // a render that throws froze the window
    });

    [Fact(DisplayName = "App: Ctrl+C and Ctrl+V place a copy of a part with its settings; Ctrl+X cuts it, and Paste puts it in a new design")]
    public void CutCopyPaste() => Gui.Run(window =>
    {
        var canvas = window.View.Board;
        void Click(Point grid)
        {
            var at = WindowPoint(window, grid);
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Gui.Settle();
        }
        void Control(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.Control, physical, null);
            Gui.Settle();
        }

        canvas.BeginPlacing("resistor");
        Click(new Point(10, 2));
        var resistor = canvas.Project.Part("r1");
        resistor.Params!["ohms"] = Project.Value(4700);
        canvas.Focus();
        Control(Key.C, PhysicalKey.C);
        Control(Key.V, PhysicalKey.V);
        Assert.Equal("resistor", canvas.Placing);
        Click(new Point(20, 7));
        var copy = canvas.Project.Part("r2");
        Assert.Equal(new GridPoint(20, 7), copy.Legs!["1"]);
        Assert.Equal(new GridPoint(24, 7), copy.Legs!["2"]);
        Assert.Equal(4700, copy.Params!["ohms"].GetDouble());
        Assert.Null(canvas.Placing);
        Assert.True(canvas.Nets!.Connected(new PinRef("r2", "1"), new PinRef("bb", "f21")));

        // Cut removes the part, undo brings it back, and the cut part pastes into another design.
        canvas.Select(copy);
        Control(Key.X, PhysicalKey.X);
        Assert.Null(canvas.Project.TryPart("r2"));
        window.View.Undo();
        Assert.NotNull(canvas.Project.TryPart("r2"));
        window.View.NewProject();
        Gui.Settle();
        Assert.Null(canvas.Project.TryPart("r1"));
        canvas.Paste();
        Click(new Point(30, 2));
        var pasted = canvas.Project.Part("r1");
        Assert.Equal(4700, pasted.Params!["ohms"].GetDouble());
        Assert.Equal(new GridPoint(34, 2), pasted.Legs!["2"]);

        // Esc cancels a paste; with nothing selected, Copy keeps the last part.
        canvas.Select(null);
        Control(Key.C, PhysicalKey.C);
        canvas.Paste();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Gui.Settle();
        Assert.Null(canvas.Placing);
        Assert.Single(canvas.Project.Parts, part => "resistor" == part.Type);
    });

    [Fact(DisplayName = "App: the Tic-Tac-Toe example opens with its parts, wires, and nets")]
    public void OpenExample() => Gui.Run(window =>
    {
        window.View.OpenExample();
        Gui.Settle();
        var canvas = window.View.Board;
        Assert.Equal("tic-tac-toe.ubsim - uBoardSim", window.Title);
        Assert.NotNull(canvas.Nets);
        Assert.True(canvas.Nets!.Connected(new PinRef("decoder", "a"), new PinRef("r_a", "1")));
        Assert.True(canvas.Nets!.Connected(new PinRef("digit", "a"), new PinRef("r_a", "2")));
        Gui.Screenshot(window, "tic-tac-toe-example");
    });

    [Fact(DisplayName = "App: an assembly program loads, assembles, and runs; the LED it lights shows lit")]
    public void AssemblyRuns() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "r1", "type": "resistor", "x": 4, "y": 0, "legs": { "1": { "x": 4, "y": 0 }, "2": { "x": 8, "y": 0 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 8, "y": 1, "legs": { "A": { "x": 8, "y": 1 }, "K": { "x": 9, "y": 1 } } }
              ],
              "wires": [
                { "from": "uno.D13", "to": "bb.a5", "color": "yellow" },
                { "from": "uno.GND3", "to": "bb.tn6", "color": "black" },
                { "from": "bb.c10", "to": "bb.tn9", "color": "black" }
              ]
            }
            """);
        view.Show(project, "led.ubsim", null);
        Assert.False(view.SetProgram(project.Part("uno"), "bad.S", "sbi 0x04, 99", null));
        Assert.True(view.SetProgram(project.Part("uno"), "led.S", """
            sbi 0x04, 5
            sbi 0x05, 5
            loop: rjmp loop
            """, null));
        view.Run();
        Assert.NotNull(view.Runner);
        view.Runner!.Advance(100);
        Assert.True(window.View.Board.Run!.Led("led1")!.IsOn);
        Gui.Screenshot(window, "led-running");
        view.Stop();
        Assert.Null(view.Runner);
        Assert.Null(window.View.Board.Run);
    });

    [Fact(DisplayName = "App: an Uno's EEPROM stays from one run to the next until Program > Erase what the boards saved, which a running design refuses")]
    public void EepromStays() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""{ "format": 1, "parts": [ { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 } ], "wires": [] }""");
        view.Show(project, "count.ubsim", null);
        // Adds 1 to the EEPROM's first byte.
        Assert.True(view.SetProgram(project.Part("uno"), "count.S", """
            sbi 0x1F, 0
            in r16, 0x20
            inc r16
            out 0x20, r16
            sbi 0x1F, 2
            sbi 0x1F, 1
            loop: rjmp loop
            """, null));
        byte Count()
        {
            view.Run();
            view.Runner!.Advance(100); // the start-up takes 65 ms
            byte count = view.Runner.Simulation.Boards["uno"].EepromBackend.ReadMemory(0);
            view.EraseMemories(); // does nothing now
            view.Stop();
            return count;
        }
        Assert.Equal([0, 1, 2], new[] { Count(), Count(), Count() });
        view.EraseMemories();
        Assert.Equal(0, Count());
    });

    [Fact(DisplayName = "App: an LED wired in backwards draws a reverse-bias warning while running")]
    public void ReversedLedWarns() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "r1", "type": "resistor", "x": 4, "y": 0, "legs": { "1": { "x": 4, "y": 0 }, "2": { "x": 8, "y": 0 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 8, "y": 1, "legs": { "K": { "x": 8, "y": 1 }, "A": { "x": 9, "y": 1 } } }
              ],
              "wires": [
                { "from": "uno.D13", "to": "bb.a5", "color": "yellow" },
                { "from": "uno.GND3", "to": "bb.tn6", "color": "black" },
                { "from": "bb.c10", "to": "bb.tn9", "color": "black" }
              ]
            }
            """);
        view.Show(project, "led.ubsim", null);
        Assert.True(view.SetProgram(project.Part("uno"), "led.S", """
            sbi 0x04, 5
            sbi 0x05, 5
            loop: rjmp loop
            """, null));
        view.Run();
        view.Runner!.Advance(100);
        Assert.False(view.Board.Run!.Led("led1")!.IsOn);
        var messages = view.FindControl<ListBox>("MessageList")!.Items.Cast<object>().Select(item => item.ToString());
        Assert.Contains(messages, message => message!.StartsWith("led1 is reverse-biased", StringComparison.Ordinal));
        Gui.Screenshot(window, "led-reversed");
        view.Stop();
    });

    [Fact(DisplayName = "App: a bare ATmega328P on the breadboard, powered by the Uno, runs its own program beside the Uno's and lights its LED; its properties offer the clock")]
    public void ChipRuns() => Gui.Run(window =>
    {
        var view = window.View;
        // The chip across the gap with pin 1 at f11: VCC (pin 7) f17, GND (pin 8) f18, PB5 (pin 19) e20.
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "chip", "type": "atmega328p", "x": 10, "y": 4, "params": { "clock": 8000000 } },
                { "id": "r1", "type": "resistor", "x": 19, "y": 0, "legs": { "1": { "x": 19, "y": 0 }, "2": { "x": 25, "y": 0 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 25, "y": 1, "legs": { "A": { "x": 25, "y": 1 }, "K": { "x": 26, "y": 1 } } }
              ],
              "wires": [
                { "from": "bb.j17", "to": "uno.5V", "color": "red" },
                { "from": "bb.j18", "to": "uno.GND1", "color": "black" },
                { "from": "bb.c27", "to": "uno.GND3", "color": "black" }
              ]
            }
            """);
        view.Show(project, "chip.ubsim", null);
        Assert.True(view.SetProgram(project.Part("uno"), "idle.S", "loop: rjmp loop", null));
        view.Run();
        Assert.NotNull(view.Runner); // a bare chip may run blank, for a programmer to program
        view.Stop();
        Assert.True(view.SetProgram(project.Part("chip"), "led.S", """
            sbi 0x04, 5
            sbi 0x05, 5
            loop: rjmp loop
            """, null));
        view.Run();
        Assert.NotNull(view.Runner);
        view.Runner!.Advance(100);
        Assert.Equal(8_000_000, view.Runner.Simulation.Boards["chip"].CpuFrequencyHz);
        Assert.True(window.View.Board.Run!.Led("led1")!.IsOn);
        view.Stop();
        view.Board.Select(project.Part("chip"));
        Gui.Settle();
        Gui.Screenshot(window, "atmega328p-chip");
    });

    [Fact(DisplayName = "App: a Raspberry Pi Pico on the breadboard runs its UF2 program and lights an LED behind a resistor on GP15")]
    public void PicoOnBreadboard() => Gui.Run(window =>
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_RP2040_ROM does not name the boot ROM image.");
        string? program = Environment.GetEnvironmentVariable("UBOARDSIM_PICO_SKETCH_UF2");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_PICO_SKETCH_UF2 does not name a built UF2 file.");
        var view = window.View;
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-firmware-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.Copy(rom!, Path.Combine(folder, UBoardSim.Circuit.Boards.PicoBoard.Rp2040RomName));
        view.Firmware = new UBoardSim.Esp32.Firmware.FirmwareStore(folder, "");
        // The Pico across the gap with VBUS (pin 40) at c11 and GP0 (pin 1) at h11, so GP15 (pin 20) is h30 and GND
        // (pin 18) is h28. GP15 drives the LED through 330 Ω; the LED's cathode returns to GND.
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "pico", "type": "raspberry-pi-pico", "x": 10, "y": 2 },
                { "id": "r1", "type": "resistor", "x": 29, "y": 11, "legs": { "1": { "x": 29, "y": 11 }, "2": { "x": 33, "y": 11 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 33, "y": 10, "legs": { "A": { "x": 33, "y": 10 }, "K": { "x": 34, "y": 10 } } }
              ],
              "wires": [
                { "from": "bb.j35", "to": "bb.j28", "color": "black" }
              ]
            }
            """);
        view.Show(project, "pico.ubsim", null);
        Assert.True(view.SetUf2Program(project.Part("pico"), "PicoCheck.ino.uf2", File.ReadAllBytes(program!), null));
        Assert.True(view.Board.Nets!.Connected(new PinRef("bb", "j30"), new PinRef("pico", "GP15")));
        view.Run();
        Assert.NotNull(view.Runner);
        Assert.Empty(view.Runner!.Simulation.Warnings);
        var led = view.Runner.Simulation.Part<UBoardSim.Circuit.Simulation.LedState>("led1");
        bool sawOn = false, sawOff = false;
        for (int step = 0; 40 > step && !(sawOn && sawOff); ++step)
        {
            view.Runner.Advance(25);
            if (0.6 < view.Runner.Simulation.Time)
            {
                sawOn |= led.IsOn;
                sawOff |= !led.IsOn;
            }
        }
        Assert.True(sawOn && sawOff);
        Gui.Settle();
        Gui.Screenshot(window, "pico-breadboard");
        var pico = view.Runner.Simulation.Part<UBoardSim.Circuit.Boards.PicoBoard>("pico");
        var bootsel = WindowPoint(window, PartArt.PicoBootsel.Center + new Vector(10, 2));
        window.MouseDown(bootsel, MouseButton.Left);
        Assert.True(pico.Bootsel);
        window.MouseUp(bootsel, MouseButton.Left);
        Assert.False(pico.Bootsel);
        view.Stop();
    });

    [Fact(DisplayName = "App: a XIAO ESP32C3 on the breadboard runs its sketch and lights an LED in the breadboard")]
    public void XiaoOnBreadboard() => Gui.Run(window =>
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32C3_ROM_ELF");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32C3_ROM_ELF does not name the mask ROM.");
        string? program = Environment.GetEnvironmentVariable("UBOARDSIM_XIAO_SKETCH");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_XIAO_SKETCH does not name a built sketch.");
        var view = window.View;
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-firmware-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.Copy(rom!, Path.Combine(folder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32C3Rom.Name));
        view.Firmware = new UBoardSim.Esp32.Firmware.FirmwareStore(folder, "");
        // The XIAO across the gap with 5V at d11 and D0 at h11, so D10 is d14 and GND d12. D10 drives the LED through
        // 330 Ω; the LED's cathode returns to GND.
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "xiao", "type": "seeed-xiao-esp32c3", "x": 10, "y": 3 },
                { "id": "r1", "type": "resistor", "x": 13, "y": 1, "legs": { "1": { "x": 13, "y": 1 }, "2": { "x": 19, "y": 1 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 19, "y": 0, "legs": { "A": { "x": 19, "y": 0 }, "K": { "x": 20, "y": 0 } } }
              ],
              "wires": [
                { "from": "bb.b21", "to": "bb.b12", "color": "black" }
              ]
            }
            """);
        view.Show(project, "xiao.ubsim", null);
        Assert.True(view.SetEspProgram(project.Part("xiao"), "XiaoCheck.ino.merged.bin", program!));
        Assert.True(view.Board.Nets!.Connected(new PinRef("bb", "d14"), new PinRef("xiao", "D10")));
        Assert.True(view.Board.Nets!.Connected(new PinRef("bb", "a21"), new PinRef("xiao", "GND")));
        view.Run();
        Assert.NotNull(view.Runner);
        Assert.Empty(view.Runner!.Simulation.Warnings);
        var led = view.Runner.Simulation.Part<UBoardSim.Circuit.Simulation.LedState>("led1");
        bool sawOn = false, sawOff = false;
        for (int step = 0; 40 > step && !(sawOn && sawOff); ++step)
        {
            view.Runner.Advance(25);
            if (0.6 < view.Runner.Simulation.Time)
            {
                sawOn |= led.IsOn;
                sawOff |= !led.IsOn;
            }
        }
        Assert.True(sawOn && sawOff);
        // Its buttons: RESET holds it, with the LED dark, and BOOT can be held down too.
        Gui.Settle();
        var origin = view.Board.PartBounds(project.Part("xiao")).TopLeft - PartArt.Body(PartLibrary.Builtin().Definition(UBoardSim.Circuit.Boards.EspParts.XiaoEsp32C3)).TopLeft;
        Point At(Rect button) => WindowPoint(window, button.Center + origin);
        window.MouseDown(At(PartArt.XiaoBoot), MouseButton.Left, RawInputModifiers.Shift);
        window.MouseUp(At(PartArt.XiaoBoot), MouseButton.Left, RawInputModifiers.Shift);
        window.MouseDown(At(PartArt.XiaoReset), MouseButton.Left);
        view.Runner.Advance(100);
        Assert.Equal((true, true, false), (view.Runner.Simulation.ResetHeld("xiao"), view.Runner.Simulation.BootHeld("xiao"), led.IsOn));
        Gui.Settle();
        Gui.Screenshot(window, "xiao-breadboard");
        window.MouseUp(At(PartArt.XiaoReset), MouseButton.Left);
        Assert.False(view.Runner.Simulation.ResetHeld("xiao"));
        window.MouseDown(At(PartArt.XiaoBoot), MouseButton.Left);
        window.MouseUp(At(PartArt.XiaoBoot), MouseButton.Left);
        Assert.False(view.Runner.Simulation.BootHeld("xiao"));
        view.Stop();
    });

    [Fact(DisplayName = "App: an Arduino Nano ESP32 on the breadboard refuses CircuitPython code, runs its sketch, lights an LED in the breadboard, and starts again at a click on its RESET button")]
    public void NanoEsp32OnBreadboard() => Gui.Run(window =>
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        string? program = Environment.GetEnvironmentVariable("UBOARDSIM_NANO_ESP32_SKETCH");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_NANO_ESP32_SKETCH does not name a built sketch.");
        var view = window.View;
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-firmware-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.Copy(rom!, Path.Combine(folder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom.Name));
        view.Firmware = new UBoardSim.Esp32.Firmware.FirmwareStore(folder, "");
        // The Nano across the gap with D12 at d11 and D13 at h11, so D2 is d21 and GND d22. D2 drives the LED through 330 ohms.
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "nano", "type": "arduino-nano-esp32", "x": 10, "y": 3 },
                { "id": "r1", "type": "resistor", "x": 20, "y": 1, "legs": { "1": { "x": 20, "y": 1 }, "2": { "x": 27, "y": 1 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 27, "y": 0, "legs": { "A": { "x": 27, "y": 0 }, "K": { "x": 28, "y": 0 } } }
              ],
              "wires": [
                { "from": "bb.b29", "to": "bb.b22", "color": "black" }
              ]
            }
            """);
        view.Show(project, "nano.ubsim", null);
        string python = Path.Combine(folder, "code.py");
        File.WriteAllText(python, "pass");
        Assert.False(view.SetEspProgram(project.Part("nano"), "code.py", python));
        Assert.True(view.SetEspProgram(project.Part("nano"), "NanoEsp32Check.ino.merged.bin", program!));
        Assert.True(view.Board.Nets!.Connected(new PinRef("bb", "d21"), new PinRef("nano", "D2")));
        Assert.True(view.Board.Nets!.Connected(new PinRef("bb", "a29"), new PinRef("nano", "GND")));
        view.Run();
        Assert.NotNull(view.Runner);
        Assert.Empty(view.Runner!.Simulation.Warnings);
        var led = view.Runner.Simulation.Part<UBoardSim.Circuit.Simulation.LedState>("led1");
        bool sawOn = false, sawOff = false;
        for (int step = 0; 100 > step && !(sawOn && sawOff); ++step)
        {
            view.Runner.Advance(25);
            if (1.6 < view.Runner.Simulation.Time)
            {
                sawOn |= led.IsOn;
                sawOff |= !led.IsOn;
            }
        }
        Assert.True(sawOn && sawOff);
        Gui.Settle();
        Gui.Screenshot(window, "nano-esp32-breadboard");
        var chip = view.Runner.Simulation.Nanos["nano"].Chip;
        Assert.Equal(0, chip.Resets);
        var button = PartArt.NanoEsp32Reset.Center;
        var at = WindowPoint(window, new Point(10 + button.X, 3 + button.Y));
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        view.Runner.Advance(1);
        Assert.Equal(1, chip.Resets);
        view.Stop();
    });

    [Fact(DisplayName = "App: Shift and a click keeps a pushbutton down, so that two can be, until a click without Shift")]
    public void TwoButtonsAtOnce() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "pb1", "type": "pushbutton", "x": 0, "y": 0 },
                { "id": "pb2", "type": "pushbutton", "x": 12, "y": 0 }
              ],
              "wires": []
            }
            """);
        view.Show(project, "buttons.ubsim", null);
        view.SetProgram(project.Part("uno"), "loop.S", " rjmp .-2", null);
        view.Board.FitToView();
        Gui.Settle();
        view.Run();
        Assert.NotNull(view.Runner);
        UBoardSim.Circuit.Simulation.PushbuttonState One() => view.Board.Run!.Pushbutton("pb1")!;
        UBoardSim.Circuit.Simulation.PushbuttonState Two() => view.Board.Run!.Pushbutton("pb2")!;
        Point Middle(string id) => WindowPoint(window, view.Board.PartBounds(project.Part(id)).Center);
        void Click(string id, RawInputModifiers keys = RawInputModifiers.None)
        {
            window.MouseDown(Middle(id), MouseButton.Left, keys);
            window.MouseUp(Middle(id), MouseButton.Left, keys);
        }
        Click("pb1", RawInputModifiers.Shift);
        Assert.True(One().IsPressed);
        window.MouseDown(Middle("pb2"), MouseButton.Left);
        Assert.True(One().IsPressed && Two().IsPressed);
        window.MouseUp(Middle("pb2"), MouseButton.Left);
        Assert.True(One().IsPressed && !Two().IsPressed);
        Gui.Screenshot(window, "pressed-pushbutton");
        Click("pb1");
        Assert.False(One().IsPressed);

        // The Uno's reset button holds the chip in reset while it is down.
        var uno = view.Runner!.Simulation.Boards["uno"];
        var reset = WindowPoint(window, PartArt.Boards["arduino-uno-r3"].ResetButton.Center + new Vector(0, 20));
        window.MouseDown(reset, MouseButton.Left);
        view.Runner.Advance(100);
        Assert.True(uno.HeldInReset && view.Runner.Simulation.ResetHeld("uno"));
        Gui.Screenshot(window, "pressed-reset");
        window.MouseUp(reset, MouseButton.Left);
        view.Runner.Advance(100);
        Assert.False(uno.HeldInReset || view.Runner.Simulation.ResetHeld("uno"));
        view.Stop();
    });

    [Fact(DisplayName = "App: Shift and a click keeps the Feather's BOOT button down, on GPIO0 and in the drawing, until a click without Shift")]
    public void FeatherButtonStaysDown()
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), imagePath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_CIRCUITPYTHON");
        Assert.SkipUnless(File.Exists(romPath) && File.Exists(imagePath), "UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32S3_CIRCUITPYTHON do not name the mask ROM and CircuitPython.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-boot").FullName;
        try
        {
            var layout = UBoardSim.Circuit.Boards.EspParts.FeatherLayout(UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft)!;
            File.Copy(romPath!, Path.Combine(folder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom.Name));
            File.Copy(imagePath!, Path.Combine(folder, UBoardSim.Circuit.Simulation.CircuitSimulation.CircuitPythonFor(layout).Name));
            string code = Path.Combine(folder, "code.py");
            File.WriteAllText(code, "print('boot')\n");
            Gui.Run(window =>
            {
                var view = window.View;
                view.Firmware = new(folder);
                var project = Project.FromJson("""
                    { "format": 1, "parts": [ { "id": "feather", "type": "adafruit-feather-esp32s3-tft", "x": 5, "y": 5 } ], "wires": [] }
                    """);
                view.Show(project, "boot.ubsim", null);
                view.SetEspProgram(project.Part("feather"), "code.py", code);
                view.Board.FitToView();
                Gui.Settle();
                view.Run();
                Assert.NotNull(view.Runner);
                var board = view.Runner!.Simulation.Feathers["feather"].Board;
                var boot = layout.Buttons[0];
                var at = PartArt.FeatherButton("adafruit-feather-esp32s3-tft", 0).Center + new Vector(5, 5);
                void Click(RawInputModifiers keys)
                {
                    window.MouseDown(WindowPoint(window, at), MouseButton.Left, keys);
                    window.MouseUp(WindowPoint(window, at), MouseButton.Left, keys);
                }
                byte free = Gui.GreenAt(window, WindowPoint(window, at));
                Click(RawInputModifiers.Shift);
                Assert.True(board.IsPressed(boot));
                Gui.Screenshot(window, "pressed-boot");
                Assert.InRange(free - Gui.GreenAt(window, WindowPoint(window, at)), 60, 255); // orange, where it was white
                Click(RawInputModifiers.None);
                Assert.False(board.IsPressed(boot));

                // RST: the chip stands still while the button is down, and starts again when it is let go.
                view.Runner.Advance(20);
                at = PartArt.FeatherReset("adafruit-feather-esp32s3-tft").Center + new Vector(5, 5);
                free = Gui.GreenAt(window, WindowPoint(window, at));
                int resets = board.Chip.Resets;
                Click(RawInputModifiers.Shift);
                view.Runner.Advance(5);
                Assert.Equal(resets + 1, board.Chip.Resets);
                Assert.InRange(free - Gui.GreenAt(window, WindowPoint(window, at)), 60, 255);
                var (cycles, time) = (board.Chip.Cycles, view.Runner.Simulation.Time);
                view.Runner.Advance(20);
                Assert.Equal(cycles, board.Chip.Cycles);
                Assert.InRange(view.Runner.Simulation.Time - time, 0.019, 0.021);
                Click(RawInputModifiers.None);
                view.Runner.Advance(20);
                Assert.Equal(resets + 1, board.Chip.Resets);
                Assert.True(cycles < board.Chip.Cycles);
                view.Stop();
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "App: a click on a Feather's touch pin, or on a hole wired to it, is a finger that touchio feels until the mouse button is released; Shift keeps it there")]
    public void TouchPin()
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), imagePath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_CIRCUITPYTHON");
        Assert.SkipUnless(File.Exists(romPath) && File.Exists(imagePath), "UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32S3_CIRCUITPYTHON do not name the mask ROM and CircuitPython.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-touch").FullName;
        try
        {
            var layout = UBoardSim.Circuit.Boards.EspParts.FeatherLayout(UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft)!;
            File.Copy(romPath!, Path.Combine(folder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom.Name));
            File.Copy(imagePath!, Path.Combine(folder, UBoardSim.Circuit.Simulation.CircuitSimulation.CircuitPythonFor(layout).Name));
            string code = Path.Combine(folder, "code.py");
            // The first TouchIn of a pin after power-on reads as touched, as on the board; the second is good.
            File.WriteAllText(code, """
                import board, time, touchio
                for pin in (board.D6, board.D9):
                    touchio.TouchIn(pin).deinit()
                time.sleep(0.1)
                for pin in (board.D6, board.D9):
                    touchio.TouchIn(pin).deinit()
                foil = touchio.TouchIn(board.D6)
                last = None
                while True:
                    if foil.value != last:
                        last = foil.value
                        print("touched" if last else "free")
                    time.sleep(0.02)
                """);
            Gui.Run(window =>
            {
                var view = window.View;
                view.Firmware = new(folder);
                var project = Project.FromJson("""
                    { "format": 1, "parts": [
                        { "id": "bb", "type": "breadboard-400", "x": 0, "y": 0 },
                        { "id": "feather", "type": "adafruit-feather-esp32s3-tft", "x": 4, "y": -15 } ],
                      "wires": [ { "from": "feather.D6", "to": "bb.a10", "color": "green" } ] }
                    """);
                view.Show(project, "touch.ubsim", null);
                view.SetEspProgram(project.Part("feather"), "code.py", code);
                view.Board.FitToView();
                Gui.Settle();
                view.Run();
                Assert.NotNull(view.Runner);
                // The design also runs by itself while the window handles the mouse, so the last word printed is what counts.
                bool Prints(string word)
                {
                    for (int i = 0; 100 > i && !view.SerialText.EndsWith(word + "\n", StringComparison.Ordinal); ++i)
                    {
                        view.Runner!.Advance(100);
                        Gui.Settle();
                    }
                    return view.SerialText.EndsWith(word + "\n", StringComparison.Ordinal);
                }
                Point At(string part, string pin) => WindowPoint(window, view.Board.PinPoint(new PinRef(part, pin))!.Value);
                Assert.True(Prints("free"));
                window.MouseDown(At("bb", "c10"), MouseButton.Left); // a free hole of the column D6 is wired to
                Assert.True(Prints("touched"));
                window.MouseUp(At("bb", "c10"), MouseButton.Left);
                Assert.True(Prints("free"));
                window.MouseDown(At("feather", "D6"), MouseButton.Left, RawInputModifiers.Shift);
                window.MouseUp(At("feather", "D6"), MouseButton.Left, RawInputModifiers.Shift);
                Assert.True(Prints("touched"));
                Gui.Screenshot(window, "touched-pin");
                window.MouseDown(At("feather", "D6"), MouseButton.Left);
                window.MouseUp(At("feather", "D6"), MouseButton.Left);
                Assert.True(Prints("free"));
                Assert.False(view.Runner!.Simulation.Touch(new PinRef("feather", "A0"), true)); // GPIO18 has no touch pad
                view.Stop();
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "App: Help > About opens a panel with the build, leaves the bottom tab as it was, and closes with Escape or a click beside it")]
    public void About() => Gui.Run(window =>
    {
        var tabs = window.View.FindControl<TabControl>("BottomTabs")!;
        var item = window.GetVisualDescendants().OfType<Menu>().First().Items.OfType<MenuItem>().SelectMany(menu => menu.Items.OfType<MenuItem>())
            .Single(entry => entry.Header is "_About uBoardSim");
        AboutPanel? Open()
        {
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Gui.Settle();
            return Shown();
        }
        AboutPanel? Shown() => window.GetVisualDescendants().OfType<AboutPanel>().SingleOrDefault();
        Assert.NotNull(Open());
        Assert.Contains(Shown()!.GetVisualDescendants().OfType<TextBlock>(), text => true == text.Text?.Contains(UBoardSim.Reporting.CrashLog.Build));
        Assert.Equal(0, tabs.SelectedIndex);
        Gui.Screenshot(window, "about");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Gui.Settle();
        Assert.Null(Shown());
        Assert.NotNull(Open());
        window.MouseDown(new Point(20, 450), MouseButton.Left);
        window.MouseUp(new Point(20, 450), MouseButton.Left);
        Gui.Settle();
        Assert.Null(Shown());
        // After a run it says where the time went.
        window.View.OpenExample("lab1-555-clock");
        window.View.Run();
        window.View.Runner!.Advance(100);
        Thread.Sleep(1100); // it measures a run of a second or more
        window.View.Stop();
        Assert.Contains(Open()!.GetVisualDescendants().OfType<TextBlock>(), text => true == text.Text?.Contains("to compute."));
        Gui.Screenshot(window, "about-speed");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    });

    [Fact(DisplayName = "App: an Arduino Nano Every on the breadboard runs an assembled program, lights an LED, and starts again at a click on its RESET button")]
    public void NanoEveryOnBreadboard() => Gui.Run(window =>
    {
        var view = window.View;
        // The Nano across the gap with D1 at h11 and VIN at d11, so GND is h14 and D2 h15. D2 drives the LED through 330 ohms.
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "nano", "type": "arduino-nano-every", "x": 10, "y": 3 },
                { "id": "r1", "type": "resistor", "x": 14, "y": 11, "legs": { "1": { "x": 14, "y": 11 }, "2": { "x": 27, "y": 11 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 27, "y": 10, "legs": { "A": { "x": 27, "y": 10 }, "K": { "x": 28, "y": 10 } } }
              ],
              "wires": [
                { "from": "bb.f29", "to": "bb.f14", "color": "black" }
              ]
            }
            """);
        view.Show(project, "nano.ubsim", null);
        Assert.False(view.SetProgram(project.Part("nano"), "wrong.S", "#include <avr/io.h>\n sts PORTB, r16", null)); // the ATmega328P's name
        Assert.True(view.SetProgram(project.Part("nano"), "led.S", """
            #include <avr/io.h>
                    sbi VPORTA_DIR, 0
                    sbi VPORTA_OUT, 0
                    sbi VPORTE_DIR, 2
                    sbi VPORTE_OUT, 2
            here:   rjmp here
            """, null));
        Assert.True(view.Board.Nets!.Connected(new PinRef("bb", "f15"), new PinRef("nano", "D2")));
        view.Run();
        Assert.NotNull(view.Runner);
        Assert.Empty(view.Runner!.Simulation.Warnings);
        var led = view.Runner.Simulation.Part<UBoardSim.Circuit.Simulation.LedState>("led1");
        for (int step = 0; 100 > step && !led.IsOn; ++step) view.Runner.Advance(10);
        Assert.True(led.IsOn);
        Gui.Settle();
        Gui.Screenshot(window, "nano-every-breadboard");
        var button = PartArt.Boards[UBoardSim.Circuit.Boards.XtParts.NanoEvery].ResetButton.Center;
        int resets = 0;
        view.Runner.Simulation.NanoEverys["nano"].Chip.HasReset += _ => ++resets;
        var at = WindowPoint(window, new Point(10 + button.X, 3 + button.Y));
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Assert.Equal(2, resets); // the press, and the release from which the chip starts
        for (int step = 0; 100 > step && !led.IsOn; ++step) view.Runner.Advance(10);
        Assert.True(led.IsOn);
        view.Stop();
    });

    [Fact(DisplayName = "App: a bare ATtiny85 on the breadboard, powered by the Uno, runs its program at 8 MHz and lights its LED")]
    public void TinyChipRuns() => Gui.Run(window =>
    {
        var view = window.View;
        // The chip across the gap with pin 1 (RESET) at f11: GND (pin 4) f14, PB0 (pin 5) e14, VCC (pin 8) e11.
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "chip", "type": "attiny85", "x": 10, "y": 4 },
                { "id": "r1", "type": "resistor", "x": 13, "y": 0, "legs": { "1": { "x": 13, "y": 0 }, "2": { "x": 19, "y": 0 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 19, "y": 1, "legs": { "A": { "x": 19, "y": 1 }, "K": { "x": 20, "y": 1 } } }
              ],
              "wires": [
                { "from": "bb.a11", "to": "uno.5V", "color": "red" },
                { "from": "bb.j14", "to": "uno.GND1", "color": "black" },
                { "from": "bb.c21", "to": "uno.GND3", "color": "black" }
              ]
            }
            """);
        view.Show(project, "tiny.ubsim", null);
        Assert.True(view.SetProgram(project.Part("uno"), "idle.S", "loop: rjmp loop", null));
        Assert.True(view.SetProgram(project.Part("chip"), "led.S", """
            sbi 0x17, 0
            sbi 0x18, 0
            loop: rjmp loop
            """, null));
        view.Run();
        Assert.NotNull(view.Runner);
        view.Runner!.Advance(100);
        Assert.Equal(8_000_000, view.Runner.Simulation.Boards["chip"].CpuFrequencyHz);
        Assert.True(window.View.Board.Run!.Led("led1")!.IsOn);
        view.Stop();
        view.Board.Select(project.Part("chip"));
        Gui.Settle();
        Gui.Screenshot(window, "attiny85-chip");
    });

    [Fact(DisplayName = "App: the haptic motor driver part draws, and its motor is driven in real-time playback")]
    public void HapticPartDraws() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "haptic1", "type": "drv2605l", "x": 4, "y": 8 }
              ],
              "wires": [
                { "from": "haptic1.VIN", "to": "uno.5V", "color": "red" },
                { "from": "haptic1.GND", "to": "uno.GND2", "color": "black" },
                { "from": "haptic1.SDA", "to": "uno.A4", "color": "blue" },
                { "from": "haptic1.SCL", "to": "uno.A5", "color": "yellow" }
              ]
            }
            """);
        view.Show(project, "haptic.ubsim", null);
        view.Board.Select(project.Part("haptic1"));
        Gui.Settle();
        Assert.True(view.SetProgram(project.Part("uno"), "idle.S", "loop: rjmp loop", null));
        view.Run();
        view.Runner!.Advance(100);
        var driver = view.Board.Run!.Part<UBoardSim.Circuit.Simulation.HapticMotorDriver>("haptic1")!;
        Assert.Equal(0, driver.DriveLevel);
        // Real-time playback at full scale, written to the chip as the library's setMode and setRealtimeValue would.
        foreach (var (register, value) in new (byte, byte)[] { (0x01, 0x05), (0x02, 0x7F) })
        {
            Assert.True(driver.Chip.Connect(false));
            driver.Chip.Write(register);
            driver.Chip.Write(value);
            driver.Chip.Stop();
        }
        view.Runner.Advance(5);
        Assert.Equal(1.0, driver.DriveLevel, 1e-9);
        Gui.Settle();
        Gui.Screenshot(window, "haptic-driver");
    });

    [Fact(DisplayName = "App: modules draw, run, and respond to clicks; every part in the library is in the parts list")]
    public void ModulesRun() => Gui.Run(window =>
    {
        var view = window.View;
        var palette = window.GetVisualDescendants().OfType<ListBox>().First(list => "Palette" == list.Name);
        var listed = palette.Items.OfType<ListBoxItem>().Select(item => item.Tag as string).OfType<string>().ToHashSet();
        Assert.All(view.Board.Library.Definitions, definition => Assert.Contains(definition.Type, listed));

        // Modules off the breadboard, wired straight to the Uno: a slide switch lighting an RGB LED's red, D13
        // lighting a bar graph segment, a PIR sensor driving a relay module, and a text label.
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "text1", "type": "text", "x": 0, "y": -28, "params": { "text": "Modules", "size": 2 } },
                { "id": "sw1", "type": "slide-switch", "x": 2, "y": 8, "params": { "position": 0 } },
                { "id": "r1", "type": "resistor", "x": 6, "y": 8, "legs": { "1": { "x": 6, "y": 8 }, "2": { "x": 10, "y": 8 } }, "params": { "ohms": 330 } },
                { "id": "rgb1", "type": "rgb-led", "x": 10, "y": 4 },
                { "id": "r2", "type": "resistor", "x": 16, "y": 8, "legs": { "1": { "x": 16, "y": 8 }, "2": { "x": 20, "y": 8 } }, "params": { "ohms": 330 } },
                { "id": "bar1", "type": "led-bar-graph", "x": 16, "y": -4 },
                { "id": "pir1", "type": "pir-motion-sensor", "x": 30, "y": 8, "params": { "delay": 5 } },
                { "id": "k1", "type": "relay-module", "x": 36, "y": 8 },
                { "id": "dip1", "type": "dip-switch-8", "x": 2, "y": -12, "params": { "s2": 1 } },
                { "id": "joy1", "type": "analog-joystick", "x": 2, "y": -16 },
                { "id": "enc1", "type": "rotary-encoder", "x": 12, "y": -16 },
                { "id": "ldr1", "type": "photoresistor-sensor", "x": 20, "y": -16 },
                { "id": "and1", "type": "gate-and", "x": 28, "y": -16 },
                { "id": "bz1", "type": "buzzer", "x": 34, "y": -16 },
                { "id": "pot1", "type": "slide-potentiometer", "x": 42, "y": -16 },
                { "id": "can1", "type": "can-pal", "x": 44, "y": 8 },
                { "id": "qt1", "type": "stemma-qt-breakout", "x": 54, "y": 8 },
                { "id": "bme1", "type": "bme280", "x": 64, "y": 8 }
              ],
              "wires": [
                { "from": "sw1.1", "to": "uno.5V", "color": "red" },
                { "from": "sw1.3", "to": "uno.GND1", "color": "black" },
                { "from": "sw1.2", "to": "r1.1", "color": "yellow" },
                { "from": "r1.2", "to": "rgb1.R", "color": "yellow" },
                { "from": "rgb1.COM", "to": "uno.GND1", "color": "black" },
                { "from": "uno.D13", "to": "r2.1", "color": "green" },
                { "from": "r2.2", "to": "bar1.A1", "color": "green" },
                { "from": "bar1.C1", "to": "uno.GND2", "color": "black" },
                { "from": "pir1.VCC", "to": "uno.5V", "color": "red" },
                { "from": "pir1.GND", "to": "uno.GND2", "color": "black" },
                { "from": "pir1.OUT", "to": "k1.IN", "color": "orange" },
                { "from": "k1.VCC", "to": "uno.5V", "color": "red" },
                { "from": "k1.GND", "to": "uno.GND2", "color": "black" },
                { "from": "qt1.VIN", "to": "uno.3V3", "color": "red" },
                { "from": "qt1.GND", "to": "uno.GND2", "color": "black" },
                { "from": "qt1.QT", "to": "bme1.QT" }
              ]
            }
            """);
        view.Show(project, "modules.ubsim", null);
        foreach (var part in project.Parts)
        {
            view.Board.Select(part); // each part's properties build
            Gui.Settle();
        }
        Assert.True(view.SetProgram(project.Part("uno"), "d13.S", """
            sbi 0x04, 5
            sbi 0x05, 5
            loop: rjmp loop
            """, null));
        view.Run();
        Assert.NotNull(view.Runner);
        view.Runner!.Advance(100); // past the start-up delay (65 ms with the Uno's fuses)
        var run = view.Board.Run!;
        Assert.InRange(run.Part<UBoardSim.Circuit.Simulation.RgbLedState>("rgb1")!.Milliamps.Red, 5, 12);
        Assert.True(run.Part<UBoardSim.Circuit.Simulation.BarGraphState>("bar1")!.IsOn(0));
        Assert.False(run.Part<UBoardSim.Circuit.Simulation.RelayModule>("k1")!.Energized);

        // A click on the PIR sensor is motion; a click on the slide switch moves its lever, and the project keeps it.
        var pir = WindowPoint(window, new Point(31, 5));
        window.MouseDown(pir, MouseButton.Left);
        window.MouseUp(pir, MouseButton.Left);
        view.Runner.Advance(20);
        Assert.Equal("pir1", view.Board.SelectedPart?.Id); // the click also shows its properties, with its controls
        Assert.True(run.Part<UBoardSim.Circuit.Simulation.RelayModule>("k1")!.Energized);
        var lever = WindowPoint(window, new Point(3, 6.8));
        window.MouseDown(lever, MouseButton.Left);
        window.MouseUp(lever, MouseButton.Left);
        view.Runner.Advance(20);
        Assert.Equal(0, run.Part<UBoardSim.Circuit.Simulation.RgbLedState>("rgb1")!.Milliamps.Red, 3);
        Assert.Equal(1, PartArt.Parameter(project.Part("sw1"), "position", 0));
        window.MouseDown(lever, MouseButton.Left);
        window.MouseUp(lever, MouseButton.Left);
        view.Runner.Advance(20);
        Assert.Equal("sw1", view.Board.SelectedPart?.Id);
        view.Board.Select(project.Part("pir1"));
        Gui.Settle();
        Gui.Screenshot(window, "modules");
        view.Stop();
    });

    [Fact(DisplayName = "App: a design made a part goes to My parts; placed in a new design, it runs, and its design opens in a window")]
    public void PackagedPart() => Gui.Run(window =>
    {
        var view = window.View;
        // A divider of two 10 kΩ resistors: IN at a1, OUT at a10, GND at a20.
        var design = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "r1", "type": "resistor", "x": 0, "y": 2, "legs": { "1": { "x": 0, "y": 2 }, "2": { "x": 9, "y": 2 } }, "params": { "ohms": 10000 } },
                { "id": "r2", "type": "resistor", "x": 9, "y": 3, "legs": { "1": { "x": 9, "y": 3 }, "2": { "x": 19, "y": 3 } }, "params": { "ohms": 10000 } }
              ],
              "wires": []
            }
            """);
        view.Show(design, "half divider.ubsim", null);
        Assert.False(view.AddToMyParts()); // not a part yet
        view.MakePart();
        var info = view.Board.Project.Package!;
        Assert.Equal("half divider", info.Title);
        Assert.StartsWith("part-half-divider-", info.Type, StringComparison.Ordinal);
        Assert.False(view.AddToMyParts()); // no pins yet
        info.Pins.Add(new PackagePin { Name = "IN", Net = "bb.a1" });
        info.Pins.Add(new PackagePin { Name = "OUT", Net = "bb.a10" });
        info.Pins.Add(new PackagePin { Name = "GND", Net = "bb.a20" });
        info.Description = "Halves the voltage on IN.";
        view.AttachFile(info, "how-it-works.txt", "Two equal resistors in series."u8.ToArray());
        Gui.Settle();
        Gui.Screenshot(window, "part-editor");
        Assert.True(view.AddToMyParts());
        Assert.True(File.Exists(Path.Combine(PartStore.Folder, info.Type + ".ubpart")));
        var palette = window.GetVisualDescendants().OfType<ListBox>().First(list => "Palette" == list.Name);
        var titles = palette.Items.OfType<ListBoxItem>().Select(item => item.Content as string).ToList();
        Assert.True(titles.IndexOf("My parts") < titles.IndexOf("half divider"));

        // A new design places it beside the Uno and wires 5 V, GND, and IN.
        view.NewProject();
        var canvas = view.Board;
        canvas.BeginPlacing(info.Type);
        var at = WindowPoint(window, new Point(45, 25));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Gui.Settle();
        var placed = Assert.Single(canvas.Project.Parts, part => info.Type == part.Type);
        Assert.Equal("part1", placed.Id);
        Assert.Equal(info.Type, Assert.Single(canvas.Project.Packages!).Package!.Type);
        canvas.Project.Wires.Add(new Wire { From = "uno.5V", To = "part1.IN", Color = "red" });
        canvas.Project.Wires.Add(new Wire { From = "uno.GND1", To = "part1.GND", Color = "black" });
        canvas.SetProject(canvas.Project);
        Assert.True(view.SetProgram(canvas.Project.Part("uno"), "idle.S", "loop: rjmp loop", null));
        view.Run();
        view.Runner!.Advance(10);
        Assert.Equal(2.5, canvas.Run!.Volts(new PinRef("part1", "OUT")), 2);
        view.Stop();
        Assert.Contains("\"packages\"", view.ProjectJson(""), StringComparison.Ordinal);

        canvas.Select(placed);
        Gui.Settle();
        Gui.Screenshot(window, "part-placed");
        var inside = view.OpenPartDesign(canvas.Project.Packages![0]);
        try
        {
            Gui.Settle();
            Assert.Equal(["bb", "r1", "r2"], inside.View.Board.Project.Parts.Select(part => part.Id));
            Assert.Equal("half divider.ubpart - uBoardSim", inside.Title);
        }
        finally
        {
            inside.Close();
            Gui.Settle();
        }

        // The part file imports into My parts, replacing the earlier copy.
        Assert.True(view.ImportPart("half divider.ubpart", view.MyParts[0].ToJson()));
        Assert.Single(view.MyParts);
        Assert.False(view.ImportPart("plain.ubsim", new Project().ToJson()));
    });

    [Fact(DisplayName = "App: a packaged part's front panel shows its button and LED; clicking the button lights the LED")]
    public void FrontPanel() => Gui.Run(window =>
    {
        var view = window.View;
        // A pushbutton that lights an LED through a resistor, from the part's VCC to GND; the button and the LED are on
        // the front panel.
        Assert.True(view.ImportPart("button lamp.ubpart", """
            {
              "format": 1,
              "parts": [
                { "id": "sw", "type": "pushbutton", "x": 0, "y": 0 },
                { "id": "led", "type": "led", "x": 5, "y": 0, "legs": { "A": { "x": 5, "y": 0 }, "K": { "x": 6, "y": 0 } }, "params": { "color": "green" } },
                { "id": "r", "type": "resistor", "x": 8, "y": 6, "legs": { "1": { "x": 8, "y": 6 }, "2": { "x": 12, "y": 6 } }, "params": { "ohms": 330 } }
              ],
              "wires": [
                { "from": "sw.3", "to": "r.1" },
                { "from": "r.2", "to": "led.A" }
              ],
              "package": {
                "type": "part-button-lamp-00000a",
                "title": "Button lamp",
                "pins": [ { "name": "VCC", "net": "sw.1" }, { "name": "GND", "net": "led.K" } ],
                "panel": [ "sw", "led" ]
              }
            }
            """));
        var canvas = view.Board;
        canvas.BeginPlacing("part-button-lamp-00000a");
        var at = WindowPoint(window, new Point(45, 25));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Gui.Settle();
        var placed = Assert.Single(canvas.Project.Parts, part => part.Type.StartsWith("part-", StringComparison.Ordinal));
        canvas.Project.Wires.Add(new Wire { From = "uno.5V", To = $"{placed.Id}.VCC", Color = "red" });
        canvas.Project.Wires.Add(new Wire { From = "uno.GND1", To = $"{placed.Id}.GND", Color = "black" });
        canvas.SetProject(canvas.Project);
        Assert.True(view.SetProgram(canvas.Project.Part("uno"), "idle.S", "loop: rjmp loop", null));
        view.Run();
        view.Runner!.Advance(10);
        var run = canvas.Run!;
        Assert.False(run.Led($"{placed.Id}/led")!.IsOn);

        var panel = PartArt.PanelOf(canvas.Library.Definition(placed.Type))!;
        var button = WindowPoint(window, new Point(placed.X + 1 + panel.Offset.X, placed.Y + 1.5 + panel.Offset.Y));
        window.MouseMove(button);
        window.MouseDown(button, MouseButton.Left);
        view.Runner.Advance(10);
        Assert.True(run.Led($"{placed.Id}/led")!.IsOn);
        canvas.Select(placed);
        Gui.Settle();
        Gui.Screenshot(window, "front-panel");
        window.MouseUp(button, MouseButton.Left);
        view.Runner.Advance(10);
        Assert.False(run.Led($"{placed.Id}/led")!.IsOn);
        view.Stop();
    });

    [Fact(DisplayName = "App: a packaged board with two rows of pins straddles a breadboard and runs the program loaded for it")]
    public void BoardInTwoRows() => Gui.Run(window =>
    {
        var view = window.View;
        // An ATmega328P that drives the LED on the board from PB5, with four pins at the board's corners.
        Assert.True(view.ImportPart("chip board.ubpart", """
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "chip", "type": "atmega328p", "x": 10, "y": 4 },
                { "id": "r", "type": "resistor", "x": 0, "y": 20, "legs": { "1": { "x": 0, "y": 20 }, "2": { "x": 4, "y": 20 } }, "params": { "ohms": 330 } },
                { "id": "led", "type": "led", "x": 8, "y": 20, "legs": { "A": { "x": 8, "y": 20 }, "K": { "x": 9, "y": 20 } }, "params": { "color": "green" } }
              ],
              "wires": [ { "from": "chip.PB5", "to": "r.1" }, { "from": "r.2", "to": "led.A" }, { "from": "led.K", "to": "chip.GND" } ],
              "package": {
                "type": "part-chip-board-00000b",
                "title": "Chip board",
                "programmable": "chip",
                "pins": [ { "name": "VCC", "net": "chip.VCC" }, { "name": "GND", "net": "chip.GND" }, { "name": "D13", "net": "chip.PB5" }, { "name": "D8", "net": "chip.PB0" } ],
                "panel": [ "led" ],
                "panelPlaces": { "led": { "x": 4, "y": 2 } }
              }
            }
            """));
        var info = view.MyParts[0].Package!;
        info.Pins[0].At = new(0, 5);
        info.Pins[1].At = new(9, 5);
        info.Pins[2].At = new(9, 0);
        info.Pins[3].At = new(0, 0);
        var project = Project.FromJson($$"""
            {
              "format": 1,
              "parts": [ { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 }, { "id": "vcc", "type": "dc-supply", "x": 70, "y": 4, "params": { "volts": 5 } },
                { "id": "b1", "type": "{{info.Type}}", "x": 10, "y": 4 } ],
              "wires": [ { "from": "vcc.+", "to": "b1.VCC" }, { "from": "vcc.-", "to": "b1.GND" } ]
            }
            """);
        project.Packages = [view.MyParts[0]];
        view.Show(project, "two rows.ubsim", null);
        var canvas = view.Board;
        Gui.Settle();
        Assert.Empty(canvas.Nets!.UnconnectedLegs);
        Assert.False(canvas.Nets.Connected(new PinRef("b1", "VCC"), new PinRef("b1", "D8")));
        var board = canvas.Project.Part("b1");
        Assert.True(view.SetProgram(board, "on.S", "sbi 0x04, 5\nsbi 0x05, 5\nloop: rjmp loop", null));
        view.Run();
        view.Runner!.Advance(100);
        Assert.True(canvas.Run!.Led("b1/led")!.IsOn);
        canvas.Select(board);
        Gui.Settle();
        Gui.Screenshot(window, "board-two-rows");
        view.Stop();
    });

    /// <summary>An Uno program that sends each array of bytes as one I2C write (START, the bytes, STOP) at 100 kHz,
    /// then loops.</summary>
    private static string I2cWrites(params int[][] transfers)
    {
        var steps = new System.Text.StringBuilder();
        foreach (int[] transfer in transfers)
        {
            steps.AppendLine("ldi r16, 0xA4").AppendLine("call go");
            foreach (int value in transfer)
            {
                steps.AppendLine($"ldi r16, {value & 0xFF}").AppendLine("sts 0xBB, r16").AppendLine("ldi r16, 0x84")
                    .AppendLine("call go");
            }
            steps.AppendLine("call stop");
        }
        return $"""
                  ldi r16, 72
                  sts 0xB8, r16
            {steps}
            done: rjmp done
            go:   sts 0xBC, r16
            wait: lds r16, 0xBC
                  sbrs r16, 7
                  rjmp wait
                  ret
            stop: ldi r16, 0x94
                  sts 0xBC, r16
            held: lds r16, 0xBC
                  sbrc r16, 4
                  rjmp held
                  ret
            """;
    }

    [Fact(DisplayName = "App: an Uno writes text to an I2C LCD and a pattern to an SSD1306 OLED, and both show it")]
    public void I2cDisplays() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 30 },
                { "id": "lcd1", "type": "lcd1602-i2c", "x": 2, "y": 22 },
                { "id": "oled1", "type": "ssd1306", "x": 40, "y": 22 },
                { "id": "sensor1", "type": "mpu6050", "x": 40, "y": 8 }
              ],
              "wires": [
                { "from": "lcd1.VCC", "to": "uno.5V", "color": "red" },
                { "from": "lcd1.GND", "to": "uno.GND1", "color": "black" },
                { "from": "lcd1.SDA", "to": "uno.A4", "color": "blue" },
                { "from": "lcd1.SCL", "to": "uno.A5", "color": "yellow" },
                { "from": "oled1.VCC", "to": "uno.5V", "color": "red" },
                { "from": "oled1.GND", "to": "uno.GND2", "color": "black" },
                { "from": "oled1.SDA", "to": "uno.A4", "color": "blue" },
                { "from": "oled1.SCL", "to": "uno.A5", "color": "yellow" }
              ]
            }
            """);
        view.Show(project, "i2c displays.ubsim", null);
        // LiquidCrystal_I2C's bytes: each 4-bit half on P4 to P7 with the backlight (P3) and RS (P0), E (P2) high then low.
        var lcd = new List<int> { 0x27 << 1 };
        void Half(int half, bool rs) => lcd.AddRange([half << 4 | 0x0C | (rs ? 1 : 0), half << 4 | 0x08 | (rs ? 1 : 0)]);
        void Byte(int value, bool rs)
        {
            Half(value >> 4, rs);
            Half(value & 0x0F, rs);
        }
        foreach (int half in new[] { 3, 3, 3, 2 })
        {
            Half(half, false);
        }
        foreach (int command in new[] { 0x28, 0x0C, 0x01, 0x06 })
        {
            Byte(command, false);
            // Bytes that leave E low, about 90 us each, wait for the clear's 1.52 ms.
            lcd.AddRange(Enumerable.Repeat(0x08, 0x01 == command ? 20 : 0));
        }
        foreach (char c in "Hello, I2C!")
        {
            Byte(c, true);
        }
        Byte(0xC0, false);
        foreach (char c in "uBoardSim")
        {
            Byte(c, true);
        }
        // The OLED: set up horizontal addressing over the whole glass, then a frame around it and a filled block.
        int[] oledSetup = [0x3C << 1, 0x00, 0xAE, 0x20, 0x00, 0x21, 0, 127, 0x22, 0, 7, 0xA1, 0xC8, 0x8D, 0x14, 0xAF];
        var frame = new List<int> { 0x3C << 1, 0x40 };
        for (int page = 0; 8 > page; ++page)
        {
            for (int column = 0; 128 > column; ++column)
            {
                int value = 0 == column || 127 == column ? 0xFF : 0;
                value |= 0 == page ? 0x01 : 0;
                value |= 7 == page ? 0x80 : 0;
                value |= page is 3 or 4 && column is >= 40 and < 88 ? 0xFF : 0;
                frame.Add(value);
            }
        }
        Assert.True(view.SetProgram(project.Part("uno"), "displays.S", I2cWrites([.. lcd], oledSetup, [.. frame]), null));
        view.Run();
        view.Runner!.Advance(300);
        var run = view.Board.Run!;
        var text = run.Part<UBoardSim.Circuit.Simulation.CharacterLcdState>("lcd1")!;
        Assert.Equal("Hello, I2C!", new string(Enumerable.Range(0, 11).Select(i => (char)text.Lcd.CharacterAt(0, i)).ToArray()));
        Assert.Equal((byte)'u', text.Lcd.CharacterAt(1, 0));
        var oled = run.Part<UBoardSim.Components.Ssd1306>("oled1")!;
        Assert.True(oled.Pixel(0, 30));
        Assert.True(oled.Pixel(60, 30));
        Assert.False(oled.Pixel(20, 30));
        view.Board.Select(project.Part("sensor1"));
        Gui.Settle();
        Gui.Screenshot(window, "i2c-displays");
        view.Stop();
    });

    [Fact(DisplayName = "App: an Uno fills a block on an ILI9341 and lights a MAX7219 matrix over SPI; the touch screen and the RFID reader take clicks")]
    public void SpiDisplays() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 40 },
                { "id": "tft", "type": "ili9341-cap-touch", "x": 4, "y": 34 },
                { "id": "matrix", "type": "max7219-matrix", "x": 30, "y": 34, "params": { "chain": 2 } },
                { "id": "rfid", "type": "rfid-rc522", "x": 36, "y": 64 }
              ],
              "wires": [
                { "from": "tft.VCC", "to": "uno.5V", "color": "red" },
                { "from": "tft.GND", "to": "uno.GND1", "color": "black" },
                { "from": "tft.CS", "to": "uno.D10", "color": "orange" },
                { "from": "tft.RST", "to": "uno.5V", "color": "red" },
                { "from": "tft.DC", "to": "uno.D8", "color": "white" },
                { "from": "tft.MOSI", "to": "uno.D11", "color": "blue" },
                { "from": "tft.SCK", "to": "uno.D13", "color": "yellow" },
                { "from": "tft.LED", "to": "uno.5V", "color": "red" },
                { "from": "tft.SDA", "to": "uno.A4", "color": "green" },
                { "from": "tft.SCL", "to": "uno.A5", "color": "green" },
                { "from": "matrix.VCC", "to": "uno.5V", "color": "red" },
                { "from": "matrix.GND", "to": "uno.GND2", "color": "black" },
                { "from": "matrix.DIN", "to": "uno.D11", "color": "blue" },
                { "from": "matrix.CLK", "to": "uno.D13", "color": "yellow" },
                { "from": "matrix.CS", "to": "uno.D9", "color": "orange" }
              ]
            }
            """);
        view.Show(project, "spi displays.ubsim", null);
        // SPI as master at f/4; D8 (DC), D9 (matrix CS), D10 (TFT CS) outputs. The TFT: reset, wake, MADCTL 0x48,
        // 16-bit color, display on, a 60 x 80 window at (90, 120), and 4800 red pixels. The matrix: wake, scan all
        // rows, and a diagonal on matrix 0 and a box edge on matrix 1.
        string program = """
                  ldi r16, 0x2F
                  out 0x04, r16
                  sbi 0x05, 1
                  sbi 0x05, 2
                  ldi r16, 0x50
                  out 0x2C, r16
                  cbi 0x05, 2
                  ldi r16, 0x01
                  rcall cmd
                  ldi r16, 0x11
                  rcall cmd
                  ldi r16, 0x36
                  rcall cmd
                  ldi r16, 0x48
                  rcall dat
                  ldi r16, 0x3A
                  rcall cmd
                  ldi r16, 0x55
                  rcall dat
                  ldi r16, 0x29
                  rcall cmd
                  ldi r16, 0x2A
                  rcall cmd
                  ldi r16, 0
                  rcall dat
                  ldi r16, 90
                  rcall dat
                  ldi r16, 0
                  rcall dat
                  ldi r16, 149
                  rcall dat
                  ldi r16, 0x2B
                  rcall cmd
                  ldi r16, 0
                  rcall dat
                  ldi r16, 120
                  rcall dat
                  ldi r16, 0
                  rcall dat
                  ldi r16, 199
                  rcall dat
                  ldi r16, 0x2C
                  rcall cmd
                  ldi r24, lo8(4800)
                  ldi r25, hi8(4800)
            fill: ldi r16, 0xF8
                  rcall dat
                  ldi r16, 0x00
                  rcall dat
                  sbiw r24, 1
                  brne fill
                  sbi 0x05, 2
                  ldi r20, 0x0C
                  ldi r21, 1
                  rcall both
                  ldi r20, 0x0B
                  ldi r21, 7
                  rcall both
                  ldi r20, 1
                  ldi r21, 0x80
            rows: rcall both
                  lsr r21
                  inc r20
                  cpi r20, 9
                  brne rows
            done: rjmp done
            both: cbi 0x05, 1
                  mov r16, r20
                  rcall spi
                  mov r16, r21
                  ori r16, 0x81
                  rcall spi
                  mov r16, r20
                  rcall spi
                  mov r16, r21
                  rcall spi
                  sbi 0x05, 1
                  ret
            cmd:  cbi 0x05, 0
                  rjmp spi
            dat:  sbi 0x05, 0
            spi:  out 0x2E, r16
            busy: in r17, 0x2D
                  sbrs r17, 7
                  rjmp busy
                  ret
            """;
        Assert.True(view.SetProgram(project.Part("uno"), "spi.S", program, null));
        view.Run();
        view.Runner!.Advance(200);
        var run = view.Board.Run!;
        var screen = run.Part<UBoardSim.Components.St7789Display>("tft")!;
        Assert.Equal(0xFF0000, screen.GetPixel(100, 150));
        Assert.Equal(0, screen.GetPixel(20, 20));
        var chain = run.Part<UBoardSim.Components.Max7219Chain>("matrix")!;
        Assert.True(chain.Lit(0, 3, 3)); // matrix 0: the diagonal
        Assert.False(chain.Lit(0, 3, 4));
        Assert.True(chain.Lit(1, 3, 0)); // matrix 1: the diagonal and the left and right columns
        Assert.True(chain.Lit(1, 3, 7));

        // Holding the mouse on the TFT touches it; the RFID reader's click holds the card at it.
        Gui.Settle();
        var touch = run.Simulation.TouchScreen("tft")!;
        var glass = PartArt.TftGlass;
        var at = WindowPoint(window, new Point(4 + glass.X + glass.Width / 4, 34 + glass.Y + glass.Height / 4));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        Assert.NotNull(touch.Touch);
        Assert.InRange(touch.Touch!.Value.X, 175, 185); // 239 - 60
        Assert.InRange(touch.Touch!.Value.Y, 235, 245); // 319 - 80
        var rfid = WindowPoint(window, new Point(40, 50));
        window.MouseUp(at, MouseButton.Left);
        Assert.Null(touch.Touch);
        window.MouseDown(rfid, MouseButton.Left);
        window.MouseUp(rfid, MouseButton.Left);
        Assert.True(run.Part<UBoardSim.Circuit.Simulation.RfidControls>("rfid")!.Reader.CardPresent);
        view.Runner.Advance(20);
        Gui.Settle();
        Gui.Screenshot(window, "spi-displays");
        view.Stop();
    });

    [Fact(DisplayName = "App: an Uno fills a 2.9 in e-paper display with a checkerboard; it turns through grays to paper white and black, and the next run starts with it")]
    public void EpaperDisplay() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 40 },
                { "id": "epd", "type": "epaper-29", "x": 10, "y": 34 }
              ],
              "wires": [
                { "from": "epd.VCC", "to": "uno.5V", "color": "red" },
                { "from": "epd.GND", "to": "uno.GND1", "color": "black" },
                { "from": "epd.DIN", "to": "uno.D11", "color": "blue" },
                { "from": "epd.CLK", "to": "uno.D13", "color": "yellow" },
                { "from": "epd.CS", "to": "uno.D10", "color": "orange" },
                { "from": "epd.DC", "to": "uno.D8", "color": "green" },
                { "from": "epd.RST", "to": "uno.D9", "color": "white" },
                { "from": "epd.BUSY", "to": "uno.D7", "color": "purple" }
              ]
            }
            """);
        view.Show(project, "e-paper.ubsim", null);
        // SPI as master at f/4 with RST high. After 20 ms: the pattern of 64 x 64 steps, black first, in the black and white RAM; the
        // sources from S8; the temperature register at 100 for the panel's fast waveform; and the update.
        string program = """
                  ldi r16, 0x2F
                  out 0x04, r16
                  sbi 0x05, 1
                  sbi 0x05, 2
                  ldi r16, 0x50
                  out 0x2C, r16
                  ldi r20, 100
            wait: dec r21
                  brne wait
                  dec r22
                  brne wait
                  dec r20
                  brne wait
                  ldi r16, 0x47
                  rcall cmd
                  ldi r16, 0x33
                  rcall dat
                  ldi r16, 0x21
                  rcall cmd
                  ldi r16, 0x00
                  rcall dat
                  ldi r16, 0x80
                  rcall dat
                  ldi r16, 0x1A
                  rcall cmd
                  ldi r16, 100
                  rcall dat
                  ldi r16, 0x22
                  rcall cmd
                  ldi r16, 0xD7
                  rcall dat
                  ldi r16, 0x20
                  rcall cmd
            done: rjmp done
            cmd:  cbi 0x05, 0
                  rjmp send
            dat:  sbi 0x05, 0
            send: sbic 0x09, 7
                  rjmp send
                  cbi 0x05, 2
                  out 0x2E, r16
            busy: in r17, 0x2D
                  sbrs r17, 7
                  rjmp busy
                  sbi 0x05, 2
                  ret
            """;
        Assert.True(view.SetProgram(project.Part("uno"), "epaper.S", program, null));
        int Shown(int x, int y)
        {
            using var buffer = view.Board.Run!.ScreenImage("epd")!.Lock();
            return System.Runtime.InteropServices.Marshal.ReadInt32(buffer.Address + (y + 1) * buffer.RowBytes + (x + 1) * 4) & 0xFF;
        }
        int white = (int)(UBoardSim.App.Drawing.RunState.PaperColor(0) & 0xFF), black = (int)(UBoardSim.App.Drawing.RunState.PaperColor(1) & 0xFF);
        Assert.InRange(white, 200, 240);
        Assert.InRange(black, 40, 90);
        view.Run();
        var display = view.Board.Run!.Part<UBoardSim.Components.Ssd1680>("epd")!;
        Assert.Equal(white, Shown(100, 10));
        while (!display.Busy) view.Runner!.Advance(10);
        while (0.4f > display.Glass.Blackness(100, 10)) view.Runner!.Advance(10); // on its way to black and back
        view.Board.Run!.Refresh();
        Assert.InRange(Shown(100, 10), black + 10, white - 10);
        Gui.Screenshot(window, "epaper-updating");
        view.Runner!.Advance(1500);
        Assert.False(display.Busy);
        view.Board.Run!.Refresh();
        Assert.Equal([black, white, white, black], new[] { Shown(10, 10), Shown(100, 10), Shown(10, 70), Shown(100, 70) });

        // The window draws it, upright above the pins, with the first pixel at the top left.
        Gui.Settle();
        Gui.Screenshot(window, "epaper");
        var glass = PartArt.EpaperGlass;
        int Drawn(double x, double y) => Gui.GreenAt(window, WindowPoint(window,
            new Point(10 + glass.X + glass.Width * x / 128, 34 + glass.Y + glass.Height * y / 296)));
        Assert.Equal(black, Drawn(32, 32));
        Assert.Equal(white, Drawn(96, 32));
        Assert.Equal(white, Drawn(32, 96));
        Assert.Equal(black, Drawn(96, 96));
        view.Stop();
        view.Run();
        Assert.Equal(black, Shown(10, 10));
        view.Stop();
    });

    [Fact(DisplayName = "App: an Uno drives a servo and a NeoPixel; the timed parts draw, and the infrared remote's buttons take clicks")]
    public void TimedParts() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 40 },
                { "id": "servo1", "type": "servo", "x": 2, "y": 34 },
                { "id": "pixel1", "type": "neopixel", "x": 16, "y": 34 },
                { "id": "ring1", "type": "led-ring", "x": 24, "y": 34, "params": { "pixels": 12 } },
                { "id": "display1", "type": "tm1637-7segment", "x": 44, "y": 34 },
                { "id": "us1", "type": "hc-sr04", "x": 8, "y": 22 },
                { "id": "dht1", "type": "dht22", "x": 24, "y": 22 },
                { "id": "t1", "type": "ds18b20", "x": 30, "y": 22 },
                { "id": "ir1", "type": "ir-receiver", "x": 36, "y": 22 },
                { "id": "remote1", "type": "ir-remote", "x": 60, "y": 20 },
                { "id": "driver1", "type": "a4988", "x": 40, "y": 8 },
                { "id": "motor1", "type": "stepper-motor", "x": 54, "y": 60 },
                { "id": "hx1", "type": "hx711", "x": 2, "y": 10 },
                { "id": "matrix1", "type": "neopixel-matrix", "x": 12, "y": 10, "params": { "rows": 4, "columns": 4 } }
              ],
              "wires": [
                { "from": "servo1.V+", "to": "uno.5V", "color": "red" },
                { "from": "servo1.GND", "to": "uno.GND1", "color": "black" },
                { "from": "servo1.PWM", "to": "uno.D9", "color": "orange" },
                { "from": "pixel1.VDD", "to": "uno.5V", "color": "red" },
                { "from": "pixel1.VSS", "to": "uno.GND2", "color": "black" },
                { "from": "pixel1.DIN", "to": "uno.D2", "color": "green" },
                { "from": "ir1.VCC", "to": "uno.5V", "color": "red" },
                { "from": "ir1.GND", "to": "uno.GND2", "color": "black" }
              ]
            }
            """);
        view.Show(project, "timed parts.ubsim", null);
        foreach (var part in project.Parts)
        {
            view.Board.Select(part);
            Gui.Settle();
        }
        view.Board.Select(null);
        // A NeoPixel color (green 0x00, red 0x40, blue 0xC0), then servo pulses of 2 ms (141°) every 10 ms.
        string program = """
                  sbi 0x0A, 2
                  sbi 0x04, 1
                  ldi r20, 0x00
                  ldi r21, 0x40
                  ldi r22, 0xC0
                  ldi r18, 24
            bit:  sbi 0x0B, 2
                  sbrs r20, 7
                  rjmp zero
                  nop
                  nop
                  nop
                  nop
                  nop
                  nop
                  nop
                  nop
                  nop
            zero: cbi 0x0B, 2
                  lsl r22
                  rol r21
                  rol r20
                  dec r18
                  brne bit
            loop: sbi 0x05, 1
                  ldi r24, lo8(8000)
                  ldi r25, hi8(8000)
            high: sbiw r24, 1
                  brne high
                  cbi 0x05, 1
                  ldi r24, lo8(32000)
                  ldi r25, hi8(32000)
            low:  sbiw r24, 1
                  brne low
                  rjmp loop
            """;
        Assert.True(view.SetProgram(project.Part("uno"), "timed.S", program, null));
        view.Run();
        view.Runner!.Advance(150);
        var run = view.Board.Run!;
        Assert.Equal(0x4000C0, run.Part<UBoardSim.Circuit.Simulation.NeoPixelChain>("pixel1")!.Color(0));
        Assert.InRange(run.Part<UBoardSim.Circuit.Simulation.ServoMotor>("servo1")!.Angle, 139, 143);

        // A click on the remote's PLAY button sends a frame to the receiver. (The runner may run on while the window
        // handles the click, past the frame's end, so the test counts frames rather than watching DAT.)
        Gui.Settle();
        int play = UBoardSim.Circuit.Modules.ModuleCatalog.RemoteButtons.ToList().FindIndex(button => "PLAY" == button.Label);
        var key = PartArt.RemoteButton(play);
        var at = WindowPoint(window, new Point(60 + key.Center.X, 20 + key.Center.Y));
        var receiver = run.Part<UBoardSim.Circuit.Simulation.InfraredReceiver>("ir1")!;
        Assert.Equal(0, receiver.FramesSent);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Assert.Equal(1, receiver.FramesSent);
        view.Runner.Advance(2);
        Gui.Settle();
        Gui.Screenshot(window, "timed-parts");
        view.Stop();
    });

    [Fact(DisplayName = "App: the Tic-Tac-Toe sketch runs in the example; clicking keys plays a move")]
    public void TicTacToeRuns()
    {
        string? hex = Environment.GetEnvironmentVariable("UBOARDSIM_TICTACTOE_HEX");
        Assert.SkipUnless(null != hex && File.Exists(hex), "UBOARDSIM_TICTACTOE_HEX does not name a built HEX file.");
        Gui.Run(window => PlayTicTacToe(window, hex!));
    }

    private static void PlayTicTacToe(MainWindow window, string hex)
    {
        var view = window.View;
        view.OpenExample();
        Gui.Settle();
        var canvas = view.Board;
        Assert.True(view.SetProgram(canvas.Project.Part("uno"), "sketch.hex", File.ReadAllText(hex!), null));
        view.Run();
        view.Runner!.Advance(2000);
        var run = canvas.Run!;
        Assert.Equal('0', run.Digit("digit")!.Digit);
        Assert.True(run.Led("led_red")!.IsOn);
        Assert.Contains("new-game", view.SerialText);

        // Click 1 (select the top-left cell), then 0 (place).
        var keypad = canvas.Project.Part("keypad");
        foreach (var (row, column) in new[] { (0, 0), (3, 1) })
        {
            var grid = PartArt.KeypadKey(row, column).Center.Transform(BreadboardCanvas.PartMatrix(keypad));
            var at = WindowPoint(window, grid);
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            view.Runner.Advance(60);
            window.MouseUp(at, MouseButton.Left);
            view.Runner.Advance(60);
        }
        Assert.Equal('1', run.Digit("digit")!.Digit);
        Assert.True(run.Led("led_green")!.IsOn);
        Assert.Contains("place", view.SerialText);
        Gui.Screenshot(window, "tic-tac-toe-running");
        view.Stop();
    }

    [Fact(DisplayName = "App: the schematic shows each part once, with pins labeled by net; moving a symbol is undone like an edit")]
    public void Schematic() => Gui.Run(window =>
    {
        var view = window.View;
        view.OpenExample();
        view.ShowingSchematic = true;
        Gui.Settle();
        var schematic = view.SchematicView;
        var layout = schematic.Layout!;
        Assert.Equal(view.Board.Project.Parts.Count(part => !part.Type.StartsWith("breadboard", StringComparison.Ordinal)),
            layout.Symbols.Count);
        Assert.Equal("D13", layout.NetName(new PinRef("uno", "D13")));
        Assert.Equal("D2", layout.NetName(new PinRef("keypad", "R1")));
        Assert.Equal("GND", layout.NetName(new PinRef("digit", "COM")));
        Assert.Equal("5V", layout.NetName(new PinRef("decoder", "VDD")));
        Assert.Equal(layout.NetName(new PinRef("decoder", "a")), layout.NetName(new PinRef("r_a", "1")));
        Assert.StartsWith("N", layout.NetName(new PinRef("decoder", "a")));
        Assert.Null(layout.NetName(new PinRef("digit", "DP")));
        // The board shows only its connected pins.
        var board = layout.Symbols.Single(symbol => "uno" == symbol.Part.Id);
        Assert.Contains(board.Pins, pin => "D13" == pin.Name);
        Assert.DoesNotContain(board.Pins, pin => "D12" == pin.Name);
        Gui.Screenshot(window, "schematic");

        // Drag the decoder's symbol by its title.
        var decoder = layout.Symbols.Single(symbol => "decoder" == symbol.Part.Id);
        var from = layout.Places["decoder"] + new Vector(4, 1);
        var start = schematic.TranslatePoint(schematic.ToScreen(from), window)!.Value;
        var end = schematic.TranslatePoint(schematic.ToScreen(from + new Vector(10, 6)), window)!.Value;
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove((start + end) / 2, RawInputModifiers.LeftMouseButton);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        Gui.Settle();
        Assert.Equal("decoder", view.Board.SelectedPart?.Id);
        Assert.True(view.Board.Project.SchematicPlaces!.ContainsKey("decoder"));
        Assert.Equal(layout.Places["decoder"].X + 10, schematic.Layout!.Places["decoder"].X, 0);
        view.Undo();
        Assert.False(view.Board.Project.SchematicPlaces?.ContainsKey("decoder") ?? false);
        Assert.NotNull(decoder);
    });

    [Fact(DisplayName = "App: the Mega and the Nano are in the parts list; a Nano placed across the gap has every leg in a hole")]
    public void MoreBoards() => Gui.Run(window =>
    {
        var view = window.View;
        var canvas = view.Board;
        foreach (var part in canvas.Project.Parts.Where(part => "arduino-uno-r3" == part.Type).ToList())
        {
            canvas.Select(part);
            canvas.DeleteSelection();
        }
        canvas.BeginPlacing("arduino-nano");
        var at = WindowPoint(window, new Point(30, 4));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        canvas.BeginPlacing("arduino-mega-2560");
        at = WindowPoint(window, new Point(0, 20));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Gui.Settle();
        Assert.NotNull(canvas.Project.TryPart("nano1"));
        Assert.NotNull(canvas.Project.TryPart("mega1"));
        Assert.DoesNotContain(canvas.Nets!.UnconnectedLegs, leg => "nano1" == leg.Part);
        Assert.True(canvas.Nets!.Connected(new PinRef("nano1", "D13"), new PinRef("bb", "a45")));
        canvas.FitToView();
        Gui.Screenshot(window, "mega-and-nano");
    });

    [Fact(DisplayName = "App: dragging a wire adds a bend; dragging the bend moves it; double-clicking it removes it")]
    public void WireBends() => Gui.Run(window =>
    {
        var canvas = window.View.Board;
        Drag(window, new Point(30, 0), new Point(40, 0)); // a31 to a41
        var wire = Assert.Single(canvas.Project.Wires);
        // The wire runs along row a, over holes; grab it between holes, where no pin is near.
        Drag(window, new Point(34.5, 0.2), new Point(35, 6));
        Assert.Equal([new GridPoint(35, 6)], wire.Bends!);
        Drag(window, new Point(35, 6), new Point(37, 6));
        Assert.Equal([new GridPoint(37, 6)], wire.Bends!);
        Assert.Equal("bb.a31", wire.From);
        window.View.Undo();
        Assert.Equal([new GridPoint(35, 6)], canvas.Project.Wires.Single().Bends!);
        window.View.Redo();
        canvas.Select(null, canvas.Project.Wires.Single());
        var at = WindowPoint(window, new Point(37, 6));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Gui.Settle();
        Assert.Null(canvas.Project.Wires.Single().Bends);
    });

    [Fact(DisplayName = "App: saving adds a timestamped version note to the file's running list, a blank note adds none, undo keeps them, and File > Version notes lists them")]
    public void VersionNotes() => Gui.Run(window =>
    {
        var view = window.View;
        var earlier = new DateTimeOffset(2026, 9, 1, 9, 0, 0, TimeSpan.Zero);
        var project = Project.FromJson(window.View.Board.Project.ToJson());
        project.Notes = [new VersionNote { Saved = earlier, Text = "Week 1: the LED" }];
        view.Show(project, "lab.ubsim", null);
        Assert.Single(view.VersionNotes);
        var before = DateTimeOffset.Now;
        var saved = Project.FromJson(view.ProjectJson("  Week 2: added the button  "));
        Assert.Equal(["Week 1: the LED", "Week 2: added the button"], saved.Notes!.Select(note => note.Text));
        Assert.Equal(earlier, saved.Notes![0].Saved);
        Assert.InRange(saved.Notes![1].Saved, before.AddSeconds(-1), DateTimeOffset.Now.AddSeconds(1));
        Assert.Equal(2, Project.FromJson(view.ProjectJson("")).Notes!.Count);
        Drag(window, new Point(30, 0), new Point(40, 0));
        view.Undo();
        Assert.Equal(2, Project.FromJson(view.ProjectJson("")).Notes!.Count);
        view.ShowVersionNotes();
        Gui.Settle();
        var messages = window.GetVisualDescendants().OfType<ListBox>().First(list => "MessageList" == list.Name);
        var lines = messages.Items.OfType<string>().ToList();
        Assert.Contains(lines, line => line.EndsWith("  Week 1: the LED", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.EndsWith("  Week 2: added the button", StringComparison.Ordinal));

        // The bar Save shows: Enter saves with the note typed, Escape cancels the save.
        var bar = window.GetVisualDescendants().OfType<Border>().First(border => "SaveNoteBar" == border.Name);
        var box = window.GetVisualDescendants().OfType<TextBox>().First(text => "SaveNoteText" == text.Name);
        var asked = view.AskVersionNote();
        Gui.Settle();
        Assert.True(bar.IsVisible);
        Assert.Contains("Week 2: added the button", box.PlaceholderText);
        box.Text = "Week 3: the buzzer";
        Gui.Screenshot(window, "version-note");
        box.Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Gui.Settle();
        Assert.True(asked.IsCompleted);
        Assert.Equal("Week 3: the buzzer", asked.Result);
        Assert.False(bar.IsVisible);
        var cancelled = view.AskVersionNote();
        Gui.Settle();
        box.Focus();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Gui.Settle();
        Assert.Null(cancelled.Result);
    });

    [Fact(DisplayName = "App: Shift and drag moves a whole wire, its ends to the holes under them and its bends with it; an arrow key moves it one hole; undo puts it back")]
    public void MoveWholeWire() => Gui.Run(window =>
    {
        var canvas = window.View.Board;
        Drag(window, new Point(30, 0), new Point(40, 0)); // a31 to a41
        var wire = Assert.Single(canvas.Project.Wires);
        Drag(window, new Point(34.5, 0.2), new Point(35, 6));
        Assert.Equal([new GridPoint(35, 6)], wire.Bends!);
        void ShiftDrag(Point fromGrid, Point toGrid)
        {
            var from = WindowPoint(window, fromGrid);
            var to = WindowPoint(window, toGrid);
            window.MouseMove(from, RawInputModifiers.Shift);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove((from + to) / 2, RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.Shift);
            Gui.Settle();
        }
        // Grab the first segment, between holes, and move two holes right and three rows down: row a to row d.
        ShiftDrag(new Point(32.5, 3.2), new Point(34.5, 6.2));
        Assert.Equal("bb.d33", wire.From);
        Assert.Equal("bb.d43", wire.To);
        Assert.Equal([new GridPoint(37, 9)], wire.Bends!);
        // Far off the breadboard, no hole is under the ends: the wire stays where it last was.
        ShiftDrag(new Point(34.5, 6.2), new Point(34.5, -40));
        Assert.Equal("bb.d33", wire.From);
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Gui.Settle();
        Assert.Equal("bb.d34", wire.From);
        Assert.Equal("bb.d44", wire.To);
        Assert.Equal([new GridPoint(38, 9)], wire.Bends!);
        window.View.Undo();
        window.View.Undo();
        var restored = canvas.Project.Wires.Single();
        Assert.Equal("bb.a31", restored.From);
        Assert.Equal([new GridPoint(35, 6)], restored.Bends!);
    });

    [Fact(DisplayName = "App: the parts list groups the catalog's 74LS and CD4000 chips, diodes, and transistors and filters by search; a placed chip shows its number")]
    public void PartsCatalog() => Gui.Run(window =>
    {
        var view = window.View;
        var palette = window.GetVisualDescendants().OfType<ListBox>().First(list => "Palette" == list.Name);
        var titles = palette.Items.OfType<ListBoxItem>().Select(item => item.Content as string).ToList();
        Assert.Contains("74LS TTL", titles);
        Assert.Contains("CD4000 CMOS", titles);
        Assert.True(titles.IndexOf("74LS04 hex inverter") < titles.IndexOf("74LS10 triple 3-input NAND"));
        Assert.True(titles.IndexOf("74LS74 dual D flip-flop with preset and clear") < titles.IndexOf("74LS112 dual JK flip-flop with preset and clear"));
        var filter = window.GetVisualDescendants().OfType<TextBox>().First(box => "PaletteFilter" == box.Name);
        filter.Text = "flip-flop";
        Gui.Settle();
        var shown = palette.Items.OfType<ListBoxItem>().Where(item => item.IsEnabled).Select(item => (string)item.Content!).ToList();
        Assert.NotEmpty(shown);
        Assert.All(shown, title => Assert.Contains("flip-flop", title));

        var canvas = view.Board;
        Assert.Contains("Diodes", titles);
        Assert.Contains("Transistors", titles);
        Assert.Contains("2N3904 NPN transistor, TO-92", titles);
        foreach (var (type, x) in new[] { ("74ls00", 10), ("cd4017", 22), ("74ls245", 36), ("2n3904", 50), ("2n2222a", 54), ("1n4148", 44), ("1n4733a", 58) })
        {
            canvas.BeginPlacing(type);
            var at = WindowPoint(window, new Point(x, 4));
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
        }
        Gui.Settle();
        Assert.Empty(canvas.Nets!.UnconnectedLegs.Where(leg => leg.Part.StartsWith('u')));
        Assert.True(canvas.Nets!.Connected(new PinRef("u1", "VCC"), new PinRef("bb", "a11")));
        foreach (var (type, x) in new[] { ("tip120", 6), ("2n7000", 12), ("c106b1", 18), ("kbp02m", 24), ("lm317t", 32), ("lm317lz", 38), ("lm336-2.5", 44) })
        {
            canvas.BeginPlacing(type);
            var at = WindowPoint(window, new Point(x, 12));
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
        }
        Gui.Settle();
        Gui.Screenshot(window, "catalog-breadboard");
        view.ShowingSchematic = true;
        Gui.Settle();
        view.SchematicView.FitToView();
        Gui.Screenshot(window, "catalog-schematic");
    });

    [Fact(DisplayName = "App: the logic analyzer records a checked pin while the design runs and draws its changes, and the meter reads the pin's average voltage and the resistor's current")]
    public void LogicAnalyzerRecords() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "r1", "type": "resistor", "x": 4, "y": 0, "legs": { "1": { "x": 4, "y": 0 }, "2": { "x": 8, "y": 0 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 8, "y": 1, "legs": { "A": { "x": 8, "y": 1 }, "K": { "x": 9, "y": 1 } } }
              ],
              "wires": [
                { "from": "uno.D13", "to": "bb.a5", "color": "yellow" },
                { "from": "uno.GND3", "to": "bb.tn6", "color": "black" },
                { "from": "bb.c10", "to": "bb.tn9", "color": "black" }
              ]
            }
            """);
        view.Show(project, "blink.ubsim", null);
        // D13 toggles every 4 * 250 + 4 cycles: about 63 µs at 16 MHz.
        Assert.True(view.SetProgram(project.Part("uno"), "blink.S", """
                sbi 0x04, 5
            loop:
                sbi 0x03, 5
                ldi r16, 250
            wait:
                nop
                dec r16
                brne wait
                rjmp loop
            """, null));
        var analyzer = view.Analyzer;
        view.ShowAnalyzer();
        analyzer.StartRecording();
        Assert.False(analyzer.Recording);
        view.Run();
        // Past the board's start-up delay.
        view.Runner!.Advance(100);
        analyzer.Poll();
        analyzer.Select("uno.D13");
        analyzer.StartRecording();
        Assert.True(analyzer.Recording);
        view.Runner!.Advance(2);
        analyzer.Poll();
        analyzer.StopRecording();
        var capture = analyzer.Capture!;
        Assert.Equal(["uno.D13"], capture.Channels);
        Assert.InRange(capture.EdgesOf(0).Count, 25, 35);
        Gui.Screenshot(window, "logic-analyzer");

        // Clear discards the recording; during a recording it starts a new one from now.
        analyzer.Clear();
        Assert.Null(analyzer.Capture);
        Assert.False(analyzer.Recording);
        analyzer.StartRecording();
        view.Runner!.Advance(1);
        analyzer.Clear();
        Assert.True(analyzer.Recording);
        Assert.Equal(0, analyzer.Capture!.EdgeCount);
        view.Runner!.Advance(2);
        analyzer.Poll();
        analyzer.StopRecording();
        Assert.InRange(analyzer.Capture!.EdgesOf(0).Count, 25, 35);
        capture = analyzer.Capture!;

        // The meter reads D13's average, about half its high level, and half the resistor's current.
        var meter = view.Meter;
        view.ShowMeter();
        meter.Red = "uno.D13";
        meter.Refresh();
        Assert.Equal("uno.GND3", meter.Black);
        view.Runner.Advance(10);
        meter.Refresh();
        Assert.StartsWith("2.", meter.Reading);
        Assert.EndsWith(" V", meter.Reading);
        meter.Current = true;
        meter.Refresh();
        Assert.Equal("r1", meter.Part);
        view.Runner.Advance(10);
        meter.Refresh();
        Assert.StartsWith("4.", meter.Reading);
        Assert.EndsWith(" mA", meter.Reading);
        Gui.Screenshot(window, "meter");
        meter.Resistance = true;
        meter.Red = "r1.1";
        meter.Black = "r1.2";
        meter.Refresh();
        Assert.EndsWith("0.0 Ω", meter.Reading);
        meter.Black = "uno.GND3";
        meter.Red = "uno.5V";
        meter.Refresh();
        Assert.Equal("OL", meter.Reading);
        view.Stop();
        analyzer.Poll();
        Assert.Same(capture, analyzer.Capture);

        // Stopped, the design's pins are listed, and Record arms the analyzer: the next run records from its start.
        analyzer.Poll();
        analyzer.StartRecording();
        Assert.True(analyzer.Armed);
        Assert.False(analyzer.Recording);
        view.Run();
        Assert.False(analyzer.Armed);
        Assert.True(analyzer.Recording);
        Assert.Equal(0, analyzer.Capture!.StartSeconds);
        view.Runner!.Advance(102);
        analyzer.Poll();
        analyzer.StopRecording();
        Assert.Equal(["uno.D13"], analyzer.Capture!.Channels);
        // The board's start-up delay, then D13's first rise, all in the recording.
        var (firstSeconds, firstLevel) = analyzer.Capture.EdgesOf(0)[0];
        Assert.InRange(firstSeconds, 0.06, 0.07);
        Assert.True(firstLevel);
        Assert.InRange(analyzer.Capture.EdgesOf(0).Count, 550, 630);
        view.Stop();

        // Record again arms; pressed once more, it takes the arming back.
        analyzer.StartRecording();
        Assert.True(analyzer.Armed);
        analyzer.Disarm();
        Assert.False(analyzer.Armed);
        view.Run();
        Assert.False(analyzer.Recording);
        view.Stop();
    });

    [Fact(DisplayName = "App: a 555 blinker on the breadboard, powered by a bench supply with no board, runs and blinks its LED")]
    public void Timer555Blinker() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "ps1", "type": "dc-supply", "x": 2, "y": -8, "params": { "volts": 9 } },
                { "id": "u1", "type": "ne555", "x": 10, "y": 4 },
                { "id": "r1", "type": "resistor", "x": 10, "y": 2, "legs": { "1": { "x": 10, "y": 2 }, "2": { "x": 11, "y": 2 } }, "params": { "ohms": 1000 } },
                { "id": "r2", "type": "resistor", "x": 11, "y": 3, "legs": { "1": { "x": 11, "y": 3 }, "2": { "x": 12, "y": 3 } }, "params": { "ohms": 10000 } },
                { "id": "c1", "type": "capacitor-electrolytic", "x": 12, "y": 1, "legs": { "+": { "x": 12, "y": 1 }, "-": { "x": 12, "y": -2 } }, "params": { "farads": 1e-5 } },
                { "id": "r3", "type": "resistor", "x": 12, "y": 9, "legs": { "1": { "x": 12, "y": 9 }, "2": { "x": 17, "y": 9 } }, "params": { "ohms": 470 } },
                { "id": "led1", "type": "led", "x": 17, "y": 10, "legs": { "A": { "x": 17, "y": 10 }, "K": { "x": 18, "y": 10 } } }
              ],
              "wires": [
                { "from": "ps1.+", "to": "bb.tp1", "color": "red" },
                { "from": "ps1.-", "to": "bb.tn1", "color": "black" },
                { "from": "bb.tp50", "to": "bb.bp50", "color": "red" },
                { "from": "bb.tn50", "to": "bb.bn50", "color": "black" },
                { "from": "bb.a11", "to": "bb.tp8", "color": "red" },
                { "from": "bb.j14", "to": "bb.bp11", "color": "red" },
                { "from": "bb.j11", "to": "bb.bn8", "color": "black" },
                { "from": "bb.h12", "to": "bb.a13", "color": "yellow" },
                { "from": "bb.j19", "to": "bb.bn14", "color": "black" }
              ]
            }
            """);
        view.Show(project, "blinker.ubsim", null);
        Assert.Empty(view.Board.Nets!.UnconnectedLegs);
        view.Run();
        Assert.NotNull(view.Runner);
        var led = view.Board.Run!.Led("led1")!;
        var samples = new List<bool>();
        for (int i = 0; 40 > i; ++i)
        {
            view.Runner!.Advance(10);
            samples.Add(led.IsOn);
        }
        // About 76 ms on and 69 ms off: both seen, with changes.
        Assert.Contains(true, samples);
        Assert.Contains(false, samples);
        Assert.InRange(samples.Zip(samples.Skip(1)).Count(pair => pair.First != pair.Second), 3, 8);
        Gui.Screenshot(window, "555-blinker");
        view.ShowingSchematic = true;
        Gui.Settle();
        view.SchematicView.FitToView();
        Gui.Screenshot(window, "555-schematic");
    });

    [Fact(DisplayName = "App: clicking a pushbutton holds it down for the program, and a potentiometer sets the voltage on A0")]
    public void PushbuttonAndPotentiometer() => Gui.Run(window =>
    {
        var view = window.View;
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "r1", "type": "resistor", "x": 4, "y": 0, "legs": { "1": { "x": 4, "y": 0 }, "2": { "x": 8, "y": 0 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 8, "y": 1, "legs": { "A": { "x": 8, "y": 1 }, "K": { "x": 9, "y": 1 } } },
                { "id": "sw1", "type": "pushbutton", "x": 19, "y": 4 },
                { "id": "pot1", "type": "potentiometer", "x": 30, "y": 0, "params": { "ohms": 10000, "position": 0.5 } }
              ],
              "wires": [
                { "from": "uno.D13", "to": "bb.a5", "color": "yellow" },
                { "from": "uno.GND3", "to": "bb.tn6", "color": "black" },
                { "from": "uno.5V", "to": "bb.tp6", "color": "red" },
                { "from": "bb.c10", "to": "bb.tn9", "color": "black" },
                { "from": "uno.D2", "to": "bb.a20", "color": "blue" },
                { "from": "bb.a22", "to": "bb.tn20", "color": "black" },
                { "from": "bb.c31", "to": "bb.tp27", "color": "red" },
                { "from": "bb.c33", "to": "bb.tn27", "color": "black" },
                { "from": "bb.c32", "to": "uno.A0", "color": "green" }
              ]
            }
            """);
        view.Show(project, "button.ubsim", null);
        Assert.Empty(view.Board.Nets!.UnconnectedLegs);
        // The LED follows the button on D2, read with its pull-up.
        Assert.True(view.SetProgram(project.Part("uno"), "button.S", """
            sbi 0x04, 5
            sbi 0x0B, 2
            loop:
            sbis 0x09, 2
            rjmp pressed
            cbi 0x05, 5
            rjmp loop
            pressed:
            sbi 0x05, 5
            rjmp loop
            """, null));
        view.Run();
        view.Runner!.Advance(50);
        var run = view.Board.Run!;
        Assert.False(run.Led("led1")!.IsOn);
        var at = WindowPoint(window, new Point(1, 1.5).Transform(BreadboardCanvas.PartMatrix(project.Part("sw1"))));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        view.Runner.Advance(20);
        Assert.True(run.Pushbutton("sw1")!.IsPressed);
        Assert.True(run.Led("led1")!.IsOn);
        Gui.Screenshot(window, "pushbutton-pressed");
        window.MouseUp(at, MouseButton.Left);
        view.Runner.Advance(20);
        Assert.False(run.Led("led1")!.IsOn);

        Assert.Equal(2.5, run.Volts(new PinRef("uno", "A0")), 2);
        run.Potentiometer("pot1")!.Position = 0.2;
        Assert.Equal(4.0, run.Volts(new PinRef("uno", "A0")), 2);
        view.Stop();
    });

    [Fact(DisplayName = "App: a reserved opcode's message names the instruction the chip runs it as, or says the simulator runs it as NOP when unmeasured")]
    public void ReservedOpcodeMessages()
    {
        var cpu = new UBoardSim.Avr.AvrCpu(new ushort[0x100], new UBoardSim.Core.Peripherals.AvrDataSpace());
        Assert.Equal("U1 ran 0xFFFF at address 0x0010, which is no instruction (erased flash); the ATmega2560 runs it as " +
            "SBRS r31, 7.",
            MainView.ReservedOpcodeText("U1", "ATmega2560", true, new(0x10, 0xFFFF, 0xFFF7), cpu));
        Assert.Equal("U1 ran 0x9548 at address 0x0010, which is no instruction; the ATmega2560 runs it as RET.",
            MainView.ReservedOpcodeText("U1", "ATmega2560", true, new(0x10, 0x9548, 0x9508), cpu));
        Assert.Equal("U1 ran 0x0001 at address 0x0010, which is no instruction; the ATmega2560 runs it as NOP.",
            MainView.ReservedOpcodeText("U1", "ATmega2560", true, new(0x10, 0x0001, 0x0000), cpu));
        Assert.Equal("uno ran 0xFFFF at address 0x0010, which is no instruction (erased flash); the simulator runs it " +
            "as NOP, since what the ATmega328P does with it has not been measured.",
            MainView.ReservedOpcodeText("uno", "ATmega328P", false, new(0x10, 0xFFFF, 0x0000), cpu));
        Assert.Equal("uno ran 0x9519 at address 0x0010, EICALL, which the ATmega328P does not have; the ATmega328P " +
            "runs it as ICALL.",
            MainView.ReservedOpcodeText("uno", "ATmega328P", true, new(0x10, 0x9519, 0x9509), cpu));
    }

    /// <summary>A work store in memory, standing in for the browser's local storage.</summary>
    private sealed class MemoryWorkStore : UBoardSim.Reporting.IWorkStore
    {
        public (string Text, string FileName)? Kept { get; set; }
        public (string Text, string FileName)? Load() => Kept;
        public bool Save(string text, string fileName)
        {
            Kept = (text, fileName);
            return true;
        }
        public void KeepPendingCrash(string report) { }
        public string? TakePendingCrash() => null;
    }

    [Fact(DisplayName = "App: with a work store, as in the browser, the design kept from the last visit opens again, and an edit is kept")]
    public void KeepsWork()
    {
        var store = new MemoryWorkStore();
        Gui.Run(window =>
        {
            window.View.OpenExample("lab2-binary-counter");
            window.View.KeepWork();
            Assert.Equal("lab2-binary-counter.ubsim", store.Kept?.FileName);
        }, store);
        int parts = UBoardSim.Circuit.Project.FromJson(store.Kept!.Value.Text).Parts.Count;
        Gui.Run(window =>
        {
            Assert.Equal("lab2-binary-counter.ubsim - uBoardSim", window.Title);
            Assert.Equal(parts, window.View.Board.Project.Parts.Count);
            window.View.NewProject();
            window.View.KeepWork();
            Assert.Equal("Untitled", store.Kept?.FileName);
        }, store);
        Gui.Run(window => Assert.Equal("Untitled - uBoardSim", window.Title));
    }

    [Fact(DisplayName = "App: a design the page's address opens leaves the last visit's design kept until it is changed")]
    public void AddressKeepsWork()
    {
        var store = new MemoryWorkStore();
        Gui.Run(window =>
        {
            window.View.OpenExample("lab2-binary-counter");
            window.View.KeepWork();
        }, store);
        Gui.Run(window =>
        {
            var view = window.View;
            var status = view.FindControl<TextBlock>("StatusText")!;
            var messages = view.FindControl<ListBox>("MessageList")!;
            Assert.Contains("last visit", status.Text);
            view.OpenExample("lab7-counter-0-to-99");
            view.OpenedFromAddress();
            Assert.DoesNotContain(messages.Items, item => item is string text && text.Contains("last visit", StringComparison.Ordinal));
            Assert.DoesNotContain("last visit", status.Text ?? "");
            view.Run();
            view.Runner!.Advance(100);
            view.KeepWork();
            Assert.Equal("lab2-binary-counter.ubsim", store.Kept?.FileName);
            view.Stop();
            view.Board.Project.Parts[0].X += 100;
            view.KeepWork();
            Assert.Equal("lab7-counter-0-to-99.ubsim", store.Kept?.FileName);
        }, store);
    }
}
