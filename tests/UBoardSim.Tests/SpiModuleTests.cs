// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// The SPI modules, driven by an Uno: through its SPI peripheral (D11 MOSI, D12 MISO, D13 SCK, with D10 as chip
/// select and D8 as data/command), or by a program that clocks the bits out itself on D2 (data), D3 (clock), and D4
/// (chip select).
/// </summary>
public class SpiModuleTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>An Uno program, as assembly: SPI transfers through the peripheral, the chip select and D/C pins, and
    /// bytes clocked out on D2 to D4. Each byte read through the peripheral is logged from 0x0200.</summary>
    private sealed class Program
    {
        private readonly StringBuilder steps = new();

        /// <summary>D10 (chip select): low selects.</summary>
        public Program Select(bool low)
        {
            steps.AppendLine(low ? "cbi 0x05, 2" : "sbi 0x05, 2");
            return this;
        }

        /// <summary>D8 (data/command): high for data.</summary>
        public Program Data(bool high)
        {
            steps.AppendLine(high ? "sbi 0x05, 0" : "cbi 0x05, 0");
            return this;
        }

        /// <summary>Bytes through the SPI peripheral; each answer is logged.</summary>
        public Program Send(params int[] values)
        {
            foreach (int value in values)
            {
                steps.AppendLine($"ldi r16, {value & 0xFF}").AppendLine("call spi");
            }
            return this;
        }

        /// <summary>Bytes clocked out on D2 (data) and D3 (clock), most significant bit first, with D4 low around
        /// them.</summary>
        public Program BitBang(params int[] values)
        {
            steps.AppendLine("cbi 0x0B, 4");
            foreach (int value in values)
            {
                steps.AppendLine($"ldi r16, {value & 0xFF}").AppendLine("call bang");
            }
            steps.AppendLine("sbi 0x0B, 4");
            return this;
        }

        /// <summary>A pause of a few milliseconds, at the Uno's 16 MHz.</summary>
        public Program Wait(int milliseconds)
        {
            steps.AppendLine($"ldi r19, {milliseconds}").AppendLine("call wait");
            return this;
        }

        public override string ToString() => $"""
                  ldi r28, 0x00
                  ldi r29, 0x02
                  ldi r16, 0x2D       ; DDRB: PB0 (D8), PB2 (D10), PB3 (MOSI), PB5 (SCK) outputs
                  out 0x04, r16
                  sbi 0x05, 2         ; D10 high: nothing selected
                  ldi r16, 0x1C       ; DDRD: PD2 to PD4 outputs
                  out 0x0A, r16
                  sbi 0x0B, 4         ; D4 high
                  ldi r16, 0x50       ; SPCR: SPI on, master, mode 0, f/4
                  out 0x2C, r16
            {steps}
            done: rjmp done
            spi:  out 0x2E, r16       ; SPDR
            busy: in r17, 0x2D        ; SPSR
                  sbrs r17, 7
                  rjmp busy
                  in r17, 0x2E
                  st Y+, r17
                  ret
            bang: ldi r18, 8
            bit:  cbi 0x0B, 2
                  sbrc r16, 7
                  sbi 0x0B, 2
                  sbi 0x0B, 3         ; clock rises: the bit is taken
                  cbi 0x0B, 3
                  lsl r16
                  dec r18
                  brne bit
                  ret
            wait: ldi r26, 0xA0       ; 4000 rounds of 4 cycles
                  ldi r27, 0x0F
            more: sbiw r26, 1
                  brne more
                  dec r19
                  brne wait
                  ret
            """;
    }

    /// <summary>An Uno and a part "m" with its pins wired as given (part pin, Uno pin).</summary>
    private static CircuitSimulation Bench(string type, Dictionary<string, object>? settings,
        params (string PartPin, string BoardPin)[] wires)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance
        {
            Id = "m", Type = type, X = 100, Y = 0,
            Params = settings?.ToDictionary(setting => setting.Key, setting => setting.Value is string text
                ? Project.Value(text)
                : Project.Value(Convert.ToDouble(setting.Value))),
        });
        project.Wires.AddRange(wires.Select(wire => new Wire { From = $"m.{wire.PartPin}", To = $"uno.{wire.BoardPin}" }));
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        return simulation;
    }

    private static byte[] Run(CircuitSimulation simulation, Program program, double milliseconds = 10)
    {
        var assembled = TestAssembler.Assemble(program.ToString());
        Assert.Empty(assembled.Errors);
        var uno = simulation.Board!;
        uno.LoadProgram(assembled.Bytes);
        simulation.PowerOn();
        simulation.RunMilliseconds(65 + milliseconds);
        return uno.Cpu.Data[0x200..0x240].ToArray();
    }

    /// <summary>A MAX7219 word: register, then data.</summary>
    private static int[] Word(int register, int data) => [register, data];

    [Fact(DisplayName = "SPI modules: a chain of two MAX7219 matrices takes words through the SPI peripheral; matrix 0 gets the last word")]
    public void Max7219Hardware()
    {
        var simulation = Bench("max7219-matrix", new() { ["chain"] = 2 },
            ("VCC", "5V"), ("GND", "GND1"), ("DIN", "D11"), ("CLK", "D13"), ("CS", "D10"));
        var program = new Program();
        foreach (var (register, data) in new[] { (0x0C, 1), (0x0B, 7), (0x01, 0x81), (0x08, 0x0F) })
        {
            // The same register for both matrices, then a different row 1 for each.
            program.Select(true).Send([.. Word(register, data), .. Word(register, data)]).Select(false);
        }
        program.Select(true).Send([.. Word(0x02, 0xF0), .. Word(0x02, 0x01)]).Select(false);
        Run(simulation, program);
        var chain = simulation.Part<Max7219Chain>("m");
        Assert.Equal(2, chain.Count);
        Assert.True(chain.Lit(0, 0, 0));
        Assert.True(chain.Lit(0, 0, 7));
        Assert.False(chain.Lit(0, 0, 1));
        Assert.True(chain.Lit(0, 7, 4));
        Assert.False(chain.Lit(0, 7, 3));
        // Row 1: matrix 1 got the first word (0xF0), matrix 0 the last (0x01).
        Assert.True(chain.Lit(1, 1, 0));
        Assert.False(chain.Lit(1, 1, 7));
        Assert.True(chain.Lit(0, 1, 7));
        Assert.False(chain.Lit(0, 1, 0));
    }

    [Fact(DisplayName = "SPI modules: a MAX7219 matrix takes the bits a program clocks out itself, as LedControl's shiftOut does")]
    public void Max7219BitBang()
    {
        var simulation = Bench("max7219-matrix", null,
            ("VCC", "5V"), ("GND", "GND1"), ("DIN", "D2"), ("CLK", "D3"), ("CS", "D4"));
        var program = new Program().BitBang(Word(0x0C, 1)).BitBang(Word(0x0B, 7)).BitBang(Word(0x03, 0x18))
            .BitBang(Word(0x0F, 0));
        Run(simulation, program);
        var chain = simulation.Part<Max7219Chain>("m");
        Assert.True(chain.Lit(0, 2, 3));
        Assert.True(chain.Lit(0, 2, 4));
        Assert.False(chain.Lit(0, 2, 2));
        Assert.False(chain.Lit(0, 0, 3));
    }

    [Fact(DisplayName = "SPI modules: the Nokia 5110 takes commands and data by DC, in horizontal and vertical addressing")]
    public void Pcd8544Draws()
    {
        var simulation = Bench("nokia5110", null, ("VCC", "3V3"), ("GND", "GND1"), ("DIN", "D11"), ("CLK", "D13"),
            ("CE", "D10"), ("DC", "D8"), ("RST", "5V"), ("BL", "5V"));
        var program = new Program().Select(true)
            .Data(false).Send(0x21, 0xBF, 0x04, 0x14, 0x20, 0x0C, 0x80 | 10, 0x40 | 2)
            .Data(true).Send(0xFF, 0x81)
            .Data(false).Send(0x22, 0x80 | 20, 0x40 | 0)
            .Data(true).Send(0x01, 0x01)
            .Select(false);
        Run(simulation, program);
        var glcd = simulation.Part<GlcdState>("m");
        Assert.True(glcd.Backlight);
        var lcd = glcd.Lcd;
        for (int row = 16; 24 > row; ++row)
        {
            Assert.True(lcd.Pixel(10, row));
        }
        Assert.True(lcd.Pixel(11, 16));
        Assert.True(lcd.Pixel(11, 23));
        Assert.False(lcd.Pixel(11, 17));
        // Vertical addressing: the second byte went down a bank, not across.
        Assert.True(lcd.Pixel(20, 0));
        Assert.True(lcd.Pixel(20, 8));
        Assert.False(lcd.Pixel(21, 0));
    }

    [Fact(DisplayName = "SPI modules: the ILI9341 draws a red pixel at the top left at rotation 0; its touch controller answers on I2C")]
    public void Ili9341Draws()
    {
        var simulation = Bench("ili9341-cap-touch", null, ("VCC", "5V"), ("GND", "GND1"), ("MOSI", "D11"),
            ("SCK", "D13"), ("MISO", "D12"), ("CS", "D10"), ("DC", "D8"), ("RST", "5V"), ("LED", "5V"),
            ("SDA", "A4"), ("SCL", "A5"));
        void Command(Program program, int command, params int[] parameters) =>
            program.Data(false).Send(command).Data(true).Send(parameters);
        var program = new Program().Select(true);
        Command(program, 0x01);
        Command(program, 0x11);
        Command(program, 0x36, 0x48); // MADCTL: MX and BGR, Adafruit_ILI9341 rotation 0
        Command(program, 0x3A, 0x55);
        Command(program, 0x29);
        Command(program, 0x2A, 0, 0, 0, 1);
        Command(program, 0x2B, 0, 0, 0, 0);
        Command(program, 0x2C, 0xF8, 0x00, 0x00, 0x1F); // red, then blue
        program.Select(false);
        Run(simulation, program);
        var screen = simulation.Part<St7789Display>("m");
        Assert.Equal(0xFF0000, screen.GetPixel(0, 0));
        Assert.Equal(0x0000FF, screen.GetPixel(1, 0));
        Assert.NotNull(simulation.TouchScreen("m"));
    }

    [Fact(DisplayName = "ILI9341: reads of its settings, its ID by index, and its pixels answer on MISO")]
    public void Ili9341Reads()
    {
        TestPin select = new(true), dataCommand = new(true);
        var screen = new St7789Display(null, select, dataCommand)
        {
            MirrorRows = false, PanelNeedsInversion = false, PanelIsBgr = true, Readable = true,
        };
        byte?[] Command(byte command, params byte[] data)
        {
            select.Apply(false);
            dataCommand.Apply(false);
            Assert.Null(screen.Transfer(command));
            dataCommand.Apply(true);
            var answers = data.Select(value => screen.Transfer(value)).ToArray();
            select.Apply(true);
            return answers;
        }
        byte? Setting(byte command, int index = 0)
        {
            Command(0xD9, (byte)(0x10 + index));
            return Command(command, 0)[0];
        }
        Assert.Equal((byte)0x08, Setting(0x0A));
        Command(0x11);
        Command(0x29);
        Command(0x36, 0x48);
        Command(0x3A, 0x55);
        Assert.Equal((byte)0x9C, Setting(0x0A));
        Assert.Equal((byte)0x48, Setting(0x0B));
        Assert.Equal((byte)0x05, Setting(0x0C));
        Assert.Equal((byte)0xC0, Setting(0x0F));
        Assert.Equal([0x00, 0x93, 0x41], new[] { 1, 2, 3 }.Select(index => Setting(0xD3, index)!.Value));
        Command(0x2A, 0, 10, 0, 11);
        Command(0x2B, 0, 20, 0, 20);
        Command(0x2C, 0xF8, 0x00, 0x07, 0xFF); // red, then cyan
        byte?[] pixels = Command(0x2E, 0, 0, 0, 0, 0, 0, 0);
        Assert.Equal([0xFC, 0x00, 0x00, 0x00, 0xFC, 0xFC], pixels[1..].Select(value => value!.Value));
        Assert.Null(Command(0x00, 0)[0]);
    }

    /// <summary>An ILI9341 module by itself, and what it answers to each command's data bytes.</summary>
    private static (St7789Display Screen, Func<byte, byte[], byte?[]> Command) Ili9341()
    {
        TestPin select = new(true), dataCommand = new(true);
        var screen = new St7789Display(null, select, dataCommand)
        {
            MirrorRows = false, PanelNeedsInversion = false, PanelIsBgr = true, Readable = true,
        };
        return (screen, (command, data) =>
        {
            select.Apply(false);
            dataCommand.Apply(false);
            screen.Transfer(command);
            dataCommand.Apply(true);
            var answers = data.Select(value => screen.Transfer(value)).ToArray();
            select.Apply(true);
            return answers;
        });
    }

    [Fact(DisplayName = "ILI9341: its identification and status come one dummy clock late, or by index, with the data sheet's reset values")]
    public void Ili9341Status()
    {
        var (_, command) = Ili9341();
        uint Long(byte read)
        {
            // The program reads five bytes, and drops the dummy clock's bit.
            var bytes = command(read, new byte[5]);
            ulong bits = 0;
            foreach (byte? value in bytes) bits = bits << 8 | (value ?? 0u);
            return (uint)(bits >> 7);
        }
        byte Read(byte read) => command(read, [0])[0]!.Value;
        Assert.Equal(0x00610000u, Long(0x09));
        Assert.Equal(0x00800000u, Long(0x04)); // the three bytes, and nothing more
        Assert.Equal([0x00, 0x80, 0x00], new byte[] { 0xDA, 0xDB, 0xDC }.Select(Read));
        Assert.Equal(0x00, Read(0x0E));

        command(0x11, []);
        command(0x29, []);
        command(0x36, [0x48]);
        command(0x3A, [0x55]);
        command(0x35, [0x01]);
        command(0x39, []);
        command(0x12, []);
        // Booster, MX, and BGR; 16 bits, idle, partial, and sleep out; display on and the tearing line; its mode.
        Assert.Equal(0xA45E0620u, Long(0x09));
        Assert.Equal(0xC0, Read(0x0E));
        Assert.Equal(0xF4, Read(0x0A));
        command(0xD9, [0x12]);
        Assert.Equal(0x5E, Read(0x09));
        command(0xD9, [0x00]);

        command(0x51, [0x7F]);
        command(0x53, [0xFF]);
        command(0x55, [0xFE]);
        command(0x5E, [0x30]);
        Assert.Equal([0x7F, 0x2C, 0x02, 0x30], new byte[] { 0x52, 0x54, 0x56, 0x5F }.Select(Read));

        // A software reset keeps MADCTL, the pixel format, and the least brightness.
        command(0x01, []);
        Assert.Equal(0x24510000u, Long(0x09));
        Assert.Equal([0x00, 0x00, 0x00, 0x30], new byte[] { 0x52, 0x54, 0x56, 0x5F }.Select(Read));
        Assert.Equal(0x48, Read(0x0B));
    }

    [Theory(DisplayName = "ILI9341: partial mode shows the partial area alone, the rest white, and idle mode shows 8 colors")]
    [InlineData(0x48, 2, 5, new[] { 2, 3, 4, 5 })]
    [InlineData(0x48, 7, 7, new[] { 7 })]
    [InlineData(0x48, 318, 1, new[] { 0, 1, 318, 319 })]    // the end before the start: both ends of the panel
    [InlineData(0x58, 2, 3, new[] { 316, 317 })]            // the rows counted from the last one
    public void Ili9341PartialAndIdle(byte access, int start, int end, int[] shown)
    {
        var (screen, command) = Ili9341();
        command(0x11, []);
        command(0x29, []);
        command(0x36, [access]);
        command(0x2C, Enumerable.Repeat(new byte[] { 0x84, 0x7C, 0x40 }, 240 * 320).SelectMany(pixel => pixel).ToArray());
        int written = screen.GetPixel(0, 0);
        Assert.Equal(0x867D41, written);
        command(0x30, [(byte)(start >> 8), (byte)start, (byte)(end >> 8), (byte)end]);
        Assert.Equal(written, screen.GetPixel(0, 100));
        command(0x37, [0, 5]);
        command(0x12, []);
        command(0x37, [0, 9]); // ignored in partial mode
        Assert.Equal(shown, Enumerable.Range(0, 320).Where(row => written == screen.GetPixel(0, row)));
        Assert.All(Enumerable.Range(0, 320).Except(shown), row => Assert.Equal(0xFFFFFF, screen.GetPixel(9, row)));
        command(0x39, []);
        Assert.Equal(0xFF0000, screen.GetPixel(0, shown[0]));
        command(0x13, []);
        Assert.Equal(0xFF0000, screen.GetPixel(0, 100));
        command(0x38, []);
        Assert.Equal(written, screen.GetPixel(0, 100));
    }

    [Theory(DisplayName = "ILI9341: vertical scrolling shows the scroll area from another row on, between the fixed areas, until NORON")]
    [InlineData(0x48, 2, 318, 0, 3)]    // the data sheet's first example, section 9.2.2
    [InlineData(0x48, 2, 316, 2, 3)]    // its second
    [InlineData(0x58, 2, 316, 2, 3)]    // the rows counted from the last one
    [InlineData(0x48, 2, 316, 4, 3)]    // areas that do not add up to 320: no scrolling
    public void Ili9341Scrolls(byte access, int top, int scroll, int bottom, int start)
    {
        TestPin select = new(true), dataCommand = new(true);
        var screen = new St7789Display(null, select, dataCommand)
        {
            MirrorRows = false, PanelNeedsInversion = false, PanelIsBgr = true, Readable = true,
        };
        void Command(byte command, params byte[] data)
        {
            select.Apply(false);
            dataCommand.Apply(false);
            screen.Transfer(command);
            dataCommand.Apply(true);
            foreach (byte value in data) screen.Transfer(value);
            select.Apply(true);
        }
        Command(0x11);
        Command(0x29);
        Command(0x36, access);
        Command(0x3A, 0x66);
        Command(0x2A, 0, 0, 0, 0);
        Command(0x2B, 0, 0, 1, 0x3F);
        // Each row's number in its color: the upper bits in green, the lower in red.
        Command(0x2C, Enumerable.Range(0, 320).SelectMany(row => new byte[] { (byte)(row << 2), (byte)(row >> 6 << 2), 0 }).ToArray());
        int Row(int y)
        {
            int color = screen.GetPixel(0, y);
            return (color >> 18 & 0x3F) | (color >> 10 & 0x3F) << 6;
        }
        Assert.Equal(Enumerable.Range(0, 320), Enumerable.Range(0, 320).Select(Row));
        Command(0x33, 0, (byte)top, (byte)(scroll >> 8), (byte)scroll, 0, (byte)bottom);
        Command(0x37, 0, (byte)start);
        int[] fixedTop = [.. Enumerable.Range(0, top)], fixedBottom = [.. Enumerable.Range(320 - bottom, bottom)];
        int[] expected = 320 != top + scroll + bottom ? [.. Enumerable.Range(0, 320)]
            : [.. fixedTop, .. Enumerable.Range(start, top + scroll - start), .. Enumerable.Range(top, start - top), .. fixedBottom];
        if (0 != (access & 0x10))
        {
            expected = [.. expected.Reverse().Select(row => 319 - row)];
        }
        Assert.Equal(expected, Enumerable.Range(0, 320).Select(Row));
        Command(0x13);
        Assert.Equal(Enumerable.Range(0, 320), Enumerable.Range(0, 320).Select(Row));
    }

    [Fact(DisplayName = "SPI modules: the microSD card answers CMD0 with R1 idle (0x01) on MISO")]
    public void SdCardAnswers()
    {
        var simulation = Bench("microsd", null, ("VCC", "5V"), ("GND", "GND1"), ("DI", "D11"), ("SCK", "D13"),
            ("DO", "D12"), ("CS", "D10"));
        var program = new Program().Send(0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF)
            .Select(true).Send(0x40, 0, 0, 0, 0, 0x95, 0xFF, 0xFF, 0xFF).Select(false);
        byte[] read = Run(simulation, program);
        Assert.Contains((byte)0x01, read[16..19]);
    }

    [Fact(DisplayName = "SPI modules: the MFRC522 names its version over SPI; with MISO not wired the pin floats and reads 0")]
    public void Mfrc522Version()
    {
        var wired = Bench("rfid-rc522", null, ("3.3V", "3V3"), ("GND", "GND1"), ("MOSI", "D11"), ("SCK", "D13"),
            ("MISO", "D12"), ("SDA", "D10"), ("RST", "5V"));
        var program = new Program().Select(true).Send(0x80 | 0x37 << 1, 0x00).Select(false);
        Assert.Equal(0x92, Run(wired, program)[1]);
        var unwired = Bench("rfid-rc522", null, ("3.3V", "3V3"), ("GND", "GND1"), ("MOSI", "D11"), ("SCK", "D13"),
            ("SDA", "D10"), ("RST", "5V"));
        Assert.Equal(0x00, Run(unwired, program)[1]);
    }

    [Fact(DisplayName = "SPI modules: a program that drives the pins itself reads the MFRC522's version on MISO")]
    public void Mfrc522BitBang()
    {
        var simulation = Bench("rfid-rc522", null, ("3.3V", "3V3"), ("GND", "GND1"), ("MOSI", "D2"), ("SCK", "D3"),
            ("SDA", "D4"), ("MISO", "D5"), ("RST", "5V"));
        var assembled = TestAssembler.Assemble("""
                  ldi r16, 0x1C       ; DDRD: PD2 to PD4 outputs
                  out 0x0A, r16
                  sbi 0x0B, 4
                  cbi 0x0B, 4         ; select
                  ldi r16, 0xEE       ; read VersionReg
                  call bang
                  ldi r16, 0x00
                  call bang
                  sts 0x0200, r17
                  sbi 0x0B, 4
            done: rjmp done
            bang: ldi r18, 8
            bit:  cbi 0x0B, 2
                  sbrc r16, 7
                  sbi 0x0B, 2
                  lsl r16
                  sbi 0x0B, 3         ; clock rises: both sides take their bit
                  lsl r17
                  sbic 0x09, 5
                  ori r17, 1
                  cbi 0x0B, 3
                  dec r18
                  brne bit
                  ret
            """);
        Assert.Empty(assembled.Errors);
        simulation.Board!.LoadProgram(assembled.Bytes);
        simulation.PowerOn();
        simulation.RunMilliseconds(67);
        Assert.Equal(0x92, simulation.Board.Cpu.Data[0x200]);
    }

    [Theory(DisplayName = "SPI modules: the MFRC522 answers in SPI modes 0 and 3, and not in mode 1, at the SPI's fastest clock")]
    [InlineData(0x50, true)]
    [InlineData(0x5C, true)]
    [InlineData(0x54, false)]
    public void Modes(int spcr, bool works)
    {
        var simulation = Bench("rfid-rc522", null, ("3.3V", "3V3"), ("GND", "GND1"), ("MOSI", "D11"), ("SCK", "D13"),
            ("MISO", "D12"), ("SDA", "D10"), ("RST", "5V"));
        string program = new Program().Select(true).Send(0x80 | 0x37 << 1, 0x00).Select(false).ToString()
            .Replace("ldi r16, 0x50 ", $"ldi r16, 1\n      out 0x2D, r16       ; SPSR: f/2\n      ldi r16, {spcr} ");
        Assert.Contains($"ldi r16, {spcr}", program);
        var assembled = TestAssembler.Assemble(program);
        Assert.Empty(assembled.Errors);
        simulation.Board!.LoadProgram(assembled.Bytes);
        simulation.PowerOn();
        simulation.RunMilliseconds(67);
        Assert.Equal(works, 0x92 == simulation.Board.Cpu.Data[0x201]);
    }

    [Fact(DisplayName = "SPI: an Uno as master reads the byte another Uno answers as slave, over the wires")]
    public void MasterReadsSlave()
    {
        var project = new Project();
        foreach (string id in new[] { "master", "slave" })
        {
            project.Parts.Add(new PartInstance { Id = id, Type = "arduino-uno-r3", X = 0, Y = 20 });
        }
        project.Wires.AddRange(new[] { "D10", "D11", "D12", "D13", "GND1" }.Select(pin => new Wire { From = $"master.{pin}", To = $"slave.{pin}" }));
        var simulation = new CircuitSimulation(project, Library);
        void Load(string id, string text)
        {
            var assembled = TestAssembler.Assemble(text);
            Assert.Empty(assembled.Errors);
            simulation.Boards[id].LoadProgram(assembled.Bytes);
        }
        Load("slave", """
                  sbi 0x04, 4         ; MISO an output
                  ldi r16, 0x40       ; SPCR: SPI on, slave
                  out 0x2C, r16
                  ldi r16, 0xA7
                  out 0x2E, r16
            done: rjmp done
            """);
        Load("master", """
                  ldi r16, 0x2C
                  out 0x04, r16
                  sbi 0x05, 2
                  ldi r16, 0x51       ; SPCR: master, f/16
                  out 0x2C, r16
                  ldi r17, 0          ; while the slave starts
            wait: dec r17
                  brne wait
                  cbi 0x05, 2
                  out 0x2E, r16
            busy: in r17, 0x2D
                  sbrs r17, 7
                  rjmp busy
                  in r17, 0x2E
                  sts 0x0200, r17
                  sbi 0x05, 2
            done: rjmp done
            """);
        simulation.PowerOn();
        simulation.RunMilliseconds(67);
        Assert.Equal(0xA7, simulation.Boards["master"].Cpu.Data[0x200]);
        Assert.Equal(0x51, simulation.Boards["slave"].Cpu.ReadData(0x4E)); // SPDR
    }

    /// <summary>A pin a test sets.</summary>
    private sealed class TestPin(bool high) : IDigitalPin
    {
        private bool level = high;

        public string Name => "test";

        public PinDrive Drive => level ? PinDrive.High : PinDrive.Low;

        public event Action<IDigitalPin>? DriveChanged;

        public void Apply(bool high)
        {
            level = high;
            DriveChanged?.Invoke(this);
        }
    }

    [Fact(DisplayName = "MFRC522: CRC_A, and the MFRC522 library's REQA, anticollision, and SELECT read the card's UID; no card times out")]
    public void Mfrc522ReadsUid()
    {
        // ISO/IEC 14443-3 annex B: 0x00 0x00 gives 0xA0 0x1E; 0x12 0x34 gives 0x26 0xCF.
        Assert.Equal(0x1EA0, MifareClassicCard.CrcA([0x00, 0x00]));
        Assert.Equal(0xCF26, MifareClassicCard.CrcA([0x12, 0x34]));

        var select = new TestPin(true);
        var reader = new Mfrc522(select);
        reader.Card.Uid = [0x01, 0x02, 0x03, 0x04];
        void Write(int register, params byte[] values)
        {
            select.Apply(false);
            reader.Transfer((byte)(register << 1));
            foreach (byte value in values)
            {
                reader.Transfer(value);
            }
            select.Apply(true);
        }
        byte Read(int register)
        {
            select.Apply(false);
            reader.Transfer((byte)(0x80 | register << 1));
            byte value = reader.Transfer(0)!.Value;
            select.Apply(true);
            return value;
        }
        byte[] Transceive(int lastBits, params byte[] frame)
        {
            Write(0x01, 0x00);
            Write(0x04, 0x7F);
            Write(0x0A, 0x80);
            Write(0x09, frame);
            Write(0x0D, (byte)lastBits);
            Write(0x01, 0x0C);
            Write(0x0D, (byte)(0x80 | lastBits));
            if (0 == (Read(0x04) & 0x30))
            {
                Assert.Equal(0x01, Read(0x04) & 0x01); // the timer: no answer
                return [];
            }
            return Enumerable.Range(0, Read(0x0A)).Select(_ => Read(0x09)).ToArray();
        }
        Assert.Equal(0x92, Read(0x37));
        Write(0x2A, 0x80); // TModeReg: the timer starts at the end of each frame
        Write(0x11, 0x3D); // ModeReg: the CRC starts from 6363h
        Assert.Empty(Transceive(7, 0x26)); // no card
        reader.CardPresent = true;
        Assert.Empty(Transceive(7, 0x26)); // the antenna is off
        Write(0x14, 0x83);
        Assert.Equal([0x04, 0x00], Transceive(7, 0x26));
        Assert.Equal([0x01, 0x02, 0x03, 0x04, 0x04], Transceive(0, 0x93, 0x20));
        byte[] selectFrame = [0x93, 0x70, 0x01, 0x02, 0x03, 0x04, 0x04];
        ushort crc = MifareClassicCard.CrcA(selectFrame);
        // The library's CalcCRC: the FIFO's bytes in, CRCResultReg out.
        Write(0x01, 0x00);
        Write(0x05, 0x04);
        Write(0x0A, 0x80);
        Write(0x09, selectFrame);
        Write(0x01, 0x03);
        Assert.Equal(0x04, Read(0x05) & 0x04);
        Assert.Equal((byte)crc, Read(0x22));
        Assert.Equal((byte)(crc >> 8), Read(0x21));
        byte[] sak = Transceive(0, [.. selectFrame, (byte)crc, (byte)(crc >> 8)]);
        Assert.Equal(0x08, sak[0]);
        ushort sakCrc = MifareClassicCard.CrcA([0x08]);
        Assert.Equal([(byte)sakCrc, (byte)(sakCrc >> 8)], sak[1..]);
        // HLTA: the card stops answering REQA.
        Assert.Empty(Transceive(0, 0x50, 0x00));
        Assert.Empty(Transceive(7, 0x26));
        Assert.Equal([0x04, 0x00], Transceive(7, 0x52));
    }

    [Fact(DisplayName = "MFRC522: with the key, a MIFARE Classic card's blocks read, write, and count as its access bits allow")]
    public void MifareMemory()
    {
        var select = new TestPin(true);
        var reader = new Mfrc522(select) { CardPresent = true };
        byte[] uid = reader.Card.Uid;
        byte[] factoryKey = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        void Write(int register, params byte[] values)
        {
            select.Apply(false);
            reader.Transfer((byte)(register << 1));
            foreach (byte value in values)
            {
                reader.Transfer(value);
            }
            select.Apply(true);
        }
        byte Read(int register)
        {
            select.Apply(false);
            reader.Transfer((byte)(0x80 | register << 1));
            byte value = reader.Transfer(0)!.Value;
            select.Apply(true);
            return value;
        }
        byte[]? Command(byte command, int lastBits, params byte[] frame)
        {
            Write(0x01, 0x00);
            Write(0x04, 0x7F);
            Write(0x0A, 0x80);
            Write(0x09, frame);
            Write(0x0D, (byte)lastBits);
            Write(0x01, command);
            if (0x0C == command)
            {
                Write(0x0D, (byte)(0x80 | lastBits));
            }
            return 0 == (Read(0x04) & 0x30) ? null : Enumerable.Range(0, Read(0x0A)).Select(_ => Read(0x09)).ToArray();
        }
        byte[] WithCrc(params byte[] data)
        {
            ushort crc = MifareClassicCard.CrcA(data);
            return [.. data, (byte)crc, (byte)(crc >> 8)];
        }
        byte[]? Send(params byte[] data) => Command(0x0C, 0, WithCrc(data));
        bool Authenticate(byte command, byte block, byte[] key) => null != Command(0x0E, 0, [command, block, .. key, .. uid]);
        void Acknowledged(byte[]? answer)
        {
            Assert.Equal([0x0A], answer!);
            Assert.Equal(4, Read(0x0C) & 7); // RxLastBits
        }
        void SelectCard()
        {
            Write(0x08, 0x00); // the cipher off
            Assert.Equal(0, Read(0x08) & 0x08);
            if (null == Command(0x0C, 7, 0x52))
            {
                Command(0x0C, 7, 0x52); // the first one only sent a card that was awake back to its start
            }
            Assert.Equal(0x08, Send(0x93, 0x70, uid[0], uid[1], uid[2], uid[3], (byte)(uid[0] ^ uid[1] ^ uid[2] ^ uid[3]))![0]);
        }

        Write(0x14, 0x83); // the antenna on
        SelectCard();
        Assert.Null(Send(0x30, 4)); // no authentication, no answer
        SelectCard();
        Assert.False(Authenticate(0x60, 4, [1, 2, 3, 4, 5, 6]));
        Assert.Equal(0, Read(0x08) & 0x08);
        SelectCard();
        Assert.True(Authenticate(0x60, 4, factoryKey));
        Assert.Equal(0x08, Read(0x08) & 0x08);
        Assert.Equal(WithCrc(new byte[16]), Send(0x30, 4)!);
        byte[] text = [.. "Digital electron"u8];
        Acknowledged(Send(0xA0, 4));
        Acknowledged(Send(text));
        Assert.Equal(WithCrc(text), Send(0x30, 4)!);
        Assert.Equal(text, reader.Card.Block(4).ToArray());
        // The trailer: key A reads as zeros; the access bits and key B, which the factory's bits let key A read, as they are.
        Assert.Equal(WithCrc([0, 0, 0, 0, 0, 0, 0xFF, 0x07, 0x80, 0x69, .. factoryKey]), Send(0x30, 7)!);
        Assert.Equal([0x04], Send(0x30, 8)!); // another sector: refused, and the card waits for a new start
        Assert.Null(Send(0x30, 4));

        // A value block: 100 + 5 - 25.
        SelectCard();
        Assert.True(Authenticate(0x60, 5, factoryKey));
        Acknowledged(Send(0xA0, 5));
        Acknowledged(Send(100, 0, 0, 0, 0x9B, 0xFF, 0xFF, 0xFF, 100, 0, 0, 0, 5, 0xFA, 5, 0xFA));
        Acknowledged(Send(0xC1, 5));
        Assert.Null(Send(5, 0, 0, 0)); // the operand is not answered
        Acknowledged(Send(0xB0, 5));
        Acknowledged(Send(0xC0, 5));
        Assert.Null(Send(25, 0, 0, 0));
        Acknowledged(Send(0xB0, 5));
        Assert.Equal(80, Send(0x30, 5)![0]);

        // New keys, with key A only reading and key B writing the data blocks (C1 C2 C3 = 100) and key B writing the trailer (011).
        byte[] keyA = [1, 1, 1, 1, 1, 1], keyB = [2, 2, 2, 2, 2, 2];
        Acknowledged(Send(0xA0, 7));
        Acknowledged(Send([.. keyA, 0x78, 0x77, 0x88, 0x69, .. keyB]));
        SelectCard();
        Assert.False(Authenticate(0x60, 4, factoryKey));
        SelectCard();
        Assert.True(Authenticate(0x60, 4, keyA));
        Assert.Equal(WithCrc(text), Send(0x30, 4)!);
        Assert.Equal([0x04], Send(0xA0, 4)!);
        SelectCard();
        Assert.True(Authenticate(0x61, 4, keyB));
        Acknowledged(Send(0xA0, 4));
        Acknowledged(Send(new byte[16]));
        Assert.Equal(WithCrc(new byte[16]), Send(0x30, 4)!);

        // After HLTA, only WUPA wakes the card, once the reader's cipher is off.
        Assert.Null(Send(0x50, 0x00));
        Write(0x08, 0x00);
        Assert.Null(Command(0x0C, 7, 0x26));
        Assert.Equal([0x04, 0x00], Command(0x0C, 7, 0x52)!);
    }

    [Fact(DisplayName = "SPI modules: a W25Q flash gives its ID, erases and programs in its time, and keeps its data for the next run")]
    public void SerialFlash()
    {
        (string, string)[] wires = [("VCC", "3V3"), ("GND", "GND1"), ("DI", "D11"), ("DO", "D12"), ("CLK", "D13"), ("/CS", "D10")];
        var simulation = Bench(CircuitSimulation.QspiFlashChip, new() { ["megabytes"] = 8 }, wires);
        var log = Run(simulation, new Program()
            .Select(true).Send(0x9F, 0, 0, 0).Select(false)
            .Select(true).Send(0x02, 0, 0x10, 0, 0x55).Select(false)                    // without a write enable: ignored
            .Select(true).Send(0x06).Select(false)
            .Select(true).Send(0x20, 0, 0x10, 0).Select(false)
            .Select(true).Send(0x05, 0).Select(false)                                   // busy with the erase
            .Wait(40)
            .Select(true).Send(0x05, 0).Select(false)
            .Select(true).Send(0x06).Select(false)
            .Select(true).Send(0x02, 0, 0x10, 0xFF, 0x12, 0x34).Select(false)           // the page's last byte, then its first
            .Wait(2)
            .Select(true).Send(0x03, 0, 0x10, 0xFF, 0).Select(false)
            .Select(true).Send(0x0B, 0, 0x10, 0, 0, 0, 0).Select(false), 60);
        Assert.Equal([0xEF, 0x40, 0x17], log[1..4]);
        Assert.Equal(0x03, log[15]);
        Assert.Equal(0x00, log[17]);
        Assert.Equal(0x12, log[29]);
        Assert.Equal([0x34, 0xFF], log[35..37]);
        var memory = simulation.Memories()["m"];
        Assert.Equal(8 << 20, memory.Bytes.Length);
        Assert.Equal([0x34, 0xFF], memory.Bytes[0x1000..0x1002]);
        Assert.Equal(0x12, memory.Bytes[0x10FF]);
    }

    [Theory(DisplayName = "SPI modules: a W25Q flash without power does not answer, and 5 V on it is reported")]
    [InlineData("GND2", 0x00, "no 3.3 V")]
    [InlineData("5V", 0xEF, "damage")]
    public void SerialFlashSupply(string supply, int identifier, string warning)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance { Id = "m", Type = CircuitSimulation.QspiFlashChip, X = 100, Y = 0 });
        foreach (var (pin, to) in new[] { ("VCC", supply), ("GND", "GND1"), ("DI", "D11"), ("DO", "D12"), ("CLK", "D13"), ("/CS", "D10") })
        {
            project.Wires.Add(new Wire { From = $"m.{pin}", To = $"uno.{to}" });
        }
        var simulation = new CircuitSimulation(project, Library);
        Assert.Contains(simulation.Warnings, text => text.Contains(warning));
        Assert.Equal(identifier, Run(simulation, new Program().Select(true).Send(0x9F, 0).Select(false))[1]);
    }
}
