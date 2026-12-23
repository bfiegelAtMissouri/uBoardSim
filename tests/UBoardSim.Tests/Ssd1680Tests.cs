// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// The SSD1680 e-paper controller and its glass, byte by byte with a clock the test sets. The sequences are those of Waveshare's
/// e-Paper library (epd2in9_V2 and epd2in9_V3); the expected times come from the waveforms, the data sheet's soft start, and GxEPD2's
/// measurements.
/// </summary>
public class Ssd1680Tests
{
    private const double Start = 0.095868, Stop = 0.140350;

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

    /// <summary>A display with power, its pins, and its clock.</summary>
    private sealed class Bench
    {
        private readonly TestPin select = new(true), dataCommand = new(true);
        private readonly DigitalSignal reset = new(true);

        public Bench() => Display = new Ssd1680(select, dataCommand, reset, () => Time);

        public double Time { get; private set; }

        public Ssd1680 Display { get; }

        /// <summary>Lets time pass, with the display doing each thing at its time.</summary>
        public void Wait(double seconds)
        {
            double end = Time + seconds;
            while (end >= Display.NextChange)
            {
                Time = Display.NextChange;
                Display.Update();
            }
            Time = end;
        }

        /// <summary>Waits for BUSY to go low; gives how long it took.</summary>
        public double WaitUntilIdle()
        {
            double from = Time;
            while (Display.Busy)
            {
                Assert.True(double.IsFinite(Display.NextChange), "BUSY stays high");
                Time = Display.NextChange;
                Display.Update();
            }
            return Time - from;
        }

        public void Command(byte command, params byte[] parameters)
        {
            select.Apply(false);
            dataCommand.Apply(false);
            Display.Transfer(command);
            dataCommand.Apply(true);
            foreach (byte parameter in parameters) Display.Transfer(parameter);
            select.Apply(true);
        }

        public byte?[] Read(byte command, int count)
        {
            select.Apply(false);
            dataCommand.Apply(false);
            Assert.Null(Display.Transfer(command));
            dataCommand.Apply(true);
            var answers = Enumerable.Range(0, count).Select(_ => Display.Transfer(0)).ToArray();
            select.Apply(true);
            return answers;
        }

        public void PulseReset()
        {
            reset.Drive(false);
            Wait(0.002);
            reset.Drive(true);
            Wait(0.002);
        }

        public void Window(int left, int top, int right, int bottom)
        {
            Command(0x44, (byte)(left / 8), (byte)(right / 8));
            Command(0x45, (byte)top, (byte)(top >> 8), (byte)bottom, (byte)(bottom >> 8));
            Command(0x4E, (byte)(left / 8));
            Command(0x4F, (byte)top, (byte)(top >> 8));
        }

        /// <summary>Waveshare's Init: both resets, 296 gates, the entry mode, the whole window, and the sources from S8.</summary>
        public void Init()
        {
            PulseReset();
            Command(0x12);
            Assert.InRange(WaitUntilIdle(), 0.001, 0.010);
            Command(0x01, 0x27, 0x01, 0x00);
            Command(0x11, 0x03);
            Window(0, 0, 127, 295);
            Command(0x21, 0x00, 0x80);
        }

        /// <summary>The library's SetLut_by_host.</summary>
        public void Waveform(byte[] setting)
        {
            Command(0x32, setting[..153]);
            Command(0x3F, setting[153]);
            Command(0x03, setting[154]);
            Command(0x04, setting[155], setting[156], setting[157]);
            Command(0x2C, setting[158]);
        }

        public void Fill(byte command, byte value)
        {
            Window(0, 0, 127, 295);
            Command(command, [.. Enumerable.Repeat(value, 16 * 296)]);
        }

        public double Refresh(byte sequence)
        {
            Command(0x22, sequence);
            Command(0x20);
            return WaitUntilIdle();
        }

        /// <summary>An 8 x 8 block of black in a RAM.</summary>
        public void Block(int x, int y, byte command = 0x24, byte value = 0x00)
        {
            Window(x, y, x + 7, y + 7);
            Command(command, value, value, value, value, value, value, value, value);
        }

        public float At(int x, int y) => Display.Glass.Blackness(x, y);

        /// <summary>Waveshare's SetFrameMemory_Partial up to its window: a reset, the waveform, ping-pong, no border, and the voltages.</summary>
        public void BeginPartial()
        {
            PulseReset();
            Command(0x32, Ssd1680Waveform.PartialUpdate[..153]);
            Command(0x37, 0, 0, 0, 0, 0, 0x40, 0, 0, 0, 0);
            Command(0x3C, 0x80);
            Assert.Equal(Start, Refresh(0xC0), 6);
        }
    }

