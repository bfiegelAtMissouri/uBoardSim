// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A DRV2605L haptic motor driver (Texas Instruments, datasheet SLOS854) on I2C at 0x5A, as on Adafruit's breakout
/// (product 2305) with an ERM vibration motor on its outputs. <see cref="DriveLevel"/> is the motor's drive, 0 to 1
/// of full scale, at the time the clock gives.
/// <para>
/// Modeled, by datasheet section: the register map and its reset values (8.6, Table 3), with STATUS reading
/// DEVICE_ID 7 (0xE0); MODE (8.6.2): DEV_RESET restores the reset values and clears itself, STANDBY (set at reset)
/// stops the outputs, and MODE[2:0] selects the internal trigger (0), the external edge (1) and level (2) triggers
/// on IN/TRIG (8.3.5.6.2, 8.3.5.6.3), the analog or PWM input (3, followed from <see cref="InputLevel"/>),
/// real-time playback (5) from RTP_INPUT (8.6.3) in the signed or unsigned format DATA_FORMAT_RTP selects (8.6.23),
/// and diagnostics (6) and auto-calibration (7), which run for a fixed time and pass; audio-to-vibe (4) does not
/// drive the motor. GO (8.6.6) starts the waveform sequencer (8.6.5): it plays the eight sequence registers from
/// 0x04, stopping at the first 0; an entry with WAIT (bit 7) set waits 10 ms times bits 6 to 0, and any other entry
/// plays that effect of the ROM library LIBRARY_SEL selects (8.6.4; library 0 is empty). GO reads 1 while the
/// sequence plays and clears itself when it ends; writing 0 cancels it. N_ERM_LRA (register 0x1A bit 7, 8.6.20)
/// selects ERM (0, the reset value) or LRA (<see cref="Lra"/>).
/// </para>
/// <para>
/// Each effect of the ERM libraries (1 to 5 and 7) lasts as long as on Adafruit's breakout
/// (tools/measurements/feather_i2c_boards), a number of 5 ms ticks of the chip's own clock; library 6, for LRAs, was not measured
/// and takes library 1's times. The datasheet's effects list (12.1.2) names each effect and its strength in percent but gives no
/// waveforms. Each effect here is its strength held for the effect's time, ramped for the transition ramps, or in pulses with
/// pauses between them in approximate proportion for the clicks and pulsing effects; the libraries' rated voltages and rise and
/// brake times (Table 1), the time offset registers (0x0D to 0x10), and overdrive and braking are not modeled.
/// </para>
/// </summary>
public sealed class Drv2605 : II2cDevice
{
    public const byte DefaultAddress = 0x5A;

    const int Status = 0x00, Mode = 0x01, RtpInput = 0x02, LibrarySelect = 0x03, WaveformSequence = 0x04,
        Go = 0x0C, FeedbackControl = 0x1A, Control3 = 0x1D, Control4 = 0x1E, Vbat = 0x21, LraPeriod = 0x22,
        RegisterCount = 0x23;

    /// <summary>The registers' reset values, 0x00 to 0x22 (Table 3).</summary>
    static readonly byte[] ResetValues =
    [
        0xE0, 0x40, 0x00, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x05, 0x19, 0xFF, 0x19, 0xFF, 0x3E, 0x8C, 0x0C, 0x6C, 0x36, 0x93, 0xF5, 0xA0, 0x20, 0x80,
        0x33, 0x00, 0x00,
    ];

    /// <summary>How long a diagnostics run takes, in seconds, as measured with an ERM selected.</summary>
    public const double DiagnosticsSeconds = 0.705;

    /// <summary>How long auto-calibration takes for AUTO_CAL_TIME 0 to 3 (register 0x1E bits 5 and 4), in
    /// seconds, as measured with an ERM selected.</summary>
    static readonly double[] CalibrationSeconds = [0.362, 0.461, 0.705, 1.390];

    /// <summary>The 5 ms the sequencer counts in, by the clock of the chip measured, in seconds.</summary>
    public const double TickSeconds = 0.004892;

