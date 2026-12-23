// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's registers as an Arduino sketch finds them, and its peripherals' after their reset, against those a
/// Feather ESP32-S3 TFT printed (tools/measurements/s3_audit). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_AUDIT_SKETCH the .ino.merged.bin of that folder's RegisterAudit.</summary>
public class Esp32S3RegisterAuditTests
{
    private static string Measured([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "tools", "measurements", "s3_audit", "measured_feather_esp32s3_tft.txt");

    // The registers that hold other values from one run or one board to the next, or that the simulator does not have.
    private static readonly Dictionary<string, string[]> Others = new()
    {
        // The time, a sleep's leftovers, the ROM's slow clock calibration, and the RTC domain's internal state.
        ["RTC_CNTL"] = ["010", "018", "054", "0d4", "0ec"],
        // The levels of pins that nothing drives.
        ["RTC_IO"] = ["024"],
        ["GPIO"] = ["03c", "040"],
        // The ADC's and the coprocessor's internal states, and the touch pads' readings.
        ["SENS"] = ["004", "0e4", .. Enumerable.Range(0, 16).Select(n => $"{0xA0 + 4 * n:x3}")],
        ["SYSTEM"] = ["054"],
        ["SYSCON"] = ["08c", "098"],
        // Counts of the caches' accesses.
        ["EXTMEM"] = ["0c8", "0cc", "0d4", "0d8"],
        // Times.
        ["SYSTIMER"] = ["018", "044", "04c", "074", "07c"],
        // SPI_MEM_INT_RAW, and the flash's status as last read.
        ["SPI0"] = ["0f8"],
        ["SPI1"] = ["02c", "0f8"],
        // The USB bus's reset and frames.
        ["USB_SERIAL_JTAG"] = ["008", "024", "038"],
        // The FIFOs' places in the UARTs' memory. UART2's RXD and CTS read low until the program gives them pins.
        ["UART1"] = ["064", "068"],
        ["UART2"] = ["004", "01c", "064", "068"],
        ["RMT"] = ["06c"],
    };

    private static Dictionary<(string Block, string Offset), string> Registers(IEnumerable<string> lines)
    {
        var registers = new Dictionary<(string, string), string>();
        string block = "";
        foreach (string line in lines)
        {
            string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (2 == words.Length && words[1].StartsWith("600", StringComparison.Ordinal) && !words[0].Contains(':')) block = words[0];
            else
                foreach (string word in words)
                    if (12 == word.Length && ':' == word[3]) registers[(block, word[..3])] = word[4..];
        }
        return registers;
    }

    [Fact(DisplayName = "ESP32-S3: a sketch finds a real Feather's register values")]
    public void AsMeasured()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_AUDIT_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_FEATHER_AUDIT_SKETCH does not name the built sketch.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = program });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
        var said = new List<string>();
        simulation.Terminal!.LineReceived += line => said.Add(line.Trim());
        simulation.PowerOn();
        for (int t = 0; 80 > t && !said.Contains("end"); ++t) simulation.RunMilliseconds(100);
        Assert.True(said.Contains("end"), $"The sketch did not finish: {string.Join('\n', said.TakeLast(8))}");
        var simulated = Registers(said);
        var measured = Registers(File.ReadLines(Measured()));
        Assert.True(1700 < measured.Count, $"{measured.Count}");
        string[] wrong = [.. measured.Where(r => !Others.GetValueOrDefault(r.Key.Block, []).Contains(r.Key.Offset)).Where(r => simulated.GetValueOrDefault(r.Key) != r.Value)
            .Select(r => $"{r.Key.Block} {r.Key.Offset} {r.Value} {simulated.GetValueOrDefault(r.Key)}")];
        Assert.True(0 == wrong.Length, string.Join('\n', wrong));
    }
}
