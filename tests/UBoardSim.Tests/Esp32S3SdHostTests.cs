// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using UBoardSim.Components;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's SD/MMC host against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_sd_host).</summary>
public class Esp32S3SdHostTests
{
    const int ClockTicks = 400; // 80 MHz / 200 kHz
    const uint Start = 1u << 31, Reply = 1u << 6, CheckCrc = 1u << 8, Data = 1u << 9, Writes = 1u << 10, Wait = 1u << 13;

    // STATUS without what the card's own lines show (DAT3, DAT0) and the last reply's index.
    const uint Compared = ~(1u << 8 | 1u << 9 | 0x3Fu << 11);

    static readonly string[] Printed = FeatherMeasurement.Printed("s3_sd_host", "measured_feather_esp32s3_tft.txt");

    /// <summary>The changes of RINTSTS and STATUS that the board printed for a case, by clocks from the command's start bit.</summary>
    static List<(int Clock, uint Raw, uint Status)> Measured(string name)
    {
        int at = Array.FindIndex(Printed, line => line.StartsWith(name + ": CMD", StringComparison.Ordinal));
        string events = Printed.Skip(at).First(line => line.StartsWith("  events", StringComparison.Ordinal));
        return Distinct(events.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(entry =>
        {
            string[] parts = entry[(entry.IndexOf(':') + 1)..].Split('/');
            return (int.Parse(entry[..entry.IndexOf(':')], CultureInfo.InvariantCulture), Hex(parts[0]), Hex(parts[1]) & Compared);
        }));
    }

    static uint Hex(string text) => uint.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    static List<(int Clock, uint Raw, uint Status)> Distinct(IEnumerable<(int Clock, uint Raw, uint Status)> entries)
    {
        var distinct = new List<(int Clock, uint Raw, uint Status)>();
        foreach (var entry in entries)
        {
            if (0 < distinct.Count && (distinct[^1].Raw, distinct[^1].Status) == (entry.Raw, entry.Status)) continue;
            // The sketch reads RINTSTS before STATUS, so that a change of both can show as two within a clock.
            if (0 < distinct.Count && (distinct[^1].Clock, distinct[^1].Status) == (entry.Clock, entry.Status)) distinct.RemoveAt(distinct.Count - 1);
            distinct.Add(entry);
        }
        return distinct;
    }

    static SdHost Host(uint blockSize, uint bytes, bool wide)
    {
        var card = new SdCard(new byte[1024 * 1024]);
        for (int n = 0; 16 > n; ++n) card.Image[n] = (byte)(0x30 + n);
        card.Command(3, 0);
        card.Command(7, SdCardAddress(card) << 16);
        // The board's block began 70 clocks after the command's end: 17 after the reply's.
        var host = new SdHost { AccessSeconds = 17 / 200e3 };
        host.Cards[0] = card;
        host.Write(0x800, 0x009F_EE01);
        host.Write(0x08, 25);
        host.Write(0x10, 1);
        host.Write(0x2C, Start | 1u << 21);
        host.Write(0x14, 400u << 8 | 100);
        host.Write(0x1C, blockSize);
        host.Write(0x20, bytes);
        host.Write(0x18, wide ? 1u : 0);
        host.Write(0x4C, 1u << 16 | 2);
        host.Write(0x44, ~0u);
        return host;
    }

    static uint SdCardAddress(SdCard card) => card.Command(3, 0)![0] >> 16;

    static List<(int Clock, uint Raw, uint Status)> Run(SdHost host, uint command, int clocks)
    {
        const int parts = 4;
        host.Write(0x2C, command | Start);
        var changes = new List<(int Clock, uint Raw, uint Status)>();
        for (int part = 0; clocks * parts > part; ++part)
        {
            changes.Add(((int)Math.Floor((double)part / parts) - 1, host.Read(0x44), host.Read(0x48) & Compared));
            host.Tick(ClockTicks / parts);
        }
        return Distinct(changes);
    }

