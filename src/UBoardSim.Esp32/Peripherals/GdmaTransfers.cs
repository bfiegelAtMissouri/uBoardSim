// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 2 (GDMA Controller); ESP32-C6 Technical
// Reference Manual, version 1.2, chapter 4.

using UBoardSim.Esp32.C6;
using UBoardSim.RiscV;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The engines that an ESP32-C3's or ESP32-C6's GDMA serves, besides SPI2, and the time of a copy from memory to memory, in APB
/// ticks: of so many bytes, with bursts (OUT_DATA_BURST_EN, IN_DATA_BURST_EN) or without on either side.</summary>
public sealed record GdmaClients(GpSpi Spi, Sha Sha, Aes Aes, Uhci Uhci, IReadOnlyList<Uart> Uarts, Func<int, bool, bool, ulong> CopyTime);

/// <summary>
/// The data movement of the ESP32-C3's and ESP32-C6's GDMA, as <see cref="Esp32S3Bus"/> does it for the ESP32-S3: a
/// general-purpose SPI controller's transaction whose MOSI data comes by DMA gathers it from the OUT channel bound to
/// SPI2 (PERI_OUT_SEL 0), and MISO data read by DMA is scattered into the IN channel bound to it. The AES accelerator (6)
/// takes its blocks from its OUT channel and returns the result to its IN channel, and the SHA accelerator (7) takes its
/// blocks from its OUT channel. A channel with MEM_TRANS_EN copies its OUT list to its IN list. A descriptor is three
/// words: the size (bits 0 to 11), the length (bits 12 to 23), the EOF flag (bit 30), and the owner (bit 31); the
/// buffer address; and the next descriptor's address. The ADC controller's results (8) go to its IN
/// channel as they come, and the I2S controller (3) takes and gives its samples through its channels at its own pace. SPI2's moves are
/// instantaneous. UHCI (2) carries frames between its channels and the UART it is linked to. The C6's PARL_IO (9) takes and gives its data at its lines' clocks.
/// </summary>
public static class GdmaTransfers
{
    /// <summary>The PERI_IN_SEL and PERI_OUT_SEL values (ESP-IDF SOC_GDMA_TRIG_PERIPH_SPI2, _UHCI0, _I2S0, _AES0, _SHA0, _ADC0, and _PARLIO0).</summary>
    public const uint TriggerSpi2 = 0, TriggerUhci = 2, TriggerI2s = 3, TriggerAes = 6, TriggerSha = 7, TriggerAdc = 8, TriggerParallelIo = 9;

    const uint DescriptorEof = 1u << 30;
    const uint DescriptorOwner = 1u << 31;

    // The frame ended with an error (UHCI's bad packets).
    const uint DescriptorErrorEof = 1u << 28;
    const int DescriptorStepLimit = 1024;

    // OUT_CHECK_OWNER and IN_CHECK_OWNER in OUT_CONF1 and IN_CONF1.
    const uint CheckOwner = 1u << 12;

    // IN interrupt bits.
    const uint InDone = 1u << 0, InSuccessEof = 1u << 1, InErrorEof = 1u << 2, InDescriptorError = 1u << 3, InDescriptorEmpty = 1u << 4;

    // OUT_DATA_BURST_EN and IN_DATA_BURST_EN in OUT_CONF0 and IN_CONF0.
    const uint OutDataBurst = 1u << 5, InDataBurst = 1u << 3;

    /// <summary>Moves the data that <paramref name="clients"/> and copies wait for.</summary>
    public static void Service(Gdma gdma, GdmaClients clients, IRiscVBus memory)
    {
        if (gdma.LinkChanged && 0 <= clients.Uhci.LinkedUart && clients.Uarts.Count > clients.Uhci.LinkedUart)
        {
            var uart = clients.Uarts[clients.Uhci.LinkedUart];
            Send(clients.Uhci, uart, gdma, memory);
            clients.Uhci.AfterMoving(uart.Pending, () => Receive(clients.Uhci, uart, gdma, memory, false, uart.LineIdle, true));
        }
        gdma.LinkChanged = false;
        if (clients.Spi.DmaTxPending is { } bits && gdma.OutFor(TriggerSpi2) is { } output)
        {
            var data = new List<byte>((bits + 7) / 8);
            if (GatherOut(output, (bits + 7) / 8, data, memory, out _)) clients.Spi.CompleteDmaTx(data.ToArray());
        }
        if (clients.Spi.DmaRx is { } received && gdma.InFor(TriggerSpi2) is { } input)
        {
            clients.Spi.DmaRx = null;
            ScatterIn(input, received, true, memory);
        }
        if (clients.Sha.DmaBytesPending is int shaBytes && gdma.OutFor(TriggerSha) is { } shaOut)
        {
            var data = new List<byte>(shaBytes);
            if (GatherOut(shaOut, shaBytes, data, memory, out _)) clients.Sha.RunDma(data.ToArray());
        }
        if (clients.Aes.DmaBlocksPending is int blocks && gdma.OutFor(TriggerAes) is { } aesOut && gdma.InFor(TriggerAes) is { } aesIn)
        {
            var data = new List<byte>(blocks * 16);
            if (GatherOut(aesOut, blocks * 16, data, memory, out _)) clients.Aes.RunDma(data.ToArray(), result => ScatterIn(aesIn, result, true, memory));
        }
        for (int n = 0; gdma.Channels > n; ++n) Copy(gdma, n, clients.CopyTime, memory);
    }

