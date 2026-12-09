// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 2 (GDMA Controller); ESP32-C6 Technical
// Reference Manual, version 1.2, chapter 4.

using UBoardSim.RiscV;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The data movement of the ESP32-C3's and ESP32-C6's GDMA, as <see cref="Esp32S3Bus"/> does it for the ESP32-S3: a
/// general-purpose SPI controller's transaction whose MOSI data comes by DMA gathers it from the OUT channel bound to
/// SPI2 (PERI_OUT_SEL 0), and MISO data read by DMA is scattered into the IN channel bound to it. A descriptor is three
/// words: the size (bits 0 to 11), the length (bits 12 to 23), the EOF flag (bit 30), and the owner (bit 31); the
/// buffer address; and the next descriptor's address. Moves are instantaneous, and the other peripherals the GDMA
/// serves on these chips (I2S, AES, SHA, UHCI, the ADC, and the C6's PARL_IO) are not connected.
/// </summary>
public static class GdmaTransfers
{
    /// <summary>The PERI_IN_SEL and PERI_OUT_SEL value of SPI2 (ESP-IDF SOC_GDMA_TRIG_PERIPH_SPI2).</summary>
    public const uint TriggerSpi2 = 0;

    const uint DescriptorEof = 1u << 30;
    const uint DescriptorOwner = 1u << 31;
    const int DescriptorStepLimit = 1024;

    // IN interrupt bits.
    const uint InDone = 1u << 0, InSuccessEof = 1u << 1, InDescriptorError = 1u << 3, InDescriptorEmpty = 1u << 4;

    /// <summary>Moves the data <paramref name="spi"/> waits for; returns whether anything moved.</summary>
    public static bool Service(Gdma gdma, GpSpi spi, IRiscVBus memory)
    {
        bool moved = false;
        gdma.LinkChanged = false;
        if (spi.DmaTxPending is { } bits && gdma.OutFor(TriggerSpi2) is { } output)
        {
            var data = new List<byte>((bits + 7) / 8);
            if (GatherOut(output, (bits + 7) / 8, data, memory)) spi.CompleteDmaTx(data.ToArray());
            moved = true;
        }
        if (spi.DmaRx is { } received && gdma.InFor(TriggerSpi2) is { } input)
        {
            spi.DmaRx = null;
            ScatterIn(input, received, memory);
            moved = true;
        }
        return moved;
    }

    static bool GatherOut(Gdma.Half channel, int wanted, List<byte> data, IRiscVBus memory)
    {
        bool writeBack = 0 != (channel.Conf0 & (1u << 2));
        for (int step = 0; data.Count < wanted && channel.Running && 0 != channel.Descriptor; ++step)
        {
            uint at = channel.Descriptor;
            try
            {
                uint control = memory.Read32(at), buffer = memory.Read32(at + 4), next = memory.Read32(at + 8);
                if (DescriptorStepLimit <= step || 0 == (control & DescriptorOwner))
                {
                    channel.Running = false;
                    channel.InterruptRaw |= Gdma.DescriptorError;
                    return false;
                }
                uint length = (control >> 12) & 0xFFF;
                for (uint i = channel.BufferPosition; length > i && data.Count < wanted; ++i)
                    data.Add(memory.Read8(buffer + i));
                if (writeBack) memory.Write32(at, control & ~DescriptorOwner);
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
            catch (RiscVBusException)
            {
                channel.Running = false;
                channel.InterruptRaw |= Gdma.DescriptorError;
                return false;
            }
        }
        return true;
    }

    static void ScatterIn(Gdma.Half channel, byte[] received, IRiscVBus memory)
    {
        int done = 0;
        for (int step = 0; channel.Running && 0 != channel.Descriptor; ++step)
        {
            uint at = channel.Descriptor;
            try
            {
                uint control = memory.Read32(at), buffer = memory.Read32(at + 4), next = memory.Read32(at + 8);
                if (DescriptorStepLimit <= step || 0 == (control & DescriptorOwner))
                {
                    channel.InterruptRaw |= InDescriptorEmpty;
                    return;
                }
                uint size = control & 0xFFF;
                uint count = (uint)Math.Min(size, received.Length - done);
                for (uint i = 0; count > i; ++i) memory.Write8(buffer + i, received[done++]);
                bool last = received.Length == done;
                memory.Write32(at, (control & ~(DescriptorOwner | DescriptorEof | 0xFFF000u)) | count << 12 | (last ? DescriptorEof : 0));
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
            catch (RiscVBusException)
            {
                channel.Running = false;
                channel.InterruptRaw |= InDescriptorError;
                return;
            }
        }
    }
}
