// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// A TCP connection between a <see cref="NetworkHost"/> and the board, opened by either side: <see cref="Send"/>
/// queues bytes, which go as the board's window allows and are sent again if not acknowledged within a second of board
/// time; <see cref="Received"/> gets the board's bytes in order (out-of-order segments are dropped for the board to
/// send again). <see cref="Close"/> sends FIN once everything queued has gone; <see cref="Abort"/> resets.
/// </summary>
public sealed class VirtualTcp
{
    private const double RetransmitSeconds = 1;
    private const double ConnectGiveUpSeconds = 20;
    private const ushort ReceiveWindow = 32 * 1024;

    private enum State { Closed, SynSent, SynReceived, Established, Finished }

    private readonly NetworkHost host;
    private readonly object gate;
    private readonly Func<uint> localAddress, remoteAddress;
    private readonly List<byte> unacknowledged = [];
    private readonly uint initialSequence;
    private State state = State.Closed;
    private uint sendUnacknowledged, sendNext, sendMaximum, receiveNext;
    private int peerWindow = NetworkHost.Mss;
    private double lastSentAt, openedAt = double.NaN;
    private bool closing, finSent, peerClosed, abortRequested;

    internal ushort LocalPort { get; }

    internal uint LocalAddress => localAddress();

    internal uint RemoteAddress => remoteAddress();

    public ushort RemotePort { get; }

    /// <summary>Called on the board's thread with each run of bytes from the board, in order.</summary>
    public event Action<byte[]>? Received;

    /// <summary>Called once when the connection ends: either side closed or reset it, or it never connected.</summary>
    public event Action? Closed;

    public bool Connected { get { lock (gate) return State.Established == state; } }

    /// <summary>Bytes queued and not yet acknowledged by the board.</summary>
    public int Queued { get { lock (gate) return unacknowledged.Count; } }

    internal bool Finished => State.Finished == state;

    internal VirtualTcp(NetworkHost host, object gate, Func<uint> localAddress, ushort localPort, Func<uint> remoteAddress,
        ushort remotePort, uint initialSequence, bool passive)
    {
        this.host = host;
        this.gate = gate;
        this.localAddress = localAddress;
        this.remoteAddress = remoteAddress;
        LocalPort = localPort;
        RemotePort = remotePort;
        this.initialSequence = initialSequence;
        if (passive) state = State.SynReceived;
    }

    public void Send(ReadOnlySpan<byte> data)
    {
        lock (gate)
        {
            if (!closing) unacknowledged.AddRange(data.ToArray());
        }
    }

    public void Close()
    {
        lock (gate) closing = true;
    }

    /// <summary>Resets the connection at the next poll.</summary>
    public void Abort()
    {
        lock (gate) abortRequested = true;
    }

    /// <summary>Answers the board's SYN (sequence <paramref name="sequence"/>).</summary>
    internal void Accept(uint sequence, ReadOnlySpan<byte> segment, double now)
    {
        receiveNext = sequence + 1;
        peerWindow = BinaryPrimitives.ReadUInt16BigEndian(segment[14..]);
        openedAt = now;
        sendUnacknowledged = initialSequence;
        sendNext = initialSequence + 1;
        SendSyn(now);
    }

    internal void Poll(double now)
    {
        if (State.Finished == state) return;
        if (abortRequested)
        {
            if (State.Closed != state) Segment(sendNext, receiveNext, 0x14, []);
            Finish();
            return;
        }
        if (State.Closed == state)
        {
            if (0 == RemoteAddress) return; // the board has no address yet
            openedAt = now;
            state = State.SynSent;
            sendUnacknowledged = initialSequence;
            sendNext = initialSequence + 1;
            SendSyn(now);
            return;
        }
        if (State.SynSent == state || State.SynReceived == state)
        {
            if (ConnectGiveUpSeconds < now - openedAt)
            {
                Finish();
                return;
            }
            if (RetransmitSeconds < now - lastSentAt) SendSyn(now);
            return;
        }
        // Go back to the oldest unacknowledged byte after a second without an acknowledgment.
        uint inFlight = sendNext - sendUnacknowledged;
        if (0 != inFlight && RetransmitSeconds < now - lastSentAt)
        {
            sendNext = sendUnacknowledged;
            finSent = false;
        }
        SendData(now);
    }

    private void SendSyn(double now)
    {
        lastSentAt = now;
        if (State.SynReceived == state)
            host.SendTcp(LocalAddress, RemoteAddress, LocalPort, RemotePort, initialSequence, receiveNext, 0x12,
                ReceiveWindow, [], true);
        else
            host.SendTcp(LocalAddress, RemoteAddress, LocalPort, RemotePort, initialSequence, 0, 0x02, ReceiveWindow, [],
                true);
    }

