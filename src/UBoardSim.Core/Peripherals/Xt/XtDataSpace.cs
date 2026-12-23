// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "Memories" and "Memory Section Access from CPU".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>Where the memories are in the data space of a chip with the AVRxt core. The I/O registers begin at 0 and end where
/// <see cref="RegisterSpace"/> says.</summary>
public sealed record XtMemoryMap
{
    /// <summary>The addresses of I/O registers, the signature row, the fuses, and the user row, from 0.</summary>
    public int RegisterSpace { get; init; } = 0x1400;

    public required int SramStart { get; init; }

    public required int SramBytes { get; init; }

    public required int EepromStart { get; init; }

    public required int EepromBytes { get; init; }

    public required int EepromPageBytes { get; init; }

    /// <summary>The data address of the flash's first byte that loads and stores reach.</summary>
    public required int MappedFlashStart { get; init; }

    public required int FlashBytes { get; init; }

    public required int FlashPageBytes { get; init; }

    public int SignatureRowStart { get; init; } = 0x1100;

    public int FuseStart { get; init; } = 0x1280;

    public int UserRowStart { get; init; } = 0x1300;

    public required int UserRowBytes { get; init; }
}

/// <summary>The memories that keep their contents without power, as loads and stores reach them in the data space. A store
/// does not change them by itself: it is for the chip's nonvolatile memory controller.</summary>
public interface IXtNonvolatileMemory
{
    /// <summary>Whether an address is in one of the memories.</summary>
    bool Contains(int address);

    /// <summary>A byte an instruction loads. A load that waits for the memory adds its cycles.</summary>
    byte Load(int address, ref long cycles);

    void Store(int address, byte value, ref long cycles);

    byte Peek(int address);

    void Poke(int address, byte value);
}

/// <summary>
/// The data space of a chip with the AVRxt core, which its core reaches as <see cref="IAvrBus"/>: I/O registers from address
/// 0, the nonvolatile memories, and SRAM. The registers that the Configuration Change Protection guards take a write only
/// while it is open. An address where nothing is reads 0.
/// </summary>
public sealed class XtDataSpace(XtMemoryMap map) : IAvrBus
{
    private readonly record struct Guard(XtProtectionKey Key, byte Bits);

    private readonly AvrRegister?[] registers = new AvrRegister?[map.RegisterSpace];
    private readonly Guard[] guards = new Guard[map.RegisterSpace];
    private readonly byte[] sram = new byte[map.SramBytes];

    public XtMemoryMap Map => map;

    /// <summary>The Configuration Change Protection.</summary>
    public XtProtection? Protection { get; set; }

    public IXtNonvolatileMemory? Nonvolatile { get; set; }

    /// <summary>The I/O registers and SRAM, to SRAM's end. The mapped flash is above.</summary>
    public int Size => map.SramStart + map.SramBytes;

    /// <summary>Makes the register at a data address, which a peripheral then has.</summary>
    /// <param name="writable">The bits an instruction can write. The others read 0, or what the chip puts there.</param>
    /// <param name="atReset">Its value after a reset.</param>
    public AvrRegister Add(int address, byte writable = 0xFF, byte atReset = 0)
    {
        if (null != registers[address])
        {
            throw new InvalidOperationException($"The register at 0x{address:X4} already belongs to a peripheral.");
        }
        return registers[address] = new AvrRegister(address) { WritableBits = writable, ResetValue = atReset, Value = atReset };
    }

    /// <summary>The register at a data address, or null where the chip has none.</summary>
    public AvrRegister? Find(int address) => (uint)registers.Length > (uint)address ? registers[address] : null;

    /// <summary>Puts <paramref name="bits"/> of a register under the Configuration Change Protection.</summary>
    public void Protect(AvrRegister register, XtProtectionKey key, byte bits = 0xFF) => guards[register.Address] = new(key, bits);

    /// <summary>Gives every register its value after a reset. SRAM keeps its contents.</summary>
    public void ResetRegisters()
    {
        foreach (var register in registers)
        {
            register?.Reset();
        }
    }

    /// <summary>Fills SRAM, as power-on leaves it.</summary>
    public void ClearSram() => Array.Clear(sram);

    public int Decode(int address) => address & 0xFFFF;

    public byte Read8(int address, ref long cycles)
    {
        if (registers.Length > address)
        {
            return registers[address]?.Read() ?? ReadNonvolatile(address, ref cycles);
        }
        int offset = address - map.SramStart;
        return (uint)sram.Length > (uint)offset ? sram[offset] : ReadNonvolatile(address, ref cycles);
    }

    private byte ReadNonvolatile(int address, ref long cycles)
    {
        if (true != Nonvolatile?.Contains(address))
        {
            return 0;
        }
        Protection?.Close();
        return Nonvolatile.Load(address, ref cycles);
    }

    public void Write8(int address, byte value, byte mask, ref long cycles)
    {
        int offset = address - map.SramStart;
        if ((uint)sram.Length > (uint)offset)
        {
            sram[offset] = value;
            Protection?.Close();
            return;
        }
        if (Find(address) is not { } register)
        {
            if (true == Nonvolatile?.Contains(address))
            {
                Nonvolatile.Store(address, value, ref cycles);
            }
            Protection?.Close();
            return;
        }
        if (register == Protection?.Register)
        {
            register.Write(value, mask);
            return;
        }
        var guard = guards[address];
        if (0 != guard.Bits && true != Protection?.IsOpen(guard.Key))
        {
            value = (byte)(value & ~guard.Bits | register.Value & guard.Bits);
            mask &= (byte)~guard.Bits;
        }
        if (0 != mask)
        {
            register.Write(value, mask);
        }
        Protection?.Close();
    }

    public byte ReadStack8(int address, bool oneByte, ref long cycles) => Peek(address);

    public void WriteStack8(int address, byte value, bool oneByte, ref long cycles) => Poke(address, value);

    public int ReturnAddressCycles(int address) => 0;

    public byte Peek(int address)
    {
        int offset = address - map.SramStart;
        if ((uint)sram.Length > (uint)offset)
        {
            return sram[offset];
        }
        return Find(address)?.Value ?? (true == Nonvolatile?.Contains(address) ? Nonvolatile.Peek(address) : (byte)0);
    }

    public void Poke(int address, byte value)
    {
        int offset = address - map.SramStart;
        if ((uint)sram.Length > (uint)offset)
        {
            sram[offset] = value;
        }
        else if (Find(address) is { } register)
        {
            register.Value = value;
        }
        else if (true == Nonvolatile?.Contains(address))
        {
            Nonvolatile.Poke(address, value);
        }
    }

    public void Watch(int address, Action changed)
    {
        if (Find(address) is { } register)
        {
            register.Changed += changed;
        }
    }
}
