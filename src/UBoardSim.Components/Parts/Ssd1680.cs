// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: SSD1680 data sheet, rev. 0.14 (Solomon Systech, June 2019); 2.9inch e-Paper V2 specification, rev. 2.1 (Waveshare).
// The order of commands is that of Waveshare's e-Paper library (epd2in9_V2 and epd2in9_V3), and the measured times are those noted in
// GxEPD2's header for this panel (GxEPD2_290_T94_V2.h).

namespace UBoardSim.Components;

/// <summary>
/// An SSD1680 e-paper controller on a 4-wire SPI connection, with the 128 x 296 black and white glass of Waveshare's 2.9 inch
/// panels (V2 and V3), whose columns are on its sources S8 to S135. Modeled: the two RAMs of 176 x 296 bits with their
/// window, address counters, and entry modes; the update sequence with each of its steps; waveforms from the LUT register or the OTP
/// memory, frame by frame, so the glass flickers and stops as they say; the RAMs' options, ping-pong, the gates' order and
/// number, the border, the source voltages, the status, temperature, and RAM reads on the data line, deep sleep, and the resets.
/// <para>A command sent while BUSY is high is lost with its parameters (the data sheet forbids it and does not say what happens), but for
/// a status read, which has a busy bit. A reset during an update leaves the pixels where they are.</para>
/// <para>RES# gives the registers their reset values but for command 0x21's, and changes neither the RAMs nor which of them ping-pong
/// writes next: Waveshare's partial updates pulse RES# and send neither again. A software reset (0x12) resets all three but the RAMs'
/// contents.</para>
/// <para>The OTP waveforms are the V3 panel's, for which Waveshare says it burned those of its V2 program: a full update; within 5 °C of
/// 90 °C in the temperature register, its four grays, and of 100 °C, its fast update, since its V3 program selects them by writing those
/// temperatures; and for display mode 2 its partial update, with ping-pong. Programming the OTP memory does nothing (it needs 7.5 V on VPP).</para>
/// </summary>
public sealed class Ssd1680 : ISpiDevice, ISelfTimedPart
{
    public const int Width = 128, Height = 296;

    private const int RamColumns = 22, FirstSource = 8;

    /// <summary>Command 0x21's bit that puts the RAM's first column on source S8 instead of S0, and command 0x18's internal sensor.</summary>
    private const byte SourceShift = 0x80, InternalSensor = 0x80;

    /// <summary>Ping-pong for display mode 2, in the sixth byte of command 0x37.</summary>
    private const byte PingPong = 0x40;

    private const int PingPongByte = 5;

    private const byte DriverOutput = 0x01, SourceVoltage = 0x04, SoftStart = 0x0C, GateStart = 0x0F, DeepSleep = 0x10,
        EntryMode = 0x11, SoftwareReset = 0x12, HighVoltageDetection = 0x14, SupplyDetection = 0x15, SensorControl = 0x18,
        WriteTemperature = 0x1A, ReadTemperature = 0x1B, WriteSensor = 0x1C, Activate = 0x20, UpdateControl = 0x21, UpdateSequence = 0x22,
        WriteBlackWhite = 0x24, WriteRed = 0x26, ReadRam = 0x27, SenseVcom = 0x28, SenseDuration = 0x29, WriteVcom = 0x2C,
        ReadDisplayOption = 0x2D, ReadUserId = 0x2E, ReadStatus = 0x2F, LoadWaveform = 0x31, WriteLut = 0x32, CalculateCrc = 0x34,
        ReadCrc = 0x35, WriteDisplayOption = 0x37, WriteUserId = 0x38, BorderControl = 0x3C, ReadRamOption = 0x41,
        ColumnWindow = 0x44, RowWindow = 0x45, RedPattern = 0x46, BlackWhitePattern = 0x47, ColumnCounter = 0x4E, RowCounter = 0x4F;

    /// <summary>The update sequence's steps (command 0x22's bits).</summary>
    private const byte StartClock = 0x80, StartAnalog = 0x40, LoadTemperature = 0x20, LoadLut = 0x10, ModeTwo = 0x08, Display = 0x04,
        StopAnalog = 0x02, StopClock = 0x01;

