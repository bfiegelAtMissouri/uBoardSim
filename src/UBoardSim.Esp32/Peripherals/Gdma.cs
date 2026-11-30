// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/gdma.rs, esp32s3/src/bus/dma.rs), Copyright (c) 2026 Joakim Eriksson, Alice,
// and Mattia Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The general DMA controller's registers: five channels, each an IN (peripheral to memory) and an OUT (memory to
/// peripheral) half that follows a linked list of descriptors once started. The chip moves the data when a peripheral
/// asks for it (see <see cref="Esp32S3Bus"/>); this class holds the channel state and interrupts.
/// </summary>
public sealed class Gdma : IEspDevice
{
    public const int Channels = 5;
    public const uint ChannelStride = 0xC0;
    /// <summary>Descriptor link fields hold the low 20 bits of an internal SRAM address.</summary>
    public const uint AddressBase = 0x3FC0_0000;

    // Interrupt bits of both halves.
    public const uint Done = 1u << 0, Eof = 1u << 1, DescriptorError = 1u << 2, TotalEof = 1u << 3;

    public sealed class Half
    {
        public uint Conf0, Conf1, InterruptRaw, InterruptEnable, Link, PeripheralSelect, Priority;
        /// <summary>The descriptor the channel works on (0: none).</summary>
        public uint Descriptor;
        /// <summary>Bytes of the current descriptor's buffer already moved.</summary>
        public uint BufferPosition;
        public uint EofDescriptor;
        public bool Running;

        public bool Interrupt => 0 != (InterruptRaw & InterruptEnable);

        public void Start(uint link)
        {
            Descriptor = AddressBase | (link & 0xF_FFFF);
            BufferPosition = 0;
            Running = true;
        }

        public void Reset()
        {
            Running = false;
            Descriptor = 0;
            BufferPosition = 0;
        }
    }

    public readonly Half[] In = [new(), new(), new(), new(), new()];
    public readonly Half[] Out = [new(), new(), new(), new(), new()];
    readonly RegRam other = new();
    uint misc;

    /// <summary>Source bits 0 to 4: OUT channels 0 to 4; bits 5 to 9: IN channels 0 to 4.</summary>
    public ulong InterruptSources
    {
        get
        {
            ulong sources = 0;
            for (int i = 0; Channels > i; ++i)
            {
                if (Out[i].Interrupt) sources |= 1ul << i;
                if (In[i].Interrupt) sources |= 1ul << (Channels + i);
            }
            return sources;
        }
    }

    /// <summary>A register write started, stopped or reset a channel: a peripheral may now be able to move data.
    /// </summary>
    public bool LinkChanged { get; set; }

    public Half? OutFor(uint peripheral) => Array.Find(Out, h => h.Running && peripheral == h.PeripheralSelect);

    public Half? InFor(uint peripheral) => Array.Find(In, h => h.Running && peripheral == h.PeripheralSelect);

    public uint Read(uint offset)
    {
        if (ChannelStride * Channels <= offset) return 0x3C8 == offset ? misc : 0x40C == offset ? 0x0200_8250u : other.Read(offset);
        var input = In[offset / ChannelStride];
        var output = Out[offset / ChannelStride];
        return (offset % ChannelStride) switch
        {
            0x00 => input.Conf0,
            0x04 => input.Conf1,
            0x08 => input.InterruptRaw,
            0x0C => input.InterruptRaw & input.InterruptEnable,
            0x10 => input.InterruptEnable,
            0x18 => 1u << 1 | 0x1F,
            0x20 => input.Link & 0xF_FFFF,
            0x24 => input.Running ? (input.Descriptor & 0x3FFFF) | 1u << 20 : 0,
            0x28 or 0x2C => input.EofDescriptor,
            0x30 => input.Descriptor,
            0x44 => input.Priority,
            0x48 => input.PeripheralSelect,
            0x60 => output.Conf0,
            0x64 => output.Conf1,
            0x68 => output.InterruptRaw,
            0x6C => output.InterruptRaw & output.InterruptEnable,
            0x70 => output.InterruptEnable,
            0x78 => output.Running && 0 != output.Descriptor ? 0 : 0x1Fu | 1u << 1,
            0x80 => output.Link & 0xF_FFFF,
            0x84 => output.Running ? (output.Descriptor & 0x3FFFF) | 1u << 20 : 0,
            0x88 or 0x8C => output.EofDescriptor,
            0x90 => output.Descriptor,
            0xA4 => output.Priority,
            0xA8 => output.PeripheralSelect,
            _ => other.Read(offset),
        };
    }

    public WriteEffect Write(uint offset, uint value)
    {
        if (ChannelStride * Channels <= offset)
        {
            if (0x3C8 == offset) misc = value;
            else other.Write(offset, value);
            return WriteEffect.None;
        }
        var input = In[offset / ChannelStride];
        var output = Out[offset / ChannelStride];
        switch (offset % ChannelStride)
        {
            // IN_RST and OUT_RST clear themselves.
            case 0x00: input.Conf0 = value & ~1u; if (0 != (value & 1)) input.Reset(); break;
            case 0x04: input.Conf1 = value; break;
            case 0x10: input.InterruptEnable = value; break;
            case 0x14: input.InterruptRaw &= ~value; break;
            case 0x20:
                input.Link = value & 0xF_FFFF;
                if (0 != (value & (1u << 22 | 1u << 23))) input.Start(value);
                if (0 != (value & (1u << 21))) input.Running = false;
                LinkChanged = true;
                break;
            case 0x44: input.Priority = value; break;
            case 0x48: input.PeripheralSelect = value & 0x3F; break;
            case 0x60: output.Conf0 = value & ~1u; if (0 != (value & 1)) output.Reset(); break;
            case 0x64: output.Conf1 = value; break;
            case 0x70: output.InterruptEnable = value; break;
            case 0x74: output.InterruptRaw &= ~value; break;
            case 0x80:
                output.Link = value & 0xF_FFFF;
                if (0 != (value & (1u << 21 | 1u << 22))) output.Start(value);
                if (0 != (value & (1u << 20))) output.Running = false;
                LinkChanged = true;
                break;
            case 0xA4: output.Priority = value; break;
            case 0xA8: output.PeripheralSelect = value & 0x3F; break;
            default: other.Write(offset, value); break;
        }
        return WriteEffect.None;
    }
}
