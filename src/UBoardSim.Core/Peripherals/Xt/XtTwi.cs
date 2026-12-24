// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "TWI - Two-Wire Interface".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The pins of a TWI: those of its host, which its client shares, and those of the client in the dual mode.</summary>
public sealed record XtTwiPins(XtSignal Sda, XtSignal Scl, XtSignal ClientSda, XtSignal ClientScl);

/// <summary>A line that the TWI's units only pull low, or let go.</summary>
internal sealed class XtTwiLine(XtSignal signal)
{
    private readonly List<object> users = [], pullers = [];

    public bool High => signal.Input;

    public event Action? Changed
    {
        add => signal.InputChanged += value;
        remove => signal.InputChanged -= value;
    }

    /// <summary>Gives the pin to a unit, or takes it back.</summary>
    public void Use(object unit, bool used)
    {
        users.Remove(unit);
        pullers.Remove(unit);
        if (used)
        {
            users.Add(unit);
        }
        Show();
    }

    public void Pull(object unit, bool low)
    {
        if (low == pullers.Contains(unit))
        {
            return;
        }
        if (low)
        {
            pullers.Add(unit);
        }
        else
        {
            pullers.Remove(unit);
        }
        Show();
    }

    private void Show()
    {
        if (0 == users.Count)
        {
            signal.Release();
        }
        else
        {
            signal.Drive(XtPinDrive.OpenDrain(0 == pullers.Count));
        }
    }
}

/// <summary>
/// The two-wire interface (TWIn), bit by bit on its lines: a host and a client that work independently, on the same pins or
/// in the dual mode on pins of their own.
/// </summary>
public sealed class XtTwi : XtPeripheral
{
    private const byte DualEnable = 0x01, LongSetup = 0x10;

    private readonly AvrRegister control, dualControl;
    private readonly XtTwiLine sda, scl, clientSda, clientScl;
    private readonly XtTwiHost host;
    private readonly XtTwiClient client;

    /// <param name="clientVector">The vector of TWIS, which TWIM's follows.</param>
    public XtTwi(XtSystem system, int address, ClockDomain domain, int clientVector, XtTwiPins pins)
        : base(system, address, domain)
    {
        (sda, scl) = (new XtTwiLine(pins.Sda), new XtTwiLine(pins.Scl));
        (clientSda, clientScl) = (new XtTwiLine(pins.ClientSda), new XtTwiLine(pins.ClientScl));
        control = Register(0x00, 0x1E);
        dualControl = Register(0x01, 0x0F);
        Register(0x02, 0x01);
        host = new XtTwiHost(Cpu, domain, sda, scl, Alarm, () => system.Clock.TimeNanos,
            Register(0x03, 0xDF), Register(0x04, 0x0F), Register(0x05), Register(0x06), Register(0x07), Register(0x08));
        client = new XtTwiClient(Cpu, () => control.Has(LongSetup) ? 8 : 4,
            Register(0x09, 0xE7), Register(0x0A, 0x07), Register(0x0B), Register(0x0C), Register(0x0D), Register(0x0E));
        client.Listen(sda, scl);
        dualControl.OnWrite(value =>
        {
            dualControl.Value = value;
            ChooseClientPins();
        });
        client.AddInterrupt(system.Interrupts, clientVector);
        host.AddInterrupt(system.Interrupts, clientVector + 1);
    }

    public override void Reset()
    {
        host.Reset();
        client.Reset();
        ChooseClientPins();
    }

    private void ChooseClientPins()
    {
        if (dualControl.Has(DualEnable))
        {
            client.Listen(clientSda, clientScl);
        }
        else
        {
            client.Listen(sda, scl);
        }
    }
}