    /// <summary>What GxEPD2's measured time to start (95.868 ms) has beyond the soft start's 90 ms.</summary>
    private const double AnalogStartSeconds = 0.005868;

    /// <summary>How long the voltages take to go, measured by GxEPD2.</summary>
    private const double AnalogStopSeconds = 0.140350;

    /// <summary>How long a software reset and the start of the supply take: the data sheet says to wait 10 ms after each, not how long they
    /// take; half of that is a guess.</summary>
    private const double SettleSeconds = 0.005;

    /// <summary>A temperature reading, an OTP load, a detection, and a pattern: the data sheet gives no times. A guess.</summary>
    private const double StepSeconds = 0.001;

    /// <summary>How much early a time counts as reached: a simulation's timers run up to 1 ns early, and the times are rounded.</summary>
    private const double Rounding = 2e-9;

    /// <summary>The pixels of the gates that are not scanned.</summary>
    private const byte NotScanned = 4;

    private readonly IDigitalPin chipSelect, dataCommand;
    private readonly Func<double> now;
    private readonly byte[][] ram = [new byte[RamColumns * Height], new byte[RamColumns * Height]];
    private readonly byte[] lut = new byte[Ssd1680Waveform.LutBytes], displayOption = new byte[10], userId = new byte[10];
    private readonly byte[] sourceVolts = new byte[3], softStart = new byte[4], updateControl = new byte[2];
    private readonly byte[] kinds = new byte[Width * Height];

    /// <summary>Which of the memories is the black and white RAM; ping-pong changes it.</summary>
    private int blackWhite;

    private bool heldInReset, powered = true, asleep, losesRam, clockOn, analogOn, readsRed, highVoltageMissing, supplyLow;
    private byte command, driverOption, entryMode, sensor, sequence, vcom, border, senseDuration;
    private int parameter, lastLine, gateStart, temperature;
    private int firstColumn, lastColumn, firstRow, lastRow, column, row;
    private bool commandLost;

    /// <summary>The operation that holds BUSY high, as the times of its steps, and when its next step is.</summary>
    private IEnumerator<double>? operation;
    private double stepAt = double.PositiveInfinity;

    private double listensAt;

    /// <param name="chipSelect">CS#.</param>
    /// <param name="dataCommand">D/C#: low for a command.</param>
    /// <param name="reset">RES#, or null when it is high.</param>
    /// <param name="now">The time in seconds.</param>
    public Ssd1680(IDigitalPin chipSelect, IDigitalPin dataCommand, DigitalSignal? reset, Func<double> now)
    {
        this.chipSelect = chipSelect;
        this.dataCommand = dataCommand;
        this.now = now;
        if (null != reset)
        {
            heldInReset = !reset.Level;
            reset.Changed += signal => HardwareReset(!signal.Level);
        }
        FillWithNoise();
        ResetRegisters();
        ResetUpdateControl();
    }

    public event Action? Changed;

    /// <summary>What the glass shows.</summary>
    public ElectrophoreticPanel Glass { get; } = new(Width, Height);

    /// <summary>The level of BUSY: high during an operation and in deep sleep.</summary>
    public bool Busy => powered && !heldInReset && (asleep || null != operation);

    /// <summary>The voltage on VCI, which command 0x15 checks.</summary>
    public double SupplyVolts { get; set; } = 3.3;

    /// <summary>The temperature that the controller's own sensor measures.</summary>
    public double Celsius { get; set; } = 25;

    /// <summary>Whether the controller has power. The glass keeps its picture without; the RAMs and registers do not.</summary>
    public bool Powered
    {
        get => powered;
        set
        {
            if (value == powered)
            {
                return;
            }
            Update();
            Abort();
            powered = value;
            asleep = false;
            if (powered)
            {
                FillWithNoise();
                ResetRegisters();
                ResetUpdateControl();
                listensAt = now() + SettleSeconds;
            }
            Changed?.Invoke();
        }
    }

    public bool Selected => powered && PinDrive.Low == chipSelect.Drive;

