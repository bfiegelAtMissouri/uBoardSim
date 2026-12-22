// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: the ESP32-S3 Technical Reference Manual, chapter "USB On-The-Go" (Slave mode, the FIFOs, and GRXSTSR); the
// register names are the DWC2 core's, as TinyUSB's dwc2_type.h has them.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The controller without its DMA (GAHBCFG's DMA_EN clear), as Arduino's TinyUSB drives it: the program moves the data itself
/// through the FIFOs, a word at a time. What arrives waits in one receive FIFO, each packet behind a status word that
/// GRXSTSP takes out; what is to be sent goes into the endpoint's transmit FIFO.
/// </summary>
public sealed partial class UsbOtg
{
    const uint DmaEnable = 1u << 5, TxFifoEmptyLevel = 1u << 7; // GAHBCFG
    const uint ReceiveFifoNotEmpty = 1u << 4; // GINTSTS
    const uint ReceiveFifoFlush = 1u << 4, TransmitFifoFlush = 1u << 5; // GRSTCTL

    // GRXSTSP: the endpoint, the byte count from bit 4, the data's PID from bit 15, and what the entry is from bit 17.
    const int ReceivedCountShift = 4, ReceivedPidShift = 15, ReceivedKindShift = 17;
    const uint OutData = 2, OutComplete = 3, SetupComplete = 4, SetupData = 6;

    readonly Queue<(uint Status, byte[] Data)> received = new();
    readonly Queue<byte> reading = new(); // the data of the entry taken out last
    readonly Queue<byte>[] transmitting = [.. Enumerable.Range(0, InEndpoints).Select(_ => new Queue<byte>())];

    bool UsesDma => 0 != (gahbcfg & DmaEnable);

    /// <summary>The blocks after the registers': the FIFO of endpoint <paramref name="endpoint"/>, at every address of its
    /// 4 KB.</summary>
    public EspDevice Fifo(int endpoint) => new FifoWindow(this, endpoint);

    sealed class FifoWindow(UsbOtg core, int endpoint) : EspDevice
    {
        public override uint Read(uint offset) => core.ReadFifo();

        public override WriteEffect Write(uint offset, uint value)
        {
            core.WriteFifo(endpoint, value);
            return WriteEffect.None;
        }
    }

    void ClearFifos()
    {
        received.Clear();
        reading.Clear();
        foreach (var fifo in transmitting) fifo.Clear();
    }

    void FlushFifos(uint resetControl)
    {
        if (0 != (resetControl & ReceiveFifoFlush))
        {
            received.Clear();
            reading.Clear();
        }
        if (0 == (resetControl & TransmitFifoFlush)) return;
        uint number = (resetControl & TxFifoNumber) >> 6; // 16 is all of them
        for (int n = 0; InEndpoints > n; ++n)
            if (16 == number || number == (0 == n ? 0 : (epIn[n].Control & TxFifo) >> 22)) transmitting[n].Clear();
    }

    /// <summary>The words an entry takes in the receive FIFO: its status and its data.</summary>
    static int Words(byte[] data) => 1 + (data.Length + 3) / 4;

    bool ReceiveFifoHas(int words) => (int)(grxfsiz & 0xFFFF) - received.Sum(entry => Words(entry.Data)) - (reading.Count + 3) / 4 >= words;

    void Receive(int endpoint, uint kind, bool data1, byte[] data) =>
        received.Enqueue(((uint)endpoint | (uint)data.Length << ReceivedCountShift | (data1 ? 2u : 0) << ReceivedPidShift | kind << ReceivedKindShift, data));

    uint PeekReceived() => received.TryPeek(out var entry) ? entry.Status : 0;

    // GRXSTSP takes the status word out; the endpoint's interrupt for the end of a transfer or of the setup stage comes then.
    uint PopReceived()
    {
        if (!received.TryDequeue(out var entry)) return 0;
        reading.Clear();
        foreach (byte value in entry.Data) reading.Enqueue(value);
        int endpoint = (int)(entry.Status & 0xF);
        switch (entry.Status >> ReceivedKindShift & 0xF)
        {
            case OutComplete: epOut[endpoint].Interrupt |= TransferComplete; break;
            case SetupComplete: epOut[endpoint].Interrupt |= SetupDone; break;
        }
        return entry.Status;
    }

    uint ReadFifo()
    {
        uint word = 0;
        for (int shift = 0; 32 > shift && reading.TryDequeue(out byte value); shift += 8) word |= (uint)value << shift;
        return word;
    }

    // DIEPTSIZ's byte count goes down as the data is written, its packet count as the packets are sent.
    void WriteFifo(int endpoint, uint word)
    {
        if (held || InEndpoints <= endpoint) return;
        var (bytes, packets) = TransferSize(endpoint, false);
        uint count = Math.Min(4, bytes);
        for (int i = 0; count > i; ++i) transmitting[endpoint].Enqueue((byte)(word >> 8 * i));
        SetTransferSize(endpoint, false, bytes - count, packets);
        Pending |= null != Host;
    }

    int TransmitFifoSpace(int endpoint) => TxFifoBytes(endpoint) / 4 - (transmitting[endpoint].Count + 3) / 4;

    /// <summary>DIEPINT's TXFE: the FIFO is empty or, as GAHBCFG's NPTXFEMPLVL chooses, half so.</summary>
    bool TransmitFifoEmpty(int endpoint) => InEndpoints > endpoint && (0 != (gahbcfg & TxFifoEmptyLevel)
        ? 0 == transmitting[endpoint].Count
        : transmitting[endpoint].Count <= TxFifoBytes(endpoint) / 2);

    /// <summary>The next packet of a transfer, if all of it is in the endpoint's FIFO.</summary>
    byte[]? TakeTransmitted(int endpoint, uint bytesLeft, int longest)
    {
        var fifo = transmitting[endpoint];
        int length = (int)Math.Min(longest, fifo.Count + bytesLeft);
        if (length > fifo.Count) return null;
        var data = new byte[length];
        for (int i = 0; length > i; ++i) data[i] = fifo.Dequeue();
        return data;
    }
}
