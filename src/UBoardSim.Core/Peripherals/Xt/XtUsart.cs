// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "USART - Universal Synchronous and Asynchronous
// Receiver and Transmitter".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The pins of a USART.</summary>
public sealed record XtUsartPins(XtSignal Txd, XtSignal Rxd, XtSignal Xck, XtSignal Xdir);

/// <summary>
/// The serial interface (USARTn), bit by bit on its pins: asynchronous with a fractional baud rate, synchronous, as an SPI
/// host, and with infrared pulses, on two wires, one wire, or an RS-485 driver.
/// </summary>
public sealed class XtUsart : XtPeripheral
{
    // STATUS
    private const byte ReceiveComplete = 0x80, TransmitComplete = 0x40, DataEmpty = 0x20, StartSeen = 0x10, SyncError = 0x08,
        BreakSeen = 0x02, WaitForBreak = 0x01;

    // RXDATAH
    private const byte Overrun = 0x40, FrameError = 0x04, ParityError = 0x02;

    // CTRLA
    private const byte StartEnable = 0x10, Loopback = 0x08, SyncErrorEnable = 0x04, DriveTransmit = 0x02, DriveDirection = 0x01;

    // CTRLB
    private const byte ReceiverEnable = 0x80, TransmitterEnable = 0x40, StartDetection = 0x10, OpenDrain = 0x08, AddressesOnly = 0x01;
    private const int DoubleSpeed = 1, GenericAutoBaud = 2, LinAutoBaud = 3;

    // CTRLC
    private const int SynchronousMode = 1, Infrared = 2, SpiHost = 3;
    private const byte LeastFirst = 0x04, SampleTrailing = 0x02;
    private const int NineBitsLowFirst = 6;

    /// <summary>TXPLCTRL's value for no pulses.</summary>
    private const byte PulsesOff = 0xFF;

    private const int BufferedFrames = 2;

    private readonly AvrRegister status, controlA, controlB, controlC, baudLow, baudHigh, controlD, eventControl, transmitPulse, receivePulse;
    private readonly AvrRegister transmitHigh;
    private readonly XtUsartPins pins;
    private readonly XtSleepControl sleep;
    private readonly XtUsartReceiver receiver;
    private readonly Action transmitEdge, clockEdge, startFrame;

    private readonly Queue<XtReceivedFrame> received = new();

    /// <summary>A frame that waits in the receiver's shift register while the buffer is full.</summary>
    private XtReceivedFrame? held;
    private XtReceivedFrame last;
    private bool overrun;

    private int? waiting;
    private bool transmitting, transmitterOn, txdLevel = true;
    private int frame, frameBit;
    private double frameStart;

    /// <summary>In the clocked modes: the edges of XCK in the current frame or since the clock began, and the bits taken in.
    /// </summary>
    private int clockEdges, spiIncoming;
    private bool clockRuns;
    private bool eventInput;
    private bool infraredLow;
    private Action? infraredEnd, infraredAccept;