    private bool Listening => !heldInReset && !asleep && listensAt <= now() + Rounding;

    /// <summary>The next byte of a read, on the data line: the panel has no other.</summary>
    public byte? Outgoing => Listening && !commandLost && PinDrive.Low != dataCommand.Drive ? Answer(parameter) : null;

    public double NextChange => stepAt;

    // Memory without power: its contents are not defined.
    private void FillWithNoise()
    {
        var random = new Random(1680);
        foreach (var memory in ram)
        {
            random.NextBytes(memory);
        }
    }

    private void ResetRegisters()
    {
        command = 0x7F;
        commandLost = false;
        parameter = 0;
        lastLine = Height - 1;
        driverOption = vcom = 0;
        gateStart = 0;
        ((byte[])[0x41, 0xA8, 0x32]).CopyTo(sourceVolts, 0);
        ((byte[])[0x8B, 0x9C, 0x96, 0x0F]).CopyTo(softStart, 0);
        entryMode = 0x03;
        sensor = 0x48;
        temperature = 0x7FF;
        sequence = 0xFF;
        senseDuration = 9;
        border = 0xC0;
        readsRed = highVoltageMissing = supplyLow = false;
        Array.Clear(lut);
        Array.Clear(displayOption);
        Array.Clear(userId);
        firstColumn = firstRow = column = row = 0;
        lastColumn = RamColumns - 1;
        lastRow = Height - 1;
        clockOn = analogOn = false;
    }

    private void ResetUpdateControl()
    {
        Array.Clear(updateControl);
        blackWhite = 0;
    }

    private void HardwareReset(bool low)
    {
        Update();
        Abort();
        heldInReset = low;
        if (asleep && losesRam)
        {
            FillWithNoise();
        }
        asleep = false;
        ResetRegisters();
        Changed?.Invoke();
    }

    private void Abort()
    {
        operation = null;
        stepAt = double.PositiveInfinity;
    }

    public void Update()
    {
        bool stepped = false;
        while (null != operation && stepAt <= now() + Rounding)
        {
            stepped = true;
            if (operation.MoveNext())
            {
                stepAt += operation.Current;
            }
            else
            {
                Abort();
            }
        }
        if (stepped)
        {
            Changed?.Invoke();
        }
    }

    private void Start(IEnumerable<double> steps)
    {
        operation = steps.GetEnumerator();
        stepAt = now();
        Update();
    }

    public void Receive(byte mosi)
    {
        Update();
        if (!Listening)
        {
            return;
        }
        if (PinDrive.Low == dataCommand.Drive)
        {
            command = mosi;
            parameter = 0;
            commandLost = null != operation && ReadStatus != command;
            if (!commandLost)
            {
                Begin();
            }
        }
        else if (!commandLost)
        {
            if (Answer(parameter) is null)
            {
                Take(mosi, parameter);
            }
            else if (ReadRam == command && 0 != parameter)
            {
                Advance();
            }
            ++parameter;
        }
    }

    /// <summary>What a command does on its own.</summary>
    private void Begin()
    {
        switch (command)
        {
            case SoftwareReset:
                ResetRegisters();
                ResetUpdateControl();
                command = SoftwareReset;
                Start([SettleSeconds]);
                break;
            case Activate:
                Start(UpdateSteps(sequence));
                break;
            case SenseVcom when clockOn && analogOn:
                // It would measure the glass's own VCOM; the register keeps the program's.
                Start([1.0 + senseDuration]);
                break;
            case LoadWaveform when clockOn:
                LoadFromOtp(false);
                Start([StepSeconds]);
                break;
            case CalculateCrc:
                Start([StepSeconds]);
                break;
        }
    }

