// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/gpio.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The GPIO matrix of the ESP32-S3's 49 pins: the output, enable, and input words, each pin's configuration and
/// interrupt type, the function selection tables, and the strapping register (SPI boot: 0x0F). A pin's input level is
/// the level a host drives on it, else its own output if it is enabled, else its pulls (a floating pin, or one with
/// both pulls, reads high).
/// </summary>
public sealed class Gpio : IEspDevice
{
    public const int Pins = 49;
    const ulong PinMask = (1ul << Pins) - 1;
    const uint InputSelect = 0x80;

    readonly RegRam ram = new();
    public ulong Output, Enable, Input = PinMask, Status;
    public readonly uint[] PinConfig = new uint[Pins];
    public readonly uint[] FunctionInSelect = Enumerable.Repeat(0x3Cu, 256).ToArray();
    public readonly uint[] FunctionOutSelect = Enumerable.Repeat(0x100u, Pins).ToArray();
    public uint Strap = 0x0F;
    ulong pullUp, pullDown, externalMask, externalLevels;
    // The pins whose interrupt is enabled (PinConfig bit 13).
    ulong interruptPins;

    /// <summary>Called with (pin, level) for each pin whose input level changes, for the peripherals that count or
    /// sample edges.</summary>
    public Action<int, bool>? InputChanged;

    /// <summary>The level of an input signal of the GPIO matrix (GPIO_FUNCn_IN_SEL_CFG: the pin in bits 0 to 5,
    /// inverted by bit 6, through the matrix when bit 7 is set; 0x38 is constant high and 0x3C constant low), and the
    /// pin it comes from (-1 for a constant); null if the signal does not come through the matrix.</summary>
    public (int Pin, bool Level)? Signal(int index)
    {
        if (0 > index || FunctionInSelect.Length <= index) return null;
        uint select = FunctionInSelect[index];
        if (0 == (select & 0x80)) return null;
        int pin = (int)(select & 0x3F);
        bool invert = 0 != (select & 0x40);
        if (Pins > pin) return (pin, Level(pin) != invert);
        return (-1, (0x38 == pin) != invert);
    }

    /// <summary>Called with (pin, level) for each pin whose driven output changes.</summary>
    public Action<int, bool>? OutputChanged;

    /// <summary>Drives a pin from outside; returns whether its level changed.</summary>
    public bool SetInput(int pin, bool level)
    {
        if (Pins <= pin) return false;
        ulong bit = 1ul << pin;
        externalMask |= bit;
        if (level) externalLevels |= bit; else externalLevels &= ~bit;
        return Resolve(bit);
    }

    /// <summary>Stops driving a pin from outside; returns whether its level changed.</summary>
    public bool ReleaseInput(int pin)
    {
        if (Pins <= pin) return false;
        externalMask &= ~(1ul << pin);
        return Resolve(1ul << pin);
    }

    /// <summary>An IO_MUX pad register write: its pull-up (bit 8) and pull-down (bit 7).</summary>
    public void SetPad(int pin, uint value)
    {
        if (Pins <= pin) return;
        ulong bit = 1ul << pin;
        pullUp = 0 != (value & (1u << 8)) ? pullUp | bit : pullUp & ~bit;
        pullDown = 0 != (value & (1u << 7)) ? pullDown | bit : pullDown & ~bit;
        Resolve(bit);
    }

    public bool Level(int pin) => Pins > pin && 0 != (Input & (1ul << pin));

    bool Resolve(ulong mask)
    {
        mask &= PinMask;
        ulong passive = pullUp | ~pullDown;
        ulong driven = (Output & Enable) | (passive & ~Enable);
        ulong levels = (externalLevels & externalMask) | (driven & ~externalMask);
        ulong changed = (Input ^ levels) & mask;
        Input = (Input & ~mask) | (levels & mask);
        bool any = 0 != changed;
        while (0 != changed)
        {
            int pin = BitOperations.TrailingZeroCount(changed);
            bool level = 0 != (Input & (1ul << pin));
            uint type = (PinConfig[pin] >> 7) & 7;
            if ((level && 1 == type) || (!level && 2 == type) || 3 == type) Status |= 1ul << pin;
            InputChanged?.Invoke(pin, level);
            changed &= changed - 1;
        }
        return any;
    }