    [Fact(DisplayName = "SSD1680: a full update takes its waveform's 1.94 s with the voltages' start and stop, flickers, and ends black and white")]
    public void FullUpdate()
    {
        var bench = new Bench();
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FullUpdate);
        bench.Fill(0x24, 0xFF);
        bench.Block(8, 100);
        Assert.Equal(0, bench.At(8, 100));
        bench.Command(0x22, 0xC7);
        bench.Command(0x20);
        Assert.True(bench.Display.Busy);
        double from = bench.Time;
        float most = 0;
        while (bench.Display.Busy)
        {
            bench.Wait(bench.Display.NextChange - bench.Time);
            most = Math.Max(most, bench.At(60, 200));
        }
        Assert.Equal(Start + 1.94 + Stop, bench.Time - from, 6);
        Assert.True(0.5 < most); // a white pixel turned dark on the way
        Assert.Equal(0, bench.At(60, 200));
        Assert.Equal(1, bench.At(8, 100));
        Assert.Equal(1, bench.At(15, 107));
        Assert.Equal(0, bench.At(16, 100));
        Assert.Equal(0, bench.At(8, 108));
    }

    [Fact(DisplayName = "SSD1680: the fast waveform takes 1 s, and the four grays 2.28 s, from the program or from the OTP memory by temperature")]
    public void FastAndGrays()
    {
        var bench = new Bench();
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FastUpdate);
        bench.Fill(0x24, 0xFF);
        bench.Block(0, 0);
        Assert.Equal(Start + 1.0 + Stop, bench.Refresh(0xC7), 6);
        Assert.Equal(1, bench.At(0, 0));
        Assert.Equal(0, bench.At(8, 0));

        // The V3 program: the temperature register set to 90, then a sequence that loads the waveform but not the temperature.
        bench.Init();
        bench.Command(0x1A, 90);
        bench.Fill(0x24, 0x00);
        bench.Fill(0x26, 0x00);
        bench.Block(8, 0, 0x24, 0xFF);   // light gray: 1 in the black and white RAM
        bench.Block(16, 0, 0x26, 0xFF);  // dark gray: 1 in the red RAM
        bench.Block(24, 0, 0x24, 0xFF);
        bench.Block(24, 0, 0x26, 0xFF);
        Assert.InRange(bench.Refresh(0xD7), Start + 2.28 + Stop, Start + 2.285 + Stop);
        Assert.Equal(0, bench.At(0, 0));
        Assert.InRange(bench.At(8, 0), 0.25, 0.40);
        Assert.InRange(bench.At(16, 0), 0.65, 0.85);
        Assert.Equal(1, bench.At(24, 0));

        bench.Init();
        bench.Command(0x1A, 100);
        Assert.InRange(bench.Refresh(0xD7), Start + 1.0 + Stop, Start + 1.005 + Stop);
        bench.Command(0x18, 0x80); // the internal sensor: 25 degrees C, so the full update
        Assert.InRange(bench.Refresh(0xF7), Start + 1.94 + Stop, Start + 1.945 + Stop);
    }

    [Fact(DisplayName = "SSD1680: partial updates move only the pixels that changed since the last one, in 0.64 s, over resets, by ping-pong")]
    public void PartialUpdates()
    {
        var bench = new Bench();
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FullUpdate);
        bench.Fill(0x24, 0xFF);
        bench.Fill(0x26, 0xFF);
        bench.Block(64, 8);
        bench.Block(64, 8, 0x26);
        bench.Refresh(0xC7);

        bench.BeginPartial();
        bench.Block(0, 8);
        bench.Command(0x22, 0x0F);
        bench.Command(0x20);
        bench.Wait(0.1);
        Assert.InRange(bench.At(0, 8), 0.5, 0.9);
        Assert.Equal(1, bench.At(64, 8)); // it does not flicker
        Assert.Equal(0, bench.At(64, 100));
        Assert.Equal(0.64 - 0.1 + Stop, bench.WaitUntilIdle(), 6);
        Assert.Equal(1, bench.At(0, 8));

        // The next one clears the block and draws another: the picture before is in the other RAM.
        bench.BeginPartial();
        bench.Block(0, 8, value: 0xFF);
        bench.Block(8, 8);
        bench.Refresh(0x0F);
        Assert.Equal(0, bench.At(0, 8));
        Assert.Equal(1, bench.At(8, 8));

        // Without ping-pong the red RAM keeps an older picture, and a pixel that turned black since stays.
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FullUpdate);
        bench.Fill(0x24, 0xFF);
        bench.Fill(0x26, 0xFF);
        bench.Refresh(0xC7);
        bench.Waveform(Ssd1680Waveform.PartialUpdate);
        bench.Block(0, 8);
        bench.Refresh(0xCF);
        bench.Block(0, 8, value: 0xFF);
        bench.Refresh(0xCF);
        Assert.InRange(bench.At(0, 8), 0.7, 0.9); // the waveform's last frame only lightens it

        // A V3 panel's partial update from its OTP memory.
        bench.Init();
        bench.Fill(0x24, 0xFF);
        bench.Fill(0x26, 0xFF);
        bench.Refresh(0xF7);
        bench.PulseReset();
        bench.Block(40, 40);
        Assert.InRange(bench.Refresh(0xFF), Start + 0.64 + Stop, Start + 0.645 + Stop);
        Assert.Equal(1, bench.At(40, 40));
        bench.PulseReset();
        bench.Block(40, 40, value: 0xFF);
        bench.Refresh(0xFF);
        Assert.Equal(0, bench.At(40, 40));
    }

    [Fact(DisplayName = "SSD1680: what is sent while BUSY is high is lost; the status can be read")]
    public void BusyLosesCommands()
    {
        var bench = new Bench();
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FullUpdate);
        bench.Fill(0x24, 0xFF);
        bench.Window(0, 0, 127, 295);
        Assert.Equal([(byte?)0x01], bench.Read(0x2F, 1));
        bench.Command(0x22, 0xC7);
        bench.Command(0x20);
        Assert.Equal([(byte?)0x05], bench.Read(0x2F, 1));
        bench.Command(0x24, 0x00, 0x00);
        Assert.Null(bench.Read(0x27, 1)[0]);
        bench.WaitUntilIdle();
        Assert.Equal([0x00, 0xFF, 0xFF], bench.Read(0x27, 3).Select(value => value!.Value));
        bench.Refresh(0xC7);
        Assert.Equal(0, bench.At(0, 0));
    }

    [Fact(DisplayName = "SSD1680: an update without the voltages keeps BUSY high for its time and the picture as it is; without a clock nothing happens")]
    public void UpdateWithoutVoltages()
    {
        var bench = new Bench();
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FullUpdate);
        bench.Fill(0x24, 0x00);
        Assert.Equal(0, bench.Refresh(0x04));
        Assert.Equal(1.94, bench.Refresh(0x84), 6);
        Assert.Equal(0, bench.At(0, 0));
        Assert.Equal(Start, bench.Refresh(0xC0), 6);
        Assert.Equal(0, bench.Refresh(0xC0)); // they are on
        bench.Refresh(0x04);
        Assert.Equal(1, bench.At(0, 0));
        Assert.Equal(Stop, bench.Refresh(0x83), 6);
    }

    [Fact(DisplayName = "SSD1680: a reset during an update leaves the pixels on their way")]
    public void ResetDuringUpdate()
    {
        var bench = new Bench();
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FastUpdate);
        bench.Fill(0x24, 0xFF);
        bench.Command(0x22, 0xC7);
        bench.Command(0x20);
        bench.Wait(Start + 0.1);
        bench.PulseReset();
        Assert.False(bench.Display.Busy);
        Assert.InRange(bench.At(50, 50), 0.4, 0.8);
        bench.Wait(5);
        Assert.InRange(bench.At(50, 50), 0.4, 0.8);
    }

    [Theory(DisplayName = "SSD1680: deep sleep holds BUSY high and ignores everything until a reset; mode 1 keeps the RAMs and mode 2 does not")]
    [InlineData(1, true)]
    [InlineData(3, false)]
    public void DeepSleeps(byte mode, bool kept)
    {
        var bench = new Bench();
        bench.Init();
        bench.Fill(0x24, 0xA5);
        bench.Command(0x10, mode);
        Assert.True(bench.Display.Busy);
        Assert.True(double.IsPositiveInfinity(bench.Display.NextChange));
        bench.Command(0x12);
        Assert.Null(bench.Read(0x2F, 1)[0]);
        bench.Wait(1);
        Assert.True(bench.Display.Busy);
        bench.PulseReset();
        Assert.False(bench.Display.Busy);
        bench.Window(0, 0, 127, 295);
        Assert.Equal(kept, bench.Read(0x27, 101).Skip(1).All(value => 0xA5 == value));
    }

    [Fact(DisplayName = "SSD1680: the address counters go around the window in the entry mode's directions")]
    public void EntryModes()
    {
        byte[] Written(byte mode, byte[] window, byte column, byte row)
        {
            var bench = new Bench();
            bench.Init();
            bench.Fill(0x24, 0x00);
            bench.Command(0x11, mode);
            bench.Command(0x44, window[0], window[1]);
            bench.Command(0x45, window[2], 0, window[3], 0);
            bench.Command(0x4E, column);
            bench.Command(0x4F, row, 0);
            bench.Command(0x24, 1, 2, 3, 4, 5);
            // Columns 1 and 2 of rows 1 and 2, as they stand.
            bench.Command(0x11, 0x03);
            return [.. new[] { (1, 1), (2, 1), (1, 2), (2, 2) }.Select(place =>
            {
                bench.Command(0x4E, (byte)place.Item1);
                bench.Command(0x4F, (byte)place.Item2, 0);
                return bench.Read(0x27, 2)[1]!.Value;
            })];
        }
        Assert.Equal([5, 2, 3, 4], Written(3, [1, 2, 1, 2], 1, 1));     // right, then down, and around
        Assert.Equal([4, 3, 2, 5], Written(0, [2, 1, 2, 1], 2, 2));     // left, then up
        Assert.Equal([3, 4, 5, 2], Written(1, [1, 2, 2, 1], 1, 2));     // right, then up
        Assert.Equal([5, 3, 2, 4], Written(7, [1, 2, 1, 2], 1, 1));     // down, then right
    }

    [Fact(DisplayName = "SSD1680: the sources start at S0 or S8, the RAMs read inverted or as 0, and the gates run backward or in part")]
    public void SourcesOptionsAndGates()
    {
        var bench = new Bench();
        void Draw(params byte[] control)
        {
            bench.Command(0x21, control);
            bench.Refresh(0xC7);
        }
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FullUpdate);
        bench.Fill(0x24, 0xFF);
        bench.Block(8, 0);
        Draw(0x00, 0x80);
        Assert.Equal(1, bench.At(8, 0));
        Draw(0x00, 0x00); // the RAM's column 8 is on S8, the glass's first
        Assert.Equal(1, bench.At(0, 0));
        Assert.Equal(0, bench.At(8, 0));
        Draw(0x08, 0x80);
        Assert.Equal(0, bench.At(8, 0));
        Assert.Equal(1, bench.At(0, 0));
        Draw(0x04, 0x80);
        Assert.Equal(1, bench.At(8, 0));
        Assert.Equal(1, bench.At(0, 0));
        bench.Command(0x01, 0x27, 0x01, 0x01);
        Draw(0x00, 0x80);
        Assert.Equal(1, bench.At(8, 295));
        Assert.Equal(0, bench.At(8, 0));
        // 150 gates from the 74th: the rest keep the picture.
        bench.Command(0x01, 0x95, 0x00, 0x00);
        bench.Command(0x0F, 0x4A, 0x00);
        bench.Fill(0x24, 0x00);
        Draw(0x00, 0x80);
        Assert.Equal([0, 1, 1, 0], new[] { 73, 74, 223, 224 }.Select(y => (int)bench.At(100, y)));
    }

    [Fact(DisplayName = "SSD1680: with SM set the even gates come first; GD exchanges the two of each pair")]
    public void GateOrders()
    {
        int GateOfRow(byte option, byte row)
        {
            var bench = new Bench();
            bench.Init();
            bench.Waveform(Ssd1680Waveform.FastUpdate);
            bench.Fill(0x24, 0xFF);
            bench.Command(0x01, 0x27, 0x01, option);
            bench.Window(0, row, 7, row);
            bench.Command(0x24, 0x00);
            bench.Refresh(0xC7);
            return Enumerable.Range(0, Ssd1680.Height).Single(y => 1 == bench.At(0, y));
        }
        // The data sheet's table in section 8.1.
        Assert.Equal([2, 3], new byte[] { 2, 3 }.Select(row => GateOfRow(0, row)));
        Assert.Equal([3, 2], new byte[] { 2, 3 }.Select(row => GateOfRow(4, row)));
        Assert.Equal([146, 147, 1], new byte[] { 73, 221, 148 }.Select(row => GateOfRow(2, row)));
        Assert.Equal([147, 0], new byte[] { 73, 148 }.Select(row => GateOfRow(6, row)));
    }

    [Fact(DisplayName = "SSD1680: the border follows a pixel table or stays, and the settings and detections read back")]
    public void BorderAndReads()
    {
        var bench = new Bench();
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FastUpdate);
        bench.Refresh(0xC7);
        Assert.Equal(0, bench.Display.Glass.Border);
        bench.Command(0x3C, 0x04);
        bench.Refresh(0xC7);
        Assert.Equal(1, bench.Display.Glass.Border);
        bench.Command(0x3C, 0x80);
        bench.Refresh(0xC7);
        Assert.Equal(1, bench.Display.Glass.Border);
        bench.Command(0x3C, 0x05);
        bench.Refresh(0xC7);
        Assert.Equal(0, bench.Display.Glass.Border);

        bench.Command(0x1A, 0x19, 0x40);
        Assert.Equal([0x19, 0x40], bench.Read(0x1B, 2).Select(value => value!.Value));
        bench.Command(0x18, 0x80);
        bench.Refresh(0xA1);
        Assert.Equal([0x19, 0x00], bench.Read(0x1B, 2).Select(value => value!.Value));
        bench.Command(0x37, 0x80, 1, 2, 3, 4, 0x40, 6, 7, 8, 9);
        bench.Command(0x2C, 0x36);
        Assert.Equal([0x80, 0x36, 1, 2, 3, 4, 0x40, 6, 7, 8, 9], bench.Read(0x2D, 11).Select(value => value!.Value));
        bench.Command(0x38, 10, 11, 12);
        Assert.Equal([10, 11, 12, 0], bench.Read(0x2E, 4).Select(value => value!.Value));

        // The high voltage is looked for three times, 20 ms apart, and not found; then found at the first.
        bench.Command(0x14, 0x13);
        Assert.Equal(0.060, bench.WaitUntilIdle(), 6);
        Assert.Equal((byte)0x21, bench.Read(0x2F, 1)[0]);
        bench.Refresh(0xC0);
        bench.Command(0x14, 0x13);
        Assert.Equal(0.020, bench.WaitUntilIdle(), 6);
        bench.Display.SupplyVolts = 2.4;
        bench.Command(0x15, 0x07);
        bench.WaitUntilIdle();
        Assert.Equal((byte)0x11, bench.Read(0x2F, 1)[0]);

        bench.Command(0x47, 0x91); // white first, steps of 16 x 16
        Assert.True(0 < bench.WaitUntilIdle());
        bench.Window(0, 15, 127, 295);
        Assert.Equal([0x00, 0xFF, 0xFF, 0x00, 0x00, 0xFF], bench.Read(0x27, 6).Select(value => value!.Value));
    }

    [Fact(DisplayName = "SSD1680: the waveforms take the times they are marked with, at the voltages of the data sheet's table")]
    public void Waveforms()
    {
        static double Seconds(byte[] setting) => Ssd1680Waveform.Phases(setting).Sum(phase => phase.Frames * phase.FrameSeconds);
        Assert.Equal(1.00, Seconds(Ssd1680Waveform.FastUpdate), 9);
        Assert.Equal(2.28, Seconds(Ssd1680Waveform.FourGrays), 9);
        Assert.Equal([15, 9, 17, 2.4, 5, 8.8, 0], new byte[] { 0x41, 0x23, 0x4B, 0x8E, 0xA8, 0xCE, 0x00 }
            .Select(setting => Math.Round(Ssd1680Waveform.HighVolts(setting), 6)));
        Assert.Equal([-15, -5.5, -17, 0], new byte[] { 0x32, 0x0C, 0x3A, 0x00 }.Select(Ssd1680Waveform.LowVolts));
    }

    [Fact(DisplayName = "SSD1680: the glass keeps its picture without power; the RAMs and the registers do not")]
    public void PowerLost()
    {
        var bench = new Bench();
        bench.Init();
        bench.Waveform(Ssd1680Waveform.FastUpdate);
        bench.Fill(0x24, 0x00);
        bench.Refresh(0xC7);
        byte[] picture = bench.Display.Glass.Save();
        bench.Display.Powered = false;
        Assert.False(bench.Display.Busy);
        Assert.Equal(1, bench.At(0, 0));
        bench.Display.Powered = true;
        bench.Command(0x1A, 0x19, 0x40); // too early
        bench.Wait(0.010);
        Assert.Equal([0x7F, 0xF0], bench.Read(0x1B, 2).Select(value => value!.Value));
        Assert.Contains(bench.Read(0x27, 50), value => 0 != value);
        var other = new Bench();
        other.Display.Glass.Restore(picture);
        Assert.Equal(1, other.At(127, 295));
    }
}