    /// <summary>Takes a parameter of the command, or a byte for the RAM.</summary>
    private void Take(byte value, int index)
    {
        switch (command)
        {
            case DriverOutput when 0 == index: lastLine = lastLine & 0x100 | value; break;
            case DriverOutput when 1 == index: lastLine = lastLine & 0xFF | (value & 1) << 8; break;
            case DriverOutput when 2 == index: driverOption = (byte)(value & 7); break;
            case SourceVoltage when sourceVolts.Length > index: sourceVolts[index] = value; break;
            case SoftStart when softStart.Length > index: softStart[index] = value; break;
            case GateStart when 0 == index: gateStart = gateStart & 0x100 | value; break;
            case GateStart when 1 == index: gateStart = gateStart & 0xFF | (value & 1) << 8; break;
            case DeepSleep when 0 == index:
                if (0 != (value & 1))
                {
                    asleep = true;
                    losesRam = 0 != (value & 2);
                    clockOn = analogOn = false;
                    Changed?.Invoke();
                }
                break;
            case EntryMode when 0 == index: entryMode = (byte)(value & 7); break;
            case HighVoltageDetection when 0 == index:
            {
                const double CoolDown = 0.010;
                double wait = CoolDown * ((value >> 4 & 7) + 1);
                highVoltageMissing = !clockOn || !analogOn;
                // It ends at the first check that finds the voltages ready.
                Start([Math.Max(StepSeconds, highVoltageMissing ? wait * (value & 7) : 0 == (value & 7) ? 0 : wait)]);
                break;
            }
            case SupplyDetection when 0 == index && clockOn && analogOn:
                supplyLow = (value & 7) switch { 3 => 2.2, 4 => 2.3, 5 => 2.4, 6 => 2.5, 7 => 2.6, _ => 0 } > SupplyVolts;
                Start([StepSeconds]);
                break;
            case SensorControl when 0 == index: sensor = value; break;
            case WriteTemperature when 0 == index: temperature = temperature & 0x00F | value << 4; break;
            case WriteTemperature when 1 == index: temperature = temperature & 0xFF0 | value >> 4; break;
            case WriteSensor when 2 == index && clockOn: Start([StepSeconds]); break;
            case UpdateControl when updateControl.Length > index: updateControl[index] = value; break;
            case UpdateSequence when 0 == index: sequence = value; break;
            case WriteBlackWhite: WriteRam(blackWhite, value); break;
            case WriteRed: WriteRam(1 - blackWhite, value); break;
            case SenseDuration when 0 == index: senseDuration = (byte)(value & 0x0F); break;
            case WriteVcom when 0 == index: vcom = value; break;
            case WriteLut when lut.Length > index: lut[index] = value; break;
            case WriteDisplayOption when displayOption.Length > index: displayOption[index] = value; break;
            case WriteUserId when userId.Length > index: userId[index] = value; break;
            case BorderControl when 0 == index: border = value; break;
            case ReadRamOption when 0 == index: readsRed = 0 != (value & 1); break;
            case ColumnWindow when 0 == index: firstColumn = value & 0x3F; break;
            case ColumnWindow when 1 == index: lastColumn = value & 0x3F; break;
            case RowWindow when 0 == index: firstRow = firstRow & 0x100 | value; break;
            case RowWindow when 1 == index: firstRow = firstRow & 0xFF | (value & 1) << 8; break;
            case RowWindow when 2 == index: lastRow = lastRow & 0x100 | value; break;
            case RowWindow when 3 == index: lastRow = lastRow & 0xFF | (value & 1) << 8; break;
            case RedPattern when 0 == index: WritePattern(1 - blackWhite, value); break;
            case BlackWhitePattern when 0 == index: WritePattern(blackWhite, value); break;
            case ColumnCounter when 0 == index: column = value & 0x3F; break;
            case RowCounter when 0 == index: row = row & 0x100 | value; break;
            case RowCounter when 1 == index: row = row & 0xFF | (value & 1) << 8; break;
        }
    }

    /// <summary>The byte at <paramref name="index"/> of a read command's answer, or null for a command that writes.</summary>
    private byte? Answer(int index) => command switch
    {
        ReadTemperature => (byte)(0 == index % 2 ? temperature >> 4 : temperature << 4),
        ReadRam => 0 == index || RamColumns <= column || Height <= row ? (byte)0 : ram[readsRed ? 1 - blackWhite : blackWhite][row * RamColumns + column],
        ReadDisplayOption => index switch
        {
            0 => displayOption[0],
            1 => vcom,
            _ => displayOption.Length >= index ? displayOption[index - 1] : (byte)0,
        },
        ReadUserId => userId.Length > index ? userId[index] : (byte)0,
        ReadStatus => (byte)((highVoltageMissing ? 0x20 : 0) | (supplyLow ? 0x10 : 0) | (null != operation ? 0x04 : 0) | 0x01),
        ReadCrc => (byte)0,
        _ => null,
    };