    static void Same(string name, List<(int Clock, uint Raw, uint Status)> had)
    {
        var wanted = Measured(name);
        int same = had.Zip(wanted).TakeWhile(pair => (pair.First.Raw, pair.First.Status) == (pair.Second.Raw, pair.Second.Status)).Count();
        string all = $"{name}, after {same} changes\n{Text(had.Skip(same))}\nwhere the board printed\n{Text(wanted.Skip(same))}";
        Assert.True(wanted.Select(entry => (entry.Raw, entry.Status)).SequenceEqual(had.Select(entry => (entry.Raw, entry.Status))), all);
        for (int n = 0; wanted.Count > n; ++n) Assert.True(2 >= Math.Abs(wanted[n].Clock - had[n].Clock), all);

        static string Text(IEnumerable<(int Clock, uint Raw, uint Status)> entries) =>
            string.Join(' ', entries.Select(entry => $"{entry.Clock}:{entry.Raw:x4}/{entry.Status:x8}"));
    }

    [Fact(DisplayName = "ESP32-S3: the SD host's commands and replies pass through a real Feather's states at its clocks")]
    public void Commands()
    {
        Same("CMD0", Run(Host(512, 0, false), 0, 120));
        Same("CMD0 after 80 clocks", [.. Run(Host(512, 0, false), 1u << 15, 220).Select(entry => (entry.Clock - 80, entry.Raw, entry.Status))]);
        var none = Host(512, 0, false);
        none.Cards[0] = null;
        Same("CMD8, no reply", Run(none, Reply | CheckCrc | 8, 260));
        foreach (int delay in (int[])[2, 5, 60, 99, 110])
        {
            var host = Host(512, 0, false);
            host.ReplyClocks = delay;
            host.Write(0x28, 0x1AA);
            Same($"reply after {delay}. CMD8", Run(host, Reply | CheckCrc | 8, 280));
            Assert.Equal(110 == delay ? 0 : 0x1AAu, host.Read(0x30));
        }
    }

    [Fact(DisplayName = "ESP32-S3: the SD host's blocks fill and empty its FIFO at a real Feather's clocks")]
    public void Blocks()
    {
        const uint read = Reply | CheckCrc | Data | Wait | 17, write = Reply | CheckCrc | Data | Writes | Wait | 24;
        var host = Host(16, 16, false);
        Same("read 16 bytes", Run(host, read, 400));
        Assert.Equal([0x33323130u, 0x37363534u, 0x3B3A3938u, 0x3F3E3D3Cu], new[] { host.Read(0x200), host.Read(0x200), host.Read(0x200), host.Read(0x200) });
        Assert.Equal(0u, host.Read(0x48) >> 17 & 0x1FFF);
        Same("read on 4 lines", Run(Host(16, 16, true), read, 300));
        host = Host(8, 8, false);
        host.Write(0x200, 0x4433_2211);
        host.Write(0x200, 0x8877_6655);
        Same("write 8 bytes", Run(host, write, 400));
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88 }, host.Cards[0]!.Image[..8]);
    }

    [Fact(DisplayName = "ESP32-S3: the SD host's registers after a reset are a real Feather's")]
    public void Registers()
    {
        var host = new SdHost();
        var values = Printed.First(line => line.StartsWith("registers after a reset", StringComparison.Ordinal)).Split(' ').Where(part => part.Contains('='))
            .ToDictionary(part => Hex(part.Split('=')[0]), part => Hex(part.Split('=')[1]));
        for (uint offset = 0; 0x110 >= offset; offset += 4)
        {
            // CDETECT and WRTPRT show the slots: the second's input reads 0 there with no pin.
            if (offset is 0x50 or 0x54) continue;
            Assert.Equal((offset, values.GetValueOrDefault(offset)), (offset, host.Read(offset)));
        }
        Assert.Equal(values[0x800], host.Read(0x800));
    }
}
