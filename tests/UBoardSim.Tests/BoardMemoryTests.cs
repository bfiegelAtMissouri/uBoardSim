// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>What a design's boards remember from one run to the next.</summary>
public class BoardMemoryTests
{
    private static Project One(string id, string type)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = id, Type = type, X = 0, Y = 0 });
        return project;
    }

    [Fact(DisplayName = "Board memory: an Uno's EEPROM stays for the next run, whatever its program, and does not go to another kind of board or part")]
    public void Eeprom()
    {
        CircuitSimulation Run(string id, string type, IReadOnlyDictionary<string, BoardMemory>? memories) =>
            new(One(id, type), PartLibrary.Builtin(), memories: memories);
        var first = Run("uno", "arduino-uno-r3", null);
        Assert.Equal(0xFF, first.Boards["uno"].EepromBackend.ReadMemory(5));
        first.Boards["uno"].EepromBackend.WriteMemory(5, 0x42);
        var memories = first.Memories();
        var second = Run("uno", "arduino-uno-r3", memories);
        Assert.Equal(0x42, second.Boards["uno"].EepromBackend.ReadMemory(5));
        second.Boards["uno"].EepromBackend.EraseMemory(5);
        Assert.Equal(0x42, memories["uno"].Bytes[5]);
        Assert.Equal(0xFF, Run("other", "arduino-uno-r3", memories).Boards["other"].EepromBackend.ReadMemory(5));
        Assert.Equal(0xFF, Run("uno", "arduino-nano", memories).Boards["uno"].EepromBackend.ReadMemory(5));
    }

    [Fact(DisplayName = "Board memory: a Pico's flash stays but for the 4 KB sectors its UF2 file writes, as its boot ROM leaves it")]
    public void PicoFlash()
    {
        const int BlockSize = 512, Payload = 256;
        byte[] uf2 = new byte[BlockSize];
        void Word(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(uf2.AsSpan(at), value);
        Word(0, 0x0A324655);
        Word(4, 0x9E5D5157);
        Word(8, 0x2000); // the family ID is there
        Word(12, 0x1000_1000);
        Word(16, Payload);
        Word(24, 1);
        Word(28, 0xE48BFF56); // the RP2040
        uf2.AsSpan(32, Payload).Fill(0x5A);
        Word(508, 0x0AB16F30);
        PicoBoard Run(IReadOnlyDictionary<string, BoardMemory>? memories, out CircuitSimulation simulation)
        {
            simulation = new CircuitSimulation(One("pico", PicoParts.Pico), PartLibrary.Builtin(), picoRom: _ => new byte[0x4000],
                binaryPrograms: new Dictionary<string, byte[]> { ["pico"] = uf2 }, memories: memories);
            return simulation.Part<PicoBoard>("pico");
        }
        var board = Run(null, out var first);
        Assert.Equal(0x5A, board.Flash[0x1000]);
        board.Flash[0x1800] = 1; // in the sector the file writes
        board.Flash[0x2000] = 2;
        board.Flash[^1] = 3;
        board = Run(first.Memories(), out _);
        Assert.Equal((0x5A, 0xFF, 2, 3), (board.Flash[0x1000], board.Flash[0x1800], board.Flash[0x2000], board.Flash[^1]));
    }
}