    /// <summary>Has an ADC controller's continuous conversions stored through the IN channel bound to it.</summary>
    public static void Connect(AdcStream adc, Gdma gdma, IRiscVBus memory) => adc.PushDma = (result, endOfFrame) =>
    {
        if (gdma.InFor(TriggerAdc) is { } input) ScatterIn(input, BitConverter.GetBytes(result), endOfFrame, memory);
    };

    /// <summary>Has the parallel IO controller's data taken from the OUT channel bound to it and stored through its IN channel.</summary>
    public static void Connect(ParallelIo parallel, Gdma gdma, IRiscVBus memory)
    {
        parallel.PullDma = wanted => gdma.OutFor(TriggerParallelIo) is { } output ? Gather(output, wanted, memory) : [];
        parallel.DmaReady = () => gdma.InFor(TriggerParallelIo) is { Running: true } input && 0 != input.Descriptor;
        parallel.PushDma = (data, endOfFrame) =>
        {
            if (gdma.InFor(TriggerParallelIo) is { } input) ScatterIn(input, data, endOfFrame, memory);
        };
    }

    /// <summary>Has UHCI carry its channels' frames to and from the UART it is linked to.</summary>
    public static void Connect(GdmaClients clients, Gdma gdma, IRiscVBus memory)
    {
        var (uhci, uarts) = (clients.Uhci, clients.Uarts);
        for (int n = 0; uarts.Count > n; ++n)
        {
            int number = n;
            uarts[n].Received = (lineBreak, idle) =>
            {
                if (number == uhci.LinkedUart) Receive(uhci, uarts[number], gdma, memory, lineBreak, idle);
            };
            uarts[n].TransmitRoomMade = () =>
            {
                if (number == uhci.LinkedUart) Send(uhci, uarts[number], gdma, memory);
            };
        }
        uhci.Transmit = bytes =>
        {
            if (uhci.LinkedUart is var linked && 0 <= linked && uarts.Count > linked) uarts[linked].SendStream(bytes);
        };
        uhci.CharacterSeconds = () => uarts[Math.Clamp(uhci.LinkedUart, 0, uarts.Count - 1)].CharacterSeconds;
    }

    /// <summary>Fills the UART's transmit FIFO with frames from UHCI's OUT channel, encoded.</summary>
    static void Send(Uhci uhci, Uart uart, Gdma gdma, IRiscVBus memory)
    {
        while (0 < uart.TransmitRoom && gdma.OutFor(TriggerUhci) is { } output)
        {
            var data = new List<byte>();
            GatherOut(output, uart.TransmitRoom, data, memory, out bool endOfFrame);
            if (0 == data.Count && !endOfFrame) break;
            uart.SendStream(uhci.Encode([.. data], endOfFrame));
        }
    }

    /// <summary>Stores the bytes the UART has received, decoded, through UHCI's IN channel when it is running or
    /// <paramref name="starting"/>.</summary>
    static void Receive(Uhci uhci, Uart uart, Gdma gdma, IRiscVBus memory, bool lineBreak, bool idle, bool starting = false)
    {
        if (gdma.InFor(TriggerUhci) is not { } input) return;
        byte[] received = uart.TakeReceived();
        if (0 == received.Length && !lineBreak && !idle) return;
        foreach (var frame in uhci.Decode(received, idle, lineBreak, starting)) ScatterIn(input, frame.Data, frame.EndOfFrame || frame.Error, memory, frame.Error);
    }

    /// <summary>Has an SPI slave's data taken from the OUT channel bound to it and stored through its IN channel.</summary>
    public static void Connect(GpSpi spi, Gdma gdma, IRiscVBus memory)
    {
        spi.PullDma = wanted => gdma.OutFor(TriggerSpi2) is { } output ? Gather(output, wanted, memory) : [];
        spi.PushDma = (data, endOfFrame) =>
        {
            if (gdma.InFor(TriggerSpi2) is not { } input) return false;
            bool ready = input.Running && 0 != input.Descriptor;
            ScatterIn(input, data, endOfFrame, memory);
            return ready;
        };
    }

    /// <summary>Takes up to <paramref name="wanted"/> bytes from an OUT channel's descriptors, whatever frames they belong to.</summary>
    static byte[] Gather(Gdma.Half channel, int wanted, IRiscVBus memory)
    {
        var data = new List<byte>(wanted);
        while (wanted > data.Count && channel.Running && 0 != channel.Descriptor && GatherOut(channel, wanted, data, memory, out _)) { }
        return [.. data];
    }