    private void Segment(uint sequence, uint acknowledgment, byte flags, ReadOnlySpan<byte> data) =>
        host.SendTcp(LocalAddress, RemoteAddress, LocalPort, RemotePort, sequence, acknowledgment, flags, ReceiveWindow,
            data);

    private void SendData(double now)
    {
        int queued = unacknowledged.Count;
        int offset = (int)Math.Min(sendNext - sendUnacknowledged, (uint)queued);
        bool sent = false;
        while (offset < queued && offset < peerWindow)
        {
            int length = Math.Min(Math.Min(NetworkHost.Mss, queued - offset), peerWindow - offset);
            var chunk = unacknowledged.GetRange(offset, length).ToArray();
            Segment(sendUnacknowledged + (uint)offset, receiveNext, 0x18, chunk);
            offset += length;
            sendNext = sendUnacknowledged + (uint)offset;
            sent = true;
        }
        if (closing && !finSent && offset == queued)
        {
            Segment(sendUnacknowledged + (uint)queued, receiveNext, 0x11, []);
            finSent = true;
            sendNext = sendUnacknowledged + (uint)queued + 1;
            sent = true;
        }
        if (sent) lastSentAt = now;
        if (0 < (int)(sendNext - sendMaximum)) sendMaximum = sendNext;
    }

    internal void Receive(ReadOnlySpan<byte> segment, double now)
    {
        uint sequence = BinaryPrimitives.ReadUInt32BigEndian(segment[4..]);
        uint acknowledgment = BinaryPrimitives.ReadUInt32BigEndian(segment[8..]);
        int headerLength = (segment[12] >> 4) * 4;
        byte flags = segment[13];
        int window = BinaryPrimitives.ReadUInt16BigEndian(segment[14..]);
        if (headerLength > segment.Length) return;
        var data = segment[headerLength..];
        if (0 != (flags & 0x04))
        {
            Finish();
            return;
        }
        if (State.SynSent == state)
        {
            if (0x12 != (flags & 0x12) || initialSequence + 1 != acknowledgment) return;
            state = State.Established;
            receiveNext = sequence + 1;
            sendUnacknowledged = acknowledgment;
            sendNext = acknowledgment;
            sendMaximum = acknowledgment;
            peerWindow = window;
            Acknowledge();
            SendData(now);
            return;
        }
        if (State.SynReceived == state)
        {
            if (0 != (flags & 0x02))
            {
                SendSyn(now); // the board sent its SYN again: our SYN-ACK was lost
                return;
            }
            if (0 == (flags & 0x10) || initialSequence + 1 != acknowledgment) return;
            state = State.Established;
            sendUnacknowledged = acknowledgment;
            sendNext = acknowledgment;
            sendMaximum = acknowledgment;
            peerWindow = window;
            // Fall through: the ACK may carry data.
        }
        if (State.Established != state) return;
        if (0 != (flags & 0x10))
        {
            uint advanced = acknowledgment - sendUnacknowledged;
            uint outstanding = sendMaximum - sendUnacknowledged;
            if (0 < advanced && advanced <= outstanding)
            {
                int bytes = Math.Min((int)advanced, unacknowledged.Count);
                unacknowledged.RemoveRange(0, bytes);
                sendUnacknowledged = acknowledgment;
                if (0 < (int)(acknowledgment - sendNext)) sendNext = acknowledgment;
                if (advanced > (uint)bytes) finSent = true; // the FIN is acknowledged too
                lastSentAt = now;
                if (finSent && 0 == unacknowledged.Count && sendNext == sendUnacknowledged && peerClosed) Finish();
            }
            peerWindow = window;
        }
        if (State.Finished == state) return;
        bool fin = 0 != (flags & 0x01);
        if (sequence == receiveNext && (0 < data.Length || fin))
        {
            if (0 < data.Length)
            {
                receiveNext += (uint)data.Length;
                Received?.Invoke(data.ToArray());
            }
            if (fin)
            {
                ++receiveNext;
                peerClosed = true;
                closing = true;
            }
            Acknowledge();
        }
        else if (0 < data.Length || fin)
        {
            Acknowledge(); // a duplicate or a gap: say again what is expected
        }
        SendData(now);
        if (peerClosed && finSent && sendNext == sendUnacknowledged) Finish();
    }

    private void Acknowledge() => Segment(sendNext, receiveNext, 0x10, []);

    /// <summary>Ends the connection without sending anything.</summary>
    internal void Drop() => Finish();

    private void Finish()
    {
        if (State.Finished == state) return;
        state = State.Finished;
        Closed?.Invoke();
    }
}
