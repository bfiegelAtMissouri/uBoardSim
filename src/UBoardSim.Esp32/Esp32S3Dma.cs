// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32s3/src/bus/dma.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using UBoardSim.Esp32.Peripherals;
using UBoardSim.Esp32.Usb;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32;

/// <summary>
/// The data movement of the general DMA controller. For the general-purpose SPI controllers a transaction whose MOSI
/// data comes by DMA gathers it from the OUT channel bound to the controller (GDMA trigger 0 for SPI2, 1 for SPI3),
/// and MISO data read by DMA is scattered into the bound IN channel. The I2S controllers (triggers 3 and 4) stream:
/// they take and give bytes as their frames fall due, so a descriptor can be part used. The AES accelerator (trigger
/// 6) takes its blocks from its OUT channel and returns the result to its IN channel; the SHA accelerator (trigger 7)
/// takes its blocks from its OUT channel. The LCD and camera controller (trigger 5) and the ADC's digital controller
/// (trigger 8) stream as the I2S controllers do. UHCI0 (trigger 2) carries frames between its OUT and IN channels
/// and the UART it is linked to (see <see cref="Uhci"/>). Moves are instantaneous, but for copies
/// from memory to memory and the engines' own times (<see cref="Esp32S3EngineTimes"/>).
/// </summary>
public sealed partial class Esp32S3Bus : IUsbDmaMemory
{
    // Descriptor word 0: buffer size bits 0 to 11, length bits 12 to 23, EOF bit 30, owned by DMA bit 31.
    const uint DescriptorEof = 1u << 30;
    const uint DescriptorOwner = 1u << 31;
    const int DescriptorStepLimit = 1024;

    // IN interrupt bits.
    const uint InDone = 1u << 0, InSuccessEof = 1u << 1, InErrorEof = 1u << 2, InDescriptorError = 1u << 3,
        InDescriptorEmpty = 1u << 4;