    /// <param name="firstVector">The vector of RXC, which DRE's and TXC's follow.</param>
    public XtUsart(XtSystem system, int address, ClockDomain domain, int firstVector, XtUsartPins pins, XtSleepControl sleep)
        : base(system, address, domain)
    {
        this.pins = pins;
        this.sleep = sleep;
        receiver = new XtUsartReceiver(this, Cpu);
        transmitEdge = TransmitEdge;
        clockEdge = ClockEdge;
        startFrame = StartFrame;
        var receiveLow = Register(0x00, 0);
        var receiveHigh = Register(0x01, 0);
        var transmitLow = Register(0x02);
        transmitHigh = Register(0x03, 0x01);
        status = Register(0x04, 0xFF, DataEmpty);
        controlA = Register(0x05);
        controlB = Register(0x06, 0xDF);
        controlC = Register(0x07, 0xFF, 0x03);
        baudLow = Register(0x08);
        baudHigh = Register(0x09);
        controlD = Register(0x0A, 0xC0);
        Register(0x0B, 0x01);
        eventControl = Register(0x0C, 0x01);
        transmitPulse = Register(0x0D);
        receivePulse = Register(0x0E, 0x7F);
        ClockSignal = new XtEventSignal(Cpu, synchronous: true);

        receiveLow.OnRead(() => ReadReceived(high: false));
        receiveHigh.OnRead(() => ReadReceived(high: true));
        transmitLow.OnRead(() => 0);
        transmitHigh.OnRead(() => 0);
        transmitLow.OnWrite(value =>
        {
            transmitLow.Value = value;
            if (NineBitsLowFirst != CharacterSize)
            {
                WriteTransmit(value);
            }
        });
        transmitHigh.OnWrite(value =>
        {
            transmitHigh.Value = value;
            if (NineBitsLowFirst == CharacterSize)
            {
                WriteTransmit(transmitLow.Value);
            }
        });
        status.OnWrite((value, mask) => status.Value =
            (byte)(status.Value & ~(value & mask & (TransmitComplete | StartSeen | SyncError | BreakSeen)) & ~WaitForBreak | value & WaitForBreak));
        controlA.OnWrite(value => { controlA.Value = value; ShowPins(); FollowLine(); });
        controlB.OnWrite(WriteControlB);
        controlC.OnWrite(value => { controlC.Value = value; ShowPins(); RunClock(); });
        pins.Rxd.InputChanged += FollowLine;
        pins.Txd.InputChanged += FollowLine;
        pins.Xck.InputChanged += FollowClock;
        system.Interrupts.Add(firstVector, () => status.Has(ReceiveComplete) && controlA.Has(ReceiveComplete)
            || status.Has(StartSeen) && controlA.Has(StartEnable) || status.Has(SyncError) && controlA.Has(SyncErrorEnable), status, controlA);
        system.Interrupts.Add(firstVector + 1, status, controlA, DataEmpty);
        system.Interrupts.Add(firstVector + 2, status, controlA, TransmitComplete);
    }

    /// <summary>XCK as host, for the event system.</summary>
    public XtEventSignal ClockSignal { get; }

    /// <summary>The level of TXD, which the CCL can take.</summary>
    public bool TransmitLevel => txdLevel;

    /// <summary>Raised when <see cref="TransmitLevel"/> changes.</summary>
    public event Action? TransmitLevelChanged;

    /// <summary>The oscillator runs in Standby for the start-of-frame detection, and until a frame in progress is done.
    /// </summary>
    public override bool RunsInStandby => controlB.Has(ReceiverEnable) && controlB.Has(StartDetection) || transmitting || receiver.Busy;

    /// <summary>The event system's signal, an input for the infrared mode.</summary>
    public void TakeEvent(bool level)
    {
        eventInput = level;
        FollowLine();
    }

    public override void Reset()
    {
        receiver.Reset();
        received.Clear();
        held = null;
        last = default;
        waiting = null;
        overrun = transmitting = transmitterOn = clockRuns = infraredLow = eventInput = false;
        txdLevel = true;
        clockEdges = 0;
        infraredEnd = infraredAccept = null;
        ClockSignal.Level = false;
        ShowPins();
    }

    internal bool Receives => controlB.Has(ReceiverEnable);

    internal bool Synchronous => Mode is SynchronousMode or SpiHost;

    internal bool AutoBaud => ReceiveMode is GenericAutoBaud or LinAutoBaud;

    internal bool LinFormat => LinAutoBaud == ReceiveMode;

    internal bool WaitsForBreak => GenericAutoBaud == ReceiveMode && status.Has(WaitForBreak);

    internal int SamplesPerBit => DoubleSpeed == ReceiveMode && Infrared != Mode ? 8 : 16;

    /// <summary>The cycles of a bit in the asynchronous modes, with the fraction that BAUD's low bits give.</summary>
    internal double BitCycles => Math.Max(1, Baud * SamplesPerBit / 64.0);

    /// <summary>The samples of 32 by which two bits of a synchronization field can differ from the others.</summary>
    internal int SyncWindow => (controlD.Value >> 6) switch { 0 => 6, 1 => 5, 2 => 7, _ => 8 };

