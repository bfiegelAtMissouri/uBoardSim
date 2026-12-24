// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "Accessing 16-Bit Registers".

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// A 16-bit register, which the 8-bit bus reaches through its peripheral's TEMP register: reading the low byte puts the high
/// byte of that moment in TEMP, where the read of the high byte finds it; writing the low byte puts it in TEMP, and writing
/// the high byte stores both.
/// </summary>
public sealed class XtWordRegister
{
    private readonly AvrRegister low, high;
    private Func<ushort>? read;
    private Action<ushort>? write;

    /// <param name="temp">The peripheral's TEMP.</param>
    public XtWordRegister(XtDataSpace space, int address, AvrRegister temp, ushort atReset = 0, ushort writable = 0xFFFF)
    {
        low = space.Add(address, (byte)writable, (byte)atReset);
        high = space.Add(address + 1, (byte)(writable >> 8), (byte)(atReset >> 8));
        low.OnRead(() =>
        {
            if (SeparateBytes)
            {
                return (byte)(read?.Invoke() ?? Value);
            }
            ushort value = read?.Invoke() ?? Value;
            temp.Value = (byte)(value >> 8);
            LowRead?.Invoke();
            return (byte)value;
        });
        high.OnRead(() => SeparateBytes ? (byte)((read?.Invoke() ?? Value) >> 8) : temp.Value);
        low.OnWrite(value =>
        {
            if (SeparateBytes)
            {
                Store((ushort)((read?.Invoke() ?? Value) & 0xFF00 | value));
            }
            else
            {
                temp.Value = value;
            }
        });
        high.OnWrite(value => Store((ushort)(value << 8 | (SeparateBytes ? read?.Invoke() ?? Value : temp.Value & low.WritableBits) & 0xFF)));
    }

    /// <summary>Whether the bytes are two registers now, each read and written by itself without TEMP.</summary>
    public bool SeparateBytes { get; set; }

    /// <summary>What the register holds, as the chip changes it.</summary>
    public ushort Value
    {
        get => (ushort)(low.Value | high.Value << 8);
        set
        {
            low.Value = (byte)value;
            high.Value = (byte)(value >> 8);
        }
    }

    private void Store(ushort word)
    {
        if (null == write)
        {
            Value = word;
        }
        else
        {
            write(word);
        }
    }

    /// <summary>Raised when an instruction reads the low byte.</summary>
    public event Action? LowRead;

    /// <summary>Gives the register a value that is computed when an instruction reads it.</summary>
    public void OnRead(Func<ushort> read) => this.read = read;

    /// <summary>Gives the register a write of its own, which stores what it keeps in <see cref="Value"/>.</summary>
    public void OnWrite(Action<ushort> write) => this.write = write;
}
