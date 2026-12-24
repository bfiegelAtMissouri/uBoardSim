// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;

namespace UBoardSim.Components;

/// <summary>The parity of a serial frame.</summary>
public enum SerialParity { None, Even, Odd }

/// <summary>
/// A serial terminal on a board's UART pins, such as the USB serial adapter of an Arduino and the Serial Monitor on
/// the computer: it reads the frames the board sends on its TX pin, and sends frames to the board's RX pin, bit by
/// bit at the baud rate. Each frame is a start bit (low), the data bits least significant first, an optional parity
/// bit, and one or two stop bits (high). The line idles high.
/// </summary>
public sealed class SerialTerminal : ISerialConnection
{
    private readonly IBoardTime board;
    private readonly IDigitalPin boardTx;
    private readonly IDigitalPin boardRx;
    private readonly StringBuilder line = new();
    private readonly StringBuilder received = new();
    private bool receiving;

    /// <summary>Counts the start bits seen, so the events of a dropped glitch know they are stale.</summary>
    private int frames;
    private double sendLineFreeAt;

    /// <param name="board">The board, for its time.</param>
    /// <param name="boardTx">The board's TX pin, which the terminal reads (D1 on an Uno).</param>
    /// <param name="boardRx">The board's RX pin, which the terminal drives (D0 on an Uno).</param>
    public SerialTerminal(IBoardTime board, IDigitalPin boardTx, IDigitalPin boardRx, int baud = 9600, int dataBits = 8,
        SerialParity parity = SerialParity.None, int stopBits = 1)
    {
        if (5 > dataBits || 8 < dataBits)
        {
            throw new ArgumentOutOfRangeException(nameof(dataBits), dataBits, "A serial frame has 5 to 8 data bits.");
        }
        this.board = board;
        this.boardTx = boardTx;
        this.boardRx = boardRx;
        Baud = baud;
        DataBits = dataBits;
        Parity = parity;
        StopBits = stopBits;
        boardRx.Apply(true);
        boardTx.DriveChanged += _ =>
        {
            if (!TxHigh)
            {
                StartBit();
            }
        };
    }

    public int Baud { get; }
    public int DataBits { get; }
    public SerialParity Parity { get; }
    public int StopBits { get; }

    /// <summary>Raised for each byte received from the board.</summary>
    public event Action<byte>? ByteReceived;

    /// <summary>Raised for each line received from the board, without its line feed (and carriage return).</summary>
    public event Action<string>? LineReceived;

    /// <summary>Everything received from the board, as text.</summary>
    public string ReceivedText => received.ToString();

    /// <summary>The number of frames received with a stop bit of 0, or a parity bit that does not match.</summary>
    public int ErrorCount { get; private set; }

    private double BitSeconds => 1.0 / Baud;

    /// <summary>The TX line reads high when the board drives it high or leaves it to a pull-up.</summary>
    private bool TxHigh => PinDrive.Low != boardTx.Drive && PinDrive.InputPullDown != boardTx.Drive;

    /// <summary>Sends <paramref name="value"/> to the board, after any frames already being sent.</summary>
    public void Send(byte value)
    {
        var levels = new List<bool> { false };
        int ones = 0;
        for (int bit = 0; DataBits > bit; ++bit)
        {
            bool one = 0 != (value & (1 << bit));
            levels.Add(one);
            if (one)
            {
                ++ones;
            }
        }
        if (SerialParity.None != Parity)
        {
            levels.Add(SerialParity.Odd == Parity ? 0 == (ones & 1) : 1 == (ones & 1));
        }
        for (int stop = 0; StopBits > stop; ++stop)
        {
            levels.Add(true);
        }

        double now = board.TimeSeconds;
        double start = Math.Max(now, sendLineFreeAt);
        for (int index = 0; levels.Count > index; ++index)
        {
            bool level = levels[index];
            double delay = start + index * BitSeconds - now;
            if (0 >= delay)
            {
                boardRx.Apply(level);
            }
            else
            {
                board.Schedule(delay, () => boardRx.Apply(level));
            }
        }
        sendLineFreeAt = start + levels.Count * BitSeconds;
    }

    /// <summary>Sends each character of <paramref name="text"/> (ASCII) to the board.</summary>
    public void Send(string text)
    {
        foreach (byte value in Encoding.ASCII.GetBytes(text))
        {
            Send(value);
        }
    }

    /// <summary>A falling edge on TX: samples the start bit, data bits, parity, and stop bit at their middles.</summary>
    private void StartBit()
    {
        if (receiving)
        {
            return;
        }
        receiving = true;
        // A glitch's sampling events stay scheduled after it is dropped; they must not touch the next frame.
        int frame = ++frames;
        int value = 0;
        int ones = 0;
        bool error = false;
        board.Schedule(BitSeconds / 2, () =>
        {
            if (frame == frames && TxHigh)
            {
                receiving = false; // a glitch, not a start bit
            }
        });
        for (int bit = 0; DataBits > bit; ++bit)
        {
            int index = bit;
            board.Schedule(BitSeconds * (1.5 + index), () =>
            {
                if (frame == frames && receiving && TxHigh)
                {
                    value |= 1 << index;
                    ++ones;
                }
            });
        }
        double next = 1.5 + DataBits;
        if (SerialParity.None != Parity)
        {
            board.Schedule(BitSeconds * next, () =>
            {
                if (frame != frames)
                {
                    return;
                }
                int total = ones + (TxHigh ? 1 : 0);
                error |= SerialParity.Odd == Parity ? 0 == (total & 1) : 1 == (total & 1);
            });
            ++next;
        }
        board.Schedule(BitSeconds * next, () =>
        {
            if (frame != frames || !receiving)
            {
                return;
            }
            receiving = false;
            if (!TxHigh || error)
            {
                ++ErrorCount;
            }
            Receive((byte)value);
        });
    }

    private void Receive(byte value)
    {
        received.Append((char)value);
        ByteReceived?.Invoke(value);
        if ('\n' == value)
        {
            LineReceived?.Invoke(line.ToString().TrimEnd('\r'));
            line.Clear();
        }
        else
        {
            line.Append((char)value);
        }
    }
}
