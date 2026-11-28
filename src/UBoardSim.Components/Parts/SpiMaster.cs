// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// An SPI master on a board's SPI pins, for testing a program that uses the SPI in slave mode. It drives SCK, MOSI,
/// and SS, and reads MISO. SCK idles at the CPOL level of <see cref="Mode"/> and SS idles high. For each transfer it
/// drives SS low, clocks each byte out on MOSI and in from MISO, and drives SS high. With CPHA = 0, each bit is on
/// MOSI half a clock period before the leading SCK edge, and both sides sample on that edge; with CPHA = 1, each bit
/// goes on MOSI at the leading edge, and both sides sample on the trailing edge.
/// </summary>
public sealed class SpiMaster
{
    private readonly IBoard board;
    private readonly IDigitalPin sck;
    private readonly IDigitalPin mosi;
    private readonly IDigitalPin miso;
    private readonly IDigitalPin? ss;
    private readonly List<byte> received = [];
    private double busyUntil;

    /// <param name="board">The board, for its time.</param>
    /// <param name="sck">The board's SCK pin (D13 on an Uno).</param>
    /// <param name="mosi">The board's MOSI pin (D11 on an Uno).</param>
    /// <param name="miso">The board's MISO pin (D12 on an Uno).</param>
    /// <param name="ss">The board's SS pin (D10 on an Uno), or null if SS is tied low.</param>
    /// <param name="mode">The SPI mode, 0 to 3: CPOL is bit 1 and CPHA is bit 0.</param>
    /// <param name="clockHz">The SCK frequency. An ATmega328P slave needs SCK high and low for more than 2 CPU cycles each.</param>
    /// <param name="lsbFirst">True to send and receive the least significant bit first.</param>
    public SpiMaster(IBoard board, IDigitalPin sck, IDigitalPin mosi, IDigitalPin miso, IDigitalPin? ss,
        int mode = 0, double clockHz = 1_000_000, bool lsbFirst = false)
    {
        if (0 > mode || 3 < mode)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "The SPI mode is 0 to 3.");
        }
        if (0 >= clockHz)
        {
            throw new ArgumentOutOfRangeException(nameof(clockHz), clockHz, "The SCK frequency must be positive.");
        }
        this.board = board;
        this.sck = sck;
        this.mosi = mosi;
        this.miso = miso;
        this.ss = ss;
        Mode = mode;
        ClockHz = clockHz;
        LsbFirst = lsbFirst;
        sck.Apply(ClockPolarityHigh);
        mosi.Apply(false);
        ss?.Apply(true);
    }

    public int Mode { get; }
    public double ClockHz { get; }
    public bool LsbFirst { get; }

    /// <summary>Raised for each byte received from the board on MISO.</summary>
    public event Action<byte>? ByteReceived;

    /// <summary>Every byte received from the board, in order.</summary>
    public IReadOnlyList<byte> Received => received;

    /// <summary>True until the transfers already started have finished.</summary>
    public bool Busy => board.TimeSeconds < busyUntil;

    private bool ClockPolarityHigh => 0 != (Mode & 2);

    private bool ClockPhase => 0 != (Mode & 1);

    private double HalfPeriod => 0.5 / ClockHz;

    /// <summary>MISO reads high when the board drives it high or leaves it to its pull-up.</summary>
    private bool MisoHigh => PinDrive.High == miso.Drive || PinDrive.InputPullUp == miso.Drive;

    /// <summary>
    /// Sends <paramref name="data"/> to the board with SS low for the whole transfer, after any transfer already
    /// started. <paramref name="done"/> is called with the bytes received when SS goes high again.
    /// </summary>
    public void Transfer(IReadOnlyList<byte> data, Action<byte[]>? done = null)
    {
        double now = board.TimeSeconds;
        double start = Math.Max(now, busyUntil) - now; // relative to now
        double half = HalfPeriod;
        var bytesIn = new byte[data.Count];
        bool idle = ClockPolarityHigh;
        bool phase = ClockPhase;

        At(start, () => ss?.Apply(false));
        double byteStart = start + half;
        for (int byteIndex = 0; data.Count > byteIndex; ++byteIndex)
        {
            int index = byteIndex;
            byte value = data[byteIndex];
            int valueIn = 0;
            for (int bitIndex = 0; 8 > bitIndex; ++bitIndex)
            {
                int position = LsbFirst ? bitIndex : 7 - bitIndex;
                bool bit = 0 != (value & (1 << position));
                double leading = byteStart + half * (2 * bitIndex);
                double trailing = leading + half;
                if (!phase)
                {
                    At(leading - half, () => mosi.Apply(bit));
                    At(leading, () =>
                    {
                        if (MisoHigh)
                        {
                            valueIn |= 1 << position;
                        }
                        sck.Apply(!idle);
                    });
                    At(trailing, () => sck.Apply(idle));
                }
                else
                {
                    At(leading, () =>
                    {
                        sck.Apply(!idle);
                        mosi.Apply(bit);
                    });
                    At(trailing, () =>
                    {
                        if (MisoHigh)
                        {
                            valueIn |= 1 << position;
                        }
                        sck.Apply(idle);
                    });
                }
            }
            At(byteStart + half * 15.5, () =>
            {
                bytesIn[index] = (byte)valueIn;
                received.Add((byte)valueIn);
                ByteReceived?.Invoke((byte)valueIn);
            });
            byteStart += half * 16;
        }
        double end = byteStart + half;
        At(end, () =>
        {
            ss?.Apply(true);
            done?.Invoke(bytesIn);
        });
        busyUntil = now + end + half;
    }

    /// <summary>Runs <paramref name="action"/> <paramref name="delaySeconds"/> from now, or at once if that is not in the future.</summary>
    private void At(double delaySeconds, Action action)
    {
        if (0 >= delaySeconds)
        {
            action();
        }
        else
        {
            board.Schedule(delaySeconds, action);
        }
    }
}