    // How long effects 1 to 69 last in each library, in ticks.
    static readonly Dictionary<int, byte[]> MeasuredTicks = new()
    {
        [1] =
        [
            14, 14, 14, 9, 7, 7, 16, 17, 16, 38, 38, 52, 40, 40, 150, 200, 13, 13, 13, 12, 11, 10, 9, 9, 8, 7, 23, 23, 23, 23,
            23, 23, 23, 23, 23, 23, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 40, 40, 40, 40, 40, 60, 55, 46, 45, 40, 40, 100,
            100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100,
        ],
        [2] =
        [
            12, 10, 8, 7, 6, 4, 14, 14, 14, 33, 27, 49, 40, 40, 150, 200, 11, 11, 11, 10, 9, 9, 8, 8, 7, 6, 29, 27, 27, 27, 27,
            25, 25, 25, 26, 24, 33, 31, 31, 31, 31, 29, 29, 29, 29, 29, 40, 40, 40, 40, 40, 64, 59, 54, 55, 50, 50, 100, 100,
            100, 100, 100, 100, 100, 100, 100, 100, 100, 100,
        ],
        [3] =
        [
            13, 11, 9, 8, 7, 5, 14, 14, 14, 35, 29, 52, 40, 40, 150, 200, 12, 12, 12, 11, 10, 10, 9, 9, 8, 7, 23, 23, 23, 23,
            23, 23, 23, 23, 23, 23, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 40, 40, 40, 40, 40, 60, 55, 46, 45, 40, 40, 100,
            100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100,
        ],
        [4] =
        [
            16, 14, 13, 12, 11, 10, 14, 14, 14, 37, 31, 55, 40, 40, 150, 200, 17, 16, 15, 14, 13, 12, 10, 8, 8, 7, 33, 33, 33,
            31, 33, 35, 29, 31, 33, 33, 37, 37, 37, 35, 37, 39, 33, 35, 37, 37, 40, 40, 40, 40, 40, 80, 75, 76, 75, 70, 60,
            100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100,
        ],
        [5] =
        [
            11, 10, 13, 12, 9, 7, 10, 10, 10, 35, 31, 55, 40, 40, 150, 200, 12, 13, 12, 11, 12, 11, 9, 10, 8, 7, 29, 29, 29,
            31, 33, 33, 33, 33, 29, 25, 33, 33, 33, 35, 37, 37, 37, 35, 33, 29, 40, 40, 40, 40, 40, 80, 75, 76, 75, 70, 60,
            103, 103, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100,
        ],
        [7] =
        [
            11, 9, 10, 9, 9, 9, 14, 14, 15, 26, 29, 47, 46, 46, 150, 200, 15, 11, 12, 16, 15, 15, 10, 12, 12, 12, 31, 31, 31,
            31, 32, 33, 27, 27, 27, 27, 34, 34, 33, 33, 35, 35, 34, 36, 35, 35, 42, 42, 42, 42, 42, 98, 59, 89, 53, 54, 53, 58,
            58, 58, 58, 58, 59, 53, 53, 53, 53, 53, 53,
        ],
    };

    // The transition ramps, effects 70 to 117, in library 7. In the others, each group of six takes these.
    static readonly byte[] Library7RampTicks =
    [
        100, 70, 57, 55, 55, 40, 107, 89, 73, 67, 60, 40, 100, 82, 69, 74, 61, 42, 128, 115, 104, 84, 64, 44, 102, 103, 51, 54,
        33, 32, 109, 107, 100, 80, 60, 40, 101, 101, 57, 58, 43, 46, 146, 137, 104, 80, 65, 60,
    ];
    static readonly int[] RampTicks = [300, 200, 100, 80, 60, 40];

    /// <summary>How often a ramp's drive level is updated while it plays, in seconds.</summary>
    public const double RampStepSeconds = 0.005;

    /// <summary>A part of a waveform: <see cref="Seconds"/> long, from level <see cref="From"/> to
    /// <see cref="To"/> (0 to 1).</summary>
    public readonly record struct Piece(double Seconds, double From, double To);

