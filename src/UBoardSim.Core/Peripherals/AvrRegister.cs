// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>Stores what an instruction writes to a register. <paramref name="mask"/> has the bits the instruction means to
/// change: 0xFF, or one bit for SBI and CBI.</summary>
public delegate void AvrRegisterWrite(byte value, byte mask);

/// <summary>
/// An I/O register of a chip. By itself it holds what is written. The peripheral it belongs to can give it a read or a
/// write of its own (<see cref="OnRead"/>, <see cref="OnWrite"/>); a second one is an error, since two peripherals would
/// then each believe the register theirs. Flag bits (<see cref="AddFlags"/>) are cleared by writing 1. Any peripheral that
/// depends on the register can watch it (<see cref="Written"/>).
/// </summary>
public sealed class AvrRegister(int address)
{
    private Func<byte>? read;
    private AvrRegisterWrite? write;
    private byte flags;

    /// <summary>The register's data address.</summary>
    public int Address { get; } = address;

    /// <summary>What the register holds, as the chip changes it: without what an instruction's access does.</summary>
    public byte Value
    {
        get => value;
        set
        {
            if (this.value != value)
            {
                this.value = value;
                Changed?.Invoke();
            }
        }
    }

    private byte value;

    /// <summary>What <see cref="Reset"/> puts in the register.</summary>
    public byte ResetValue { get; set; }

    /// <summary>Gives the register its value after a reset, in a chip whose resets reach every register alike.</summary>
    public void Reset() => Value = ResetValue;

    /// <summary>The clock of the register's peripheral: while the Power Reduction Register stops it, the register reads 0
    /// and ignores writes.</summary>
    public ClockDomain Domain { get; set; }

    /// <summary>The bits an instruction can write. The register's others ignore a write: they read 0, or what the chip puts
    /// there.</summary>
    public byte WritableBits { get; set; } = 0xFF;

    /// <summary>Raised when <see cref="Value"/> becomes another, by an instruction or by the chip.</summary>
    public event Action? Changed;

    /// <summary>Raised after an instruction writes the register, with the <see cref="WritableBits"/> of the value
    /// it wrote.</summary>
    public event Action<byte>? Written;

    /// <summary>Whether any of <paramref name="bits"/> is 1.</summary>
    public bool Has(int bits) => 0 != (Value & bits);

    public void Set(int bits) => Value |= (byte)bits;

    public void Clear(int bits) => Value &= (byte)~bits;

    /// <summary>Gives the register a read of its own.</summary>
    public void OnRead(Func<byte> read)
    {
        CheckFree(this.read);
        this.read = read;
    }

    /// <summary>Gives the register a write of its own, which stores what it keeps in <see cref="Value"/>.</summary>
    public void OnWrite(AvrRegisterWrite write)
    {
        CheckFree(this.write);
        this.write = write;
    }

    /// <summary>Gives the register a write that needs no mask.</summary>
    public void OnWrite(Action<byte> write) => OnWrite((value, _) => write(value));

    /// <summary>Makes a register that instructions cannot change.</summary>
    public void ReadOnly() => OnWrite(_ => { });

    /// <summary>Makes <paramref name="bits"/> flags, which writing 1 clears and writing 0 leaves. Several peripherals can
    /// have flags in one register; its other bits are then reserved and read 0.</summary>
    public void AddFlags(int bits) => flags |= (byte)bits;

    /// <summary>Changes the register's present write, whatever it does, into <paramref name="wrap"/> of it: a timer's
    /// registers reach it later while it counts another clock.</summary>
    public void WrapWrite(Func<AvrRegisterWrite, AvrRegisterWrite> wrap)
    {
        var inner = write ?? Store;
        write = wrap(inner);
    }

    /// <summary>An instruction's read.</summary>
    public byte Read() => null == read ? Value : read();

    /// <summary>An instruction's write.</summary>
    public void Write(byte value, byte mask = 0xFF)
    {
        value &= WritableBits;
        mask &= WritableBits;
        if (null != write)
        {
            write(value, mask);
        }
        else
        {
            Store(value, mask);
        }
        Written?.Invoke(value);
    }

    private void Store(byte value, byte mask) => Value = 0 == flags ? value : (byte)(Value & flags & ~value);

    private void CheckFree(object? taken)
    {
        if (null != taken)
        {
            throw new InvalidOperationException($"The register at 0x{Address:X2} already belongs to a peripheral.");
        }
    }
}
