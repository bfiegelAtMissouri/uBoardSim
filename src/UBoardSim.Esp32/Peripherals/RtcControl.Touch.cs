// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 39 (On-Chip Sensors); fields from ESP-IDF soc/esp32s3/register/soc
// (rtc_cntl_reg.h, sens_reg.h) and hal/touch_sensor_ll.h; times and filters as a Feather ESP32-S3 TFT showed them
// (tools/measurements/s3_touch).

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The touch sensor. While RTC_CNTL_TOUCH_CTRL2 TOUCH_SLP_TIMER_EN is set, it measures the pads in TOUCH_SCAN_PAD_MAP one after
/// another, each TOUCH_SLEEP_CYCLES of the slow clock and a fixed time after the one before; with TOUCH_START_FORCE, a rise of
/// TOUCH_START_EN measures the next of them at once. A measurement takes TOUCH_XPD_WAIT cycles of the fast RC oscillator and its
/// reading in cycles of 17.7 MHz; the reading goes with the charge cycles (TOUCH_MEAS_NUM).
/// <para>
/// A reading is smoothed by TOUCH_SMOOTH_LVL. A pad is active once its smoothed reading has exceeded its benchmark by more than its
/// SENS_SAR_TOUCH_THRESn and the hysteresis in TOUCH_DEBOUNCE + 1 measurements in a row, and inactive again by the same rule. The
/// benchmark follows the reading by TOUCH_FILTER_MODE while the two are within a share of the threshold of each other. Above that it
/// stays; below, it takes the smoothed reading once that has lasted (config1, 15 measurements). Until a pad's first measurement after
/// SENS_TOUCH_CHANNEL_CLR, its benchmark and smoothed reading are all ones, and until its first of all its reading is too.
/// </para>
/// <para>
/// A measurement raises TOUCH_DONE, and TOUCH_ACTIVE or TOUCH_INACTIVE when the pad's state changed; the last of a scan raises
/// TOUCH_SCAN_DONE; all in RTC_CNTL_INT_RAW and in SENS_SAR_COCPU_INT_RAW. SENS_SAR_TOUCH_STATUS0 TOUCH_SCAN_CURR has the pad. With
/// touch wakeup enabled (RTC_TOUCH_TRIG_EN), a sleeping chip wakes when the sleep pad (RTC_CNTL_TOUCH_SLP_THRES TOUCH_SLP_PAD)
/// exceeds its benchmark by more than TOUCH_SLP_TH, or when a pad is active while the RTC peripheral power domain stays on in sleep
/// (RTC_CNTL_PWC PD_EN clear), as Espressif describes it.
/// </para>
/// </summary>
public sealed partial class RtcControl
{
    const int TouchPads = 15;
    const uint TouchNothing = 0x3F_FFFF, TouchDefaultCharges = 500;
    const double TouchClockHz = 17_700_000, TouchSetupSeconds = 116e-6;

    // RTC_CNTL_INT_RAW bits.
    const uint IntTouchScanDone = 1u << 4, IntTouchDone = 1u << 6, IntTouchActive = 1u << 7, IntTouchInactive = 1u << 8;
    const uint IntTouchAll = IntTouchScanDone | IntTouchDone | IntTouchActive | IntTouchInactive;

    /// <summary>What is known of a pad: its last reading, the filtered values, and how many measurements in a row were past the
    /// threshold, past the sleep threshold, and far below the benchmark.</summary>
    struct TouchPad
    {
        public uint Raw;
        public double Benchmark, Smooth;
        public bool Measured, Active;
        public int Past, SleepPast, Below;
    }

    readonly TouchPad[] touchPads = [.. Enumerable.Repeat(new TouchPad { Raw = TouchNothing }, TouchPads)];
    uint touchCurrent;
    int touchMeasuring;     // the pad being measured, or 0
    int touchNext = 1;      // the first pad that the next measurement can be of
    double touchLeft;       // the slow clock's cycles until its measurement ends
    bool touchOnce;
    bool touchMeasured;     // SENS_TOUCH_MEAS_DONE

    /// <summary>A touch pad's reading for 500 charge cycles (pads 1 to 14 are GPIO1 to GPIO14): larger the more capacitance a
    /// finger adds. A measurement of a pad that reads 0 never ends, as with a load that keeps the pad from being charged.</summary>
    public Func<int, uint> TouchReading { get; set; } = _ => TouchUntouched;

    /// <summary>The reading of an untouched pad, about what a Feather's pads with nothing wired to them read.</summary>
    public const uint TouchUntouched = 16_000;

    /// <summary>Whether a finger is on the touch pad of a GPIO, which raises its reading by <see cref="TouchIncrease"/>.</summary>
    public Func<int, bool> IsTouched { get; set; } = _ => false;