    readonly Func<double> clock;
    readonly byte[] registers = new byte[RegisterCount];
    readonly List<(double Start, Piece Piece)> sequence = [];
    int pointer;
    bool pointerSet;
    double playStart = double.NaN, playEnd = double.NaN, busyEnd = double.NaN;
    bool trigger;

    /// <param name="clock">The time now, in seconds.</param>
    public Drv2605(Func<double> clock, byte address = DefaultAddress)
    {
        this.clock = clock;
        Address = address;
        Reset();
    }

    public byte Address { get; }

    /// <summary>Raised when a register write or the IN/TRIG input may have changed <see cref="DriveLevel"/> or
    /// <see cref="NextChange"/>.</summary>
    public event Action? OutputChanged;

    /// <summary>The level on IN/TRIG for the analog or PWM input mode, 0 to 1 of the supply.</summary>
    public double InputLevel { get; set; }

    /// <summary>True in software standby (MODE bit 6): the outputs are off.</summary>
    public bool Standby => 0 != (registers[Mode] & 0x40);

    /// <summary>MODE[2:0].</summary>
    public int OperatingMode => registers[Mode] & 0x07;

    /// <summary>True with N_ERM_LRA set: the driver is set up for an LRA; false for an ERM.</summary>
    public bool Lra => 0 != (registers[FeedbackControl] & 0x80);

    /// <summary>True with HI_Z set (register 0x03 bit 4): the outputs are high impedance.</summary>
    public bool HighImpedance => 0 != (registers[LibrarySelect] & 0x10);

    /// <summary>The ROM library LIBRARY_SEL selects, 0 (empty) to 7.</summary>
    public int Library => registers[LibrarySelect] & 0x07;

    /// <summary>True while the waveform sequencer plays.</summary>
    public bool Playing => !double.IsNaN(playStart) && clock() < playEnd;

    /// <summary>True while diagnostics or auto-calibration runs.</summary>
    public bool Busy => !double.IsNaN(busyEnd) && clock() < busyEnd;

    /// <summary>The register's value, as a read returns it.</summary>
    public byte Register(int address) => Go == address ? GoValue() : registers[address];

    public void PowerOn() => Reset();

    /// <summary>Restores the reset values (power-on or DEV_RESET) and stops any playback.</summary>
    public void Reset()
    {
        Array.Copy(ResetValues, registers, RegisterCount);
        Cancel();
        busyEnd = double.NaN;
    }

    /// <summary>The motor's drive now, 0 to 1 of full scale.</summary>
    public double DriveLevel
    {
        get
        {
            if (Standby || HighImpedance) return 0;
            switch (OperatingMode)
            {
                case 0 or 1 or 2:
                    return SequenceLevel(clock());
                case 3:
                    return Math.Clamp(InputLevel, 0, 1);
                case 5:
                {
                    byte value = registers[RtpInput];
                    if (0 != (registers[Control3] & 0x08)) return value / 255.0;
                    // Signed: a negative value drives the motor in reverse (braking), which is shown as no drive.
                    return Math.Max(0, (int)(sbyte)value) / 127.0;
                }
                case 7:
                    return Busy ? 1 : 0;
                default:
                    return 0;
            }
        }
    }

    /// <summary>When <see cref="DriveLevel"/> or GO next changes without a write or a trigger, in seconds of the
    /// clock; null if it will not.</summary>
    public double? NextChange
    {
        get
        {
            double now = clock();
            if (Busy) return busyEnd;
            if (!Playing) return null;
            foreach (var (start, piece) in sequence)
            {
                double end = playStart + start + piece.Seconds;
                if (end <= now) continue;
                return piece.From != piece.To ? Math.Min(end, now + RampStepSeconds) : end;
            }
            return playEnd;
        }
    }

    /// <summary>IN/TRIG went to <paramref name="high"/>: in the edge trigger mode a rising edge starts the sequence,
    /// or cancels it while it plays; in the level trigger mode a rising edge starts it and a falling edge cancels
    /// it.</summary>
    public void SetTrigger(bool high)
    {
        if (high == trigger) return;
        trigger = high;
        if (Standby) return;
        if (1 == OperatingMode && high)
        {
            if (Playing) Cancel();
            else Start();
        }
        else if (2 == OperatingMode)
        {
            if (high) Start();
            else Cancel();
        }
        OutputChanged?.Invoke();
    }

