// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The ESP32-S3's LCD and camera controller (LCD_CAM; ESP-IDF soc/esp32s3/include/soc/lcd_cam_reg.h), which moves its data
/// through the GDMA channels bound to it (trigger 5; see <see cref="Esp32S3Bus"/>). The LCD's half and the camera's work as a
/// Feather's did (tools/measurements/s3_lcd_cam). This part has the registers, the clocks, and the signals.
/// </summary>
public sealed partial class LcdCam : EspDevice
{
    const uint LcdClock = 0x00, CamControl = 0x04, CamControl1 = 0x08, CamRgbYuv = 0x0C, LcdRgbYuv = 0x10, LcdUser = 0x14, LcdMisc = 0x18;
    const uint LcdControl = 0x1C, LcdControl1 = 0x20, LcdControl2 = 0x24, LcdCommand = 0x28, LcdDelays = 0x30, LcdDataDelays = 0x38;
    const uint IntEna = 0x64, IntRaw = 0x68, IntSt = 0x6C, IntClr = 0x70, Date = 0xFC;
    const double ApbHz = 80_000_000;

    /// <summary>The interrupts' bits.</summary>
    public const uint LcdVsync = 1, LcdTransDone = 2, CamVsync = 4, CamLine = 8;

    readonly RegRam registers = new();
    uint interruptRaw;

    // In APB ticks.
    double now;

    public override ClockDomain? Clock => ClockDomain.Apb;

    protected override void Clear()
    {
        registers.ModuleReset();
        interruptRaw = 0;
        ClearLcd();
        StopCamera();
    }

    public override ulong InterruptSources => 0 != (interruptRaw & registers.Read(IntEna)) ? 1ul : 0ul;

    bool Has(uint register, int bit) => 0 != (registers.Read(register) & (1u << bit));

    int Field(uint register, int shift, int bits) => (int)(registers.Read(register) >> shift & ((1u << bits) - 1));

    /// <summary>The rate of a half's clock: its source (1 the 40 MHz crystal, 2 240 MHz, 3 160 MHz) over DIV_NUM + DIV_B / DIV_A.</summary>
    double ModuleClock(uint register)
    {
        double source = Field(register, 29, 2) switch { 1 => 40_000_000, 2 => 240_000_000, 3 => 160_000_000, _ => 0 };
        int whole = Field(register, 9, 8), b = Field(register, 17, 6), a = Field(register, 23, 6);
        return source / ((0 == whole ? 256 : whole) + (0 == a ? 0 : (double)b / a));
    }

    /// <summary>Pixel clocks a second: LCD_CLK over LCD_CLKCNT_N + 1, unless LCD_CLK_EQU_SYSCLK.</summary>
    public double PixelClock => ModuleClock(LcdClock) / ClocksPerPixel * (Has(LcdClock, 31) ? 1 : 0);

    int ClocksPerPixel => Has(LcdClock, 6) ? 1 : Field(LcdClock, 0, 6) + 1;

