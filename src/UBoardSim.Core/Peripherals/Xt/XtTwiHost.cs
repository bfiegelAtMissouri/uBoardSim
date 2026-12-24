// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "TWI Host Operation".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The host of a TWI: makes SCL, sends addresses and data, and takes data in. After each byte it holds SCL low until the
/// program says what comes next. It also watches the bus for other hosts.
/// </summary>
internal sealed class XtTwiHost
{
    // MCTRLA
    private const byte QuickCommand = 0x10, SmartMode = 0x02, Enable = 0x01;

    // MCTRLB
    private const byte Flush = 0x08, SendNack = 0x04;
    private const int RepeatStart = 1, Continue = 2, Stop = 3;

    // MSTATUS
    private const byte ReadFlag = 0x80, WriteFlag = 0x40, ClockHeld = 0x20, NackReceived = 0x10, ArbitrationLost = 0x08, BusError = 0x04,
        BusStateBits = 0x03;
    private const byte Unknown = 0, Idle = 1, Owner = 2, Busy = 3;

    private const byte ReadDirection = 0x01;

    /// <summary>The cycles that the low and the high half of SCL take besides BAUD.</summary>
    private const int FixedCycles = 5;

    private readonly AvrCpu cpu;
    private readonly ClockDomain domain;
    private readonly XtTwiLine sda, scl;
    private readonly Func<double> timeNanos;
    private readonly AvrRegister controlA, controlB, status, baud, address, data;
    private readonly XtAlarm inactivity;
    private readonly Action step;
    private Action? next, whenHigh;

    /// <summary>Whether the edges of the lines are this host's own start and stop conditions.</summary>
    private bool makesCondition;

    /// <summary>Whether an address waits for the bus.</summary>
    private bool startWaits;

    /// <summary>Whether a byte has come in whose acknowledge bit is still to be sent.</summary>
    private bool acknowledgeOwed;
    private bool sclWasHigh = true, sdaWasHigh = true;

    public XtTwiHost(AvrCpu cpu, ClockDomain domain, XtTwiLine sda, XtTwiLine scl, Func<Action, XtAlarm> alarm, Func<double> timeNanos,
        AvrRegister controlA, AvrRegister controlB, AvrRegister status, AvrRegister baud, AvrRegister address, AvrRegister data)
    {
        this.cpu = cpu;
        this.domain = domain;
        this.sda = sda;
        this.scl = scl;
        this.timeNanos = timeNanos;
        this.controlA = controlA;
        this.controlB = controlB;
        this.status = status;
        this.baud = baud;
        this.address = address;
        this.data = data;
        inactivity = alarm(() => { if (Owner != BusState) { SetBusState(Idle); } });
        step = () =>
        {
            var action = next;
            next = null;
            action?.Invoke();
        };
        controlA.OnWrite(value =>
        {
            bool wasEnabled = Enabled;
            controlA.Value = value;
            if (wasEnabled != Enabled)
            {
                Stopped(Unknown);
                sda.Use(this, Enabled);
                scl.Use(this, Enabled);
            }
            NoteActivity();
        });
        controlB.OnRead(() => (byte)(controlB.Value & SendNack));
        controlB.OnWrite(WriteControlB);
        status.OnWrite((value, mask) =>
        {
            value &= mask;
            status.Value &= (byte)~(value & (ReadFlag | WriteFlag | ArbitrationLost | BusError));
            if (Idle == (value & BusStateBits))
            {
                SetBusState(Idle);
            }
        });
        address.OnWrite(value =>
        {
            address.Value = data.Value = value;
            status.Clear(ReadFlag | WriteFlag | ArbitrationLost | BusError);
            Begin();
        });
        data.OnRead(ReadData);
        data.OnWrite(value =>
        {
            status.Clear(ReadFlag | WriteFlag);
            data.Value = value;
            if (Holds)
            {
                Release();
                SendByte();
            }
        });
        sda.Changed += Watch;
        scl.Changed += Watch;
    }

