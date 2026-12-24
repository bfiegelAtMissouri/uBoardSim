// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 6, and a Feather ESP32-S3 TFT (tools/measurements/s3_pad_logic).

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The sigma-delta modulator of the GPIO block (GPIO_SD, at 0xF00 of it): eight channels on the ESP32-S3 and four on the ESP32-C3 and
/// ESP32-C6 (whose GPIO_EXT has it), each clocked at the APB clock (the IO MUX's function clock on the ESP32-C6) over
/// GPIO_SDn_PRESCALE + 1 (bits 8 to 15 of its register) while GPIO_SIGMADELTA_MISC's FUNCTION_CLK_EN (bit 30) is set, and high
/// for (duty + 128) / 256 of its clocks with the signed byte of bits 0 to 7 its duty. The modulator is a second-order one with
/// that average; the chip's own gives another order of bits, and misses the average by up to 1 in 256.
/// </summary>
public sealed class SigmaDelta : EspDevice
{
    const uint Base = 0xF00, Misc = 0xF24, FunctionClockEnable = 1u << 30;
    const int MostChannels = 8;

    // The clocks of a channel nobody follows that are run at most, at the end of a stretch of time.
    const ulong UnwatchedClocks = 64;

    readonly uint firstSignal;
    readonly int channels;
    readonly RegRam ram = new();
    readonly uint[] phase = new uint[MostChannels];
    readonly int[] error = new int[MostChannels], errors = new int[MostChannels];
    readonly bool[] level = [.. Enumerable.Repeat(true, MostChannels)];
    Func<(uint Routed, uint Watched)> pins = () => (0, 0);
    Action<int, double> changed = (_, _) => { };

    /// <param name="firstSignal">The GPIO matrix's output signal of channel 0.</param>
    /// <param name="channels">How many channels the chip has.</param>
    /// <param name="resetValues">The registers that are not 0 after a reset.</param>
    public SigmaDelta(uint firstSignal, int channels, params (uint Offset, uint Value)[] resetValues)
    {
        this.firstSignal = firstSignal;
        this.channels = channels;
        foreach (var (offset, value) in resetValues) ram.Set(offset, value);
    }

    /// <summary>The APB clock now, in Hz.</summary>
    public Func<ulong> ApbHz { get; set; } = () => 80_000_000;

    /// <summary>A period of the clock before the prescalers, in APB ticks; 0 when it stands.</summary>
    public Func<uint> SourceTicks { get; set; } = () => 1;

    bool Runs => 0 != (ram.Read(Misc) & FunctionClockEnable) && 0 != SourceTicks();

    uint Prescaler(int channel) => (ram.Read(Base + 4 * (uint)channel) >> 8 & 0xFF) + 1;

    int Duty(int channel) => (sbyte)ram.Read(Base + 4 * (uint)channel);

    /// <summary>Puts the channels on the GPIO matrix.</summary>
    public void Connect(Gpio gpio)
    {
        for (int channel = 0; channels > channel; ++channel)
        {
            int own = channel;
            gpio.ConnectSignal(firstSignal + (uint)channel, () => level[own]);
        }
        int version = -1;
        (uint Routed, uint Watched) known = (0, 0);
        pins = () =>
        {
            if (version == gpio.WatchVersion) return known;
            uint routed = 0, count = (uint)channels;
            for (int pin = 0; gpio.Matrix.PinCount > pin; ++pin)
                if (gpio.CarriedSignal(pin) - firstSignal is uint channel && count > channel) routed |= 1u << (int)channel;
            known = (routed, gpio.WatchedFrom(firstSignal, channels));
            version = gpio.WatchVersion;
            return known;
        };
        changed = (channel, age) => gpio.Report(firstSignal + (uint)channel, age);
    }

    /// <summary>The modulator on a pin, if the matrix routes one of its channels there and its clock runs: the channel's clock and
    /// its density of high bits as 0 to 65535.</summary>
    public (double Hz, int Duty)? Output(Gpio gpio, int pin)
    {
        if (0 > pin || Gpio.Pins <= pin || 0 == (gpio.Enable & (1ul << pin)) || !Runs) return null;
        uint channel = gpio.CarriedSignal(pin) - firstSignal;
        if ((uint)channels <= channel) return null;
        return (ApbHz() / ((double)Prescaler((int)channel) * SourceTicks()), (int)Math.Round((Duty((int)channel) + 128) * 65535.0 / 256));
    }

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override uint Read(uint offset) => ram.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        ram.Set(offset, value);
        return WriteEffect.None;
    }

    public override void Tick(ulong ticks)
    {
        if (!Runs) return;
        var (routed, watched) = pins();
        for (uint mask = routed; 0 != mask; mask &= mask - 1)
        {
            int channel = BitOperations.TrailingZeroCount(mask);
            uint period = Prescaler(channel) * SourceTicks();
            ulong passed = phase[channel] + ticks, clocks = passed / period;
            phase[channel] = (uint)(passed % period);
            bool follow = 0 != (watched & 1u << channel);
            if (!follow) clocks = Math.Min(clocks, UnwatchedClocks);
            for (; 0 < clocks; --clocks)
            {
                if (!Next(channel) || !follow) continue;
                changed(channel, ((clocks - 1) * period + phase[channel]) / (double)ApbHz());
            }
        }
    }

    /// <summary>One clock of a channel. Returns whether its level changed.</summary>
    bool Next(int channel)
    {
        bool high = 0 <= errors[channel];
        int feedback = high ? 128 : -128;
        error[channel] = Math.Clamp(error[channel] + Duty(channel) - feedback, -512, 511);
        errors[channel] = Math.Clamp(errors[channel] + error[channel] - feedback, -512, 511);
        if (high == level[channel]) return false;
        level[channel] = high;
        return true;
    }
}