    public bool Connect(bool read)
    {
        if (!read) pointerSet = false;
        return true;
    }

    public bool Write(byte value)
    {
        if (!pointerSet)
        {
            pointer = value;
            pointerSet = true;
            return true;
        }
        if (RegisterCount > pointer) WriteRegister(pointer, value);
        ++pointer;
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = RegisterCount > pointer ? Register(pointer) : (byte)0;
        ++pointer;
        return value;
    }

    public void Stop()
    {
    }

    void WriteRegister(int address, byte value)
    {
        switch (address)
        {
            case Status or Vbat or LraPeriod:
                return;
            case Mode:
                if (0 != (value & 0x80))
                {
                    Reset();
                    break;
                }
                if ((registers[Mode] & 0x07) != (value & 0x07) || 0 != (value & 0x40)) Cancel();
                registers[Mode] = (byte)(value & 0x47);
                break;
            case Go:
                if (0 == (value & 0x01))
                {
                    Cancel();
                    busyEnd = double.NaN;
                }
                else if (!Standby && !Playing && !Busy)
                {
                    switch (OperatingMode)
                    {
                        case 0 or 1 or 2:
                            Start();
                            break;
                        case 6:
                            busyEnd = clock() + DiagnosticsSeconds;
                            break;
                        case 7:
                            busyEnd = clock() + CalibrationSeconds[(registers[Control4] >> 4) & 0x03];
                            break;
                    }
                }
                break;
            default:
                registers[address] = value;
                break;
        }
        OutputChanged?.Invoke();
    }

    byte GoValue()
    {
        // In the level trigger mode GO follows IN/TRIG.
        if (2 == OperatingMode && !Standby) return trigger ? (byte)1 : (byte)0;
        return Playing || Busy ? (byte)1 : (byte)0;
    }

    void Start()
    {
        sequence.Clear();
        double at = 0;
        for (int slot = 0; 8 > slot; ++slot)
        {
            byte entry = registers[WaveformSequence + slot];
            if (0 == entry) break;
            IReadOnlyList<Piece> pieces = 0 != (entry & 0x80)
                ? [new Piece(2 * TickSeconds * (entry & 0x7F), 0, 0)]
                : 0 == Library ? [] : Effect(entry & 0x7F, Library);
            foreach (var piece in pieces)
            {
                sequence.Add((at, piece));
                at += piece.Seconds;
            }
        }
        playStart = clock();
        playEnd = playStart + at;
    }

    void Cancel()
    {
        sequence.Clear();
        playStart = playEnd = double.NaN;
    }

    double SequenceLevel(double now)
    {
        if (double.IsNaN(playStart) || now >= playEnd) return 0;
        double t = now - playStart;
        foreach (var (start, piece) in sequence)
        {
            if (t >= start + piece.Seconds) continue;
            if (t < start) return 0;
            double fraction = 0 < piece.Seconds ? (t - start) / piece.Seconds : 0;
            return piece.From + (piece.To - piece.From) * fraction;
        }
        return 0;
    }

    /// <summary>The time an effect of a library takes, in seconds; 0 for 124 to 127, which play nothing.</summary>
    public static double EffectSeconds(int effect, int library = 1) => TickSeconds * (effect switch
    {
        >= 1 and <= 69 => MeasuredTicks[MeasuredTicks.ContainsKey(library) ? library : 1][effect - 1],
        >= 70 and <= 117 => 7 == library ? Library7RampTicks[effect - 70] : RampTicks[(effect - 70) % 6],
        118 => 2000,
        >= 119 and <= 123 => 100,
        _ => 0,
    });

    /// <summary>
    /// The pieces of ROM effect <paramref name="effect"/> (1 to 123, as in the datasheet's list, 12.1.2) of a library: its strength
    /// from the list, over the effect's time (see the class summary). 124 to 127 play nothing.
    /// </summary>
    public static IReadOnlyList<Piece> Effect(int effect, int library = 1)
    {
        var shape = Shape(effect);
        double scale = EffectSeconds(effect, library) / shape.Sum(piece => piece.Seconds);
        return [.. shape.Select(piece => piece with { Seconds = scale * piece.Seconds })];
    }