    public void AddInterrupt(XtInterrupts interrupts, int vector) => interrupts.Add(vector, status, controlA, ReadFlag | WriteFlag);

    public void Reset()
    {
        Stopped(Unknown);
        sda.Use(this, false);
        scl.Use(this, false);
        (sclWasHigh, sdaWasHigh) = (scl.High, sda.High);
    }

    private bool Enabled => controlA.Has(Enable);

    private bool Holds => status.Has(ClockHeld);

    private int BusState => status.Value & BusStateBits;

    private int HalfPeriod => baud.Value + FixedCycles;

    private void SetBusState(byte state)
    {
        status.Value = (byte)(status.Value & ~BusStateBits | state);
        if (Idle == state && startWaits)
        {
            Start();
        }
    }

    /// <summary>Drops what the host is doing and lets go of the lines.</summary>
    private void Stopped(byte state)
    {
        if (null != next)
        {
            cpu.Events.Remove(step);
        }
        next = whenHigh = null;
        startWaits = acknowledgeOwed = makesCondition = false;
        inactivity.Stop();
        sda.Pull(this, false);
        scl.Pull(this, false);
        status.Value = state;
    }

    private void After(int cycles, Action action)
    {
        next = action;
        cpu.Events.Add(step, cycles, domain);
    }

    private void WriteControlB(byte value)
    {
        controlB.Value = (byte)(value & SendNack);
        if (0 != (value & Flush))
        {
            Stopped(Enabled ? Idle : Unknown);
            return;
        }
        int command = value & 3;
        if (0 == command || !Enabled)
        {
            return;
        }
        status.Clear(ReadFlag | WriteFlag | ArbitrationLost);
        if (!Holds || Owner != BusState)
        {
            return;
        }
        switch (command)
        {
            case RepeatStart:
                Acknowledge(Restart);
                break;
            case Continue when 0 != (address.Value & ReadDirection):
                Acknowledge(ReceiveByte);
                break;
            case Stop:
                Acknowledge(StopLow);
                break;
        }
    }

    private byte ReadData()
    {
        byte value = data.Value;
        bool read = status.Has(ReadFlag);
        status.Clear(ReadFlag | WriteFlag);
        if (read && Holds && controlA.Has(SmartMode) && !controlB.Has(SendNack))
        {
            Acknowledge(ReceiveByte);
        }
        return value;
    }

    /// <summary>Begins a transaction: at once on an idle bus or as its owner, or when the bus becomes idle.</summary>
    private void Begin()
    {
        if (!Enabled)
        {
            return;
        }
        if (Owner == BusState)
        {
            if (Holds)
            {
                Acknowledge(Restart);
            }
        }
        else if (Idle == BusState)
        {
            Start();
        }
        else
        {
            startWaits = true;
        }
    }

    private void Start()
    {
        startWaits = false;
        if (!sda.High || !scl.High)
        {
            LoseArbitration();
            return;
        }
        SetBusState(Owner);
        StartCondition();
    }

    private void StartCondition()
    {
        makesCondition = true;
        sda.Pull(this, true);
        makesCondition = false;
        data.Value = address.Value;
        After(HalfPeriod, SendAddress);
    }

    private void SendAddress()
    {
        scl.Pull(this, true);
        SendByte(isAddress: true);
    }

    /// <summary>A repeated start: SDA and then SCL go high, and SDA falls.</summary>
    private void Restart()
    {
        scl.Pull(this, true);
        sda.Pull(this, false);
        After(HalfPeriod, () => RaiseClock(() => After(HalfPeriod, () =>
        {
            if (!sda.High)
            {
                LoseArbitration();
                return;
            }
            StartCondition();
        })));
    }

    private void StopLow()
    {
        scl.Pull(this, true);
        sda.Pull(this, true);
        After(HalfPeriod, () => RaiseClock(() => After(HalfPeriod, () =>
        {
            makesCondition = true;
            sda.Pull(this, false);
            makesCondition = false;
            SetBusState(Idle);
        })));
    }

