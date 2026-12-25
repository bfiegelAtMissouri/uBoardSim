// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// A UART's wakeup from light sleep by the rising edges of its RXD, whatever the UART's clock: UART_ACTIVE_THRESHOLD + 3 of them
/// (uart_set_wakeup_threshold's number). Two edges heard in one sleep still count in the next, unless one came while the chip was awake
/// between them, as a XIAO ESP32C3 and an ESP32-C6 showed (tools/measurements/c3_c6_sleep).
/// </summary>
/// <param name="gpio">The pins.</param>
/// <param name="uart">The UART.</param>
/// <param name="signal">RXD's input signal in the GPIO matrix.</param>
/// <param name="source">The wakeup source's bit.</param>
/// <param name="edges">The rising edges the UART waits for now, 0 for the falling edge of a start bit, or null if its wakeup is set to
/// something other than the line's edges.</param>
public sealed class UartWakeup(Gpio gpio, Uart uart, int signal, uint source, Func<uint?> edges)
{
    const int KeptEdges = 2;
    uint heard;
    bool asleep;

    /// <summary>The edges to wait for of the UARTs before the ESP32-C6: UART_SLEEP_CONF's ACTIVE_THRESHOLD.</summary>
    public static Func<uint?> ByThreshold(Uart uart) => () => (uart.Read(0x38) & 0x3FF) + 3;

    /// <summary>The chip falls asleep with this wakeup on, or wakes.</summary>
    public void SleepChanged(bool sleeps)
    {
        if (sleeps == asleep) return;
        asleep = sleeps;
        if (sleeps) gpio.ListenOn(signal);
        else
        {
            heard = Math.Min(heard, KeptEdges);
            if (0 == heard) gpio.StopListening(signal);
        }
    }

    /// <summary>A pin's level changed. Returns the wakeup's source bit if this wakes the chip, else 0.</summary>
    public uint PinChanged(int pin, bool level)
    {
        if (!asleep && 0 == heard || pin != gpio.InputPin(signal)) return 0;
        bool rises = level != gpio.InputInverted(signal), startBit = asleep && 0 == edges();
        if (rises == startBit) return 0;
        if (!asleep)
        {
            heard = 0;
            gpio.StopListening(signal);
            return 0;
        }
        if (!startBit)
        {
            ++heard;
            if (edges() is not uint needed || heard < needed) return 0;
        }
        uart.InterruptRaw |= Uart.Wakeup;
        return source;
    }
}