    public override uint Read(uint offset) => offset switch
    {
        IntRaw => interruptRaw,
        IntSt => interruptRaw & registers.Read(IntEna),
        Date => 0x0200_3020,
        LcdUser => registers.Read(LcdUser) & ~(1u << 27) | (running && !stopping ? 1u << 27 : 0),
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case IntClr:
                interruptRaw &= ~value;
                break;
            case IntRaw or IntSt or Date:
                break;
            case LcdUser:
                registers.Write(offset, value & ~(1u << 20 | 1u << 27 | 1u << 28));   // LCD_UPDATE completes at once
                if (0 != (value & 1u << 28)) ClearLcd();
                if (0 == (value & 1u << 27)) StopLcd();
                else if (!running || stopping) StartLcd();
                break;
            case LcdMisc:
                registers.Write(offset, value & ~(1u << 27));
                if (0 != (value & 1u << 27)) ClearFifo();
                break;
            case LcdRgbYuv:
                registers.Write(offset, value & 0xFFF0_0000);
                break;
            case CamControl:
                registers.Write(offset, value & ~(1u << 4));
                break;
            case CamControl1:
                bool started = Has(CamControl1, 29);
                registers.Write(offset, value & 0x3FFF_FFFF);
                if (0 != (value & 3u << 30) || 0 == (value & 1u << 29)) StopCamera();
                if (0 != (value & 1u << 29) && (!started || 0 != (value & 1u << 30))) StartCamera();
                break;
            default:
                registers.Write(offset, value);
                break;
        }
        if (!running) RestLines(now);
        return WriteEffect.None;
    }

    // The output signals, counted from LCD_CS.
    const uint FirstSignal = 132, CameraClockInput = 149, CameraEnableInput = 150, CameraLineInput = 151, CameraFrameInput = 152;
    const int ChipSelect = 0, FirstData = 1, CameraClock = 17, DataEnable = 18, LineSync = 19, FrameSync = 20, DataOrCommand = 21, WriteClock = 22;
    const int Signals = 23;

    readonly bool[] levels = StartLevels(), planned = StartLevels();

    // The edges still to come, by their times: a clock's second half, and what the delay modes put off.
    readonly PriorityQueue<(int Signal, bool Level), (double At, long Order)> edges = new();
    long order;
    uint watched;
    double cameraEdgeAt;
    Gpio? pins;

    static bool[] StartLevels()
    {
        var start = new bool[Signals];
        start[ChipSelect] = true;
        return start;
    }

    /// <summary>Puts the controller's signals on the GPIO matrix.</summary>
    internal void Connect(Gpio gpio)
    {
        pins = gpio;
        gpio.InputRouting = signal =>
        {
            if (CameraEnableInput <= signal && CameraFrameInput >= signal) TakeRestingClocks();
        };
        for (int n = 0; Signals > n; ++n)
        {
            int signal = n;
            // LCD_CS and LCD_DC are enabled while the controller's clock is off, and then leave the pad's output to GPIO_ENABLE.
            if (signal is ChipSelect or DataOrCommand)
                gpio.ConnectSignal(FirstSignal + (uint)n, () => levels[signal], () => !Has(LcdClock, 31), true);
            else gpio.ConnectSignal(FirstSignal + (uint)n, () => levels[signal]);
        }
        gpio.ListenOn(Enumerable.Range((int)FirstSignal + FirstData, 20));
    }

    void Look() => watched = pins?.WatchedFrom(FirstSignal, Signals) ?? 0;

    /// <summary>Changes a signal at a time in APB ticks, now or later.</summary>
    void Change(int signal, bool level, double at)
    {
        if (level == planned[signal]) return;
        planned[signal] = level;
        if (at <= now && 0 == (watched & 1u << signal)) levels[signal] = level;
        else edges.Enqueue((signal, level), (at, order++));
    }

    /// <summary>Forgets the changes still to come.</summary>
    void DropEdges()
    {
        edges.Clear();
        levels.CopyTo(planned, 0);
    }

    /// <summary>Carries out the changes up to a time.</summary>
    void MakeEdges(double until)
    {
        while (edges.TryPeek(out var edge, out var when) && when.At <= until)
        {
            edges.Dequeue();
            if (edge.Level == levels[edge.Signal]) continue;
            levels[edge.Signal] = edge.Level;
            pins?.Report(FirstSignal + (uint)edge.Signal, Math.Max(0, now - when.At) / ApbHz);
        }
    }

    public override void Tick(ulong ticks)
    {
        double from = now;
        now += ticks;
        if (running || 0 < edges.Count) Look();
        MoveLcd();
        MakeEdges(now);
        MoveCameraClock(from);
    }

    /// <summary>CAM_CLK's frequency; 0 while it stands.</summary>
    public double CameraClockHertz => 0 == Field(CamControl, 29, 2) ? 0 : ModuleClock(CamControl);

    /// <summary>The GPIO matrix's output signal of CAM_CLK.</summary>
    public const uint CameraClockSignal = FirstSignal + CameraClock;

    /// <summary>CAM_CLK, the master clock for a camera, while something follows it.</summary>
    void MoveCameraClock(double from)
    {
        if (0 == Field(CamControl, 29, 2)) return;
        if (true != pins?.Watched(FirstSignal + CameraClock))
        {
            cameraEdgeAt = now;
            return;
        }
        double half = ApbHz / ModuleClock(CamControl) / 2;
        for (cameraEdgeAt = Math.Max(cameraEdgeAt, from); cameraEdgeAt <= now; cameraEdgeAt += half)
        {
            levels[CameraClock] = !levels[CameraClock];
            pins.Report(FirstSignal + CameraClock, (now - cameraEdgeAt) / ApbHz);
        }
    }
}
