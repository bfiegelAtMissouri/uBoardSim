// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "TWI Client Operation".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The client of a TWI: waits for its address, and holds SCL low after the address and after each byte until the program says
/// what to do. SCL times it, so it works in every sleep mode.
/// </summary>
internal sealed class XtTwiClient
{
    // SCTRLA
    private const byte StopEnable = 0x20, AnyAddress = 0x04, SmartMode = 0x02, Enable = 0x01;

    // SCTRLB
    private const byte SendNack = 0x04;
    private const int Complete = 2, Respond = 3;

    // SSTATUS
    private const byte DataFlag = 0x80, AddressFlag = 0x40, ClockHeld = 0x20, NackReceived = 0x10, Collision = 0x08, BusError = 0x04,
        ReadDirection = 0x02, IsAddress = 0x01;

    private const byte SecondAddress = 0x01, GeneralCall = 0x01;

    private enum State
    {
        /// <summary>Waits for a start condition.</summary>
        Waiting,
        Address,
        Receiving,

        /// <summary>Sends the acknowledge bit of the byte or the address that came in.</summary>
        Acknowledging,
        Sending,

        /// <summary>Takes the host's acknowledge bit.</summary>
        Acknowledged,
    }

    private readonly AvrCpu cpu;
    private readonly Func<int> setupCycles;
    private readonly AvrRegister controlA, controlB, status, address, data, mask;
    private readonly Action letClockGo;
    private XtTwiLine? sda, scl;
    private bool sclWasHigh = true, sdaWasHigh = true;
    private State state, afterAcknowledge;
    private int bits, shift;

    /// <summary>Whether the client has been addressed since the last start condition.</summary>
    private bool addressed;

    public XtTwiClient(AvrCpu cpu, Func<int> setupCycles, AvrRegister controlA, AvrRegister controlB, AvrRegister status, AvrRegister address,
        AvrRegister data, AvrRegister mask)
    {
        this.cpu = cpu;
        this.setupCycles = setupCycles;
        this.controlA = controlA;
        this.controlB = controlB;
        this.status = status;
        this.address = address;
        this.data = data;
        this.mask = mask;
        letClockGo = () => scl!.Pull(this, false);
        controlA.OnWrite(value =>
        {
            bool wasEnabled = Enabled;
            controlA.Value = value;
            if (wasEnabled != Enabled)
            {
                Forget();
                UseLines(Enabled);
            }
        });
        controlB.OnRead(() => (byte)(controlB.Value & SendNack));
        controlB.OnWrite(value =>
        {
            controlB.Value = (byte)(value & SendNack);
            Command(value & 3);
        });
        status.OnWrite((value, bitMask) => status.Value &= (byte)~(value & bitMask & (DataFlag | AddressFlag | Collision | BusError)));
        data.OnRead(() =>
        {
            byte value = data.Value;
            bool wasData = status.Has(DataFlag);
            status.Clear(DataFlag | AddressFlag);
            if (wasData && controlA.Has(SmartMode))
            {
                Command(Respond);
            }
            return value;
        });
        data.OnWrite(value =>
        {
            data.Value = value;
            bool wasData = status.Has(DataFlag);
            status.Clear(DataFlag | AddressFlag);
            if (wasData && controlA.Has(SmartMode))
            {
                Command(Respond);
            }
        });
    }

    public void AddInterrupt(XtInterrupts interrupts, int vector) => interrupts.Add(vector, status, controlA, DataFlag | AddressFlag);

    /// <summary>Puts the client on a pair of lines.</summary>
    public void Listen(XtTwiLine newSda, XtTwiLine newScl)
    {
        if (sda == newSda)
        {
            return;
        }
        if (null != sda && null != scl)
        {
            UseLines(false);
            sda.Changed -= Watch;
            scl.Changed -= Watch;
        }
        (sda, scl) = (newSda, newScl);
        sda.Changed += Watch;
        scl.Changed += Watch;
        UseLines(Enabled);
    }

    public void Reset()
    {
        Forget();
        UseLines(false);
    }

    private bool Enabled => controlA.Has(Enable);

    private void UseLines(bool used)
    {
        sda!.Use(this, used);
        scl!.Use(this, used);
        (sclWasHigh, sdaWasHigh) = (scl.High, sda.High);
    }

    private void Forget()
    {
        state = State.Waiting;
        addressed = false;
        bits = shift = 0;
        cpu.Events.Remove(letClockGo);
        sda?.Pull(this, false);
        scl?.Pull(this, false);
    }

