// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual sections 22.5 (Camera-LCD Controller), 22.5.3 (ADC/DAC mode), and 31.4.5; the
// samples' rate and order from ESP-IDF v5.1's DAC and ADC drivers (dac_dma.c, adc_hal.c).

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// I2S0's ADC and DAC mode. With I2S_LCD_EN the frequency of WS is half of BCK's, and each period of WS moves one 16-bit value in
/// place of a frame of serial bits.
/// <para>
/// The transmitter, a master, gives each value's top 8 bits to a DAC: the right channel's to DAC1 (GPIO25), the left's to DAC2, and
/// in a one-channel mode the same to both. A two-channel word takes two periods, one for each DAC, in the order of
/// I2S_TX_RIGHT_FIRST. The receiver, a master, starts the ADCs' digital controller each period and takes its result. Two results make
/// a word in I2S_RX_FIFO_MOD's one-channel mode, the earlier in the high half with I2S_RX_MSB_RIGHT, as ESP-IDF's older ADC example
/// has them.
/// </para>
/// Not modeled: the LCD master and camera slave modes on the pads.
/// </summary>
public sealed partial class ClassicI2s
{
    const uint LcdEnable = 1u << 5, CameraEnable = 1u << 0;

    /// <summary>What the ADCs' digital controller gives at a start, or null while it does not feed I2S0.</summary>
    public Func<IEnumerable<ushort>?>? Scan { get; set; }

    /// <summary>The DACs' codes: DAC1's and DAC2's.</summary>
    public readonly byte[] DacCodes = new byte[2];

    /// <summary>Called with each code the transmitter gives a DAC (0 or 1), and how many seconds ago.</summary>
    public Action<int, byte, double>? DacChanged { get; set; }

    bool OnLcdBus => IsI2s0 && LcdEnable == (ram.Read(0xA8) & (LcdEnable | CameraEnable));

    // Whether the second value of a two-channel word is out.
    bool secondValueOut;

    bool OneChannel => 0 != (FifoMode & 1);

    (ulong Period, ulong Scale) TransmitTime() => OnLcdBus ? FrameTime(OneChannel ? 1 : 2, ram.Read(0xB0) & 0x3F) : FrameTime();

    /// <summary>The first value of the samples just taken goes out.</summary>
    void BeginValues(double age)
    {
        secondValueOut = false;
        if (OneChannel)
        {
            SetDac(0, right, age);
            SetDac(1, left, age);
        }
        else SetDac(RightFirst ? 0 : 1, RightFirst ? right : left, age);
    }

    void EndValues(ulong within, ulong after, ulong period, ulong scale)
    {
        if (secondValueOut || OneChannel || period > 2 * within) return;
        secondValueOut = true;
        SetDac(RightFirst ? 1 : 0, RightFirst ? left : right, (within + after - period / 2.0) / scale);
    }

    void SetDac(int channel, uint sample, double age)
    {
        DacCodes[channel] = (byte)(sample >> 24);
        DacChanged?.Invoke(channel, DacCodes[channel], age / apbHz());
    }

    (ulong Period, ulong Scale) ScanTime() => FrameTime(1, ram.Read(0xB0) >> 6 & 0x3F);

    /// <summary>The receiver on the ADCs: a start each period of WS.</summary>
    void TickScan(ulong ticks)
    {
        var (period, scale) = ScanTime();
        receiverTicks += ticks * scale;
        for (; period <= receiverTicks; receiverTicks -= period)
        {
            if (Scan?.Invoke() is not { } results) continue;
            foreach (ushort result in results)
            {
                if (0 != (ReceiverFifoMode & 1)) PairReceived(result);
                else KeepReceived((uint)result << 16);
            }
            StoreReceived();
        }
    }

    /// <summary>APB ticks until the ADCs' results fill the words that I2S_RXEOF_NUM asks for, or the next word without DMA.</summary>
    ulong ScanDeadline()
    {
        var (period, scale) = ScanTime();
        ulong words = inActive && ram.Read(0x24) > eofWords ? ram.Read(0x24) - eofWords : 1;
        ulong results = 0 != (ReceiverFifoMode & 1) ? 2 * words - (halfReceived is null ? 0ul : 1) : words;
        return (results * period - receiverTicks % period + scale - 1) / scale;
    }
}