    internal XtFrameFormat Format => new(CharacterSize switch { < 4 => 5 + CharacterSize, 6 or 7 => 9, _ => 8 },
        controlC.Has(0x20) && !LinFormat, controlC.Has(0x10), controlC.Has(0x08) ? 2 : 1);

    private int Mode => controlC.Value >> 6;

    private int ReceiveMode => controlB.Value >> 1 & 3;

    private int CharacterSize => SpiHost == Mode ? 3 : controlC.Value & 7;

    private int Baud => baudHigh.Value << 8 | baudLow.Value;

    /// <summary>Whether an XCK pin that the port makes an output carries the USART's clock.</summary>
    private bool DrivesClock => Synchronous && pins.Xck.Pin is { PortDrives: true };

    private int HalfClockCycles => Math.Max(1, Baud >> 6);

    /// <summary>A valid start bit has come.</summary>
    internal void NoteStart()
    {
        if (null != held)
        {
            held = null;
            overrun = true;
        }
        if (controlB.Has(StartDetection) && sleep.InStandby)
        {
            status.Set(StartSeen);
        }
    }

    internal void Take(XtReceivedFrame newFrame)
    {
        if (controlB.Has(AddressesOnly))
        {
            bool address = 9 == Format.DataBits ? 0 != (newFrame.Data & 0x100) : !newFrame.FrameError;
            if (!address)
            {
                return;
            }
        }
        if (LinFormat)
        {
            // The first byte after the synchronization field is the protected identifier; DATA8 tells it from the response.
            bool identifier = status.Has(BreakSeen);
            newFrame = identifier
                ? newFrame with { ParityError = !IdentifierIsValid(newFrame.Data) }
                : newFrame with { Data = newFrame.Data | 0x100 };
        }
        status.Clear(BreakSeen);
        if (BufferedFrames > received.Count)
        {
            received.Enqueue(newFrame);
            status.Set(ReceiveComplete);
        }
        else
        {
            held = newFrame;
        }
    }

    /// <summary>A synchronization field has come. <paramref name="baud"/> is what it gives BAUD, or null when it is not
    /// valid.</summary>
    internal void TakeSync(int? baud)
    {
        if (baud is { } value)
        {
            baudLow.Value = (byte)value;
            baudHigh.Value = (byte)(value >> 8);
            status.Set(BreakSeen);
            status.Clear(WaitForBreak);
        }
        else
        {
            status.Set(SyncError);
        }
    }

    private static bool IdentifierIsValid(int data)
    {
        int Bit(int index) => data >> index & 1;
        return Bit(6) == (Bit(0) ^ Bit(1) ^ Bit(2) ^ Bit(4)) && Bit(7) == (1 ^ Bit(1) ^ Bit(3) ^ Bit(4) ^ Bit(5));
    }

    private byte ReadReceived(bool high)
    {
        if (received.TryPeek(out var oldest))
        {
            last = oldest;
        }
        byte value = high
            ? (byte)((0 < received.Count ? ReceiveComplete : 0) | (overrun ? Overrun : 0) | (last.FrameError ? FrameError : 0)
                | (last.ParityError ? ParityError : 0) | last.Data >> 8)
            : (byte)last.Data;
        if (high == (NineBitsLowFirst == CharacterSize))
        {
            overrun = false;
            if (received.TryDequeue(out _) && held is { } next)
            {
                received.Enqueue(next);
                held = null;
            }
            if (0 == received.Count)
            {
                status.Clear(ReceiveComplete);
            }
        }
        return value;
    }

    private void WriteControlB(byte value)
    {
        bool received = Receives, transmitted = controlB.Has(TransmitterEnable);
        controlB.Value = value;
        if (received && !Receives)
        {
            receiver.Reset();
            this.received.Clear();
            held = null;
            overrun = false;
            status.Clear(ReceiveComplete);
        }
        if (controlB.Has(TransmitterEnable))
        {
            transmitterOn = true;
            if (!transmitted)
            {
                BeginWaiting();
            }
        }
        else if (transmitterOn && !transmitting && null == waiting)
        {
            StopTransmitter();
        }
        ShowPins();
        RunClock();
        FollowLine();
    }

