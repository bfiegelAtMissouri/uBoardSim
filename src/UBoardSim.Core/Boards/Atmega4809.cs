// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "Peripherals and Architecture", "I/O Multiplexing and
// Considerations", and "Memories".

using UBoardSim.Avr;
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

    /// <summary>The registers of PORTMUX, in the order of their addresses.</summary>
    private const int EventRoute = 0, CclRoute = 1, UsartRoute = 2, TwiSpiRoute = 3, TcaRoute = 4, TcbRoute = 5, RouteCount = 6;

    private static readonly XtMemoryMap Map = new()
    {
        SramStart = 0x2800, SramBytes = SramBytes,
        EepromStart = 0x1400, EepromBytes = EepromBytes, EepromPageBytes = 64,
        MappedFlashStart = 0x4000, FlashBytes = FlashBytes, FlashPageBytes = 128,
        UserRowBytes = UserRowBytes,
    };

    public const string Name = "ATmega4809";

    /// <summary>Assembles <paramref name="source"/> for this chip, with the names #include &lt;avr/io.h&gt; gives.</summary>
    public static AssemblyResult Assemble(string source, Func<string, byte[]?>? readFile = null) =>
        AvrAssembler.Assemble(source, FlashBytes, XtSystem.Instructions, Name, AvrChipConfig.NamesOf(Name), readFile);

    /// <param name="fuses">The fuses; null for the factory's.</param>
    /// <param name="eeprom">The EEPROM's contents; null for an erased one.</param>
    public Atmega4809(XtFuses? fuses = null, IEepromBackend? eeprom = null)
        : this(fuses ?? new XtFuses(), eeprom ?? new EepromMemoryBackend(EepromBytes), new EepromMemoryBackend(UserRowBytes))
    {
    }

    private Atmega4809(XtFuses fuses, IEepromBackend eeprom, IEepromBackend userRow)
        : base(Map, fuses, eeprom, monitorVector: 2)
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
        var routes = Enumerable.Range(0, RouteCount).Select(index => space.Add(0x5E0 + index)).ToArray();
        Vref = new XtVref(System, 0xA0);
        Rtc = new XtRtc(System, 0x140, 3, Sleep);
        Tca0 = new XtTca(System, 0xA00, ClockDomain.Tca0, 7,
            [.. Enumerable.Range(0, XtTca.Outputs).Select(output => new XtSignal(
                [.. Ports.Select(port => 'E' == port.Letter && 3 < output ? null : port.Pins[output])], routes[TcaRoute], 0, 7))]);
        XtTcb TimerB(int number, ClockDomain domain, int vector, string pin, string alternate) => new(System, 0xA80 + 0x10 * number, domain,
            vector, Tca0, new XtSignal([Pin(pin), Pin(alternate)], routes[TcbRoute], number, 1));
        Tcbs =
        [
            TimerB(0, ClockDomain.Tcb0, 12, "PA2", "PF4"), TimerB(1, ClockDomain.Tcb1, 13, "PA3", "PF5"),
            TimerB(2, ClockDomain.Tcb2, 25, "PC0", "PB4"), TimerB(3, ClockDomain.Tcb3, 36, "PB5", "PC1"),
        ];
        Usarts =
        [
            Usart(0, ClockDomain.Usart, 17, "PA0 PA1 PA2 PA3", "PA4 PA5 PA6 PA7"),
            Usart(1, ClockDomain.Usart1, 26, "PC0 PC1 PC2 PC3", "PC4 PC5 PC6 PC7"),
            Usart(2, ClockDomain.Usart2, 31, "PF0 PF1 PF2 PF3", "PF4 PF5 PF6 -"),
            Usart(3, ClockDomain.Usart3, 37, "PB0 PB1 PB2 PB3", "PB4 PB5 - -"),
        ];
        var spiPins = Signals(routes[TwiSpiRoute], 0, "PA4 PA5 PA6 PA7", "PC0 PC1 PC2 PC3", "PE0 PE1 PE2 PE3");
        Spi0 = new XtSpi(System, 0x8C0, ClockDomain.Spi, 16, new XtSpiPins(spiPins[0], spiPins[1], spiPins[2], spiPins[3]));
        var twiPins = Signals(routes[TwiSpiRoute], 4, "PA2 PA3 PC2 PC3", "PA2 PA3 PF2 PF3", "PC2 PC3 PF2 PF3");
        Twi0 = new XtTwi(System, 0x8A0, ClockDomain.Twi, 14, new XtTwiPins(twiPins[0], twiPins[1], twiPins[2], twiPins[3]));
        Ac0 = new XtComparator(System, 0x680, ClockDomain.Ac0, 21, [Pin("PD2"), Pin("PD4"), Pin("PD6"), Pin("PD1")],
            [Pin("PD3"), Pin("PD5"), Pin("PD7")], new XtSignal([Pin("PA7")]), Vref, () => SupplyVolts);
        SupplyChanged += Ac0.Compare;
        Adc0 = new XtAdc(System, 0x600, ClockDomain.Adc, 22,
            [.. Ports[3].Pins, .. Ports[4].Pins.Take(4), .. Ports[5].Pins.Skip(2).Take(4)], Pin("PD7"), Vref, Ac0, () => SupplyVolts);
        Ccl = new XtCcl(System, 0x1C0, ClockDomain.Ccl, 5,
            [.. new[] { "PA3 PA6", "PC3 PC6", "PD3 PD6", "PF3 PF6" }.Select((pins, table) =>
                new XtSignal([.. pins.Split(' ').Select(Pin)], routes[CclRoute], table, 1))],
            LogicInput, Sleep);
        FollowLogicInputs();
        Events = new XtEvents(System, 0x180, 8, 24, Generator);
        ConnectEventUsers(routes[EventRoute]);
        Clock.Requested = source => Rtc.Uses(source) || XtClockSource.OscUlp32K == source && (Watchdog.Enabled || BrownOut.Samples);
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

    public XtVref Vref { get; }

    public XtRtc Rtc { get; }

    public XtTca Tca0 { get; }

    /// <summary>TCB0 to TCB3.</summary>
    public IReadOnlyList<XtTcb> Tcbs { get; }

    /// <summary>USART0 to USART3.</summary>
    public IReadOnlyList<XtUsart> Usarts { get; }

    public XtSpi Spi0 { get; }

    public XtTwi Twi0 { get; }

    public XtComparator Ac0 { get; }

    public XtAdc Adc0 { get; }

    public XtCcl Ccl { get; }

    public XtEvents Events { get; }

    protected override byte FactoryCalibration => OscillatorCalibration;

    /// <summary>The pin with a data sheet name, such as PA3.</summary>
    public XtPin Pin(string name) => Ports[name[1] - 'A'].Pins[name[2] - '0'];

    /// <summary>Makes the signals of a peripheral that follow a two-bit field of PORTMUX, whose values select one of
    /// <paramref name="sets"/> of pins, or none.</summary>
    private XtSignal[] Signals(AvrRegister route, int shift, params string[] sets)
    {
        var pins = sets.Select(set => set.Split(' ').Select(name => "-" == name ? null : Pin(name)).ToArray()).ToArray();
        return [.. pins[0].Select((_, signal) => new XtSignal([.. pins.Select(set => set[signal])], route, shift, 3))];
    }

    private XtUsart Usart(int number, ClockDomain domain, int firstVector, string pins, string alternate)
    {
        var signals = Signals(System.Space.Find(0x5E0 + UsartRoute)!, 2 * number, pins, alternate);
        return new XtUsart(System, 0x800 + 0x20 * number, domain, firstVector,
            new XtUsartPins(signals[0], signals[1], signals[2], signals[3]), Sleep);
    }

    /// <summary>The first pins of the CCL's inputs: LUT0 has PA0 to PA2, and the others PORTC's, PORTD's, and PORTF's.</summary>
    private XtPort LogicPort(int table) => Ports[table switch { 0 => 0, 1 => 2, 2 => 3, _ => 5 }];

    /// <summary>What a value of INSELn from IO on gives an input of a look-up table.</summary>
    private bool LogicInput(int table, int input, int source) => source switch
    {
        0x05 => LogicPort(table).Pins[input].Input,
        0x06 => Ac0.OutputSignal.Level,
        0x08 => Usarts[input].TransmitLevel,
        0x09 => 2 == input ? Spi0.ClockLevel : Spi0.HostDataLevel,
        0x0A => Tca0.Output(input),
        0x0C => Tcbs[input].Output,
        _ => false,
    };

    private void FollowLogicInputs()
    {
        for (int table = 0; 4 > table; ++table)
        {
            foreach (var pin in LogicPort(table).Pins.Take(3))
            {
                pin.InputChanged += Ccl.Update;
            }
        }
        Ac0.OutputSignal.Changed += _ => Ccl.Update();
        Tca0.OutputChanged += Ccl.Update;
        Spi0.LevelsChanged += Ccl.Update;
        for (int input = 0; 3 > input; ++input)
        {
            Usarts[input].TransmitLevelChanged += Ccl.Update;
            Tcbs[input].OutputChanged += Ccl.Update;
        }
    }

    /// <summary>The event generator that a value of a CHANNELn register selects.</summary>
    private XtEventSignal? Generator(int channel, byte code) => code switch
    {
        0x06 => Rtc.OverflowSignal,
        0x07 => Rtc.CompareSignal,
        >= 0x08 and <= 0x0B => Rtc.PrescalerSignals[(0 == (channel & 1) ? 8192 : 512) >> code - 0x08],
        >= 0x10 and <= 0x13 => Ccl.OutputSignals[code - 0x10],
        0x20 => Ac0.OutputSignal,
        0x24 => Adc0.ReadySignal,
        // Two channels share a pair of ports: A and B, C and D, or E and F.
        >= 0x40 and <= 0x4F => 6 > channel ? Ports[(channel & ~1) + (code >> 3 & 1)].Signals[code & 7] : null,
        >= 0x60 and <= 0x63 => Usarts[code - 0x60].ClockSignal,
        0x68 => Spi0.ClockSignal,
        0x80 => Tca0.OverflowSignal,
        0x81 => Tca0.HighUnderflowSignal,
        >= 0x84 and <= 0x86 => Tca0.CompareSignals[code - 0x84],
        0xA0 or 0xA2 or 0xA4 or 0xA6 => Tcbs[code - 0xA0 >> 1].CaptureSignal,
        _ => null,
    };

    /// <summary>Connects the event system's users, in the order of the USERn registers.</summary>
    private void ConnectEventUsers(AvrRegister route)
    {
        for (int user = 0; 8 > user; ++user)
        {
            var (table, input) = (user >> 1, user & 1);
            Events.UseDirectly(user, level => Ccl.TakeEvent(table, input, level));
        }
        Events.UseDirectly(8, Adc0.TakeEvent);
        for (int port = 0; Ports.Count > port; ++port)
        {
            // EVOUTx is on the port's pin 2, or for three of the ports on pin 7.
            var pins = Ports[port].Pins;
            var output = new XtSignal([pins[2], 0 == port || 2 == port || 3 == port ? pins[7] : null], route, port, 1);
            var select = System.Space.Find(0x1A0 + 9 + port)!;
            bool carried = false;
            void Show()
            {
                if (0 == select.Value)
                {
                    output.Release();
                }
                else
                {
                    output.Drive(new XtPinDrive(carried));
                }
            }
            Events.UseDirectly(9 + port, level => { carried = level; Show(); });
            select.Changed += Show;
        }
        for (int number = 0; Usarts.Count > number; ++number)
        {
            Events.Use(15 + number, Usarts[number].TakeEvent);
        }
        Events.Use(19, Tca0.TakeEvent);
        for (int number = 0; Tcbs.Count > number; ++number)
        {
            Events.Use(20 + number, Tcbs[number].TakeEvent);
            Events.UseDirectly(20 + number, Tcbs[number].TakeDirectEvent);
        }
    }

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