    // Descriptor word 0 bit 28: the frame ended with an error (UHCI's bad packets).
    const uint DescriptorErrorEof = 1u << 28;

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
        var sha = Peripherals.Sha;
        if (sha.DmaBytesPending is int shaBytes && gdma.OutFor(DmaTriggerSha) is { } shaOut)
        {
            var data = new List<byte>(shaBytes);
            if (GatherOut(shaOut, shaBytes, data)) sha.RunDma(data.ToArray());
            InterruptsDirty = true;
        }
        if (0 <= Peripherals.Uhci.LinkedUart)
        {
            var uart = Peripherals.Uart[Peripherals.Uhci.LinkedUart];
            SendUhci(uart);
            Peripherals.Uhci.AfterMoving(uart.Pending, () => ReceiveUhci(uart, false, uart.LineIdle, true));
        }
        var aes = Peripherals.Aes;
        if (aes.DmaBlocksPending is int blocks && gdma.OutFor(DmaTriggerAes) is { } aesOut
            && gdma.InFor(DmaTriggerAes) is { } aesIn)
        {
            var data = new List<byte>(blocks * 16);
            if (GatherOut(aesOut, blocks * 16, data)) aes.RunDma(data.ToArray(), result => ScatterIn(aesIn, result));
            InterruptsDirty = true;
        }
        for (int n = 0; gdma.Channels > n; ++n) CopyMemory(gdma, n);
    }

    /// <summary>Starts a channel's copy from memory to memory, of its OUT list up to a descriptor marked EOF, when both halves run.</summary>
    void CopyMemory(Gdma gdma, int n)
    {
        var (input, output, copy) = (gdma.In[n], gdma.Out[n], gdma.Copies[n]);
        if (0 == (input.Conf0 & Gdma.MemoryToMemory) || !input.Running || !output.Running || copy.Busy) return;
        byte[] data = GatherStream(output, int.MaxValue, true, out bool endOfFrame);
        InterruptsDirty = true;
        if (0 == data.Length && !endOfFrame) return;
        const uint OutDataBurst = 1u << 5, InDataBurst = 1u << 3;
        copy.Start(Esp32S3EngineTimes.Copy(data.Length, 0 != (output.Conf0 & OutDataBurst), 0 != (input.Conf0 & InDataBurst)), () =>
        {
            ScatterFrame(input, data, endOfFrame);
            CopyMemory(gdma, n); // the lists may hold another frame
        });
    }

    /// <summary>GDMA peripheral selections (PERI_IN_SEL and PERI_OUT_SEL) of the I2S controllers.</summary>
    const uint DmaTriggerI2s0 = 3;

    /// <summary>GDMA peripheral selections of the LCD and camera controller and of the ADC's digital controller.
    /// </summary>
    const uint DmaTriggerLcdCam = 5, DmaTriggerAdc = 8;

    /// <summary>GDMA peripheral selection of UHCI0.</summary>
    const uint DmaTriggerUhci = 2;

    /// <summary>Fills a UART's transmit FIFO with frames from UHCI0's OUT channel, encoded.</summary>
    void SendUhci(Uart uart)
    {
        while (0 < uart.TransmitRoom && Peripherals.Gdma.OutFor(DmaTriggerUhci) is { } output)
        {
            byte[] data = GatherStream(output, uart.TransmitRoom, true, out bool endOfFrame);
            if (0 == data.Length && !endOfFrame) break;
            uart.SendStream(Peripherals.Uhci.Encode(data, endOfFrame));
            InterruptsDirty = true;
        }
    }

    /// <summary>
    /// Stores the bytes a UART has received, decoded, through UHCI0's IN channel when it is running. <paramref name="lineBreak"/>: the
    /// UART has just received a break. <paramref name="idle"/>: the line has been idle. <paramref name="starting"/>: the channel has just
    /// started.
    /// </summary>
    void ReceiveUhci(Uart uart, bool lineBreak, bool idle, bool starting = false)
    {
        if (Peripherals.Gdma.InFor(DmaTriggerUhci) is not { } input) return;
        byte[] received = uart.TakeReceived();
        if (0 == received.Length && !lineBreak && !idle) return;
        var uhci = Peripherals.Uhci;
        foreach (var frame in uhci.Decode(received, idle, lineBreak, starting))
            ScatterFrame(input, frame.Data, frame.EndOfFrame, frame.Error);
        InterruptsDirty = true;
    }

    /// <summary>GDMA peripheral selection of the AES accelerator.</summary>
    const uint DmaTriggerAes = 6;

    /// <summary>GDMA peripheral selection of the SHA accelerator.</summary>
    const uint DmaTriggerSha = 7;

    // OUT_CONF0 OUT_AUTO_WRBACK (bit 2); OUT_CONF1 and IN_CONF1 CHECK_OWNER (bit 12).
    const uint AutoWriteBack = 1u << 2, CheckOwner = 1u << 12;

    /// <summary>Binds the streaming users of DMA to their channels: the SPI controllers as slaves, the LCD and camera
    /// controller, the ADC's digital controller, and the I2S controllers.</summary>
    void ConnectStreams()
    {
        Peripherals.Gpio.CatchUp = FlushTicks;
        Peripherals.Rtc.Ulp.Memory = RtcSlow;
        for (int n = 0; Peripherals.Uart.Length > n; ++n)
        {
            var (number, uart) = (n, Peripherals.Uart[n]);
            uart.Received = (lineBreak, idle) =>
            {
                if (number == Peripherals.Uhci.LinkedUart) ReceiveUhci(uart, lineBreak, idle);
            };
            uart.TransmitRoomMade = () =>
            {
                if (number == Peripherals.Uhci.LinkedUart) SendUhci(uart);
            };
        }
        Peripherals.Uhci.Transmit = bytes =>
        {
            int linked = Peripherals.Uhci.LinkedUart;
            if (0 <= linked) Peripherals.Uart[linked].SendStream(bytes);
        };
        Peripherals.Uhci.CharacterSeconds = () =>
            Peripherals.Uart[Math.Max(0, Peripherals.Uhci.LinkedUart)].CharacterSeconds;
        Peripherals.SdHost.Memory = this;
        var gdma = Peripherals.Gdma;
        for (int h = 0; Peripherals.GpSpi.Length > h; ++h)
        {
            uint trigger = (uint)h;
            Peripherals.GpSpi[h].PullDma = wanted => gdma.OutFor(trigger) is { } output ? GatherStream(output, wanted) : [];
            Peripherals.GpSpi[h].PushDma = (data, endOfFrame) =>
            {
                if (gdma.InFor(trigger) is not { } input) return false;
                bool ready = input.Running && 0 != input.Descriptor;
                ScatterFrame(input, data, endOfFrame);
                return ready;
            };
        }
        var lcd = Peripherals.LcdCam;
        lcd.PullDma = (wanted, toEof) =>
        {
            if (gdma.OutFor(DmaTriggerLcdCam) is not { } output) return ([], false);
            byte[] data = GatherStream(output, wanted, toEof, out bool endOfFrame);
            return (data, endOfFrame);
        };
        lcd.PushDma = (data, endOfFrame) =>
        {
            if (gdma.InFor(DmaTriggerLcdCam) is not { } input) return false;
            bool ready = input.Running && 0 != input.Descriptor;
            ScatterFrame(input, data, endOfFrame, closeLate: true);
            return ready;
        };
        Peripherals.DigitalAdc.Stream.PushDma = (result, endOfFrame) =>
        {
            int sinceEof = 0;
            byte[] data = BitConverter.GetBytes(result);
            if (gdma.InFor(DmaTriggerAdc) is { } input) ScatterStream(input, data, endOfFrame ? data.Length : 0, ref sinceEof);
        };
        for (int n = 0; Peripherals.I2s.Length > n; ++n)
        {
            uint trigger = DmaTriggerI2s0 + (uint)n;
            int sinceEof = 0;
            Peripherals.I2s[n].PullTx = wanted => gdma.OutFor(trigger) is { } output ? GatherStream(output, wanted) : [];
            Peripherals.I2s[n].PushRx = (data, eofEvery) =>
            {
                if (gdma.InFor(trigger) is { } input) ScatterStream(input, data, eofEvery, ref sinceEof);
            };
            Peripherals.I2s[n].ReceiverReset = () => sinceEof = 0;
        }
    }

    /// <summary>
    /// Takes up to <paramref name="wanted"/> bytes from an OUT channel, continuing inside the current descriptor. A
    /// finished descriptor raises OUT_DONE (and OUT_EOF if it is marked EOF, recording it as the EOF descriptor); the
    /// end of the list raises OUT_TOTAL_EOF and stops the channel. With CHECK_OWNER a descriptor the CPU owns stops
    /// the channel with a descriptor error.
    /// </summary>
    byte[] GatherStream(Gdma.Half channel, int wanted, bool stopAtEof = false) =>
        GatherStream(channel, wanted, stopAtEof, out _);

    /// <inheritdoc cref="GatherStream(Gdma.Half, int, bool)"/>
    /// <param name="reachedEof">The bytes end with a descriptor marked EOF.</param>
    byte[] GatherStream(Gdma.Half channel, int wanted, bool stopAtEof, out bool reachedEof)
    {
        reachedEof = false;
        var data = new List<byte>(Math.Min(wanted, 4096));
        bool writeBack = 0 != (channel.Conf0 & AutoWriteBack);
        bool checkOwner = 0 != (channel.Conf1 & CheckOwner);
        for (int step = 0; data.Count < wanted && channel.Running && 0 != channel.Descriptor; ++step)
        {
            uint at = channel.Descriptor;
            try
            {
                uint control = Read32(at), buffer = Read32(at + 4), next = Read32(at + 8);
                if (DescriptorStepLimit <= step || (checkOwner && 0 == (control & DescriptorOwner)))
                {
                    channel.Running = false;
                    channel.InterruptRaw |= Gdma.DescriptorError;
                    break;
                }
                uint length = (control >> 12) & 0xFFF;
                while (length > channel.BufferPosition && data.Count < wanted)
                    data.Add(Read8(buffer + channel.BufferPosition++));
                if (length > channel.BufferPosition) break;
                if (writeBack) Write32(at, control & ~DescriptorOwner);
                channel.InterruptRaw |= Gdma.Done;
                if (0 != (control & DescriptorEof))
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
                reachedEof = 0 != (control & DescriptorEof);
                if (stopAtEof && reachedEof) break;
            }
            catch (XtensaBusException)
            {
                channel.Running = false;
                channel.InterruptRaw |= Gdma.DescriptorError;
                break;
            }
        }
        return data.ToArray();
    }

    /// <summary>
    /// Writes streamed bytes into an IN channel, continuing inside the current descriptor. A descriptor is closed (its
    /// length written back, the CPU made its owner, IN_DONE raised) when its buffer is full or when
    /// <paramref name="eofEvery"/> bytes have arrived since the last EOF, which also marks it EOF and raises
    /// IN_SUC_EOF. Bytes that find no descriptor are dropped with IN_DSCR_EMPTY. With <paramref name="closeLate"/> a full descriptor
    /// is closed when more bytes or the EOF come, as the camera's are.
    /// </summary>
    void ScatterStream(Gdma.Half channel, byte[] data, int eofEvery, ref int sinceEof, bool closeLate = false)
    {
        bool checkOwner = 0 != (channel.Conf1 & CheckOwner);
        int done = 0;
        for (int step = 0; data.Length > done; ++step)
        {
            if (!channel.Running || 0 == channel.Descriptor)
            {
                channel.InterruptRaw |= InDescriptorEmpty;
                return;
            }
            uint at = channel.Descriptor;
            try
            {
                uint control = Read32(at), buffer = Read32(at + 4), next = Read32(at + 8);
                if (DescriptorStepLimit <= step || (checkOwner && 0 == (control & DescriptorOwner)))
                {
                    channel.InterruptRaw |= InDescriptorEmpty;
                    return;
                }
                uint size = control & 0xFFF;
                while (size > channel.BufferPosition && data.Length > done && (0 == eofEvery || eofEvery > sinceEof))
                {
                    Write8(buffer + channel.BufferPosition++, data[done++]);
                    ++sinceEof;
                }
                bool eof = 0 != eofEvery && eofEvery <= sinceEof;
                if (!eof && (size > channel.BufferPosition || (closeLate && data.Length == done))) return;
                Write32(at, (control & ~(DescriptorOwner | DescriptorEof | 0xFFF000u)) | channel.BufferPosition << 12
                    | (eof ? DescriptorEof : 0));
                channel.InterruptRaw |= InDone;
                if (eof)
                {
                    sinceEof = 0;
                    channel.InterruptRaw |= InSuccessEof;
                    channel.EofDescriptor = at;
                }
                channel.BufferPosition = 0;
                channel.Descriptor = next;
                if (0 == next) channel.Running = false;
            }
            catch (XtensaBusException)
            {
                channel.Running = false;
                channel.InterruptRaw |= InDescriptorError;
                return;
            }
        }
    }

    /// <summary>
    /// Writes part of a frame into an IN channel, continuing inside the current descriptor: a full descriptor is
    /// closed with IN_DONE; with <paramref name="endOfFrame"/> the descriptor that takes the last byte is closed marked
    /// EOF, with IN_SUC_EOF (when the frame's bytes all came earlier, the current descriptor is closed with what it
    /// holds). With <paramref name="error"/> the current descriptor is closed with what it holds and its error flag
    /// (bit 28), not EOF, with IN_ERR_EOF. Bytes that find no descriptor are dropped with IN_DSCR_EMPTY.
    /// </summary>
    void ScatterFrame(Gdma.Half channel, byte[] data, bool endOfFrame, bool error = false, bool closeLate = false)
    {
        int sinceEof = 0;
        if (0 < data.Length && !error)
        {
            ScatterStream(channel, data, endOfFrame ? data.Length : 0, ref sinceEof, closeLate);
            return;
        }
        if (0 < data.Length) ScatterStream(channel, data, 0, ref sinceEof);
        if (!endOfFrame && !error) return;
        if (!channel.Running || 0 == channel.Descriptor)
        {
            channel.InterruptRaw |= InDescriptorEmpty;
            return;
        }
        uint at = channel.Descriptor;
        try
        {
            uint control = Read32(at), next = Read32(at + 8);
            Write32(at, (control & ~(DescriptorOwner | DescriptorEof | DescriptorErrorEof | 0xFFF000u))
                | channel.BufferPosition << 12 | (error ? DescriptorErrorEof : DescriptorEof));
            channel.InterruptRaw |= InDone | (error ? InErrorEof : InSuccessEof);
            channel.EofDescriptor = at;
            channel.BufferPosition = 0;
            channel.Descriptor = next;
            if (0 == next) channel.Running = false;
        }
        catch (XtensaBusException)
        {
            channel.Running = false;
            channel.InterruptRaw |= InDescriptorError;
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