    ulong StatusNow
    {
        get
        {
            ulong status = Status;
            for (int p = 0; Pins > p; ++p)
            {
                uint type = (PinConfig[p] >> 7) & 7;
                if ((4 == type && !Level(p)) || (5 == type && Level(p))) status |= 1ul << p;
            }
            return status;
        }
    }

    public ulong InterruptSources
    {
        get
        {
            if (0 == interruptPins) return 0;
            for (ulong pins = interruptPins; 0 != pins; pins &= pins - 1)
            {
                int p = BitOperations.TrailingZeroCount(pins);
                uint config = PinConfig[p];
                uint type = (config >> 7) & 7;
                if (0 != (Status & (1ul << p)) || (4 == type && !Level(p)) || (5 == type && Level(p))) return 1;
            }
            return 0;
        }
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x4: return (uint)Output;
            case 0x10: return (uint)(Output >> 32);
            case 0x20: return (uint)Enable;
            case 0x2C: return (uint)(Enable >> 32);
            case 0x38: return Strap;
            case 0x3C: return (uint)Input;
            case 0x40: return (uint)(Input >> 32);
            case 0x44: case 0x5C: return (uint)StatusNow;
            case 0x50: case 0x68: return (uint)(StatusNow >> 32);
            case 0x6FC: return 0x0200_6130;
        }
        if (0x74 <= offset && 0x134 >= offset) return PinConfig[(offset - 0x74) / 4];
        if (0x154 <= offset && 0x550 >= offset) return FunctionInSelect[(offset - 0x154) / 4];
        if (0x554 <= offset && 0x614 >= offset) return FunctionOutSelect[(offset - 0x554) / 4];
        return ram.Read(offset);
    }

    public WriteEffect Write(uint offset, uint value)
    {
        ulong oldOutput = Output, oldEnable = Enable;
        ulong v = value;
        bool outputs = true;
        switch (offset)
        {
            case 0x4: Output = (Output & ~0xFFFF_FFFFul) | v; break;
            case 0x8: Output |= v; break;
            case 0xC: Output &= ~v; break;
            case 0x10: Output = (Output & 0xFFFF_FFFF) | ((v & (PinMask >> 32)) << 32); break;
            case 0x14: Output |= v << 32; break;
            case 0x18: Output &= ~(v << 32); break;
            case 0x20: Enable = (Enable & ~0xFFFF_FFFFul) | v; break;
            case 0x24: Enable |= v; break;
            case 0x28: Enable &= ~v; break;
            case 0x2C: Enable = (Enable & 0xFFFF_FFFF) | ((v & (PinMask >> 32)) << 32); break;
            case 0x30: Enable |= v << 32; break;
            case 0x34: Enable &= ~(v << 32); break;
            default:
                outputs = false;
                if (0x44 == offset) Status = (Status & ~0xFFFF_FFFFul) | v;
                else if (0x48 == offset) Status |= v;
                else if (0x4C == offset) Status &= ~v;
                else if (0x50 == offset) Status = (Status & 0xFFFF_FFFF) | (v << 32);
                else if (0x54 == offset) Status |= v << 32;
                else if (0x58 == offset) Status &= ~(v << 32);
                else if (0x74 <= offset && 0x134 >= offset)
                {
                    int pin = (int)((offset - 0x74) / 4);
                    PinConfig[pin] = value;
                    // INT_ENA (bits 13 to 17) routes the pin's interrupt to a CPU; bit 13 is the one modeled.
                    if (0 != ((value >> 13) & 1)) interruptPins |= 1ul << pin;
                    else interruptPins &= ~(1ul << pin);
                }
                else if (0x154 <= offset && 0x550 >= offset) FunctionInSelect[(offset - 0x154) / 4] = value;
                else if (0x554 <= offset && 0x614 >= offset) FunctionOutSelect[(offset - 0x554) / 4] = value;
                else ram.Set(offset, value);
                break;
        }
        if (outputs)
        {
            ulong visible = Output & Enable, oldVisible = oldOutput & oldEnable;
            for (ulong diff = (visible ^ oldVisible) & PinMask; 0 != diff; diff &= diff - 1)
            {
                int pin = BitOperations.TrailingZeroCount(diff);
                OutputChanged?.Invoke(pin, 0 != (visible & (1ul << pin)));
            }
            Resolve((oldOutput ^ Output) | (oldEnable ^ Enable));
        }
        return WriteEffect.None;
    }
}
