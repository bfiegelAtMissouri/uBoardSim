// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layouts from ESP-IDF v4.4.7 components/soc/esp32/include/soc rtc_io_reg.h and rtc_cntl_reg.h; ESP32 Technical
// Reference Manual sections 6.5, 6.7, and 6.11.

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The pads' RTC side. A pad with an RTC GPIO takes its pull resistors from its RTC_IO register whatever IO_MUX says, which
/// is why ESP-IDF's gpio_pullup_en and gpio_pulldown_en write that register. Its MUX_SEL gives the pad to the RTC domain:
/// RTC_GPIO_OUT and RTC_GPIO_ENABLE then drive it (open drain with RTC_GPIO_PINn's PAD_DRIVER), RTC_GPIO_IN reads it, and the
/// GPIO matrix neither drives nor reads it. A pad on hold keeps the output and the pulls it had when the hold began, through
/// resets and deep sleep. While the digital domain is off, only the RTC side and held pads drive.
/// </summary>
public sealed partial class ClassicGpio
{
    /// <summary>One RTC GPIO: its pad's register (from the RTC block's start) and bits, and its HOLD_FORCE bit. The input-only
    /// pads have no pull resistors (<paramref name="PullUp"/> and <paramref name="PullDown"/> 0).</summary>
    readonly record struct RtcPad(int Pin, uint Register, uint MuxSelect, uint InputEnable, uint Hold, uint PullUp, uint PullDown,
        int HoldForce);

    static RtcPad TouchPad(int pin, int channel) =>
        new(pin, 0x494 + 4 * (uint)channel, 1u << 19, 1u << 13, 1u << 31, 1u << 27, 1u << 28, 8 + channel);

    // In the order of the RTC GPIO numbers (TRM Table 6.11-1): the SENSE and ADC pads, the DACs' pads, the 32 kHz crystal's,
    // and the touch pads'.
    static readonly RtcPad[] RtcPads =
    [
        new(36, 0x47C, 1u << 27, 1u << 19, 1u << 31, 0, 0, 4), new(37, 0x47C, 1u << 26, 1u << 14, 1u << 30, 0, 0, 5),
        new(38, 0x47C, 1u << 25, 1u << 9, 1u << 29, 0, 0, 6), new(39, 0x47C, 1u << 24, 1u << 4, 1u << 28, 0, 0, 7),
        new(34, 0x480, 1u << 29, 1u << 23, 1u << 31, 0, 0, 0), new(35, 0x480, 1u << 28, 1u << 18, 1u << 30, 0, 0, 1),
        new(25, 0x484, 1u << 17, 1u << 11, 1u << 29, 1u << 27, 1u << 28, 2),
        new(26, 0x488, 1u << 17, 1u << 11, 1u << 29, 1u << 27, 1u << 28, 3),
        new(33, 0x48C, 1u << 18, 1u << 11, 1u << 29, 1u << 27, 1u << 28, 17),
        new(32, 0x48C, 1u << 17, 1u << 5, 1u << 24, 1u << 22, 1u << 23, 16),
        TouchPad(4, 0), TouchPad(0, 1), TouchPad(2, 2), TouchPad(15, 3), TouchPad(13, 4), TouchPad(12, 5), TouchPad(14, 6),
        TouchPad(27, 7),
    ];

    /// <summary>Each pin's RTC GPIO number, or -1.</summary>
    static readonly int[] RtcNumbers = Enumerable.Range(0, Pins).Select(pin => Array.FindIndex(RtcPads, pad => pin == pad.Pin)).ToArray();

    /// <summary>Each digital pad's bit in RTCIO_DIG_PAD_HOLD_REG (TRM Table 6.13-1), or -1.</summary>
    static readonly int[] DigitalHoldBits = Enumerable.Range(0, Pins).Select(pin => pin switch
    {
        3 => 0, 1 => 1, >= 6 and <= 11 => pin - 4, 5 => 8, >= 16 and <= 23 => pin - 7, _ => -1,
    }).ToArray();