    /// <summary>Has an I2S controller's samples taken from the OUT channel bound to it and stored through its IN channel.</summary>
    public static void Connect(I2s i2s, Gdma gdma, IRiscVBus memory)
    {
        int sinceEof = 0;
        i2s.PullTx = wanted => gdma.OutFor(TriggerI2s) is { } output ? Gather(output, wanted, memory) : [];
        i2s.PushRx = (data, eofEvery) =>
        {
            if (gdma.InFor(TriggerI2s) is not { } input) return;
            for (int done = 0; data.Length > done;)
            {
                int piece = 0 < eofEvery ? Math.Clamp(eofEvery - sinceEof, 1, data.Length - done) : data.Length - done;
                sinceEof += piece;
                bool endOfFrame = 0 < eofEvery && eofEvery <= sinceEof;
                ScatterIn(input, data[done..(done + piece)], endOfFrame, memory);
                if (endOfFrame) sinceEof = 0;
                done += piece;
            }
        };
        i2s.ReceiverReset = () => sinceEof = 0;
    }

    /// <summary>Starts a channel's copy from memory to memory, of its OUT list up to a descriptor marked EOF, when both halves run.</summary>
    static void Copy(Gdma gdma, int n, Func<int, bool, bool, ulong> time, IRiscVBus memory)
    {
        var (input, output, copy) = (gdma.In[n], gdma.Out[n], gdma.Copies[n]);
        if (0 == (input.Conf0 & Gdma.MemoryToMemory) || !input.Running || !output.Running || copy.Busy) return;
        var data = new List<byte>();
        GatherOut(output, int.MaxValue, data, memory, out bool endOfFrame);
        if (0 == data.Count && !endOfFrame) return;
        copy.Start(time(data.Count, 0 != (output.Conf0 & OutDataBurst), 0 != (input.Conf0 & InDataBurst)), () =>
        {
            ScatterIn(input, data.ToArray(), endOfFrame, memory);
            Copy(gdma, n, time, memory); // the lists may hold another frame
        });
    }

    /// <summary>Reads up to <paramref name="wanted"/> bytes from an OUT channel's descriptors, stopping at an EOF descriptor. False if
    /// a descriptor is not owned by the DMA or cannot be read.</summary>
    static bool GatherOut(Gdma.Half channel, int wanted, List<byte> data, IRiscVBus memory, out bool endOfFrame)
    {
        endOfFrame = false;
        bool writeBack = 0 != (channel.Conf0 & (1u << 2));
        for (int step = 0; data.Count < wanted && channel.Running && 0 != channel.Descriptor; ++step)
        {
            uint at = channel.Descriptor;
            try
            {
                uint control = memory.Read32(at), buffer = memory.Read32(at + 4), next = memory.Read32(at + 8);
                if (DescriptorStepLimit <= step || (0 != (channel.Conf1 & CheckOwner) && 0 == (control & DescriptorOwner)))
                {
                    channel.Running = false;
                    channel.InterruptRaw |= Gdma.DescriptorError;
                    return false;
                }
                uint length = (control >> 12) & 0xFFF;
                while (length > channel.BufferPosition && data.Count < wanted) data.Add(memory.Read8(buffer + channel.BufferPosition++));
                if (length > channel.BufferPosition) break; // the next request goes on here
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
                endOfFrame = eof;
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

    /// <summary>Writes bytes into an IN channel, going on inside the current descriptor. A descriptor is closed when its buffer is
    /// full, or with <paramref name="endOfFrame"/> when it takes the last byte, which marks it EOF, or with
    /// <paramref name="error"/> as a bad packet.</summary>
    static void ScatterIn(Gdma.Half channel, byte[] received, bool endOfFrame, IRiscVBus memory, bool error = false)
    {
        int done = 0;
        for (int step = 0; channel.Running && 0 != channel.Descriptor; ++step)
        {
            uint at = channel.Descriptor;
            try
            {
                uint control = memory.Read32(at), buffer = memory.Read32(at + 4), next = memory.Read32(at + 8);
                if (DescriptorStepLimit <= step || (0 != (channel.Conf1 & CheckOwner) && 0 == (control & DescriptorOwner)))
                {
                    channel.InterruptRaw |= InDescriptorEmpty;
                    return;
                }
                uint size = control & 0xFFF;
                while (size > channel.BufferPosition && received.Length > done) memory.Write8(buffer + channel.BufferPosition++, received[done++]);
                bool last = received.Length == done;
                if (last && !endOfFrame && size > channel.BufferPosition) return;
                memory.Write32(at, (control & ~(DescriptorOwner | DescriptorEof | DescriptorErrorEof | 0xFFF000u)) | channel.BufferPosition << 12
                    | (last && endOfFrame ? error ? DescriptorErrorEof : DescriptorEof : 0));
                channel.InterruptRaw |= InDone;
                channel.BufferPosition = 0;
                channel.Descriptor = next;
                if (0 == next) channel.Running = false;
                if (!last) continue;
                if (!endOfFrame) return;
                channel.InterruptRaw |= error ? InErrorEof : InSuccessEof;
                channel.EofDescriptor = at;
                return;
            }
            catch (RiscVBusException)
            {
                channel.Running = false;
                channel.InterruptRaw |= InDescriptorError;
                return;
            }
        }
        if (received.Length > done) channel.InterruptRaw |= InDescriptorEmpty;
    }
}