    /// <summary>How much a finger raises a pad's reading here; what it does on a board was not measured.</summary>
    public const uint TouchIncrease = 5000;

    /// <summary>RTC_CNTL_TOUCH_SLP_THRES TOUCH_SLP_PAD (bits 27 to 31): the sleep pad, 1 to 14, or another value for
    /// none.</summary>
    int SleepPad => (int)(Ram.Read(0x114) >> 27) is >= 1 and < TouchPads and int pad ? pad : 0;

    /// <summary>RTC_CNTL_TOUCH_CTRL2 TOUCH_SLP_TIMER_EN.</summary>
    bool TouchTimerOn => 0 != (Ram.Read(0x10C) & (1u << 13));

    bool TouchRuns => TouchTimerOn || touchOnce;

    bool TouchWakes => Sleeping && 0 != ((Ram.Read(0x3C) >> 15) & WakeTouch);

    /// <summary>A measurement's results are wanted at once: a touch interrupt is enabled, or a sleeping chip may wake by touch.
    /// </summary>
    bool TouchWatched => TouchRuns && (0 != (Ram.Read(0x40) & IntTouchAll) || 0 != (Ram.Read(0x8EC) & CocpuTouchAll) || TouchWakes);

    /// <summary>The slow clock's cycles until the measurement under way ends.</summary>
    ulong TouchDeadline => !double.IsFinite(touchLeft) ? 1ul << 62 : 0 == touchMeasuring ? 1 : (ulong)Math.Max(1, Math.Ceiling(touchLeft));

    /// <summary>TOUCH_SCAN_PAD_MAP (bits 10 to 24 of RTC_CNTL_TOUCH_SCAN_CTRL), and the sleep pad while the chip sleeps.</summary>
    uint TouchMap => ((Ram.Read(0x110) >> 10) & 0x7FFE) | (TouchWakes && 0 != SleepPad ? 1u << SleepPad : 0);

    uint TouchActive
    {
        get
        {
            uint active = 0;
            for (int pad = 1; TouchPads > pad; ++pad)
                if (touchPads[pad].Active) active |= 1u << pad;
            return active;
        }
    }

    uint TouchCount(int pad) => (uint)Math.Min(TouchNothing, (ulong)(TouchReading(pad) is var untouched && 0 != untouched && IsTouched(pad) ? untouched + TouchIncrease : untouched) * (Ram.Read(0x108) >> 16 is var charges and > 0 ? charges : TouchDefaultCharges) / TouchDefaultCharges);

    /// <summary>The value SENS_SAR_TOUCH_STATUSn has by TOUCH_DATA_SEL (SENS_SAR_TOUCH_CONF bits 16 and 17).</summary>
    uint TouchData(int pad)
    {
        ref readonly TouchPad of = ref touchPads[pad];
        uint selected = (Ram.Read(0x85C) >> 16) & 3;
        return 2 > selected ? of.Raw : !of.Measured ? TouchNothing : (uint)Math.Round(2 == selected ? of.Benchmark : of.Smooth);
    }

    /// <summary>SENS_TOUCH_CHANNEL_CLR: the pads' benchmarks begin anew at the next measurement.</summary>
    void ClearTouch(uint pads)
    {
        for (int pad = 1; TouchPads > pad; ++pad)
            if (0 != (pads & 1u << pad)) touchPads[pad] = new() { Raw = touchPads[pad].Raw };
    }

    /// <summary>TOUCH_START_EN rose: with TOUCH_START_FORCE (bit 16) one measurement starts.</summary>
    void StartTouch()
    {
        if (TouchTimerOn || 0 == (Ram.Read(0x10C) & 1u << 16)) return;
        touchOnce = true;
        touchMeasuring = 0;
        touchMeasured = false;
    }

    /// <summary>The timer stopped: the next measurement is of the first pad.</summary>
    void StopTouch() => (touchMeasuring, touchNext) = (0, 1);

    void BeginMeasurement()
    {
        uint later = TouchMap & ~((1u << touchNext) - 1);
        if (0 == later) later = TouchMap;
        touchMeasuring = 0 != later ? BitOperations.TrailingZeroCount(later) : TouchPads; // TouchPads stands for an empty map
        uint wait = Ram.Read(0x10C) >> 17 & 0xFF, count = TouchPads == touchMeasuring ? 0 : TouchCount(touchMeasuring);
        double seconds = wait / (double)RcFastHz + count / TouchClockHz;
        if (!touchOnce) seconds += TouchSetupSeconds;
        touchLeft = seconds * SlowClockHz + (touchOnce ? 0 : Ram.Read(0x108) & 0xFFFF);
        if (TouchPads != touchMeasuring && 0 == count) touchLeft = double.PositiveInfinity;
    }

