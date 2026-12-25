// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>
/// A bare ESP32-S3, C3, or C6 on the breadboard with the circuit its hardware design guidelines ask for: 3.3 V, a pull-up and capacitor on its
/// enable pin, a 40 MHz crystal, and a flash chip on VDD_SPI. The tests that run one need the mask ROMs and UBOARDSIM_ESP_CHIP_SKETCHES, a folder with
/// tests/Sketches/EspChipCheck built for Espressif's development modules: s3, c3, and c6 with Serial on UART0; s3usb, c3usb, and c6usb with
/// it on the USB Serial/JTAG controller; and s3tiny with it on TinyUSB. The radio tests take tests/Sketches/WifiBoards from s3wifi, c3wifi, and
/// c6wifi, and BleBoards from s3ble, c3ble, and c6ble, each with its .elf beside it, and a Feather's (UBOARDSIM_WIFI_BOARDS_SKETCH,
/// UBOARDSIM_BLE_BOARDS_SKETCH). They are skipped without them.
/// </summary>
public class EspChipCircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static BareEspChip Chip(string name) => BareEspChip.All.Single(chip => name == chip.Name);

    private static IEnumerable<(string From, string To)> Wiring(BareEspChip chip, bool usb)
    {
        foreach (string pin in chip.Supplies) yield return ("reg.OUT", $"u1.{pin}");
        foreach (var wire in new (string From, string To)[]
                 {
                     ("supply.VBUS", "reg.IN"), ("supply.GND", "reg.GND"), ("supply.GND", "u1.GND"),
                     ("reg.OUT", "ren.1"), ("ren.2", $"u1.{chip.Enable}"), ($"u1.{chip.Enable}", "cen.1"), ("cen.2", "u1.GND"),
                     ("y1.1", "u1.XTAL_N"), ("y1.2", "u1.XTAL_P"),
                     ("flash./CS", "u1.SPICS0"), ("flash.CLK", "u1.SPICLK"), ("flash.DI", "u1.SPID"), ("flash.DO", "u1.SPIQ"), ("flash./WP", "u1.SPIWP"),
                     ("flash./HOLD", "u1.SPIHD"), ("flash.VCC", "u1.VDD_SPI"), ("flash.GND", "u1.GND"),
                     ("u1.GPIO10", "rl.1"), ("rl.2", "led1.A"), ("led1.K", "u1.GND"),
                     ("reg.OUT", "high.1"), ("high.2", "u1.GPIO3"), ("u1.GPIO3", "low.1"), ("low.2", "u1.GND"),
                     ($"u1.{chip.Enable}", "reset.1"), ("reset.3", "u1.GND"), ($"u1.{chip.Boot}", "boot.1"), ("boot.3", "u1.GND"),
                 })
        {
            yield return wire;
        }
        // The download mode needs GPIO8 high on these.
        if ("GPIO9" == chip.Boot)
        {
            yield return ("reg.OUT", "r8.1");
            yield return ("r8.2", "u1.GPIO8");
        }
        if (!usb) yield break;
        yield return ("supply.D+", $"u1.{chip.UsbPlus}");
        yield return ("supply.D-", $"u1.{chip.UsbMinus}");
    }

    private static Project Design(BareEspChip chip, bool usb = false, Func<(string From, string To), bool>? without = null, double crystal = 40e6)
    {
        var project = new Project();
        int x = 0;
        void Add(string id, string type, string? name = null, double value = 0)
        {
            var part = new PartInstance { Id = id, Type = type, X = x += 100, Y = 0 };
            if (Library.Definition(type).FlexibleLeads)
            {
                var pins = Library.Definition(type).Pins;
                part.Legs = new() { [pins[0].Name] = new(x, 0), [pins[1].Name] = new(x + 10, 0) };
            }
            if (null != name) part.Params = new() { [name] = Project.Value(value) };
            project.Parts.Add(part);
        }
        Add("u1", chip.Type);
        Add("supply", CircuitSimulation.UsbConnector);
        Add("reg", "reg-ld1117v33");
        Add("y1", CircuitSimulation.Crystal, CircuitSimulation.CrystalHertzParam, crystal);
        Add("flash", CircuitSimulation.QspiFlashChip);
        Add("ren", "resistor", "ohms", 10_000);
        Add("cen", "capacitor", "farads", 1e-6);
        Add("rl", "resistor", "ohms", 330);
        Add("high", "resistor", "ohms", 10_000);
        Add("low", "resistor", "ohms", 10_000);
        Add("r8", "resistor", "ohms", 10_000);
        Add("led1", "led");
        Add("reset", "pushbutton");
        Add("boot", "pushbutton");
        foreach (var wire in Wiring(chip, usb).Where(wire => null == without || !without(wire)))
        {
            project.Wires.Add(new Wire { From = wire.From, To = wire.To });
        }
        return project;
    }

    private static CircuitSimulation Run(Project project, string sketch)
    {
        string? folder = Environment.GetEnvironmentVariable("UBOARDSIM_ESP_CHIP_SKETCHES");
        Assert.SkipUnless(null != folder && Directory.Exists(folder), "UBOARDSIM_ESP_CHIP_SKETCHES does not name the folder of built sketches.");
        project.Part("u1").Program = Path.Combine(folder!, sketch, "EspChipCheck.ino.merged.bin");
        byte[] rom = Rom(project.Part("u1").Type);
        var simulation = new CircuitSimulation(project, Library, espFirmware: _ => rom);
        simulation.PowerOn();
        return simulation;
    }

    private static byte[] Rom(string type)
    {
        string variable = BareEspChip.Of(type)!.Name switch
        {
            "ESP32-S3" => "UBOARDSIM_ESP32S3_ROM_ELF",
            "ESP32-C3" => "UBOARDSIM_ESP32C3_ROM_ELF",
            _ => "UBOARDSIM_ESP32C6_ROM_ELF",
        };
        string? path = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{variable} does not name the mask ROM.");
        return File.ReadAllBytes(path!);
    }

    private static int Blinks(CircuitSimulation simulation, int milliseconds)
    {
        var led = simulation.Part<LedState>("led1");
        bool was = led.IsOn;
        int changes = 0;
        for (int step = 0; milliseconds > step; ++step)
        {
            simulation.RunMilliseconds(1);
            if (was != led.IsOn) ++changes;
            was = led.IsOn;
        }
        return changes;
    }

    [Theory(DisplayName = "Bare ESP32: the package's pins in order, and its ground pad at the end of both sides; the title says it is a virtual DIP")]
    [InlineData("ESP32-S3", 56, "LNA_IN 1, CHIP_PU 4, GPIO0 5, GPIO14 19, VDD3P3_RTC 20, GPIO20 26, SPICS1 28, VDD_SPI 29, SPICS0 32, SPID 35, GPIO38 43, VDD3P3_CPU 46, U0TXD 49, XTAL_P 54, VDDA_2 56")]
    [InlineData("ESP32-C3", 32, "LNA_IN 1, GPIO2 6, CHIP_EN 7, VDD3P3_RTC 11, GPIO10 16, VDD3P3_CPU 17, VDD_SPI 18, SPIQ 24, GPIO19 26, U0TXD 28, XTAL_P 30, VDDA_2 32")]
    [InlineData("ESP32-C6", 40, "ANT 1, CHIP_PU 4, VDDPST1 5, GPIO8 14, GPIO13 19, SPICS0 20, SPIQ 21, VDD_SPI 23, GPIO15 27, VDDPST2 28, SDIO_DATA3 36, VDDA1 37, XTAL_P 39, VDDA2 40")]
    public void Pins(string name, int pins, string numbers)
    {
        var chip = Chip(name);
        var definition = Library.Definition(chip.Type);
        Assert.Equal(PartLibrary.MicrocontrollerChips, definition.Category);
        Assert.Contains("virtual DIP", definition.Title, StringComparison.Ordinal);
        Assert.Equal(pins + 2, definition.Pins.Count);
        int Number(string pin) => VirtualDips.PackagePinNumber(chip.Type, definition.Pins.ToList().FindIndex(other => pin == other.Name));
        foreach (string[] entry in numbers.Split(", ").Select(entry => entry.Split(' '))) Assert.Equal(int.Parse(entry[1]), Number(entry[0]));
        Assert.Equal(pins + 1, Number("GND"));
        Assert.Equal(pins + 1, Number("GND2"));
    }

    [Theory(DisplayName = "Bare ESP32: with its supplies, crystal, and flash wired, it runs a sketch from the flash and answers on its Serial Monitor")]
    [InlineData("ESP32-S3", "s3", false)]
    [InlineData("ESP32-S3", "s3usb", true)]
    [InlineData("ESP32-S3", "s3tiny", true)]
    [InlineData("ESP32-C3", "c3", false)]
    [InlineData("ESP32-C3", "c3usb", true)]
    [InlineData("ESP32-C6", "c6", false)]
    [InlineData("ESP32-C6", "c6usb", true)]
    public void Runs(string name, string sketch, bool usb)
    {
        var simulation = Run(Design(Chip(name), usb), sketch);
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.RunMilliseconds(1000);
        Assert.InRange(Blinks(simulation, 400), 7, 9);
        lines.Clear();
        simulation.Terminal.Send("r");
        simulation.RunMilliseconds(30);
        string[] answer = Assert.Single(lines).Split(',');
        Assert.InRange(int.Parse(answer[0]), 1600, 1700); // millivolts, as the core calibrates them
        Assert.Equal(4 << 20, int.Parse(answer[1]));
        Assert.Equal(3.3, simulation.NodeOf(new PinRef("flash", "VCC")).Volts, 2);
    }

    [Fact(DisplayName = "Bare ESP32-S3: the example design runs a sketch without a warning")]
    public void Example()
    {
        var simulation = Run(Project.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Projects", "esp32s3-chip.ubsim"))), "s3usb");
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.RunMilliseconds(1000);
        Assert.InRange(Blinks(simulation, 400), 7, 9);
        lines.Clear();
        simulation.Terminal.Send("r");
        simulation.RunMilliseconds(30);
        Assert.Equal("4194304", Assert.Single(lines).Split(',')[1]);
    }

    [Theory(DisplayName = "Bare ESP32: it does nothing without a supply, its enable pin's pull-up, or its crystal, and the message names what is missing")]
    [InlineData("ESP32-S3", "s3", "u1.VDDA_2", "VDDA_2 is without 3.3 V")]
    [InlineData("ESP32-S3", "s3", "u1.VDD3P3_CPU", "VDD3P3_CPU is without 3.3 V")]
    [InlineData("ESP32-S3", "s3", "u1.GND", "GND (the pad under the chip, pin 57)")]
    [InlineData("ESP32-S3", "s3", "u1.CHIP_PU", "nothing is on CHIP_PU")]
    [InlineData("ESP32-S3", "s3", "u1.XTAL_P", "no crystal is between XTAL_N and XTAL_P")]
    [InlineData("ESP32-S3", "s3", "u1.SPICLK", "wire its CLK to SPICLK")]
    [InlineData("ESP32-S3", "s3", "u1.VDD_SPI", "the flash flash has no 3.3 V")]
    [InlineData("ESP32-C3", "c3", "u1.VDD3P3_RTC", "VDD3P3_RTC is without 3.3 V")]
    [InlineData("ESP32-C3", "c3", "u1.CHIP_EN", "nothing is on CHIP_EN")]
    [InlineData("ESP32-C3", "c3", "u1.SPIQ", "wire its DO to SPIQ")]
    [InlineData("ESP32-C6", "c6", "u1.VDDPST1", "VDDPST1 is without 3.3 V")]
    [InlineData("ESP32-C6", "c6", "u1.XTAL_N", "no crystal is between XTAL_N and XTAL_P")]
    public void Missing(string name, string sketch, string end, string message)
    {
        var simulation = Run(Design(Chip(name), without: wire => end == wire.From || end == wire.To), sketch);
        Assert.Contains(message, Assert.Single(simulation.Warnings), StringComparison.Ordinal);
        simulation.RunMilliseconds(800);
        Assert.Equal(0, Blinks(simulation, 200));
    }

    [Theory(DisplayName = "Bare ESP32: a button on its enable pin resets it, and one on its boot pin held at reset has the boot ROM wait for a download")]
    [InlineData("ESP32-S3", "s3")]
    [InlineData("ESP32-C3", "c3")]
    [InlineData("ESP32-C6", "c6")]
    public void Buttons(string name, string sketch)
    {
        var simulation = Run(Design(Chip(name)), sketch);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.RunMilliseconds(1000);
        Assert.True(0 < Blinks(simulation, 120));
        var reset = simulation.Part<PushbuttonState>("reset");
        var boot = simulation.Part<PushbuttonState>("boot");
        reset.Press();
        simulation.RunMilliseconds(5);
        Assert.Equal(0, Blinks(simulation, 120));
        boot.Press();
        lines.Clear();
        reset.Release();
        simulation.RunMilliseconds(400);
        boot.Release();
        Assert.Contains(lines, line => line.Contains("wait", StringComparison.Ordinal) && line.Contains("download", StringComparison.Ordinal));
        Assert.Equal(0, Blinks(simulation, 200));
        reset.Press();
        simulation.RunMilliseconds(5);
        reset.Release();
        simulation.RunMilliseconds(1000);
        Assert.True(0 < Blinks(simulation, 120));
    }

    [Fact(DisplayName = "Bare ESP32: the 10 kΩ and 1 µF on its enable pin hold it in reset until the pin reaches 0.75 of the supply")]
    public void EnableDelay()
    {
        var simulation = Run(Design(Chip("ESP32-C3")), "c3");
        double? first = null;
        simulation.Terminal!.LineReceived += _ => first ??= simulation.Time;
        var enable = simulation.NodeOf(new PinRef("u1", "CHIP_EN"));
        while (2.475 > enable.Volts) simulation.RunMilliseconds(1);
        Assert.InRange(simulation.Time, 0.012, 0.016); // 1.39 times 10 ms
        Assert.Null(first);
        simulation.RunMilliseconds(100);
        Assert.NotNull(first);
    }

    [Fact(DisplayName = "Bare ESP32-S3: GPIO45 pulled up at reset sets VDD_SPI to 1.8 V, too low for the flash")]
    public void FlashVoltage()
    {
        var project = Design(Chip("ESP32-S3"));
        project.Wires.Add(new Wire { From = "reg.OUT", To = "u1.GPIO45" });
        var simulation = Run(project, "s3");
        Assert.Contains("sets VDD_SPI to 1.8 V", Assert.Single(simulation.Warnings), StringComparison.Ordinal);
        Assert.Equal(1.8, simulation.NodeOf(new PinRef("flash", "VCC")).Volts, 2);
        simulation.RunMilliseconds(800);
        Assert.Equal(0, Blinks(simulation, 200));
    }

    [Fact(DisplayName = "Bare ESP32: a crystal other than 40 MHz does not start it, and the message says why")]
    public void OtherCrystal()
    {
        var simulation = Run(Design(Chip("ESP32-C6"), crystal: 12e6), "c6");
        Assert.Contains("12 MHz", Assert.Single(simulation.Warnings), StringComparison.Ordinal);
        simulation.RunMilliseconds(500);
        Assert.Equal(0, Blinks(simulation, 100));
    }

    [Fact(DisplayName = "Bare ESP32: pulling the USB cable out takes its supply, and putting it back starts it again with the program still in the flash")]
    public void Cable()
    {
        var simulation = Run(Design(Chip("ESP32-S3"), usb: true), "s3usb");
        simulation.RunMilliseconds(1000);
        Assert.True(0 < Blinks(simulation, 120));
        var cable = simulation.Part<UsbCable>("supply");
        cable.Set(0, 0);
        simulation.RunMilliseconds(20);
        Assert.Equal(0, Blinks(simulation, 120));
        Assert.False(simulation.Part<LedState>("led1").IsOn);
        cable.Set(0, 1);
        simulation.RunMilliseconds(1000);
        Assert.InRange(Blinks(simulation, 400), 7, 9);
    }

    /// <summary>A design with a bare chip and a Feather, and what each prints.</summary>
    private sealed class RadioPair
    {
        private readonly CircuitSimulation simulation;
        private readonly System.Text.StringBuilder chipPrinted = new(), featherPrinted = new();

        public RadioPair(string name, string folder, string sketch, string featherVariable)
        {
            string? sketches = Environment.GetEnvironmentVariable("UBOARDSIM_ESP_CHIP_SKETCHES");
            string path = Path.Combine(sketches ?? "", folder, $"{sketch}.ino.merged.bin");
            Assert.SkipUnless(File.Exists(path), $"UBOARDSIM_ESP_CHIP_SKETCHES has no {folder}.");
            string? featherSketch = Environment.GetEnvironmentVariable(featherVariable);
            Assert.SkipUnless(null != featherSketch && File.Exists(featherSketch), $"{featherVariable} does not name a file.");
            var project = Design(Chip(name), usb: true);
            project.Part("u1").Program = path;
            project.Parts.Add(new PartInstance { Id = "feather", Type = EspParts.FeatherS3Tft, X = 0, Y = 200, Program = featherSketch });
            byte[] rom = Rom(Chip(name).Type), featherRom = Rom(Chip("ESP32-S3").Type);
            simulation = new CircuitSimulation(project, Library,
                espFirmware: file => UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom == file ? featherRom : rom);
            Assert.Empty(simulation.Warnings);
            simulation.Terminal!.LineReceived += line => chipPrinted.Append(line).Append('\n');
            simulation.Feathers["feather"].SerialReceived += text => featherPrinted.Append(text);
            simulation.PowerOn();
            simulation.RunMilliseconds(1200);
        }

        public (string Chip, string Feather) Do(bool chip, double seconds, string command)
        {
            chipPrinted.Clear();
            featherPrinted.Clear();
            if (chip) simulation.Terminal!.Send(command + "\n");
            else simulation.Feathers["feather"].Type(command + "\n");
            simulation.RunMilliseconds(1000 * seconds);
            TestContext.Current.TestOutputHelper?.WriteLine($"chip: {chipPrinted}\nfeather: {featherPrinted}");
            return (chipPrinted.ToString(), featherPrinted.ToString());
        }
    }

    [Theory(DisplayName = "Bare ESP32: its Wi-Fi works as a board's: it joins the router, and a Feather joins its access point and reaches it by TCP")]
    [InlineData("ESP32-S3", "s3wifi")]
    [InlineData("ESP32-C3", "c3wifi")]
    [InlineData("ESP32-C6", "c6wifi")]
    public void Wifi(string name, string folder)
    {
        var pair = new RadioPair(name, folder, "WifiBoards", "UBOARDSIM_WIFI_BOARDS_SKETCH");
        Assert.Contains("sta ip 192.168.50.2", pair.Do(true, 2, "join Lab secret123").Chip);
        Assert.Contains("sta disconnected reason=8", pair.Do(true, 0.5, "leave").Chip);
        Assert.Contains("ap start", pair.Do(true, 0.7, "ap uBoardBench secret123").Chip);
        Assert.Contains("sta ip 192.168.4.2", pair.Do(false, 2, "join uBoardBench secret123").Feather);
        Assert.Contains("tcp HELLO", pair.Do(false, 1, "tcp 192.168.4.1 hello").Feather);
    }

    [Theory(DisplayName = "Bare ESP32: its Bluetooth works as a board's: a Feather finds it by its service, connects, and writes")]
    [InlineData("ESP32-S3", "s3ble")]
    [InlineData("ESP32-C3", "c3ble")]
    [InlineData("ESP32-C6", "c6ble")]
    public void Bluetooth(string name, string folder)
    {
        var pair = new RadioPair(name, folder, "BleBoards", "UBOARDSIM_BLE_BOARDS_SKETCH");
        Assert.Contains("serving", pair.Do(true, 1, "serve uB one").Chip);
        Assert.Contains("found uB one", pair.Do(false, 3.5, "find 3").Feather);
        Assert.Contains("client connected", pair.Do(false, 3, "connect uB one").Feather);
        Assert.Contains("server got hello", pair.Do(false, 0.5, "write hello").Chip);
    }

    [Fact(DisplayName = "Bare ESP32-C6: its 802.15.4 radio works as a board's: a XIAO ESP32C6 takes its frame and acknowledges it")]
    public void ThreadRadio()
    {
        string path = Path.Combine(Environment.GetEnvironmentVariable("UBOARDSIM_THREAD_RADIO_SKETCHES") ?? "", "ThreadRadioBoards.ino.merged.bin");
        Assert.SkipUnless(File.Exists(path), "UBOARDSIM_THREAD_RADIO_SKETCHES has no ThreadRadioBoards.");
        var project = Design(Chip("ESP32-C6"), usb: true);
        project.Part("u1").Program = path;
        project.Parts.Add(new PartInstance { Id = "xiao", Type = EspParts.XiaoEsp32C6, X = 0, Y = 200, Program = path });
        byte[] rom = Rom(Chip("ESP32-C6").Type);
        var simulation = new CircuitSimulation(project, Library, espFirmware: _ => rom);
        Assert.Empty(simulation.Warnings);
        var printed = new System.Text.StringBuilder();
        simulation.Terminal!.LineReceived += line => printed.Append(line).Append('\n');
        simulation.PowerOn();
        simulation.RunMilliseconds(1000);
        simulation.C6Boards["xiao"].SendUsbSerial("address 2\n"u8.ToArray());
        foreach (string command in new[] { "address 1", "send 2 hello" })
        {
            simulation.Terminal.Send(command + "\n");
            simulation.RunMilliseconds(100);
        }
        TestContext.Current.TestOutputHelper?.WriteLine(printed.ToString());
        Assert.Contains("acknowledged at -50 dBm", printed.ToString());
        Assert.Contains("received \"hello\" from 0001", simulation.C6Boards["xiao"].Chip.UsbConsole.ToString());
    }
}
