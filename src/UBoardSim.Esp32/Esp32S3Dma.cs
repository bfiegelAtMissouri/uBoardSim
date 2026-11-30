// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32s3/src/bus/dma.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using UBoardSim.Esp32.Peripherals;
using UBoardSim.Esp32.Usb;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32;

/// <summary>
/// The data movement of the general DMA controller for the general-purpose SPI controllers: a transaction whose MOSI
/// data comes by DMA gathers it from the OUT channel bound to the controller (GDMA trigger 0 for SPI2, 1 for SPI3),
/// and MISO data read by DMA is scattered into the bound IN channel. Moves are instantaneous.
/// </summary>
public sealed partial class Esp32S3Bus : IUsbDmaMemory
{
    // Descriptor word 0: buffer size bits 0 to 11, length bits 12 to 23, EOF bit 30, owned by DMA bit 31.
    const uint DescriptorEof = 1u << 30;
    const uint DescriptorOwner = 1u << 31;
    const int DescriptorStepLimit = 1024;

    // IN interrupt bits.
    const uint InDone = 1u << 0, InSuccessEof = 1u << 1, InDescriptorError = 1u << 3, InDescriptorEmpty = 1u << 4;

    /// <summary>Internal SRAM, the only memory the USB controller's DMA reaches: its offset, or -1.</summary>
    static int SramOffset(uint address, int length)
    {
        uint end = address + (uint)length;
        if (DramLow <= address && DramHigh >= end) return (int)(address - DramLow) + 0x8000;
        if (IramLow <= address && IramHigh >= end) return (int)(address - IramLow);
        return -1;
    }

    bool IUsbDmaMemory.Read(uint address, Span<byte> data)
    {
        int offset = SramOffset(address, data.Length);
        if (0 > offset) return false;
        Sram.AsSpan(offset, data.Length).CopyTo(data);
        return true;
    }

    bool IUsbDmaMemory.Write(uint address, ReadOnlySpan<byte> data)
    {
        int offset = SramOffset(address, data.Length);
        if (0 > offset) return false;
        data.CopyTo(Sram.AsSpan(offset));
        return true;
    }

    /// <summary>Runs the USB link and host when they have work.</summary>
    void ServiceUsb()
    {
        if (!Peripherals.UsbOtg.Pending) return;
        Peripherals.UsbOtg.Run(this);
        InterruptsDirty = true;
    }

    void ServiceDma()
    {
        var gdma = Peripherals.Gdma;
        gdma.LinkChanged = false;
        for (int h = 0; Peripherals.GpSpi.Length > h; ++h)
        {
            var spi = Peripherals.GpSpi[h];
            if (spi.DmaTxPending is { } bits && gdma.OutFor((uint)h) is { } output)
            {
                var data = new List<byte>((bits + 7) / 8);
                if (GatherOut(output, (bits + 7) / 8, data)) spi.CompleteDmaTx(data.ToArray());
                InterruptsDirty = true;
            }
            if (spi.DmaRx is { } received && gdma.InFor((uint)h) is { } input)
            {
                spi.DmaRx = null;
                ScatterIn(input, received);
                InterruptsDirty = true;
            }
        }
    }

    /// <summary>Reads up to <paramref name="wanted"/> bytes from an OUT channel's descriptors, stopping at an EOF
    /// descriptor. False if a descriptor is not owned by the DMA or cannot be read.</summary>
    bool GatherOut(Gdma.Half channel, int wanted, List<byte> data)
    {
        bool writeBack = 0 != (channel.Conf0 & (1u << 2));
        for (int step = 0; data.Count < wanted && channel.Running && 0 != channel.Descriptor; ++step)
        {
            uint at = channel.Descriptor;
            try
            {
                uint control = Read32(at), buffer = Read32(at + 4), next = Read32(at + 8);
                if (DescriptorStepLimit <= step || 0 == (control & DescriptorOwner))
                {
                    channel.Running = false;
                    channel.InterruptRaw |= Gdma.DescriptorError;
                    return false;
                }
                uint length = (control >> 12) & 0xFFF;
                for (uint i = channel.BufferPosition; length > i && data.Count < wanted; ++i) data.Add(Read8(buffer + i));
                if (writeBack) Write32(at, control & ~DescriptorOwner);
                channel.InterruptRaw |= Gdma.Done;
                bool eof = 0 != (control & DescriptorEof);
                if (eof)
                {
                    channel.InterruptRaw |= Gdma.Eof;
                    channel.EofDescriptor = at;
                }
                channel.BufferPosition = 0;
                if (0 == next)
                {
                    channel.Running = false;
                    channel.Descriptor = 0;
                    channel.InterruptRaw |= Gdma.TotalEof;
                }
                else channel.Descriptor = next;
                if (eof) break;
            }
            catch (XtensaBusException)
            {
                channel.Running = false;
                channel.InterruptRaw |= Gdma.DescriptorError;
                return false;
            }
        }
        return true;
    }

    /// <summary>Writes received bytes into an IN channel's descriptors and ends the frame with a successful EOF.
    /// </summary>
    void ScatterIn(Gdma.Half channel, byte[] received)
    {
        int done = 0;
        for (int step = 0; channel.Running && 0 != channel.Descriptor; ++step)
        {
            uint at = channel.Descriptor;
            try
            {
                uint control = Read32(at), buffer = Read32(at + 4), next = Read32(at + 8);
                if (DescriptorStepLimit <= step || 0 == (control & DescriptorOwner))
                {
                    channel.InterruptRaw |= InDescriptorEmpty;
                    return;
                }
                uint size = control & 0xFFF;
                uint count = (uint)Math.Min(size, received.Length - done);
                for (uint i = 0; count > i; ++i) Write8(buffer + i, received[done++]);
                bool last = received.Length == done;
                Write32(at, (control & ~(DescriptorOwner | DescriptorEof | 0xFFF000u)) | count << 12 | (last ? DescriptorEof : 0));
                channel.InterruptRaw |= InDone;
                channel.Descriptor = next;
                if (0 == next) channel.Running = false;
                if (last)
                {
                    channel.InterruptRaw |= InSuccessEof;
                    channel.EofDescriptor = at;
                    return;
                }
            }
            catch (XtensaBusException)
            {
                channel.Running = false;
                channel.InterruptRaw |= InDescriptorError;
                return;
            }
        }
    }
}