    void RunTouch(ulong ticks)
    {
        // A long stretch leaves the filters settled, however many scans it has.
        const double Longest = 1 << 20;
        double left = Math.Min(ticks, Longest);
        while (TouchRuns)
        {
            if (0 == touchMeasuring) BeginMeasurement();
            if (touchLeft > left)
            {
                touchLeft -= left;
                return;
            }
            left -= touchLeft;
            int pad = touchMeasuring;
            bool last = TouchPads == pad || 0 == (TouchMap & ~((2u << pad) - 1));
            touchNext = last ? 1 : pad + 1;
            touchOnce = false;
            touchMeasuring = 0;
            EndMeasurement(pad, last);
        }
        touchMeasuring = 0;
    }

    void EndMeasurement(int pad, bool last)
    {
        uint interrupts = last ? IntTouchDone | IntTouchScanDone : IntTouchDone, cocpu = last ? CocpuTouchDone | CocpuTouchScanDone : CocpuTouchDone;
        touchMeasured = true;
        if (TouchPads > pad)
        {
            touchCurrent = (uint)pad;
            ref TouchPad of = ref touchPads[pad];
            bool before = of.Active;
            Filter(ref of, TouchCount(pad), Ram.Read(0x864 + 4 * (uint)(pad - 1)) & TouchNothing);
            if (before != of.Active)
            {
                interrupts |= of.Active ? IntTouchActive : IntTouchInactive;
                cocpu |= of.Active ? CocpuTouchActive : CocpuTouchInactive;
            }
        }
        Ram.Set(0x44, Ram.Read(0x44) | interrupts);
        cocpuInterruptRaw |= cocpu;
        if (!TouchWakes || TouchPads == pad) return;
        // RTC_CNTL_PWC PD_EN (bit 20) powers the RTC peripherals down in sleep: then only the sleep pad wakes.
        if ((pad == SleepPad && touchPads[pad].SleepPast > TouchDebounce) || (touchPads[pad].Active && 0 == (Ram.Read(0x88) & (1u << 20))))
            EndSleep(WakeTouch);
    }

    /// <summary>RTC_CNTL_TOUCH_FILTER_CTRL.</summary>
    uint TouchFilter => Ram.Read(0x11C);

    bool TouchFilters => 0 != (TouchFilter & 1u << 31);

    int TouchDebounce => TouchFilters ? (int)(TouchFilter >> 25 & 7) : 0;

    static double NoiseShare(uint field) => field switch { 0 => 1.0 / 2, 1 => 3.0 / 8, 2 => 1.0 / 4, _ => 1 };

    void Filter(ref TouchPad pad, uint raw, uint threshold)
    {
        pad.Raw = raw;
        if (!pad.Measured)
        {
            pad.Measured = true;
            pad.Benchmark = pad.Smooth = raw;
        }
        uint filter = TouchFilters ? TouchFilter : 0;
        uint smoothing = filter >> 9 & 3;
        pad.Smooth += (raw - pad.Smooth) / (1 << (int)smoothing);
        double above = pad.Smooth - pad.Benchmark;
        // The hysteresis is a share of the threshold: an eighth, 3/32, a sixteenth, or 1/32.
        double hysteresis = TouchFilters ? threshold * (4 - (filter >> 23 & 3)) / 32.0 : 0;
        pad.Past = (pad.Active ? above < threshold - hysteresis : above > threshold + hysteresis) ? pad.Past + 1 : 0;
        if (pad.Past > TouchDebounce)
        {
            pad.Active = !pad.Active;
            pad.Past = 0;
        }
        pad.SleepPast = above > (Ram.Read(0x114) & TouchNothing) ? pad.SleepPast + 1 : 0;
        if (!TouchFilters) return;
        const uint AlwaysAbove = 1u << 8, AlwaysBelow = 1u << 7;
        bool follows = 0 <= above ? 0 != (filter & AlwaysAbove) || above < threshold * NoiseShare(filter >> 21 & 3)
            : 0 != (filter & AlwaysBelow) || -above < threshold * NoiseShare(filter >> 19 & 3);
        if (!follows && 0 > above)
        {
            if ((filter >> 15 & 0xF) >= ++pad.Below) return;
            pad.Benchmark = pad.Smooth;
        }
        pad.Below = 0;
        if (!follows) return;
        uint mode = filter >> 28 & 7;
        double error = raw - pad.Benchmark, step = filter >> 11 & 0xF;
        pad.Benchmark += 7 == mode ? Math.Clamp(error, -step, step) : error / (4 << (int)mode);
    }
}
