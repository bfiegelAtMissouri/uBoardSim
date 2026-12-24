// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/gdma.rs, esp32s3/src/bus/dma.rs), Copyright (c) 2026 Joakim Eriksson, Alice,
// and Mattia Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>How a chip's GDMA arranges its interrupt registers.</summary>
public enum GdmaInterrupts
{
    /// <summary>Each half of a channel has its own interrupt registers among the channel's (the ESP32-S3).</summary>
    PerHalf,

    /// <summary>One set of interrupt registers per channel at 0x10 * n, before the channels, holding both halves'
    /// bits (the ESP32-C3).</summary>
    PerChannel,

    /// <summary>The IN halves' interrupt registers at 0x10 * n and the OUT halves' at 0x30 + 0x10 * n, before the
    /// channels (the ESP32-C6).</summary>
    InThenOut,
}

/// <summary>
/// Where a chip's GDMA keeps its registers (ESP-IDF components/soc/&lt;chip&gt;/register/soc/gdma_reg.h): the number of
/// channels, the offset of channel 0's IN_CONF0 (each channel takes 0xC0 bytes, the OUT half 0x60 after the IN half),
/// the interrupt registers, and the address a descriptor link's low 20 bits are added to.
/// </summary>
public sealed record GdmaLayout(int Channels, uint ChannelBase, GdmaInterrupts Interrupts, uint AddressBase)
{
    /// <summary>The ESP32-S3's GDMA: five channels from 0x0, links into internal SRAM at 0x3FC00000.</summary>
    public static readonly GdmaLayout Esp32S3 = new(5, 0, GdmaInterrupts.PerHalf, 0x3FC0_0000);

    /// <summary>The ESP32-C3's GDMA (TRM chapter 2): three channels from 0x70, one interrupt per channel, links into
    /// SRAM1 on the data bus (0x3FC80000 to 0x3FCDFFFF).</summary>
    public static readonly GdmaLayout Esp32C3 = new(3, 0x70, GdmaInterrupts.PerChannel, 0x3FC0_0000);

    /// <summary>The ESP32-C6's GDMA (TRM chapter 4): three channels from 0x70, separate IN and OUT interrupts, links
    /// into HP SRAM (0x40800000 to 0x4087FFFF).</summary>
    public static readonly GdmaLayout Esp32C6 = new(3, 0x70, GdmaInterrupts.InThenOut, 0x4080_0000);
}

/// <summary>
/// The general DMA controller's registers: five channels on the ESP32-S3 and three on the ESP32-C3 and ESP32-C6, each
/// an IN (peripheral to memory) and an OUT (memory to peripheral) half that follows a linked list of descriptors once
/// started. The chip moves the data when a peripheral asks for it (see <see cref="Esp32S3Bus"/> and
/// <see cref="GdmaTransfers"/>); this class holds the channel state and interrupts. The C3's and C6's channel
/// registers are the S3's in a different order, and they reach the same state.
/// </summary>
public sealed class Gdma : EspDevice
{
    public const uint ChannelStride = 0xC0;
    /// <summary>The ESP32-S3's base for descriptor links, which hold the low 20 bits of an internal SRAM address.
    /// </summary>
    public const uint AddressBase = 0x3FC0_0000;

    /// <param name="layout">The chip's register layout; null for the ESP32-S3's.</param>
    public Gdma(GdmaLayout? layout = null)
    {
        Layout = layout ?? GdmaLayout.Esp32S3;
        Channels = Layout.Channels;
        In = Enumerable.Range(0, Channels).Select(_ => new Half(Layout.AddressBase)).ToArray();
        Out = Enumerable.Range(0, Channels).Select(_ => new Half(Layout.AddressBase)).ToArray();
        Copies = Enumerable.Range(0, Channels).Select(_ => new EngineTimer()).ToArray();
    }

    /// <summary>The chip's register layout.</summary>
    public GdmaLayout Layout { get; }

    /// <summary>The number of channels.</summary>
    public int Channels { get; }

    // Interrupt bits of both halves.
    public const uint Done = 1u << 0, Eof = 1u << 1, DescriptorError = 1u << 2, TotalEof = 1u << 3;