    private void WriteRam(int memory, byte value)
    {
        if (RamColumns > column && Height > row)
        {
            ram[memory][row * RamColumns + column] = value;
        }
        Advance();
    }

    /// <summary>Moves the address counters on: along X (or Y, with AM set) to the end of the window, then to its start on the next line.
    /// Outside the window they go on to the end of their range.</summary>
    private void Advance()
    {
        bool rowsFirst = 0 != (entryMode & 4);
        if (rowsFirst ? NextRow() : NextColumn())
        {
            _ = rowsFirst ? NextColumn() : NextRow();
        }
    }

    private bool NextColumn()
    {
        bool ended = lastColumn == column;
        column = ended ? firstColumn : column + (0 != (entryMode & 1) ? 1 : -1) & 0x3F;
        return ended;
    }

    private bool NextRow()
    {
        bool ended = lastRow == row;
        row = ended ? firstRow : row + (0 != (entryMode & 2) ? 1 : -1) & 0x1FF;
        return ended;
    }

    /// <summary>Fills a whole RAM with a checkerboard of steps (commands 0x46 and 0x47).</summary>
    private void WritePattern(int memory, byte setting)
    {
        int stepHeight = Math.Min(Height, 8 << (setting >> 4 & 7)), stepBytes = Math.Min(RamColumns, 1 << (setting & 7));
        for (int y = 0; Height > y; ++y)
        {
            for (int x = 0; RamColumns > x; ++x)
            {
                bool one = 0 != (setting & 0x80) ^ 0 != (y / stepHeight + x / stepBytes) % 2;
                ram[memory][y * RamColumns + x] = (byte)(one ? 0xFF : 0);
            }
        }
        Start([StepSeconds]);
    }

    /// <summary>The steps of the update sequence, as their times.</summary>
    private IEnumerable<double> UpdateSteps(byte steps)
    {
        bool modeTwo = 0 != (steps & ModeTwo);
        clockOn |= 0 != (steps & StartClock);
        if (!clockOn)
        {
            yield break;
        }
        if (0 != (steps & StartAnalog) && !analogOn)
        {
            double phases = 0;
            for (int phase = 0; 3 > phase; ++phase)
            {
                phases += 0.010 * ((softStart[3] >> (2 * phase) & 3) + 1);
            }
            yield return phases + AnalogStartSeconds;
            analogOn = true;
        }
        if (0 != (steps & LoadTemperature))
        {
            yield return StepSeconds;
            // No other sensor is on the panel, so with that one selected the register keeps its value.
            if (InternalSensor == sensor)
            {
                temperature = (int)Math.Round(Celsius * 16) & 0xFFF;
            }
        }
        if (0 != (steps & LoadLut))
        {
            yield return StepSeconds;
            LoadFromOtp(modeTwo);
        }
        if (0 != (steps & Display))
        {
            foreach (double seconds in WaveformSteps())
            {
                yield return seconds;
            }
            if (modeTwo && 0 != (displayOption[PingPongByte] & PingPong))
            {
                blackWhite = 1 - blackWhite;
            }
        }
        if (0 != (steps & StopAnalog) && analogOn)
        {
            analogOn = false;
            yield return AnalogStopSeconds;
        }
        clockOn &= 0 == (steps & StopClock);
    }

    /// <summary>Puts one of the OTP memory's waveforms in the registers.</summary>
    private void LoadFromOtp(bool modeTwo)
    {
        const int Grays = 85 << 4, Fast = 95 << 4, FastEnd = 105 << 4;
        byte[] setting = modeTwo ? Ssd1680Waveform.PartialUpdate : temperature switch
        {
            > Grays and <= Fast => Ssd1680Waveform.FourGrays,
            > Fast and <= FastEnd => Ssd1680Waveform.FastUpdate,
            _ => Ssd1680Waveform.FullUpdate,
        };
        setting.AsSpan(0, Ssd1680Waveform.LutBytes).CopyTo(lut);
        setting.AsSpan(155, sourceVolts.Length).CopyTo(sourceVolts);
        vcom = setting[158];
        if (modeTwo)
        {
            displayOption[PingPongByte] |= PingPong;
        }
    }

