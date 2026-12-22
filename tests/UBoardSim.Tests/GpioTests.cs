// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/gpio.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class GpioTests
{
    // CPU registers
    private const int SREG = 95;

    // GPIO registers
    private const int PINB = 0x23, DDRB = 0x24, PORTB = 0x25;
    private const int PIND = 0x29, DDRD = 0x2A, PORTD = 0x2B;
    private const int EIFR = 0x3C, EIMSK = 0x3D, PCICR = 0x68, EICRA = 0x69, PCIFR = 0x3B, PCMSK0 = 0x6B;

    // Register bit names
    private const int INT0 = 0, ISC00 = 0, ISC01 = 1, PCIE0 = 0, PCINT3 = 3;

    // Pin names
    private const int PB0 = 0, PB1 = 1, PB3 = 3, PB4 = 4, PD2 = 2;

    // Interrupt vector addresses
    private const int PC_INT_INT0 = 2, PC_INT_PCINT0 = 6;

    /// <summary>Records each call as (value, oldValue), like a vitest mock function.</summary>
    private sealed class ListenerRecorder
    {
        public readonly List<(int Value, int OldValue)> Calls = [];
        public Action? OnCall;

        public void Listen(byte value, byte oldValue)
        {
            Calls.Add((value, oldValue));
            OnCall?.Invoke();
        }
    }

    private static AvrCpu NewCpu() => new(new ushort[1024], new AvrDataSpace());

    [Fact(DisplayName = "GPIO: should invoke the listeners when the port is written to")]
    public void ListenersOnPortWrite()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var listener = new ListenerRecorder();
        cpu.WriteData(DDRB, 0x0F);
        port.AddListener(listener.Listen);
        cpu.WriteData(PORTB, 0x55);
        Assert.Contains((0x55, 0), listener.Calls);
        // PINB returns the output levels, and the pull-ups (PB4 and PB6) of the unconnected inputs (datasheet; avr8js
        // reads them as 0 and expects 0x05).
        Assert.Equal(0x55, cpu.Data[0x23]);
    }

    [Fact(DisplayName = "GPIO: should invoke the listeners when DDR changes (issue #28)")]
    public void ListenersOnDdrChange()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var listener = new ListenerRecorder();
        cpu.WriteData(PORTB, 0x55);
        port.AddListener(listener.Listen);
        cpu.WriteData(DDRB, 0xF0);
        Assert.Contains((0x55, 0x55), listener.Calls);
    }

    [Fact(DisplayName = "GPIO: should invoke the listeners when pullup register enabled (issue #62)")]
    public void ListenersOnPullUp()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var listener = new ListenerRecorder();
        port.AddListener(listener.Listen);
        cpu.WriteData(PORTB, 0x55);
        Assert.Contains((0x55, 0), listener.Calls);
    }

    [Fact(DisplayName = "GPIO: should toggle the pin when writing to the PIN register")]
    public void PinWriteToggles()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var listener = new ListenerRecorder();
        port.AddListener(listener.Listen);
        cpu.WriteData(DDRB, 0x0F);
        cpu.WriteData(PORTB, 0x55);
        cpu.WriteData(PINB, 0x01);
        Assert.Contains((0x54, 0x55), listener.Calls);
        // PINB returns the output levels, and the pull-ups (PB4 and PB6) of the unconnected inputs (datasheet; avr8js
        // reads them as 0 and expects 0x04).
        Assert.Equal(0x54, cpu.Data[PINB]);
    }

    [Fact(DisplayName = "GPIO: should only affect one pin when writing to PIN using SBI (issue #103)")]
    public void SbiOnPinTogglesOnePin()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE DDRD, {DDRD - 0x20}
            _REPLACE PIND, {PIND - 0x20}
            _REPLACE PORTD, {PORTD - 0x20}

            ; Setup
            ldi r24, 0x48
            out DDRD, r24
            out PORTD, r24

            ; Now toggle pin 6 with SBI
            sbi PIND, 6

            break
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var runner = new TestProgramRunner(cpu);

        var listener = new ListenerRecorder();
        portD.AddListener(listener.Listen);

        // Setup: pins 6, 3 are output, set to HIGH
        runner.RunInstructions(3);
        Assert.Contains((0x48, 0x0), listener.Calls);
        Assert.Equal(0x48, cpu.Data[PORTD]);
        listener.Calls.Clear();

        // Now we toggle pin 6
        runner.RunInstructions(1);
        Assert.Contains((0x08, 0x48), listener.Calls);
        Assert.Equal(0x8, cpu.Data[PORTD]);
    }

    [Fact(DisplayName = "GPIO: should update the PIN register on output compare (OCR) match (issue #102)")]
    public void PinRegisterFollowsTimerOverride()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(DDRB, 1 << 1);
        port.TimerOverridePin(1, PinOverrideMode.Set);
        Assert.Equal(PinState.High, port.GetPinState(1));
        Assert.Equal(1 << 1, cpu.Data[PINB]);
        port.TimerOverridePin(1, PinOverrideMode.Clear);
        Assert.Equal(PinState.Low, port.GetPinState(1));
        Assert.Equal(0, cpu.Data[PINB]);
    }

    [Fact(DisplayName = "GPIO removeListener: should remove the given listener")]
    public void RemoveListener()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var listener = new ListenerRecorder();
        GpioListener handler = listener.Listen;
        port.AddListener(handler);
        cpu.WriteData(DDRB, 0x0F);
        port.RemoveListener(handler);
        cpu.WriteData(PORTB, 0x99);
        Assert.Single(listener.Calls);
    }

    [Fact(DisplayName = "GPIO pinState: should return PinState.High when the pin set to output and HIGH")]
    public void PinStateHigh()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(DDRB, 0x1);
        cpu.WriteData(PORTB, 0x1);
        Assert.Equal(PinState.High, port.GetPinState(PB0));
    }

    [Fact(DisplayName = "GPIO pinState: should return PinState.Low when the pin set to output and LOW")]
    public void PinStateLow()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(DDRB, 0x8);
        cpu.WriteData(PORTB, 0xF7);
        Assert.Equal(PinState.Low, port.GetPinState(PB3));
    }

    [Fact(DisplayName = "GPIO pinState: should return PinState.Input by default (reset state)")]
    public void PinStateInputAtReset()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        Assert.Equal(PinState.Input, port.GetPinState(PB1));
    }

    [Fact(DisplayName = "GPIO pinState: should return PinState.InputPullUp when the pin is set to input with pullup")]
    public void PinStateInputPullUp()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(DDRB, 0);
        cpu.WriteData(PORTB, 0x2);
        Assert.Equal(PinState.InputPullUp, port.GetPinState(PB1));
    }

    [Fact(DisplayName = "GPIO pinState: should reflect the current port state when called inside a listener")]
    public void PinStateInsideListener()
    {
        // Related issue: https://github.com/wokwi/avr8js/issues/9
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var listener = new ListenerRecorder();
        var stateInListener = new List<PinState>();
        listener.OnCall = () => stateInListener.Add(port.GetPinState(PB0));
        Assert.Equal(PinState.Input, port.GetPinState(PB0));
        cpu.WriteData(DDRB, 0x01);
        port.AddListener(listener.Listen);
        cpu.WriteData(PORTB, 0x01);
        Assert.NotEmpty(listener.Calls);
        Assert.All(stateInListener, state => Assert.Equal(PinState.High, state));
    }

    [Fact(DisplayName = "GPIO pinState: should reflect the current port state when called inside a listener after DDR change")]
    public void PinStateInsideListenerAfterDdrChange()
    {
        // Related issue: https://github.com/wokwi/avr8js/issues/47
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var listener = new ListenerRecorder();
        var stateInListener = new List<PinState>();
        listener.OnCall = () => stateInListener.Add(port.GetPinState(PB0));
        Assert.Equal(PinState.Input, port.GetPinState(PB0));
        port.AddListener(listener.Listen);
        cpu.WriteData(DDRB, 0x01);
        Assert.NotEmpty(listener.Calls);
        Assert.All(stateInListener, state => Assert.Equal(PinState.Low, state));
    }

    [Fact(DisplayName = "GPIO setPin: should set the value of the given pin")]
    public void SetPin()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(DDRB, 0);
        port.SetPin(PB4, true);
        Assert.Equal(0x10, cpu.Data[0x23]);
        port.SetPin(PB4, false);
        Assert.Equal(0x0, cpu.Data[0x23]);
    }

    [Fact(DisplayName = "GPIO setPin: should only update PIN register when pin in Input mode")]
    public void SetPinOnlyInInputMode()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(DDRB, 0x10);
        cpu.WriteData(PORTB, 0x0);
        port.SetPin(PB4, true);
        Assert.Equal(0x0, cpu.Data[PINB]);
        cpu.WriteData(DDRB, 0x0);
        Assert.Equal(0x10, cpu.Data[PINB]);
    }

    [Fact(DisplayName = "GPIO External interrupt: should generate INT0 interrupt on rising edge")]
    public void Int0RisingEdge()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        cpu.WriteData(EIMSK, 1 << INT0);
        cpu.WriteData(EICRA, (1 << ISC01) | (1 << ISC00));

        Assert.Equal(0, cpu.Data[EIFR]);
        port.SetPin(PD2, true);
        Assert.Equal(1 << INT0, cpu.Data[EIFR]);

        cpu.Data[SREG] = 0x80; // SREG: I------- (enable interrupts)
        cpu.Tick();
        Assert.Equal(PC_INT_INT0, cpu.PC);
        Assert.Equal(4, cpu.Cycles);  // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        Assert.Equal(0, cpu.Data[EIFR]);

        port.SetPin(PD2, false);
        Assert.Equal(0, cpu.Data[EIFR]);
    }

    [Fact(DisplayName = "GPIO External interrupt: should generate INT0 interrupt on falling edge")]
    public void Int0FallingEdge()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        cpu.WriteData(EIMSK, 1 << INT0);
        cpu.WriteData(EICRA, 1 << ISC01);

        Assert.Equal(0, cpu.Data[EIFR]);
        port.SetPin(PD2, true);
        Assert.Equal(0, cpu.Data[EIFR]);
        port.SetPin(PD2, false);
        Assert.Equal(1 << INT0, cpu.Data[EIFR]);

        cpu.Data[SREG] = 0x80; // SREG: I------- (enable interrupts)
        cpu.Tick();
        Assert.Equal(PC_INT_INT0, cpu.PC);
        Assert.Equal(4, cpu.Cycles);  // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        Assert.Equal(0, cpu.Data[EIFR]);
    }

    [Fact(DisplayName = "GPIO External interrupt: should generate INT0 interrupt on level change")]
    public void Int0LevelChange()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        cpu.WriteData(EIMSK, 1 << INT0);
        cpu.WriteData(EICRA, 1 << ISC00);

        Assert.Equal(0, cpu.Data[EIFR]);
        port.SetPin(PD2, true);
        Assert.Equal(1 << INT0, cpu.Data[EIFR]);
        cpu.WriteData(EIFR, 1 << INT0);
        Assert.Equal(0, cpu.Data[EIFR]);
        port.SetPin(PD2, false);
        Assert.Equal(1 << INT0, cpu.Data[EIFR]);
    }

    [Fact(DisplayName = "GPIO External interrupt: should a sticky INT0 interrupt while the pin level is low")]
    public void Int0LowLevelIsSticky()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        cpu.WriteData(EIMSK, 1 << INT0);
        cpu.WriteData(EICRA, 0);
        Assert.Equal(0, cpu.Data[EIFR]);

        port.SetPin(PD2, true);
        Assert.Equal(0, cpu.Data[EIFR]);

        // avr8js sets INTF0 here; the datasheet: "This flag is always cleared when INT0 is configured as a level
        // interrupt." The interrupt is requested without the flag.
        port.SetPin(PD2, false);
        Assert.Equal(0, cpu.Data[EIFR]);
        Assert.Equal(PC_INT_INT0, cpu.Interrupts.Next);

        // This is a sticky interrupt; writing EIFR does not remove the request:
        cpu.WriteData(EIFR, 1 << INT0);
        Assert.Equal(PC_INT_INT0, cpu.Interrupts.Next);

        cpu.Data[SREG] = 0x80; // SREG: I------- (enable interrupts)
        cpu.Tick();
        Assert.Equal(PC_INT_INT0, cpu.PC);
        Assert.Equal(4, cpu.Cycles);  // avr8js: 2; the datasheet's interrupt response time is 4 cycles

        // The request stays while the pin is low, as the interrupt is sticky
        Assert.Equal(PC_INT_INT0, cpu.Interrupts.Next);

        // But it is removed as soon as the pin goes high.
        port.SetPin(PD2, true);
        Assert.Equal(-1, cpu.Interrupts.Next);
        Assert.Equal(0, cpu.Data[EIFR]);
    }

    [Fact(DisplayName = "GPIO Pin change interrupts (PCINT): should generate a pin change interrupt when PB3 (PCINT3) goes high")]
    public void PcintRising()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(PCICR, 1 << PCIE0);
        cpu.WriteData(PCMSK0, 1 << PCINT3);

        port.SetPin(PB3, true);
        Assert.Equal(1 << PCIE0, cpu.Data[PCIFR]);

        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.Tick();
        Assert.Equal(PC_INT_PCINT0, cpu.PC);
        Assert.Equal(4, cpu.Cycles);  // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        Assert.Equal(0, cpu.Data[PCIFR]);
    }

    [Fact(DisplayName = "GPIO Pin change interrupts (PCINT): should generate a pin change interrupt when PB3 (PCINT3) goes low")]
    public void PcintFalling()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);

        port.SetPin(PB3, true);
        cpu.WriteData(PCICR, 1 << PCIE0);
        cpu.WriteData(PCMSK0, 1 << PCINT3);
        Assert.Equal(0, cpu.Data[PCIFR]);

        port.SetPin(PB3, false);
        Assert.Equal(1 << PCIE0, cpu.Data[PCIFR]);

        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.Tick();
        Assert.Equal(PC_INT_PCINT0, cpu.PC);
        Assert.Equal(4, cpu.Cycles);  // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        Assert.Equal(0, cpu.Data[PCIFR]);
    }

    [Fact(DisplayName = "GPIO Pin change interrupts (PCINT): should clear the interrupt flag when writing to PCIFR")]
    public void PcifrWriteClearsFlag()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(PCICR, 1 << PCIE0);
        cpu.WriteData(PCMSK0, 1 << PCINT3);

        port.SetPin(PB3, true);
        Assert.Equal(1 << PCIE0, cpu.Data[PCIFR]);

        cpu.WriteData(PCIFR, 1 << PCIE0);
        Assert.Equal(0, cpu.Data[PCIFR]);
    }

    [Fact(DisplayName = "GPIO: a PinChanged listener that changes another pin of the port is followed by that pin's last level only")]
    public void PinChangedListenerChangesAnotherPin()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var changes = new List<(int Pin, bool High)>();
        port.PinChanged += (pin, high) =>
        {
            changes.Add((pin, high));
            if (PB0 == pin && high)
            {
                port.PeripheralOverridePin(PB1, true, false); // drives PB1 low again
            }
        };
        cpu.WriteData(DDRB, 0x03);
        cpu.WriteData(PORTB, 0x03); // PB0 and PB1 go high together
        Assert.Equal([(PB0, true), (PB1, false)], changes);
        Assert.False(port.PinLevel(PB1));
    }

    [Fact(DisplayName = "GPIO (datasheet): an INT0 edge sets INTF0 with INT0 masked, and setting EIMSK then requests the interrupt")]
    public void Int0FlagWhileMasked()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        cpu.WriteData(EICRA, (1 << ISC01) | (1 << ISC00)); // rising edge
        port.SetPin(PD2, false);
        port.SetPin(PD2, true);
        Assert.Equal(1 << INT0, cpu.Data[EIFR]);
        Assert.Equal(-1, cpu.Interrupts.Next);
        cpu.WriteData(EIMSK, 1 << INT0);
        Assert.Equal(PC_INT_INT0, cpu.Interrupts.Next);
        cpu.WriteData(EIFR, 1 << INT0);
        Assert.Equal(0, cpu.Data[EIFR]);
        Assert.Equal(-1, cpu.Interrupts.Next);
    }

    [Fact(DisplayName = "GPIO (datasheet): the INT0 low level interrupt is requested while the pin is low, and INTF0 stays clear")]
    public void Int0LowLevelHasNoFlag()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        port.SetPin(PD2, true);
        cpu.WriteData(EICRA, 0); // low level
        cpu.WriteData(EIMSK, 1 << INT0);
        port.SetPin(PD2, false);
        Assert.Equal(PC_INT_INT0, cpu.Interrupts.Next);
        Assert.Equal(0, cpu.Data[EIFR]);
        port.SetPin(PD2, true);
        Assert.Equal(-1, cpu.Interrupts.Next);
    }

    [Fact(DisplayName = "GPIO (datasheet): a low level request ends when ISC01:00 changes to an edge or INT0 is disabled, though the pin stays low")]
    public void Int0LowLevelEndsWithItsSenseControl()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        port.SetPin(PD2, false);
        cpu.WriteData(EICRA, 0); // low level
        cpu.WriteData(EIMSK, 1 << INT0);
        Assert.Equal(PC_INT_INT0, cpu.Interrupts.Next);
        cpu.WriteData(EICRA, 1 << ISC01); // falling edge: the low pin is no edge
        Assert.Equal(-1, cpu.Interrupts.Next);
        Assert.Equal(0, cpu.Data[EIFR]);

        cpu.WriteData(EICRA, 0);
        Assert.Equal(PC_INT_INT0, cpu.Interrupts.Next);
        cpu.WriteData(EIMSK, 0);
        Assert.Equal(-1, cpu.Interrupts.Next);
    }

    [Fact(DisplayName = "GPIO Pin change interrupts (PCINT): a change seen while PCICR is 0 interrupts once PCICR enables it, and a write to PCMSK0 does not withdraw it")]
    public void PinChangeEnabledLater()
    {
        var cpu = NewCpu();
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        cpu.WriteData(PCMSK0, 1 << 3);
        port.SetPin(3, true);
        Assert.Equal(1, cpu.Data[PCIFR]);
        cpu.Data[AvrCpu.StatusRegisterAddress] = 0x80;
        cpu.Tick();
        Assert.Equal(0, cpu.PC);
        cpu.WriteData(PCICR, 1);
        cpu.WriteData(PCMSK0, 0);
        cpu.Tick();
        Assert.Equal(AvrPortConfigs.PCINT0.PinChangeInterrupt, cpu.PC);
        Assert.Equal(0, cpu.Data[PCIFR]);
    }
}
