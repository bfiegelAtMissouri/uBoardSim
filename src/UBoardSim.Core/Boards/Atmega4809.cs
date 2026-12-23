// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "Peripherals and Architecture", "I/O Multiplexing and
// Considerations", and "Memories".

using UBoardSim.Core.Peripherals;
using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Core.Boards;

/// <summary>An ATmega4809 (megaAVR 0-series) in its 48-pin package.</summary>
public sealed class Atmega4809 : XtChip
{
    public const int FlashBytes = 0xC000, SramBytes = 0x1800, EepromBytes = 0x100, UserRowBytes = 0x40;

    /// <summary>The calibration of the oscillator and the temperature sensor in the signature row. Each chip has its own; these
    /// are the values of a sensor and an oscillator with no error.</summary>
    private const byte OscillatorCalibration = 0x40, TemperatureGain = 0x80, TemperatureOffset = 0x00;

    private static readonly XtMemoryMap Map = new()
    {
        SramStart = 0x2800, SramBytes = SramBytes,
        EepromStart = 0x1400, EepromBytes = EepromBytes, EepromPageBytes = 64,
        MappedFlashStart = 0x4000, FlashBytes = FlashBytes, FlashPageBytes = 128,
        UserRowBytes = UserRowBytes,
    };

    /// <param name="fuses">The fuses; null for the factory's.</param>
    /// <param name="eeprom">The EEPROM's contents; null for an erased one.</param>
    public Atmega4809(XtFuses? fuses = null, IEepromBackend? eeprom = null)
        : this(fuses ?? new XtFuses(), eeprom ?? new EepromMemoryBackend(EepromBytes), new EepromMemoryBackend(UserRowBytes))
    {
    }

    private Atmega4809(XtFuses fuses, IEepromBackend eeprom, IEepromBackend userRow)
        : base(Map, fuses, eeprom)
    {
        EepromBackend = eeprom;
        var space = System.Space;
        for (int address = 0x1C; 0x1F >= address; ++address)
        {
            space.Add(address); // GPIOR0 to GPIOR3
        }
        space.Add(0x0F01, 0, 0x00); // SYSCFG.REVID: revision A
        Nvm = new XtNvm(System, 0x1000, 30, SignatureRow(), eeprom, userRow);
        Ports =
        [
            new XtPort(System, 'A', 0x400, 0x00, 6), new XtPort(System, 'B', 0x420, 0x04, 34),
            new XtPort(System, 'C', 0x440, 0x08, 24), new XtPort(System, 'D', 0x460, 0x0C, 20),
            new XtPort(System, 'E', 0x480, 0x10, 35), new XtPort(System, 'F', 0x4A0, 0x14, 29),
        ];
        Sleep.Changed += () =>
        {
            if (null == Sleep.Mode)
            {
                Nvm.ForgetBuffer();
            }
        };
    }

    public IEepromBackend EepromBackend { get; }

    public XtNvm Nvm { get; }

    /// <summary>PORTA to PORTF.</summary>
    public IReadOnlyList<XtPort> Ports { get; }

    protected override byte FactoryCalibration => OscillatorCalibration;

    /// <summary>The pin with a data sheet name, such as PA3.</summary>
    public XtPin Pin(string name) => Ports[name[1] - 'A'].Pins[name[2] - '0'];

    protected override void LoadFuses()
    {
        base.LoadFuses();
        Nvm.Fuses = Fuses;
    }

    private static byte[] SignatureRow()
    {
        var row = new byte[0x26];
        Array.Fill(row, (byte)0xFF);
        ReadOnlySpan<byte> deviceId = [0x1E, 0x96, 0x51];
        deviceId.CopyTo(row);
        for (int index = 0; 10 > index; ++index)
        {
            row[3 + index] = (byte)index; // SERNUM0 to SERNUM9
        }
        row[0x18] = row[0x1A] = OscillatorCalibration; // OSCCAL16M0, OSCCAL20M0
        row[0x19] = row[0x1B] = 0; // OSCCAL16M1, OSCCAL20M1
        row[0x20] = TemperatureGain;
        row[0x21] = TemperatureOffset;
        row[0x22] = row[0x23] = row[0x24] = row[0x25] = 0; // OSC16ERR3V to OSC20ERR5V
        return row;
    }
}
