// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// An I2C master on a board's SDA and SCL pins, for testing a program that uses the I2C interface as a slave. It
/// drives both lines open-drain (low, or released to the pull-up), at the clock rate given. Before each SCL high
/// period it waits for SCL to go high, so a slave that holds SCL low (clock stretching) delays it. Transfers wait for
/// any transfer already started.
/// </summary>
public sealed class I2cMaster
{
    /// <summary>A step of a transfer: a delay in seconds, or a wait for SCL to go high.</summary>
    private readonly record struct Step(double Seconds, bool WaitForScl);

    private readonly IBoard board;
    private readonly IDigitalPin sda;
    private readonly IDigitalPin scl;
    private readonly Queue<IEnumerator<Step>> transfers = new();
    private IEnumerator<Step>? running;
    private bool waitingForScl;

    /// <param name="sda">The board's SDA pin (A4 on an Uno).</param>
    /// <param name="scl">The board's SCL pin (A5 on an Uno).</param>
    public I2cMaster(IBoard board, IDigitalPin sda, IDigitalPin scl, double clockHz = 100_000)
    {
        if (0 >= clockHz)
        {
            throw new ArgumentOutOfRangeException(nameof(clockHz), clockHz, "The SCL frequency must be positive.");
        }
        this.board = board;
        this.sda = sda;
        this.scl = scl;
        ClockHz = clockHz;
        sda.Apply(true);
        scl.Apply(true);
        scl.DriveChanged += _ =>
        {
            if (waitingForScl && SclHigh)
            {
                waitingForScl = false;
                Continue();
            }
        };
    }

    public double ClockHz { get; }

    /// <summary>True while a transfer is in progress or waiting.</summary>
    public bool Busy => null != running;

    private double Half => 0.5 / ClockHz;

    private bool ownSda = true;
    private bool ownScl = true;

    /// <summary>A line is high when this master releases it and the board does not drive it low.</summary>
    private bool SdaHigh => ownSda && PinDrive.Low != sda.Drive;

    private bool SclHigh => ownScl && PinDrive.Low != scl.Drive;

    private void SetSda(bool high)
    {
        ownSda = high;
        sda.Apply(high);
    }

    private void SetScl(bool high)
    {
        ownScl = high;
        scl.Apply(high);
    }

    /// <summary>
    /// Writes <paramref name="data"/> to the slave at <paramref name="address"/>: START, SLA+W, the bytes, and STOP
    /// (or a repeated START when <paramref name="stop"/> is false and another transfer follows). <paramref name="done"/>
    /// receives true for each byte the slave acknowledged, the address first; the transfer ends at the first NACK.
    /// </summary>
    public void Write(byte address, IReadOnlyList<byte> data, Action<IReadOnlyList<bool>>? done = null, bool stop = true) =>
        Enqueue(WriteSteps(address, data, done, stop));

    /// <summary>
    /// Reads <paramref name="count"/> bytes from the slave at <paramref name="address"/>, acknowledging all but the
    /// last. <paramref name="done"/> receives the bytes, or null if the slave did not acknowledge its address.
    /// </summary>
    public void Read(byte address, int count, Action<byte[]?>? done = null, bool stop = true) =>
        Enqueue(ReadSteps(address, count, done, stop));

    private void Enqueue(IEnumerable<Step> steps)
    {
        transfers.Enqueue(steps.GetEnumerator());
        if (null == running)
        {
            running = transfers.Dequeue();
            Continue();
        }
    }

    private void Continue()
    {
        while (null != running)
        {
            if (!running.MoveNext())
            {
                running = 0 < transfers.Count ? transfers.Dequeue() : null;
                continue;
            }
            var step = running.Current;
            if (step.WaitForScl)
            {
                if (SclHigh)
                {
                    continue;
                }
                waitingForScl = true;
                return;
            }
            board.Schedule(step.Seconds, Continue);
            return;
        }
    }