    private void WriteTransmit(byte low)
    {
        if (!status.Has(DataEmpty))
        {
            return;
        }
        waiting = low | transmitHigh.Value << 8;
        status.Clear(DataEmpty);
        BeginWaiting();
    }

    /// <summary>Moves a waiting frame to the shift register when that is free.</summary>
    private void BeginWaiting()
    {
        if (null == waiting || transmitting || !transmitterOn)
        {
            return;
        }
        transmitting = true;
        TakeWaiting();
        if (SynchronousMode == Mode)
        {
            return; // the next edge of XCK begins it
        }
        // An RS-485 driver is on for one bit before the frame.
        bool guard = SpiHost != Mode && controlA.Has(DriveTransmit | DriveDirection);
        ShowPins();
        frameStart = Cpu.Cycles + 1 + (guard ? BitCycles : 0);
        After((long)frameStart - Cpu.Cycles, startFrame);
    }

    private void TakeWaiting()
    {
        frame = SpiHost == Mode ? waiting!.Value & 0xFF : Format.Encode(waiting!.Value);
        waiting = null;
        frameBit = 0;
        status.Set(DataEmpty);
    }

    private void StartFrame()
    {
        if (SpiHost == Mode)
        {
            clockEdges = spiIncoming = 0;
            ShowSpiBit();
            After(HalfClockCycles, clockEdge);
        }
        else
        {
            TransmitEdge();
        }
    }

    /// <summary>The beginning of a bit in the asynchronous modes, or the end of the frame.</summary>
    private void TransmitEdge()
    {
        if (Format.Bits == frameBit)
        {
            frameStart += frameBit * BitCycles;
            if (!EndFrame())
            {
                return;
            }
        }
        PutBit(0 != (frame & 1 << frameBit));
        ++frameBit;
        After((long)Math.Round(frameStart + frameBit * BitCycles) - Cpu.Cycles, transmitEdge);
    }

    /// <summary>Goes on with the frame that waits, or ends the transmission.</summary>
    private bool EndFrame()
    {
        if (null != waiting)
        {
            TakeWaiting();
            return true;
        }
        transmitting = false;
        status.Set(TransmitComplete);
        if (!controlB.Has(TransmitterEnable))
        {
            StopTransmitter();
        }
        ShowPins();
        return false;
    }

    private void StopTransmitter()
    {
        transmitterOn = false;
        pins.Txd.Release();
        pins.Txd.Pin?.MakeInput();
    }

    private void PutBit(bool high)
    {
        if (Infrared != Mode || PulsesOff == transmitPulse.Value)
        {
            SetTxd(high);
            return;
        }
        // A 0 is a pulse, which is low on the pin.
        if (!high)
        {
            SetTxd(false);
            After(Math.Max(1, 0 == transmitPulse.Value ? (long)(BitCycles * 3 / 16) : transmitPulse.Value), () => SetTxd(true));
        }
    }

    private void SetTxd(bool high)
    {
        if (txdLevel == high)
        {
            return;
        }
        txdLevel = high;
        ShowTxd();
        TransmitLevelChanged?.Invoke();
    }

    private void ShowTxd()
    {
        if (transmitterOn)
        {
            pins.Txd.Drive(controlB.Has(OpenDrain) ? XtPinDrive.OpenDrain(txdLevel)
                : controlA.Has(DriveTransmit) ? new XtPinDrive(txdLevel, transmitting) : new XtPinDrive(txdLevel));
        }
        else
        {
            pins.Txd.Release();
        }
    }

    private void ShowPins()
    {
        ShowTxd();
        if (Receives && !controlA.Has(Loopback))
        {
            pins.Rxd.Drive(XtPinDrive.Input);
        }
        else
        {
            pins.Rxd.Release();
        }
        if (controlA.Has(DriveDirection) && transmitterOn)
        {
            pins.Xdir.Drive(new XtPinDrive(transmitting));
        }
        else
        {
            pins.Xdir.Release();
        }
        if (!Synchronous || !transmitterOn && !Receives)
        {
            pins.Xck.Release();
        }
        else if (!clockRuns && 0 == clockEdges)
        {
            pins.Xck.Drive(new XtPinDrive(false));
        }
    }

