// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.C3;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The dedicated GPIO of an ESP32-C3 or ESP32-C6: the CPU's CSRs GPIO_OEN, GPIO_IN, and GPIO_OUT (0x803 to 0x805), whose eight bits are the
/// GPIO matrix's signals CPU_GPIO_IN0 to 7 and CPU_GPIO_OUT0 to 7, all from index 28 on.
/// </summary>
static class DedicatedGpio
{
    const uint Signal0 = 28;
    const int Signals = 8;

    /// <param name="delay">CPU cycles from a change of the outputs until GPIO_IN has it.</param>
    /// <param name="cycles">The CPU's cycles.</param>
    /// <param name="catchUp">Brings the peripherals' time up to the instruction that runs.</param>
    /// <param name="changed">Called after a pin may have changed.</param>
    public static void Connect(Gpio gpio, Esp32C3CoreCsrs csrs, int delay, Func<ulong> cycles, Action catchUp, Action changed)
    {
        for (int bit = 0; Signals > bit; ++bit)
        {
            uint mask = 1u << bit;
            gpio.ConnectSignal(Signal0 + (uint)bit, () => 0 != (csrs.GpioOutput & mask), () => 0 != (csrs.GpioEnables & mask));
        }
        // The levels after each change still on its way, the oldest first, and those before them.
        var underWay = new Queue<(ulong At, uint Levels)>();
        uint arrived = 0;
        uint Levels()
        {
            uint levels = 0;
            for (int bit = 0; Signals > bit; ++bit)
                if (gpio.MatrixSignal((int)Signal0 + bit)) levels |= 1u << bit;
            return levels;
        }
        void Arrive()
        {
            while (0 < underWay.Count && cycles() - underWay.Peek().At >= (ulong)delay) arrived = underWay.Dequeue().Levels;
        }
        csrs.GpioInput = () =>
        {
            catchUp();
            Arrive();
            return 0 < underWay.Count ? arrived : Levels();
        };
        csrs.GpioChanging = () =>
        {
            catchUp();
            Arrive();
            if (0 == underWay.Count) arrived = Levels();
        };
        csrs.GpioChanged = signals =>
        {
            for (int bit = 0; Signals > bit; ++bit)
                if (0 != (signals & 1u << bit) && gpio.Watched(Signal0 + (uint)bit)) gpio.Report(Signal0 + (uint)bit, 0);
            underWay.Enqueue((cycles(), Levels()));
            changed();
        };
    }
}