    public sealed class Half(uint addressBase)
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
            Descriptor = addressBase | (link & 0xF_FFFF);
            BufferPosition = 0;
            Running = true;
        }

        public void Reset()
        {
            Running = false;
            Descriptor = 0;
            BufferPosition = 0;
        }

        internal void ModuleReset()
        {
            Reset();
            Conf0 = Conf1 = InterruptRaw = InterruptEnable = Link = PeripheralSelect = Priority = EofDescriptor = 0;
        }
    }

    public readonly Half[] In;
    public readonly Half[] Out;

    /// <summary>The copies from memory to memory under way, a channel each.</summary>
    public readonly EngineTimer[] Copies;

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks)
    {
        foreach (var copy in Copies) copy.Tick(ticks);
    }

    public override ulong? NextDeadline => EngineTimers.NextOf(Copies);

    /// <summary>MEM_TRANS_EN in IN_CONF0: the channel copies what its OUT half reads to where its IN half writes.</summary>
    public const uint MemoryToMemory = 1u << 4;
    readonly RegRam other = new();
    uint misc;

    /// <summary>The reset values of every channel, from those that each has from its IN_CONF0 on.</summary>
    public (uint Offset, uint Value)[] AtReset((uint Offset, uint Value)[] channel) =>
        [.. Enumerable.Range(0, Channels).SelectMany(n => channel.Select(r => (Layout.ChannelBase + ChannelStride * (uint)n + r.Offset, r.Value)))];

    protected override void Clear()
    {
        other.ModuleReset();
        foreach (var half in In) half.ModuleReset();
        foreach (var half in Out) half.ModuleReset();
        foreach (var copy in Copies) copy.Cancel();
        misc = 0;
        LinkChanged = true;
    }

    /// <summary>Source bits 0 to n - 1: the OUT halves of channels 0 to n - 1; bits n to 2n - 1: the IN halves. With
    /// one interrupt per channel (<see cref="GdmaInterrupts.PerChannel"/>), bit i is channel i, either half.</summary>
    public override ulong InterruptSources
    {
        get
        {
            ulong sources = 0;
            for (int i = 0; Channels > i; ++i)
            {
                if (GdmaInterrupts.PerChannel == Layout.Interrupts)
                {
                    if (Out[i].Interrupt || In[i].Interrupt) sources |= 1ul << i;
                    continue;
                }
                if (Out[i].Interrupt) sources |= 1ul << i;
                if (In[i].Interrupt) sources |= 1ul << (Channels + i);
            }
            return sources;
        }
    }

    // The ESP32-C3's interrupt bits of a channel: (bit, IN half, bit in the half).
    static readonly (int Bit, bool In, int HalfBit)[] ChannelInterruptBits =
    [
        (0, true, 0), (1, true, 1), (2, true, 2), (3, false, 0), (4, false, 1), (5, true, 3), (6, false, 2),
        (7, true, 4), (8, false, 3), (9, true, 5), (10, true, 6), (11, false, 4), (12, false, 5),
    ];

    static uint Combine(uint input, uint output)
    {
        uint value = 0;
        foreach (var (bit, isIn, halfBit) in ChannelInterruptBits)
            if (0 != ((isIn ? input : output) & (1u << halfBit))) value |= 1u << bit;
        return value;
    }

    static (uint In, uint Out) Split(uint value)
    {
        uint input = 0, output = 0;
        foreach (var (bit, isIn, halfBit) in ChannelInterruptBits)
        {
            if (0 == (value & (1u << bit))) continue;
            if (isIn) input |= 1u << halfBit;
            else output |= 1u << halfBit;
        }
        return (input, output);
    }

    /// <summary>The ESP32-S3 offset of a C3 or C6 channel register (from IN_CONF0 of channel 0): within each half,
    /// CONF0 and CONF1 stay, FIFO_STATUS to DSCR_BF1 move up 0x10, and PRI and PERI_SEL up 0x18.</summary>
    uint ToS3ChannelOffset(uint offset)
    {
        uint relative = offset - Layout.ChannelBase;
        uint channel = relative / ChannelStride, register = relative % ChannelStride;
        uint half = register / 0x60 * 0x60, inHalf = register % 0x60;
        uint moved = 0x08 > inHalf ? inHalf : 0x2C > inHalf ? inHalf + 0x10 : inHalf + 0x18;
        return channel * ChannelStride + half + moved;
    }

    /// <summary>The ESP32-S3 offset of a C6 interrupt register, or null (see <see cref="GdmaInterrupts.InThenOut"/>).
    /// </summary>
    uint? ToS3InterruptOffset(uint offset)
    {
        bool output = 0x30 <= offset;
        uint relative = output ? offset - 0x30 : offset;
        uint channel = relative / 0x10;
        if (Channels <= channel) return null;
        return channel * ChannelStride + (output ? 0x68u : 0x08u) + relative % 0x10;
    }

    // The last register of a half in the C3's and C6's channels, PERI_SEL.
    const uint LastInHalf = 0x30;

    public override uint Read(uint offset)
    {
        if (0 == Layout.ChannelBase) return ReadS3(offset);
        if (Layout.ChannelBase <= offset && LastInHalf < (offset - Layout.ChannelBase) % 0x60) return other.Read(offset);
        if (Layout.ChannelBase <= offset && Layout.ChannelBase + Channels * ChannelStride > offset)
            return ReadS3(ToS3ChannelOffset(offset));
        if (GdmaInterrupts.PerChannel == Layout.Interrupts && Channels * 0x10 > offset)
        {
            var input = In[offset / 0x10];
            var output = Out[offset / 0x10];
            return (offset % 0x10) switch
            {
                0x0 => Combine(input.InterruptRaw, output.InterruptRaw),
                0x4 => Combine(input.InterruptRaw & input.InterruptEnable, output.InterruptRaw & output.InterruptEnable),
                0x8 => Combine(input.InterruptEnable, output.InterruptEnable),
                _ => 0,
            };
        }
        if (GdmaInterrupts.InThenOut == Layout.Interrupts && 0x60 > offset && ToS3InterruptOffset(offset) is uint s3)
            return ReadS3(s3);
        return other.Read(offset);
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0 == Layout.ChannelBase) return WriteS3(offset, value);
        if (Layout.ChannelBase <= offset && LastInHalf < (offset - Layout.ChannelBase) % 0x60) return other.Write(offset, value);
        if (Layout.ChannelBase <= offset && Layout.ChannelBase + Channels * ChannelStride > offset)
            return WriteS3(ToS3ChannelOffset(offset), value);
        if (GdmaInterrupts.PerChannel == Layout.Interrupts && Channels * 0x10 > offset)
        {
            var input = In[offset / 0x10];
            var output = Out[offset / 0x10];
            var (inBits, outBits) = Split(value);
            if (0x8 == offset % 0x10)
            {
                input.InterruptEnable = inBits;
                output.InterruptEnable = outBits;
            }
            else if (0xC == offset % 0x10)
            {
                input.InterruptRaw &= ~inBits;
                output.InterruptRaw &= ~outBits;
            }
            return WriteEffect.None;
        }
        if (GdmaInterrupts.InThenOut == Layout.Interrupts && 0x60 > offset && ToS3InterruptOffset(offset) is uint s3)
            return WriteS3(s3, value);
        other.Write(offset, value);
        return WriteEffect.None;
    }

    /// <summary>A register write started, stopped or reset a channel: a peripheral may now be able to move data.
    /// </summary>
    public bool LinkChanged { get; set; }

    public Half? OutFor(uint peripheral) => Find(Out, peripheral);

    public Half? InFor(uint peripheral) => Find(In, peripheral);

    // A channel that copies from memory to memory serves no peripheral. With MEM_TRANS_EN but no IN list under way its OUT half still
    // does (an ESP32-C3's and ESP32-C6's SHA took its blocks so).
    Half? Find(Half[] halves, uint peripheral)
    {
        for (int n = 0; Channels > n; ++n)
            if (halves[n].Running && peripheral == halves[n].PeripheralSelect && (0 == (In[n].Conf0 & MemoryToMemory) || !In[n].Running)) return halves[n];
        return null;
    }

    uint ReadS3(uint offset)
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
            0x18 => 0 == Layout.ChannelBase ? 0x0F00_003Au : 1u << 1 | 0x1F,
            // PARK: the channel has nothing to do. IN_LINK also has AUTO_RET.
            0x20 => input.Link | (input.Running ? 0 : 1u << 24),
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
            0x78 => output.Running && 0 != output.Descriptor ? 0 : 0 == Layout.ChannelBase ? 0x0780_002Au : 0x1Fu | 1u << 1,
            0x80 => output.Link | (output.Running ? 0 : 1u << 23),
            0x84 => output.Running ? (output.Descriptor & 0x3FFFF) | 1u << 20 : 0,
            0x88 or 0x8C => output.EofDescriptor,
            0x90 => output.Descriptor,
            0xA4 => output.Priority,
            0xA8 => output.PeripheralSelect,
            _ => other.Read(offset),
        };
    }

    WriteEffect WriteS3(uint offset, uint value)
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
            case 0x00:
                input.Conf0 = value & ~1u;
                if (0 == (value & 1)) break;
                input.Reset();
                Copies[offset / ChannelStride].Cancel();
                break;
            case 0x04: input.Conf1 = value; break;
            case 0x10: input.InterruptEnable = value; break;
            case 0x14: input.InterruptRaw &= ~value; break;
            case 0x20:
                input.Link = value & 0x1F_FFFF;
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
