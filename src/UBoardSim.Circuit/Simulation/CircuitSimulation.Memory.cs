// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;
using UBoardSim.Circuit.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Circuit.Simulation;

/// <summary>What a board remembers with its power off: an AVR's EEPROM, the flash of a Raspberry Pi or ESP32 board, or the picture on
/// an e-paper glass.
/// </summary>
/// <param name="PartType">The board's part type; the bytes go only to a board of the same type.</param>
public sealed record BoardMemory(string PartType, byte[] Bytes);

/// <summary>The boards' memories from one run to the next. A program is put on a board as the usual tools do it: an upload leaves
/// an AVR's EEPROM as it was, a UF2 file erases only the sectors it writes, and an ESP32's uploader leaves the data partitions
/// (Preferences, Bluetooth bonds, a file system) that the program's files do not fill.</summary>
public sealed partial class CircuitSimulation
{
    private readonly IReadOnlyDictionary<string, BoardMemory>? memories;

    private const int FlashSector = 0x1000;

    /// <summary>Each board's memory as it is now, by part id, for the next run.</summary>
    public IReadOnlyDictionary<string, BoardMemory> Memories()
    {
        var now = new Dictionary<string, BoardMemory>();
        void Add(string id, byte[] bytes) => now[id] = new BoardMemory(Project.Part(id).Type, [.. bytes]);
        foreach (var (id, board) in boards)
        {
            if (board.EepromBackend is EepromMemoryBackend eeprom) Add(id, eeprom.Memory);
        }
        foreach (var (id, board) in nanoEverys)
        {
            if (board.Chip.EepromBackend is EepromMemoryBackend eeprom) Add(id, eeprom.Memory);
        }
        foreach (var (id, pico) in picos) Add(id, pico.Board.Flash);
        foreach (var (id, esp) in esps) Add(id, esp.Flash);
        foreach (var (id, epaper) in epapers) Add(id, epaper.Glass.Save());
        return now;
    }

    private byte[]? Remembered(PartInstance part, int size) =>
        null != memories && memories.TryGetValue(part.Id, out var memory) && part.Type == memory.PartType && size == memory.Bytes.Length
            ? memory.Bytes : null;

    private void RememberEeprom(PartInstance part, IEepromBackend backend)
    {
        if (backend is EepromMemoryBackend eeprom) Remembered(part, eeprom.Memory.Length)?.CopyTo(eeprom.Memory, 0);
    }

    // Call it once the program is in the flash.
    private void RememberEspFlash(PartInstance part, byte[] flash)
    {
        if (Remembered(part, flash.Length) is not { } before) return;
        const byte DataPartition = 1;
        foreach (var partition in FlashLoader.ReadTable(flash.AsSpan((int)FlashLoader.PartitionTableOffset)))
        {
            // The subtype 0 chooses between application partitions; an upload sets it.
            if (DataPartition != partition.Type || 0 == partition.Subtype || flash.Length < (long)partition.Offset + partition.Size) continue;
            var now = flash.AsSpan((int)partition.Offset, (int)partition.Size);
            if (!now.ContainsAnyExcept((byte)0xFF)) before.AsSpan((int)partition.Offset, (int)partition.Size).CopyTo(now);
        }
    }

    // Call it once the UF2 file is in the flash.
    private void RememberPicoFlash(PartInstance part, byte[] flash, byte[] uf2)
    {
        if (Remembered(part, flash.Length) is not { } before) return;
        const int BlockSize = 512, AddressAt = 12, SizeAt = 16;
        const uint FlashStart = 0x1000_0000;
        var written = new HashSet<long>();
        for (int block = 0; uf2.Length >= block + BlockSize; block += BlockSize)
        {
            uint address = BinaryPrimitives.ReadUInt32LittleEndian(uf2.AsSpan(block + AddressAt)), size = BinaryPrimitives.ReadUInt32LittleEndian(uf2.AsSpan(block + SizeAt));
            if (FlashStart > address || 0 == size) continue;
            written.Add((address - FlashStart) / FlashSector);
            written.Add((address - FlashStart + size - 1) / FlashSector);
        }
        for (int sector = 0; flash.Length / FlashSector > sector; ++sector)
        {
            if (!written.Contains(sector)) before.AsSpan(sector * FlashSector, FlashSector).CopyTo(flash.AsSpan(sector * FlashSector));
        }
    }
}