    /// <summary>Plays the waveform in the registers on the glass.</summary>
    private IEnumerable<double> WaveformSteps()
    {
        ReadPixelKinds();
        double[] levels = [0, Ssd1680Waveform.HighVolts(sourceVolts[0]), Ssd1680Waveform.LowVolts(sourceVolts[2]),
            Ssd1680Waveform.HighVolts(sourceVolts[1])];
        foreach (var phase in Ssd1680Waveform.Phases([.. lut]))
        {
            // The DC part of VCOM only makes up for what the gates couple into the pixels.
            double common = levels[phase.Levels[Ssd1680Waveform.VcomTable]];
            var volts = new double[NotScanned + 1];
            for (int kind = 0; NotScanned > kind; ++kind)
            {
                volts[kind] = levels[phase.Levels[kind]] - common;
            }
            double borderVolts = BorderVolts(phase, levels, common);
            if (!analogOn || (volts.All(level => 0 == level) && 0 == borderVolts))
            {
                yield return phase.Frames * phase.FrameSeconds;
                continue;
            }
            for (int frame = 0; phase.Frames > frame; ++frame)
            {
                yield return phase.FrameSeconds;
                Glass.Drive(kinds, volts, borderVolts, phase.FrameSeconds);
            }
        }
    }

    /// <summary>The voltage across the border (command 0x3C): a pixel table's, a fixed one, or none.</summary>
    private double BorderVolts(Ssd1680Waveform.Phase phase, double[] levels, double common)
    {
        const int RedLevel = 3;
        switch (border >> 6)
        {
            case 0:
                int level = phase.Levels[border & 3];
                return RedLevel == level && 0 == (border & 4) ? 0 : levels[level] - common;
            case 1:
                return levels[border >> 4 & 3] - common;
            default:
                return 0;
        }
    }

    /// <summary>Finds each pixel's table from its bits in the two RAMs, as the gates are scanned.</summary>
    private void ReadPixelKinds()
    {
        Array.Fill(kinds, NotScanned);
        int firstBit = 0 != (updateControl[1] & SourceShift) ? 0 : FirstSource;
        for (int line = 0; lastLine >= line; ++line)
        {
            int gate = Gate(line), ramRow = gateStart + line;
            if (0 > gate || Height <= gate || Height <= ramRow)
            {
                continue;
            }
            for (int x = 0; Width > x; ++x)
            {
                int place = ramRow * RamColumns + (x + firstBit) / 8, bit = 7 - (x + firstBit) % 8;
                int white = Option(ram[blackWhite][place] >> bit & 1, updateControl[0]);
                int red = Option(ram[1 - blackWhite][place] >> bit & 1, updateControl[0] >> 4);
                kinds[gate * Width + x] = (byte)(red << 1 | white);
            }
        }
    }

    /// <summary>A RAM's bit as command 0x21 has it read: as it is, as 0, or inverted.</summary>
    private static int Option(int bit, int option) => (option & 0x0F) switch
    {
        4 => 0,
        8 => 1 - bit,
        _ => bit,
    };

    /// <summary>The gate that is scanned in place <paramref name="line"/> (command 0x01; the data sheet's section 8.1 shows the orders for
    /// 296 gates, and fewer are taken to follow them).</summary>
    private int Gate(int line)
    {
        bool secondFirst = 0 != (driverOption & 4), apart = 0 != (driverOption & 2), backward = 0 != (driverOption & 1);
        int half = lastLine / 2 + 1;
        int gate = apart ? 2 * (line % half) + (half <= line ^ secondFirst ? 1 : 0) : secondFirst ? line ^ 1 : line;
        return gateStart + (backward ? lastLine - gate : gate);
    }
}