    private static Step Wait(double seconds) => new(seconds, false);

    private static readonly Step WaitForScl = new(0, true);

    /// <summary>A START (or repeated START): SDA falls while SCL is high, then SCL falls.</summary>
    private IEnumerable<Step> Start()
    {
        if (!ownSda || !ownScl)
        {
            // A repeated START: SCL is low after the last byte.
            SetSda(true);
            yield return Wait(Half);
            SetScl(true);
            yield return WaitForScl;
            yield return Wait(Half);
        }
        SetSda(false);
        yield return Wait(Half);
        SetScl(false);
        yield return Wait(Half);
    }

    /// <summary>A STOP: SDA low while SCL is low, SCL released, then SDA released while SCL is high.</summary>
    private IEnumerable<Step> Stop()
    {
        SetSda(false);
        yield return Wait(Half);
        SetScl(true);
        yield return WaitForScl;
        yield return Wait(Half);
        SetSda(true);
        yield return Wait(Half);
    }

    /// <summary>One clock pulse with SDA at <paramref name="level"/>; <paramref name="sampled"/> gets SDA while SCL is high.</summary>
    private IEnumerable<Step> Bit(bool level, Action<bool> sampled)
    {
        SetSda(level);
        yield return Wait(Half);
        SetScl(true);
        yield return WaitForScl;
        yield return Wait(Half);
        sampled(SdaHigh);
        SetScl(false);
    }

    /// <summary>Sends a byte, most significant bit first; <paramref name="ack"/> gets true for an ACK.</summary>
    private IEnumerable<Step> SendByte(byte value, Action<bool> ack)
    {
        for (int bit = 7; 0 <= bit; --bit)
        {
            foreach (var step in Bit(0 != (value & (1 << bit)), _ => { }))
            {
                yield return step;
            }
        }
        foreach (var step in Bit(true, high => ack(!high)))
        {
            yield return step;
        }
    }

    private IEnumerable<Step> ReceiveByte(bool ack, Action<byte> received)
    {
        int value = 0;
        for (int bit = 7; 0 <= bit; --bit)
        {
            int position = bit;
            foreach (var step in Bit(true, high => value |= high ? 1 << position : 0))
            {
                yield return step;
            }
        }
        received((byte)value);
        foreach (var step in Bit(!ack, _ => { }))
        {
            yield return step;
        }
    }

    private IEnumerable<Step> WriteSteps(byte address, IReadOnlyList<byte> data, Action<IReadOnlyList<bool>>? done, bool stop)
    {
        var acks = new List<bool>();
        foreach (var step in Start())
        {
            yield return step;
        }
        bool ack = false;
        foreach (var step in SendByte((byte)(address << 1), value => ack = value))
        {
            yield return step;
        }
        acks.Add(ack);
        for (int index = 0; ack && data.Count > index; ++index)
        {
            foreach (var step in SendByte(data[index], value => ack = value))
            {
                yield return step;
            }
            acks.Add(ack);
        }
        if (stop)
        {
            foreach (var step in Stop())
            {
                yield return step;
            }
        }
        done?.Invoke(acks);
    }

    private IEnumerable<Step> ReadSteps(byte address, int count, Action<byte[]?>? done, bool stop)
    {
        foreach (var step in Start())
        {
            yield return step;
        }
        bool ack = false;
        foreach (var step in SendByte((byte)((address << 1) | 1), value => ack = value))
        {
            yield return step;
        }
        var bytes = new byte[count];
        if (ack)
        {
            for (int index = 0; count > index; ++index)
            {
                int position = index;
                foreach (var step in ReceiveByte(count - 1 > index, value => bytes[position] = value))
                {
                    yield return step;
                }
            }
        }
        if (stop)
        {
            foreach (var step in Stop())
            {
                yield return step;
            }
        }
        done?.Invoke(ack ? bytes : null);
    }
}
