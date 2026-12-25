// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.C6;

namespace UBoardSim.Tests;

/// <summary>Runs the measurement sketches that serve both the ESP32-C3 and the ESP32-C6 (tools/measurements/c3_c6_*) and compares what they
/// print with what a XIAO ESP32C3 and an ESP32-C6 board printed, and one of them with a Feather ESP32-S3 TFT's. Skipped unless
/// UBOARDSIM_ESP32C3_ROM_ELF, UBOARDSIM_ESP32C6_ROM_ELF, and UBOARDSIM_ESP32S3_ROM_ELF name the mask ROMs and UBOARDSIM_C3_C6_SKETCHES a
/// folder with c3/NAME.ino.merged.bin, c6/NAME.ino.merged.bin, and s3/NAME.ino.merged.bin.</summary>
public partial class Esp32C3C6MeasurementTests
{
    const string Boards = "ESP32-C3 and ESP32-C6: ";

    /// <summary>What a simulated chip prints up to "end", or in the time given.</summary>
    static string Printed(string chip, string sketch, double seconds, ulong followed = 0)
    {
        string romVariable = $"UBOARDSIM_ESP32{chip.ToUpperInvariant()}_ROM_ELF";
        string? rom = Environment.GetEnvironmentVariable(romVariable), folder = Environment.GetEnvironmentVariable("UBOARDSIM_C3_C6_SKETCHES");
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{romVariable} does not name the mask ROM.");
        string program = Path.Combine(folder ?? "", chip, $"{sketch}.ino.merged.bin");
        Assert.SkipUnless(null != folder && File.Exists(program), "UBOARDSIM_C3_C6_SKETCHES does not name the folder of the built sketches.");
        byte[] romImage = File.ReadAllBytes(rom!), flash = File.ReadAllBytes(program);
        ulong limit = (ulong)(seconds * 160_000_000);
        string printed;
        if ("c3" == chip)
        {
            var c3 = new Esp32C3();
            c3.LoadRom(romImage);
            c3.LoadFlash(0, flash);
            c3.Reset();
            while (limit > c3.Cycles && !c3.UsbConsole.ToString().Contains("\nend", StringComparison.Ordinal))
            {
                c3.Bus.Peripherals.Gpio.FollowedPins = followed;
                c3.RunRound();
            }
            printed = c3.UsbConsole.ToString();
        }
        else if ("s3" == chip)
        {
            var feather = new FeatherEsp32S3Tft(romImage);
            feather.LoadFlash(0, flash);
            for (double t = 0; seconds > t && !feather.Chip.UsbConsole.ToString().Contains("\nend", StringComparison.Ordinal); t += 0.1)
            {
                feather.Chip.Bus.Peripherals.Gpio.FollowedPins = followed;
                feather.Chip.RunSeconds(0.1);
            }
            printed = feather.Chip.UsbConsole.ToString();
        }
        else
        {
            var c6 = new Esp32C6();
            c6.LoadRom(romImage);
            c6.LoadFlash(0, flash);
            c6.Reset();
            while (limit > c6.Cycles && !c6.UsbConsole.ToString().Contains("\nend", StringComparison.Ordinal))
            {
                c6.Bus.Peripherals.Gpio.FollowedPins = followed;
                c6.RunRound();
            }
            printed = c6.UsbConsole.ToString();
        }
        return printed;
    }

    /// <summary>What a sketch prints from its name to "end" on a simulated chip.</summary>
    /// <param name="followed">The pins whose every edge counts, a bit for each, as those wired on the breadboard do.</param>
    static string[] Run(string chip, string sketch, double seconds = 30, ulong followed = 0) =>
        [.. Printed(chip, sketch, seconds, followed).Split('\n').Select(line => line.TrimEnd()).SkipWhile(line => sketch != line).TakeWhile(line => "end" != line)];

    static string Printout(string chip, string more = "") =>
        $"measured_{more}{chip switch { "c3" => "xiao_esp32c3", "c6" => "esp32c6", _ => "feather_esp32s3_tft" }}.txt";

    [GeneratedRegex(@"\b\d+(\.\d+)?\b")]
    private static partial Regex Number();