    const uint RtcOut = 0x400, RtcEnable = 0x40C, RtcPinConfig = 0x428, DigitalHold = 0x474, DigitalIsolation = 0x88, HoldForce = 0xC8;
    const uint ForceHoldAll = 1u << 15;
    const int RtcDataShift = 14;

    /// <summary>Reads the RTC block (RTC_CNTL, with RTC_IO at 0x400), where the RTC side of the pads is set.</summary>
    public Func<uint, uint> ReadRtc { get; set; } = _ => 0;

    /// <summary>Whether the digital domain is off, as in deep sleep.</summary>
    public Func<bool> DigitalDomainOff { get; set; } = () => false;

    /// <summary>What a pad on hold keeps: its drive (null when released) and its pulls.</summary>
    readonly record struct PadState(bool? Drive, bool PullUp, bool PullDown);

    readonly PadState?[] heldPads = new PadState?[Pins];

    // From the RTC_IO registers, at the last RtcWritten: the pads that belong to the RTC domain (MUX_SEL), and the pulls.
    ulong rtcMuxed, rtcPullUps, rtcPullDowns;

    bool OnRtcMux(int pin) => 0 != (rtcMuxed & (1ul << pin));

    void ReadRtcPads()
    {
        rtcMuxed = rtcPullUps = rtcPullDowns = 0;
        foreach (var pad in RtcPads)
        {
            uint register = ReadRtc(pad.Register);
            ulong bit = 1ul << pad.Pin;
            if (0 != (register & pad.MuxSelect)) rtcMuxed |= bit;
            if (0 != (register & pad.PullUp)) rtcPullUps |= bit;
            if (0 != (register & pad.PullDown)) rtcPullDowns |= bit;
        }
    }

    bool? RtcDriven(int pin)
    {
        int number = RtcNumbers[pin];
        uint bit = 1u << (RtcDataShift + number);
        if (34 <= pin || 0 == (ReadRtc(RtcEnable) & bit)) return null;
        bool level = 0 != (ReadRtc(RtcOut) & bit);
        return level && 0 != (ReadRtc(RtcPinConfig + 4 * (uint)number) & (1u << 2)) ? null : level;
    }

    /// <summary>The pad's own pull resistors.</summary>
    (bool Up, bool Down) Pulls(int pin)
    {
        if (0 <= RtcNumbers[pin]) return (0 != (rtcPullUps & (1ul << pin)), 0 != (rtcPullDowns & (1ul << pin)));
        uint mux = Mux(pin);
        return (0 != (mux & (1u << 8)), 0 != (mux & (1u << 7)));
    }

    bool OnHold(int pin)
    {
        if (0 != (ReadRtc(DigitalIsolation) & ForceHoldAll)) return true;
        int number = RtcNumbers[pin];
        if (0 > number) return 0 <= DigitalHoldBits[pin] && 0 != (ReadRtc(DigitalHold) & (1u << DigitalHoldBits[pin]));
        var pad = RtcPads[number];
        return 0 != (ReadRtc(pad.Register) & pad.Hold) || 0 != (ReadRtc(HoldForce) & (1u << pad.HoldForce));
    }

    /// <summary>RTC_GPIO_IN: the levels of the RTC domain's pads whose input is on.</summary>
    public uint RtcInput()
    {
        uint input = 0;
        for (int number = 0; RtcPads.Length > number; ++number)
        {
            var pad = RtcPads[number];
            if (OnRtcMux(pad.Pin) && 0 != (ReadRtc(pad.Register) & pad.InputEnable) && Level(pad.Pin)) input |= 1u << (RtcDataShift + number);
        }
        return input;
    }

    /// <summary>To be called when the RTC side of the pads changed, or the digital domain went off. The pads newly on hold keep what
    /// they drive, and the others follow their registers.</summary>
    public void RtcWritten()
    {
        ReadRtcPads();
        for (int pin = 0; Pins > pin; ++pin)
        {
            if (!OnHold(pin)) heldPads[pin] = null;
            else if (null == heldPads[pin])
            {
                var (up, down) = Pulls(pin);
                heldPads[pin] = new(Driven(pin), up, down);
            }
        }
        NoteChanges();
    }
}