    /// <summary>Lets SCL go, and goes on when it is high: another chip can hold it low.</summary>
    private void RaiseClock(Action whenItIs)
    {
        whenHigh = whenItIs;
        scl.Pull(this, false);
        TakeHighClock();
    }

    private void TakeHighClock()
    {
        if (scl.High && whenHigh is { } action)
        {
            whenHigh = null;
            action();
        }
    }

    /// <summary>Puts a bit on SDA while SCL is low, and does <paramref name="done"/> with the level that was on the line when
    /// SCL has been high and falls.</summary>
    private void Clock(bool high, Action<bool> done)
    {
        sda.Pull(this, !high);
        After(HalfPeriod, () => RaiseClock(() =>
        {
            bool level = sda.High;
            After(HalfPeriod, () =>
            {
                scl.Pull(this, true);
                done(level);
            });
        }));
    }

    private void SendByte(bool isAddress = false)
    {
        byte value = data.Value;
        void SendBit(int bit)
        {
            if (0 > bit)
            {
                Clock(true, level => Sent(isAddress, value, acknowledged: !level));
                return;
            }
            bool high = 0 != (value & 1 << bit);
            Clock(high, level =>
            {
                if (high && !level)
                {
                    LoseArbitration();
                }
                else
                {
                    SendBit(bit - 1);
                }
            });
        }
        SendBit(7);
    }

    private void Sent(bool isAddress, byte value, bool acknowledged)
    {
        if (acknowledged)
        {
            status.Clear(NackReceived);
        }
        else
        {
            status.Set(NackReceived);
        }
        bool reads = isAddress && 0 != (value & ReadDirection);
        if (reads && acknowledged && !controlA.Has(QuickCommand))
        {
            ReceiveByte();
            return;
        }
        status.Set((reads && acknowledged ? ReadFlag : WriteFlag) | ClockHeld);
    }

    private void ReceiveByte()
    {
        int value = 0;
        void TakeBit(int bit)
        {
            if (0 > bit)
            {
                data.Value = (byte)value;
                acknowledgeOwed = true;
                status.Set(ReadFlag | ClockHeld);
                return;
            }
            Clock(true, level =>
            {
                value |= level ? 1 << bit : 0;
                TakeBit(bit - 1);
            });
        }
        TakeBit(7);
    }

    /// <summary>Sends the acknowledge bit of a byte that came in, if one is owed, and goes on.</summary>
    private void Acknowledge(Action then)
    {
        Release();
        if (!acknowledgeOwed)
        {
            then();
            return;
        }
        acknowledgeOwed = false;
        bool high = controlB.Has(SendNack);
        Clock(high, level =>
        {
            if (high && !level)
            {
                LoseArbitration();
            }
            else
            {
                then();
            }
        });
    }

    private void Release() => status.Clear(ClockHeld);

    private void LoseArbitration()
    {
        sda.Pull(this, false);
        scl.Pull(this, false);
        acknowledgeOwed = false;
        status.Set(ArbitrationLost | WriteFlag);
        SetBusState(Busy);
        NoteActivity();
    }

    /// <summary>Watches the lines: the start and stop conditions of other hosts change the bus's state.</summary>
    private void Watch()
    {
        bool sclHigh = scl.High, sdaHigh = sda.High;
        bool condition = sclHigh && sclWasHigh && sdaHigh != sdaWasHigh;
        (sclWasHigh, sdaWasHigh) = (sclHigh, sdaHigh);
        if (!Enabled)
        {
            return;
        }
        NoteActivity();
        if (condition && !makesCondition)
        {
            if (Owner == BusState)
            {
                Stopped(Owner);
                status.Set(BusError);
                LoseArbitration();
            }
            if (sdaHigh)
            {
                SetBusState(Idle);
            }
            else if (Unknown != BusState)
            {
                SetBusState(Busy);
            }
        }
        TakeHighClock();
    }

    private void NoteActivity()
    {
        int setting = controlA.Value >> 2 & 3;
        inactivity.Stop();
        if (Enabled && 0 != setting && scl.High && sda.High)
        {
            inactivity.Set(timeNanos() + (25_000 << setting));
        }
    }
}