    static double[] Numbers(string text) => [.. Number().Matches(text).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture))];

    /// <summary>Compares line by line: the text must be the same, and each number within the tolerance. Lines that
    /// <paramref name="apart"/> names are not modeled.</summary>
    static void Compare(string[] board, string[] simulated, Func<double, double> tolerance, Func<string, bool>? apart = null)
    {
        board = [.. board.TakeWhile(line => "end" != line)];
        Assert.True(board.Length == simulated.Length, $"{board.Length} lines on the board: {string.Join('\n', simulated)}");
        var wrong = new List<string>();
        foreach (var (real, own) in board.Zip(simulated))
        {
            if (real == own || true == apart?.Invoke(real)) continue;
            bool agree = Number().Replace(real, "#") == Number().Replace(own, "#")
                && Numbers(real).Zip(Numbers(own)).All(p => tolerance(p.First) >= Math.Abs(p.First - p.Second));
            if (!agree) wrong.Add($"{real} | {own}");
        }
        Assert.True(0 == wrong.Count, string.Join('\n', wrong));
    }

    [Theory(DisplayName = Boards + "SHA, AES, RSA, the C6's ECC, and memory-to-memory DMA take the real ones' times and give their results")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void EngineTimes(string chip) =>
        // A copy of one word is quicker on the chips.
        Compare(FeatherMeasurement.Printed("c3_c6_engine_times", Printout(chip)), Run(chip, "EngineTimes"), cycles => Math.Max(45, 0.02 * cycles),
            line => line.StartsWith("memory to memory in bursts, bytes") && Regex.IsMatch(line, "bytes [14]:"));

    [Theory(DisplayName = Boards + "RSA's memory without power, copies with bursts on one side, and the C6's protection against power analysis are as measured")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void EngineStates(string chip) =>
        // The AES's OUT channel reports its end when it has fetched the blocks here, not near the end of the work. The C6's
        // SHA by DMA took from 2885 to 2949 cycles for the same work.
        Compare(FeatherMeasurement.Printed("c3_c6_engine_times", Printout(chip, "more_")), Run(chip, "EngineMore"), cycles => Math.Max(65, 0.02 * cycles),
            line => line.StartsWith("AES state") || line.StartsWith("RSA memory cleared, power back 0"));

    [Theory(DisplayName = Boards + "ADC conversions, by their clocks and waits, the temperature sensor, and the analog I2C bus take the real ones' times")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void AnalogTimes(string chip)
    {
        // The value of an analog register, and the first functions' times, which hang on the flash cache.
        static bool Apart(string line) => line.StartsWith("the first") || line.StartsWith("analog register 0") || line.StartsWith("CTRL");
        static string[] Lines(string[] lines) => [.. lines.Select(line => Regex.Replace(line, @"^(analog register \d+): [0-9a-f]+ ", "$1 "))];
        // With the SAR clock divided by 4 and 8, the chips' clocks between them do not follow the divider evenly.
        Compare(Lines(FeatherMeasurement.Printed("c3_c6_analog_times", Printout(chip))), Lines(Run(chip, "AnalogTimes")), t => Math.Max(5, 0.03 * t),
            line => Apart(line) || line.StartsWith("SAR clock divider 4") || line.StartsWith("SAR clock divider 8"));
    }

    /// <summary>The first values of a filter's line after its pin went high, or down from its top.</summary>
    static double[] Step(string line, bool up)
    {
        var values = line[(line.IndexOf(':') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(run => run.Split('x'))
            .SelectMany(run => Enumerable.Repeat(double.Parse(run[0], CultureInfo.InvariantCulture), 1 < run.Length ? int.Parse(run[1], CultureInfo.InvariantCulture) : 1)).ToArray();
        int start = Array.FindIndex(values, value => 40 < value);
        if (!up) start = Array.FindIndex(values, start + 580, value => 3050 > value);
        return values[start..(start + (up ? 60 : 8))];
    }

    [Theory(DisplayName = Boards + "the ADC's continuous conversions, filters, monitors, and calibration are the real ones'")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void AdcStream(string chip)
    {
        string[] board = FeatherMeasurement.Printed("c3_c6_adc_stream", Printout(chip)), simulated = Run(chip, "AdcStream");
        static bool Filter(string line) => Regex.IsMatch(line, @"^filter \d");
        // The codes at the ends of the range: a pulled-down pin read 3 on the XIAO, and 3.3 V read 3260 on the C6 where the calibration says 3226.
        static bool Codes(string line) => Regex.IsMatch(line, "^(words|unit 1|filter|reset|monitor pin 0)");
        Compare([.. board.Where(line => !Filter(line))], [.. simulated.Where(line => !Filter(line))], us => Math.Max(75, 0.06 * us), line => Codes(line) || line.StartsWith("monitor behind"));
        Compare([.. board.Where(line => line.StartsWith("attenuation"))], [.. simulated.Where(line => line.StartsWith("attenuation"))], _ => 0);
        // With a factor of 1 the XIAO's filter goes one over 4095, which reads 0.
        foreach (var (real, own) in board.Where(Filter).Zip(simulated.Where(Filter)).Where(pair => !pair.First.StartsWith("filter 1") && !pair.First.Contains("channel 4")))
            foreach (bool up in "c3" == chip ? new[] { true, false } : [true]) // the C6's lines, full of its ADC's noise, end before the fall
                Assert.All(Step(real, up).Zip(Step(own, up)), pair => Assert.InRange(pair.First - pair.Second, -4 - 0.012 * pair.First, 4 + 0.012 * pair.First));
    }

    [Theory(DisplayName = Boards + "the UART's RS-485 driver enable, delays, clash, and deafness, and IrDA's pulses are the real ones'")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void Rs485(string chip)
    {
        // With both delay bits, the XIAO's DTR falls for 0.2 us between two frames.
        Compare(FeatherMeasurement.Printed("c3_c6_rs485", Printout(chip)), Run(chip, "Rs485"), _ => 2,
            line => "c3" == chip && line.StartsWith("  EN HEAR DL0 DL1"));
    }

    [Theory(DisplayName = "ESP32-C3, ESP32-C6, and ESP32-S3: SPI2 as a device answers, keeps, and reports what the real one does, in full and half duplex, with DMA and without")]
    [InlineData("c3")]
    [InlineData("c6")]
    [InlineData("s3")]
    public void SpiDevice(string chip)
    {
        string[] printed = Run(chip, "SpiDevice", 6);
        string[] measured = [.. FeatherMeasurement.Printed("esp_spi_device", Printout(chip)).TakeWhile(line => "end" != line).Select(line => line.TrimEnd())];
        if ("c3" == chip)
        {
            // After a transaction of a single bit the ESP32-C3 sends what the buffer held before that bit came.
            int at = Array.IndexOf(measured, "2 bits of B5C396") + 1;
            measured[at] = printed[at];
        }
        if ("s3" == chip)
        {
            // Of 4 bytes that DMA has no room for, the ESP32-S3 tells only as the transaction ends.
            int at = Array.IndexOf(measured, "  64 bits given, 96 clocked: ESP_OK, trans_len 96", Array.IndexOf(measured, "the driver with DMA: ESP_OK")) - 1;
            measured[at] = printed[at];
        }
        Assert.Equal(measured, printed);
    }

    [Theory(DisplayName = Boards + "I2S as a device sends and takes the bits that the real chips did, whatever the controller's slots")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void I2sDevice(string chip) =>
        Assert.Equal(FeatherMeasurement.Printed("esp_i2s_device", Printout(chip)).TakeWhile(line => "end" != line).Select(line => line.TrimEnd()), Run(chip, "I2sDevice", 6));

    [Theory(DisplayName = Boards + "the RMT's clocks, receive filter, short levels, and carrier, and the C6's pulse counter's filter are the real ones'")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void RmtAndPcnt(string chip)
    {
        // Levels of 1 to 9 ticks at the full clock, too short for the transmitter, which repeats them (GAPS.md S3-18). The CPU comes to its
        // loop after the shortest high's rise, and into a carrier on a low at any of its cycles; and each chip's RC_FAST clock is its own.
        static bool Apart(string line) => Regex.IsMatch(line, @"FILTER_THRES 1, 1:|FILTER_THRES [012], .*pulses|^  DIV_CNT \d, [1-9]:|(80 MHz / [12]|XTAL / 1), DIV_CNT 1:|CARRIER_OUT_LV 0: \d+ |RC_FAST|A 0, B 0");
        string[] board = FeatherMeasurement.Printed("c3_c6_rmt_pcnt", Printout(chip)), simulated = Run(chip, "RmtPcnt");
        static bool Long(string line) => Regex.IsMatch(line, @"^  (A \d|XTAL|80 MHz)|CARRIER_OUT_LV \d: \d+ ");
        Compare([.. board.Where(line => !Long(line))], [.. simulated.Where(line => !Long(line))], _ => 3, Apart);
        // Lengths as the CPU's loop sees them.
        Compare([.. board.Where(Long)], [.. simulated.Where(Long)], cycles => 60 + cycles / 60, Apart);
    }

    [Theory(DisplayName = Boards + "pins that nothing drives any more keep reading high for a while, and never rise from low")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void FloatingPins(string chip)
    {
        // The pins' own times differ by up to 50 times; the simulator gives them all one.
        string[] simulated = Run(chip, "FloatingPins");
        Assert.Equal(FeatherMeasurement.Printed("floating_pins", Printout(chip)).SkipWhile(line => "FloatingPins" != line).TakeWhile(line => "end" != line).Count(), simulated.Length);
        Assert.All(simulated.Skip(1), line => Assert.Matches(@"^GPIO\d+: \d{5} \d{5} - -$", line));
    }

    [Theory(DisplayName = Boards + "a UART on one open-drain pin hears itself from its first byte, as Espressif's example does on the boards")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void OneWireUart(string chip) => Assert.Contains("Received back: \"ONEWIRE\" -> one-wire OK", Printed(chip, "OneWire_UART_Demo", 2));

    [Fact(DisplayName = "ESP32-C3: the checksum of the RTC memory is the real one's, for each place and length")]
    public void RtcMemoryChecksum() =>
        Compare([.. FeatherMeasurement.Printed("esp_rtc_crc", Printout("c3")).SkipWhile(line => "RtcCrc" != line)], Run("c3", "RtcCrc"), _ => 0, line => line.EndsWith(" cycles"));

    [Theory(DisplayName = Boards + "light sleeps end by the timer, a pin, and a UART's edges, sleeps whose wakeup is there are refused, and deep sleeps wake, as on the boards")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void SleepWays(string chip)
    {
        // The slow clock is each chip's own, as is what its SRAM keeps. The boards were reset over USB, the simulator is switched on.
        static string[] Lines(IEnumerable<string> lines) => [.. lines.SkipWhile(line => "SleepWays" != line).Select(line =>
            Regex.Replace(line.Replace("start 1: reset cause 21, esp_reset_reason 11", "start 1: reset cause 1, esp_reset_reason 1"), "SRAM (?!c0de)[0-9a-f]{8}", "SRAM lost"))];
        // Codes, causes, and levels are the same; a wave of the chip's own oscillator ends the sleeps by pin and UART. The boot is up to 11 %
        // shorter, and the C6's third start waits for the charge of a pin that a deep sleep leaves without its pull-up.
        string[] board = Lines(FeatherMeasurement.Printed("c3_c6_sleep", Printout(chip))), simulated = Lines(Run(chip, "SleepWays", 25));
        static bool Start(string line) => line.StartsWith("  GPIO_OUT");
        Compare([.. board.Where(line => !Start(line))], [.. simulated.Where(line => !Start(line))], n => 200 < n ? Math.Max(120, n / 80) : 0,
            line => line.StartsWith("slow clock") || "c3" == chip && line.StartsWith("deep sleep with its pin's level there"));
        Compare([.. board.Where(Start)], [.. simulated.Where(Start)], n => n / 9, line => line.Contains(" 51093 us after"));
    }

    [Theory(DisplayName = Boards + "the dedicated GPIO drives and reads a pin, and the glitch filters drop the pulses that the real ones' do")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void FastGpio(string chip)
    {
        // Without a filter, a pulse of one CPU cycle reaches the C3's status nearly always and the C6's never.
        static string[] Lines(IEnumerable<string> lines) => [.. lines.SkipWhile(line => "FastGpio" != line).Select(line => Regex.Replace(line, "^no filter: 1=[0-9]+", "no filter:"))];
        Compare(Lines(FeatherMeasurement.Printed("c3_c6_fast_gpio", Printout(chip))), Lines(Run(chip, "FastGpio", 4)), n => 1000 < n ? n / 100 : 0);
    }

    [Theory(DisplayName = Boards + "UHCI carries a UART's bytes by DMA, ends frames when idle, by length, and at a break, and escapes them, as the real ones do")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void UhciFrames(string chip) =>
        // The hang and start interrupts after bytes that a stopped channel left behind, on the C3 (INT_RAW b and 1); and when the driver
        // reports a bad packet as a full buffer.
        Compare([.. FeatherMeasurement.Printed("c3_c6_uhci", Printout(chip)).Skip(2)], Run(chip, "UhciFrames"), t => 4000 < t ? 500 : 15 < t ? 40 : 10 < t ? 4 : 0,
            line => "c3" == chip && line.Contains("15 bytes, their sum") || line.EndsWith("UHCI INT_RAW b") || line.Contains("2048 bytes at"));

    [Theory(DisplayName = Boards + "UHCI's packets with headers, checksums, sequence numbers, and CRCs are taken and refused as on the real ones")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void UhciPackets(string chip) =>
        Compare([.. FeatherMeasurement.Printed("c3_c6_uhci", Printout(chip, "packets_")).Skip(2)], Run(chip, "UhciPackets"), _ => 0);

    [Theory(DisplayName = Boards + "SCL_RST_SLV_EN clears an I2C bus with the real ones' pulses, and its bit clears itself")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void BusClear(string chip)
    {
        // Pulses that never end stop at any moment, so what SCL does next, and the state in SR, depend on that moment.
        static string[] Lines(string[] lines) => [.. lines.Select(line => Regex.Replace(line, ", SR [0-9a-f]+$", ""))
            .Select((line, n) => 0 < n && Regex.IsMatch(lines[n - 1], " 0 pulses| 1 pulses|9 pulses, CONF_UPGATE 0") || 1 < n && line.Contains("SCL and SDA") && lines[n - 3].Contains("CONF_UPGATE 0") ? "" : line)];
        Compare(Lines([.. FeatherMeasurement.Printed("c3_c6_i2c_clear", Printout(chip)).Skip(2)]), Lines(Run(chip, "BusClear")), t => 100 < t ? 15 : 3);
    }

    /// <summary>The printout without what is known to differ: the low-power clock (16.2 MHz on the board and 17.5 here), the order in which
    /// a UART's FIFO keeps characters after it overflows, status bits of unused modem lines, and LP_IO's interrupt left by the pins.</summary>
    static string[] LowPowerLines(string[] lines) => [.. lines.Where(line => !line.StartsWith("received '") || 20 > line.Length)
        .Select(line => Regex.Replace(line, @"CLKDIV [0-9a-f]+", "CLKDIV"))
        .Select(line => line.StartsWith("LP UART a") ? Regex.Replace(line, @"\b(4|c|14)=[0-9a-f]+", "$1") : line)
        .Select(line => Regex.Replace(line, @"(STATUS|LP_IO_STATUS|LPPERI_INTERRUPT_SOURCE) [0-9a-f]+", "$1"))
        .Select(line => Regex.Replace(line, "^(cleared): .*", "$1"))
        .Select(line => Regex.Replace(line, @"(: )\d+( edges, in 0.1 us: \d+).*", "$1$2"))];

    [Fact(DisplayName = "ESP32-C6: the low-power UART and I2C send, receive, interrupt, and wake the low-power core as the real ones do")]
    public void LowPowerBuses() =>
        Compare(LowPowerLines([.. FeatherMeasurement.Printed("c6_low_power_buses", Printout("c6")).Skip(2)]), LowPowerLines(Run("c6", "LowPowerBuses")),
            number => 100 < number ? 0.12 * number : 30 < number ? 6 : 1);

    /// <summary>The parallel IO's printout without what depends on the moment: the clocks that an earlier program left in the PCR, the lines and
    /// states before the first data, interrupts that the driver has not cleared yet, bytes that come while it handles a frame's end, and bytes
    /// that it lost. The board of this printout also sent one transaction's first word twice.</summary>
    static string[] ParallelLines(string[] lines)
    {
        string Line(string line, int n)
        {
            if (2 < n && lines[n - 2].StartsWith("8 wide with a valid") || 3 < n && lines[n - 3].StartsWith("8 wide with a valid")) return "";
            line = Regex.Replace(line, " / PCR ([0-3]) .*", " / PCR $1");
            line = line.Replace("30\\ 30=", "30\\=");
            line = Regex.Replace(line, "^  before .*?: ((?:\\S+ ){20}).*", "$1").Replace("51=a5 ", "").Replace("=8005", "=8049");
            line = Regex.Replace(line, "^  states: \\S+", "  states:");
            line = Regex.Replace(line, " -?[0-9]+=[0-9a-f]?[08]4(?= )", "");
            if (0 < n && Regex.IsMatch(lines[n - 1], "^  [-#]+, CFG0") || 1 < n && lines[n - 2].StartsWith("a length of 6"))
                line = Regex.Replace(line, "^  (\\d) frames: (\\d+).*INT_RAW .: ([0-9a-f]{2,8}).*", "first $2, $3");
            return line;
        }
        return [.. lines.Select(Line).Select(line => line.TrimEnd())];
    }

    [Fact(DisplayName = "ESP32-C6: the parallel IO sends and receives at each clock, by its modes, with the times and interrupts of the real one")]
    public void ParallelIo() =>
        Compare(ParallelLines([.. FeatherMeasurement.Printed("c6_parallel_io", Printout("c6")).Skip(2)]), ParallelLines(Run("c6", "ParallelIo", 12)),
            number => 60 < number ? Math.Max(13, 0.03 * number) : 5);

    [Fact(DisplayName = "ESP32-C3: a program sleeps deeply, wakes by the timer, and counts its boots in the RTC memory")]
    public void DeepSleep()
    {
        string printed = Printed("c3", "TimerWakeUp", 14);
        Assert.Contains("rst:0x5 (DSLEEP)", printed);
        Assert.Contains("Boot number: 3", printed);
        Assert.Contains("Wakeup caused by timer", printed);
    }

    [Theory(DisplayName = Boards + "the pads' input enable, inversions, pulls, and hold, the sigma-delta modulator's density, and I2S's standard formats and PDM levels are the real ones'")]
    [InlineData("c3")]
    [InlineData("c6")]
    public void PadsAndSound(string chip)
    {
        // The modulator's bits come in another order. At a fast clock the raw receiver's second slot is a clock late on the chips; and the
        // clock's level is what a loop of the CPU's caught of a clock near its own pace.
        static string[] Lines(string[] lines) => [.. lines.Select(line => Regex.Replace(Regex.Replace(line, "(of 1024 high;).*", "$1"), @"clock high [\d.]+ %", "clock"))];
        string[] board = Lines(FeatherMeasurement.Printed("c3_c6_pads_and_sound", Printout(chip))), simulated = Lines(Run(chip, "PadsAndSound", followed: 0x38));
        static bool Density(string line) => line.Contains("of 1024 high");
        Compare([.. board.Where(line => !Density(line))], [.. simulated.Where(line => !Density(line))], number => 100 < number ? 4 : 0.25, line => line.StartsWith("raw PDM, stereo"));
        // The modulator misses its average by up to 1 in 256 on the chips.
        Compare([.. board.Where(Density)], [.. simulated.Where(Density)], _ => 1024 / 256);
    }

    /// <summary>A line's repeated 16-bit word from wherever the recording began, given from its smallest rotation.</summary>
    static string FromWordStart(string line) => Regex.Replace(line, "[01]{16,}$", bits =>
    {
        string word = bits.Value[..16];
        bool repeats = Enumerable.Range(0, bits.Length).All(n => bits.Value[n] == word[n % 16]);
        return repeats ? Enumerable.Range(0, 16).Select(n => word[n..] + word[..n]).Min(StringComparer.Ordinal)! : bits.Value;
    });

    [Theory(DisplayName = "ESP32-C3, ESP32-C6, and ESP32-S3: PDM's clock and data, converted and raw, change when the real ones' do")]
    [InlineData("c3")]
    [InlineData("c6")]
    [InlineData("s3")]
    public void PdmLines(string chip) =>
        // The converter's bits come in another order, so its data changes more or less often.
        Compare([.. FeatherMeasurement.Printed("c3_c6_pads_and_sound", Printout(chip, "pdm_")).Select(FromWordStart)],
            [.. Run(chip, "PdmLines", followed: "s3" == chip ? 0x60u : 0x38).Select(FromWordStart)], number => 100 < number ? 45 : 1,
            line => Regex.IsMatch(line, "^  at the (rise|fall) [01]{17,}$"));

    static readonly uint[] AcceptanceFilter = [0x40, 0x44, 0x48, 0x4C, 0x50, 0x54, 0x58, 0x5C];

    // The registers after a reset that hold a state, not a setting: the interrupts and lines of UART and I2C, the RMT's and GDMA's status,
    // and RSA's, which it does not give yet while it clears its memory. TWAI's acceptance filter is memory, with other values in each
    // controller, which no reset sets.
    static readonly Dictionary<string, uint[]> States = new()
    {
        ["UART0"] = [0x04, 0x1C], ["UART1"] = [0x04, 0x1C], ["I2C0"] = [0x20], ["RMT"] = [0x2C, 0x30, 0x34], ["GDMA"] = [0x78, 0xD8], ["RSA"] = [0x18, 0x20, 0x2C],
        ["TWAI0"] = AcceptanceFilter, ["TWAI1"] = AcceptanceFilter,
    };

    /// <summary>The registers that the lines "NAME after its reset: OFFSET=VALUE ..." and "NAME and: ..." list.</summary>
    static Dictionary<(string Name, uint Offset), uint> AfterReset(IEnumerable<string> lines) =>
        lines.Select(line => Regex.Match(line, @"^(\S+) (?:after its reset|and):(.*)$")).Where(m => m.Success)
            .SelectMany(m => m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(r => (m.Groups[1].Value, r.Split('='))))
            .ToDictionary(r => (r.Value, Convert.ToUInt32(r.Item2[0], 16)), r => Convert.ToUInt32(r.Item2[1], 16));

    static bool ListsRegisters(string line) => Regex.IsMatch(line, @"^\S+ (after its reset|and):");

    [Theory(DisplayName = Boards + "registers without a clock and in reset, the counters, and the values after a reset are the real ones'")]
    [InlineData("c3", "ClockGates", "")]
    [InlineData("c6", "ClockGates", "")]
    [InlineData("c3", "ClockMore", "more_")]
    [InlineData("c6", "ClockMore", "more_")]
    public void ClockGates(string chip, string sketch, string more)
    {
        string[] board = FeatherMeasurement.Printed("c3_c6_clock_gates", Printout(chip, more)), simulated = Run(chip, sketch);
        // The clocks' settings that a sketch before left, as the reset between two sketches does not reach them.
        string Settled(string line) => Regex.Replace(line, @"^(\S+) \([0-9a-f]+\)", "$1");
        Compare([.. board.Where(line => !ListsRegisters(line)).Select(Settled)], [.. simulated.Where(line => !ListsRegisters(line)).Select(Settled)],
            count => Math.Max(30, count / 500), line => line.StartsWith("SYSTEM clocks"));
        var real = AfterReset(board);
        foreach (var ((name, offset), value) in AfterReset(simulated))
        {
            // The C3's ADC controller keeps its settings.
            if (States.GetValueOrDefault(name, []).Contains(offset) || "c3" == chip && "SARADC" == name) continue;
            Assert.True(real.GetValueOrDefault((name, offset)) == value, $"{name} {offset:x}: {value:x}, {real.GetValueOrDefault((name, offset)):x} on the board");
        }
    }
}