    /// <summary>Starts or stops the clock that a synchronous host gives all the time.</summary>
    private void RunClock()
    {
        bool runs = SynchronousMode == Mode && DrivesClock && (transmitterOn || Receives);
        if (runs == clockRuns)
        {
            return;
        }
        clockRuns = runs;
        clockEdges = 0;
        if (runs)
        {
            After(HalfClockCycles, clockEdge);
        }
        else
        {
            Cpu.Events.Remove(clockEdge);
        }
    }

    /// <summary>An edge of the clock that this USART makes.</summary>
    private void ClockEdge()
    {
        bool rising = 0 == (clockEdges++ & 1);
        ClockSignal.Level = rising;
        pins.Xck.Drive(new XtPinDrive(rising));
        if (SpiHost == Mode)
        {
            TakeSpiEdge(rising);
            return;
        }
        TakeClockEdge(rising);
        After(HalfClockCycles, clockEdge);
    }

    /// <summary>An edge of the clock that another chip makes.</summary>
    private void FollowClock()
    {
        if (SynchronousMode == Mode && !DrivesClock && (transmitterOn || Receives))
        {
            TakeClockEdge(pins.Xck.Input);
        }
    }

    /// <summary>The synchronous mode: a rising edge begins a bit, and a falling edge samples it.</summary>
    private void TakeClockEdge(bool rising)
    {
        if (!rising)
        {
            if (Receives)
            {
                receiver.SampleClocked(ReceiverInput);
            }
            return;
        }
        if (!transmitting || Format.Bits == frameBit && !EndFrame())
        {
            return;
        }
        SetTxd(0 != (frame & 1 << frameBit));
        ++frameBit;
    }

    private void TakeSpiEdge(bool leading)
    {
        if (leading != controlC.Has(SampleTrailing))
        {
            int bit = clockEdges - 1 >> 1;
            if (pins.Rxd.Input)
            {
                spiIncoming |= controlC.Has(LeastFirst) ? 1 << bit : 0x80 >> bit;
            }
        }
        if (16 > clockEdges)
        {
            if (leading == controlC.Has(SampleTrailing))
            {
                frameBit = clockEdges >> 1;
                ShowSpiBit();
            }
            After(HalfClockCycles, clockEdge);
            return;
        }
        clockEdges = 0;
        if (Receives)
        {
            NoteStart();
            Take(new XtReceivedFrame(spiIncoming, FrameError: false, ParityError: false));
        }
        if (EndFrame())
        {
            StartFrame();
        }
    }

    private void ShowSpiBit() => SetTxd(0 != (frame & (controlC.Has(LeastFirst) ? 1 << frameBit : 0x80 >> frameBit)));

    /// <summary>The level of the wire that the receiver listens to.</summary>
    private bool ReceiverInput => Infrared == Mode && eventControl.Has(1) ? eventInput : controlA.Has(Loopback) ? pins.Txd.Input : pins.Rxd.Input;

    private void FollowLine()
    {
        bool level = ReceiverInput;
        if (Infrared != Mode || PulsesOff == transmitPulse.Value)
        {
            receiver.Line(level);
            return;
        }
        TakePulse(level);
    }

    /// <summary>A pulse, low on the pin, that is long enough makes a bit a 0.</summary>
    private void TakePulse(bool level)
    {
        if (infraredLow == !level)
        {
            return;
        }
        infraredLow = !level;
        infraredAccept ??= () =>
        {
            infraredEnd ??= () => receiver.Line(true);
            Cpu.Events.Remove(infraredEnd);
            receiver.Line(false);
            After((long)BitCycles, infraredEnd);
        };
        if (infraredLow)
        {
            After(Math.Max(1, (int)receivePulse.Value), infraredAccept);
        }
        else
        {
            Cpu.Events.Remove(infraredAccept);
        }
    }
}
