// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A MAX17048 lithium battery fuel gauge (Analog Devices) on I2C at 0x36, as on the Adafruit Feather ESP32-S3 TFT. Its
/// registers are 16 bits, most significant byte first: VCELL reports <see cref="CellVoltage"/> (78.125 µV per bit), SOC
/// <see cref="StateOfCharge"/> (1/256 % per bit), and CRATE <see cref="ChargeRate"/> (0.208 %/h per bit); VERSION is
/// 0x0012, and MODE, HIBRT, CONFIG, VALRT, VRESET, and STATUS hold what is written, with their reset values. The
/// power-on reset command (0x5400 to CMD) restores them, and its last byte is not acknowledged. Alerts, sleep, and
/// hibernation do not change the readings.
/// </summary>
public sealed class Max17048 : II2cDevice
{
    const int Vcell = 0x02, Soc = 0x04, Version = 0x08, Crate = 0x16, Command = 0xFE;

    readonly byte[] registers = new byte[256];
    int pointer;
    bool expectPointer;

    public byte Address => 0x36;

    /// <summary>The battery's voltage in volts.</summary>
    public double CellVoltage { get; set; } = 3.9;

    /// <summary>The state of charge in percent.</summary>
    public double StateOfCharge { get; set; } = 80;

    /// <summary>The rate of charge in percent per hour; negative while discharging.</summary>
    public double ChargeRate { get; set; }

    public Max17048() => Reset();

    void Reset()
    {
        Array.Clear(registers);
        Set(Version, 0x0012);
        Set(0x0A, 0x8030);    // HIBRT
        Set(0x0C, 0x971C);    // CONFIG
        Set(0x14, 0x00FF);    // VALRT
        Set(0x18, 0x9600);    // VRESET and ID
        Set(0x1A, 0x0100);    // STATUS: RI, the reset indicator
    }

    void Set(int register, int value)
    {
        registers[register] = (byte)(value >> 8);
        registers[register + 1] = (byte)value;
    }

    public bool Connect(bool read)
    {
        if (!read) expectPointer = true;
        return true;
    }

    public bool Write(byte value)
    {
        if (expectPointer)
        {
            expectPointer = false;
            pointer = value;
            return true;
        }
        int register = pointer & ~1;
        bool readOnly = Vcell == register || Soc == register || Version == register || Crate == register;
        if (!readOnly) registers[pointer] = value;
        if (Command + 1 == pointer && 0x54 == registers[Command] && 0x00 == value)
        {
            // The chip resets while it takes the command's last byte, so it does not acknowledge that byte.
            Reset();
            return false;
        }
        pointer = (pointer + 1) & 0xFF;
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = Read16(pointer)[pointer & 1];
        pointer = (pointer + 1) & 0xFF;
        return value;
    }

    public void Stop()
    {
    }

    byte[] Read16(int at)
    {
        int register = at & ~1;
        int value = register switch
        {
            Vcell => (int)Math.Clamp(Math.Round(CellVoltage / 78.125e-6), 0, 0xFFFF),
            Soc => (int)Math.Clamp(Math.Round(StateOfCharge * 256), 0, 0xFFFF),
            Crate => (int)Math.Clamp(Math.Round(ChargeRate / 0.208), short.MinValue, short.MaxValue),
            Version => 0x0012,
            _ => registers[register] << 8 | registers[register + 1],
        };
        return [(byte)(value >> 8), (byte)value];
    }
}