    private void Command(int command)
    {
        if (Complete > command)
        {
            return;
        }
        status.Clear(DataFlag | AddressFlag);
        if (!status.Has(ClockHeld))
        {
            return;
        }
        status.Clear(ClockHeld);
        bool reads = status.Has(ReadDirection);
        if (State.Acknowledged == state || reads && State.Sending == state)
        {
            // The host took a byte, or its address has been acknowledged and it waits for the first one.
            if (Respond == command)
            {
                Send();
            }
            else
            {
                Leave();
            }
            return;
        }
        if (Complete == command && reads)
        {
            Leave();
            return;
        }
        // The acknowledge bit goes out, and then the next byte comes, or nothing until a start condition.
        afterAcknowledge = Complete == command ? State.Waiting : reads ? State.Sending : State.Receiving;
        state = State.Acknowledging;
        sda!.Pull(this, !controlB.Has(SendNack));
        LetClockGo();
    }

    private void Send()
    {
        state = State.Sending;
        bits = 0;
        shift = data.Value;
        PutBit();
        LetClockGo();
    }

    private void PutBit() => sda!.Pull(this, 0 == (shift & 0x80));

    private void Leave()
    {
        state = State.Waiting;
        sda!.Pull(this, false);
        LetClockGo();
    }

    /// <summary>Lets SCL go when SDA has had its setup time.</summary>
    private void LetClockGo() => cpu.Events.Add(letClockGo, setupCycles());

    private void Hold(byte flag)
    {
        scl!.Pull(this, true);
        status.Set(flag | ClockHeld);
    }

    private void Watch()
    {
        bool sclHigh = scl!.High, sdaHigh = sda!.High;
        bool sclChanged = sclHigh != sclWasHigh, sdaChanged = sdaHigh != sdaWasHigh;
        (sclWasHigh, sdaWasHigh) = (sclHigh, sdaHigh);
        if (!Enabled)
        {
            return;
        }
        if (sclChanged)
        {
            if (sclHigh)
            {
                Rise(sdaHigh);
            }
            else
            {
                Fall();
            }
        }
        else if (sdaChanged && sclHigh)
        {
            TakeCondition(isStop: sdaHigh);
        }
    }

    private void TakeCondition(bool isStop)
    {
        sda!.Pull(this, false);
        if (!isStop)
        {
            state = State.Address;
            addressed = false;
            bits = shift = 0;
            status.Clear(Collision);
            return;
        }
        if (addressed && controlA.Has(StopEnable))
        {
            status.Clear(IsAddress);
            status.Set(AddressFlag);
        }
        state = State.Waiting;
        addressed = false;
    }

    /// <summary>SCL rises: the bit on SDA counts.</summary>
    private void Rise(bool high)
    {
        switch (state)
        {
            case State.Address or State.Receiving:
                shift = shift << 1 | (high ? 1 : 0);
                ++bits;
                break;
            case State.Sending:
                if (!high && 0 != (shift & 0x80))
                {
                    Collide();
                }
                ++bits;
                break;
            case State.Acknowledging:
                if (!high && controlB.Has(SendNack))
                {
                    Collide();
                }
                ++bits;
                break;
            case State.Acknowledged:
                if (high)
                {
                    status.Set(NackReceived);
                }
                else
                {
                    status.Clear(NackReceived);
                }
                ++bits;
                break;
        }
    }

    /// <summary>Another client pulls SDA low where this one does not: it sends no more low bits.</summary>
    private void Collide()
    {
        status.Set(Collision);
        shift = 0xFF;
    }

    /// <summary>SCL falls: SDA can change.</summary>
    private void Fall()
    {
        switch (state)
        {
            case State.Address when 8 == bits:
                bits = 0;
                if (!Matches((byte)shift))
                {
                    state = State.Waiting;
                    return;
                }
                addressed = true;
                data.Value = (byte)shift;
                if (0 != (shift & 1))
                {
                    status.Set(ReadDirection);
                }
                else
                {
                    status.Clear(ReadDirection);
                }
                status.Set(IsAddress);
                Hold(AddressFlag);
                break;
            case State.Receiving when 8 == bits:
                bits = 0;
                data.Value = (byte)shift;
                Hold(DataFlag);
                break;
            case State.Sending when 8 == bits:
                bits = 0;
                sda!.Pull(this, false);
                state = State.Acknowledged;
                break;
            case State.Sending when 0 < bits:
                shift = shift << 1 | 1;
                PutBit();
                break;
            case State.Acknowledged when 1 == bits:
                bits = 0;
                Hold(DataFlag);
                break;
            case State.Acknowledging when 1 == bits:
                bits = shift = 0;
                sda!.Pull(this, false);
                state = afterAcknowledge;
                if (State.Sending == state)
                {
                    Hold(DataFlag);
                }
                break;
        }
    }

    private bool Matches(byte received)
    {
        int wanted = address.Value >> 1, got = received >> 1;
        return controlA.Has(AnyAddress)
            || 0 == received && address.Has(GeneralCall)
            || (mask.Has(SecondAddress) ? wanted == got || mask.Value >> 1 == got : 0 == ((wanted ^ got) & ~(mask.Value >> 1) & 0x7F));
    }
}