    // The pieces of an effect, with their times in proportion to one another.
    static IReadOnlyList<Piece> Shape(int effect)
    {
        const double Click = 0.050, Sharp = 0.030, Bump = 0.100;
        double Level(int first, params int[] percents) => percents[effect - first] / 100.0;
        switch (effect)
        {
            case >= 1 and <= 3: return Pulses(1, Click, 0, Level(1, 100, 60, 30));
            case >= 4 and <= 6: return Pulses(1, Sharp, 0, Level(4, 100, 60, 30));
            case >= 7 and <= 9: return Pulses(1, Bump, 0, Level(7, 100, 60, 30));
            case 10 or 11: return Pulses(2, Click, 0.100, Level(10, 100, 60));
            case 12: return Pulses(3, Click, 0.100, 1);
            case 13: return Pulses(1, 0.200, 0, 0.6);
            case 14: return Pulses(1, 0.400, 0, 1);
            case 15: return Pulses(1, 0.750, 0, 1);
            case 16: return Pulses(1, 1.000, 0, 1);
            case >= 17 and <= 20: return Pulses(1, Click, 0, Level(17, 100, 80, 60, 30));
            case >= 21 and <= 23: return Pulses(1, Click, 0, Level(21, 100, 80, 60));
            case >= 24 and <= 26: return Pulses(1, Sharp, 0, Level(24, 100, 80, 60));
            case >= 27 and <= 30: return Pulses(2, Click, 0.050, Level(27, 100, 80, 60, 30));
            case >= 31 and <= 33: return Pulses(2, Click, 0.050, Level(31, 100, 80, 60));
            case >= 34 and <= 36: return Pulses(2, Sharp, 0.050, Level(34, 100, 80, 60));
            case >= 37 and <= 40: return Pulses(2, Sharp, 0.150, Level(37, 100, 80, 60, 30));
            case >= 41 and <= 43: return Pulses(2, Sharp, 0.150, Level(41, 100, 80, 60));
            case >= 44 and <= 46: return Pulses(2, Sharp, 0.150, Level(44, 100, 80, 60));
            case >= 47 and <= 51: return Pulses(1, 0.300, 0, Level(47, 100, 80, 60, 40, 20));
            case >= 52 and <= 55: return Pulses(4, Click, Click, Level(52, 100, 60, 100, 60));
            case 56 or 57: return Pulses(4, Sharp, Sharp, Level(56, 100, 60));
            case >= 58 and <= 63: return Pulses(1, Click, 0, Level(58, 100, 80, 60, 40, 20, 10));
            case >= 64 and <= 69: return Pulses(1, 0.300, 0, Level(64, 100, 80, 60, 40, 20, 10));
            case >= 70 and <= 117:
            {
                // Four blocks of twelve: down from 100 %, up to 100 %, down from 50 %, up to 50 %; in each, two
                // each of long, medium, and short smooth ramps, then long, medium, and short sharp ones.
                int block = (effect - 70) / 12, index = (effect - 70) % 12;
                double seconds = ((index / 2) % 3) switch { 0 => 1.000, 1 => 0.500, _ => 0.250 };
                double top = 2 > block ? 1.0 : 0.5;
                bool down = 0 == block % 2;
                return [new Piece(seconds, down ? top : 0, down ? 0 : top)];
            }
            case 118: return Pulses(1, 5.000, 0, 1);
            case >= 119 and <= 123: return Pulses(1, 0.500, 0, Level(119, 50, 40, 30, 20, 10));
            default: return [];
        }
    }

    static Piece[] Pulses(int count, double on, double off, double level)
    {
        var pieces = new List<Piece>();
        for (int i = 0; count > i; ++i)
        {
            if (0 < i) pieces.Add(new Piece(off, 0, 0));
            pieces.Add(new Piece(on, level, level));
        }
        return [.. pieces];
    }
}
