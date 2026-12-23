// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual, chapter 22 (I2S Controller), sections 22.3 (the clock) and 22.4 (the transmitter);
// signals from ESP-IDF v4.4.7 components/soc/esp32/include/soc/gpio_sig_map.h.

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The transmitter's lines: BCK falls as each of a frame's periods begins, with WS and the data changing then, and rises in its
/// middle. The lines keep their levels while the transmitter is stopped.
/// </summary>
public sealed partial class ClassicI2s
{
    ClassicGpio? gpio;
    int clockSignal, selectSignal, dataSignal;
    Func<double> apbHz = () => 80_000_000;

    // The frame on the lines, and the half of a BCK period it is in: even while BCK is low.
    I2sFrame onLines;
    int half;

    bool ClockLevel => 0 != (half & 1);
    bool SelectLevel => onLines.WsAt(half >> 1);
    bool DataLevel => onLines.DataAt(half >> 1);

    /// <summary>Puts the lines on the GPIO matrix's signals.</summary>
    public void Connect(ClassicGpio gpio, int clockSignal, int selectSignal, int dataSignal, Func<double> apbHz)
    {
        (this.gpio, this.clockSignal, this.selectSignal, this.dataSignal, this.apbHz) = (gpio, clockSignal, selectSignal, dataSignal, apbHz);
        gpio.ConnectSignal(clockSignal, () => ClockLevel);
        gpio.ConnectSignal(selectSignal, () => SelectLevel);
        gpio.ConnectSignal(dataSignal, () => DataLevel);
    }

    bool Watched => null != gpio && (gpio.Watched(clockSignal) || gpio.Watched(selectSignal) || gpio.Watched(dataSignal));

    /// <summary>Moves the lines to a half period of a frame, <paramref name="age"/> APB ticks ago.</summary>
    void MoveLines(I2sFrame frame, int to, double age)
    {
        bool clock = ClockLevel, select = SelectLevel, data = DataLevel;
        (onLines, half) = (frame, to);
        if (null == gpio) return;
        double seconds = age / apbHz();
        if (clock != ClockLevel) gpio.Report(clockSignal, seconds);
        if (select != SelectLevel) gpio.Report(selectSignal, seconds);
        if (data != DataLevel) gpio.Report(dataSignal, seconds);
    }

    /// <summary>Moves the lines on within the frame, to <paramref name="upTo"/> of its <paramref name="period"/>.</summary>
    /// <param name="after">The time that has passed since, in the same units.</param>
    void MoveLinesTo(ulong upTo, ulong after, ulong period, ulong scale)
    {
        int halves = 2 * onLines.Length, to = (int)Math.Min((ulong)halves - 1, upTo * (ulong)halves / period);
        if (to <= half) return;
        if (!Watched)
        {
            half = to;
            return;
        }
        while (half < to) MoveLines(onLines, half + 1, (upTo + after - (double)(half + 1) * period / halves) / scale);
    }
}
