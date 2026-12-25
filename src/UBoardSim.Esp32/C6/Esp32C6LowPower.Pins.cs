// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.C6;

/// <summary>
/// LP_IO: GPIO0 to 7 as the pins of the low-power system. A pin that LP_AON_GPIO_MUX gives to it takes its pulls, input enable, and
/// output from here and not from IO_MUX and the GPIO matrix; its level sets LP_IO_STATUS by LP_IO_PINn's INT_TYPE, which interrupts the
/// LP core and, with WAKEUP_ENABLE, wakes it.
/// </summary>
public sealed partial class Esp32C6LowPower
{
    const uint LowPowerPins = 0x1028;
    const uint LowPowerOutput = 0x2000, LowPowerEnable = 0x200C, LowPowerStatus = 0x2018, LowPowerInput = 0x2024, LowPowerPin0 = 0x2028,
        LowPowerPad0 = 0x2048, LowPowerStatusInterrupt = 0x2068;
    const int LowPowerPinCount = 8;
    const uint LowPowerPinMask = 0xFF;

    // WAKEUP_EN's bit of the LP IO's interrupt.
    const uint WakeLpCoreByPin = 1u << 2;

    /// <summary>Gives the pads what LP_IO sets: the pins that are its own, and of these the ones it enables, drives high, pulls up, pulls
    /// down, and makes open drain.</summary>
    public Action<ulong, ulong, ulong, ulong, ulong, ulong> LowPowerPadsChanged { get; set; } = (_, _, _, _, _, _) => { };

    /// <summary>The pins whose register, the first of which is at <paramref name="first"/>, has <paramref name="bit"/> set.</summary>
    uint PinsWith(uint first, int bit)
    {
        uint pins = 0;
        for (int pin = 0; LowPowerPinCount > pin; ++pin) pins |= (Get(first + 4 * (uint)pin) >> bit & 1) << pin;
        return pins;
    }

    void ChangePads()
    {
        uint own = Get(LowPowerPins) & LowPowerPinMask;
        LowPowerPadsChanged(own, own & Get(LowPowerEnable), own & Get(LowPowerOutput), own & PinsWith(LowPowerPad0, 8), own & PinsWith(LowPowerPad0, 7),
            own & PinsWith(LowPowerPin0, 2));
        for (int pin = 0; LowPowerPinCount > pin; ++pin) LookAtPin(pin, null);
    }

    /// <summary>What LP_IO_IN reads: the levels of its own pins with FUN_IE set.</summary>
    uint LowPowerLevels
    {
        get
        {
            uint levels = 0, read = Get(LowPowerPins) & PinsWith(LowPowerPad0, 9);
            for (int pin = 0; LowPowerPinCount > pin; ++pin)
                if (0 != (read >> pin & 1) && PinLevel(pin)) levels |= 1u << pin;
            return levels;
        }
    }

    bool PinLpInterrupt => 0 != Get(LowPowerStatus);

    /// <summary>Sets a pin's status by its interrupt type.</summary>
    /// <param name="edge">The level the pin went to, or null if it only stands at its level.</param>
    void LookAtPin(int pin, bool? edge)
    {
        if (LowPowerPinCount <= pin) return;
        uint settings = Get(LowPowerPin0 + 4 * (uint)pin), type = settings >> 7 & 7;
        if (0 == type || 0 == (Get(LowPowerPins) & PinsWith(LowPowerPad0, 9) & 1u << pin)) return;
        bool rings = type switch
        {
            1 => true == edge,
            2 => false == edge,
            3 => null != edge,
            4 => !PinLevel(pin),
            5 => PinLevel(pin),
            _ => false,
        };
        if (!rings) return;
        Set(LowPowerStatus, Get(LowPowerStatus) | 1u << pin);
        if (0 != (settings & 1u << 10) && 0 != (Get(LpCpuPower1) & WakeLpCoreByPin)) LpCoreWakeRequested = true;
    }

    /// <summary>A write to LP_IO; the offset is from the block's start.</summary>
    void WriteLowPowerPins(uint offset, uint value)
    {
        uint register = offset & ~3u;
        switch (register)
        {
            case LowPowerOutput or LowPowerEnable or LowPowerStatus: Set(register, value & LowPowerPinMask); break;
            case LowPowerOutput + 4 or LowPowerEnable + 4 or LowPowerStatus + 4: Set(register - 4, Get(register - 4) | value & LowPowerPinMask); break;
            case LowPowerOutput + 8 or LowPowerEnable + 8 or LowPowerStatus + 8: Set(register - 8, Get(register - 8) & ~value); break;
            case LowPowerInput: break;
            case LowPowerStatusInterrupt: Set(LowPowerStatus, Get(LowPowerStatus) & ~value); break;
            // EDGE_WAKEUP_CLR reads 0.
            case >= LowPowerPin0 and < LowPowerPad0: Set(register, value & ~(1u << 3)); break;
            default: Set(register, value); break;
        }
        ChangePads();
    }
}
