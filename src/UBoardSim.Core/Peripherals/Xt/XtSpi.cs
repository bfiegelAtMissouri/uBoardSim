// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "SPI - Serial Peripheral Interface".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The pins of an SPI.</summary>
public sealed record XtSpiPins(XtSignal Mosi, XtSignal Miso, XtSignal Sck, XtSignal Select);

/// <summary>
/// The serial peripheral interface (SPIn), bit by bit on its pins, as host and as client, in the normal and the buffer mode.
/// </summary>
public sealed class XtSpi : XtPeripheral
{
    private const byte LeastFirst = 0x40, Host = 0x20, DoubleSpeed = 0x10, Enable = 0x01;
    private const byte BufferMode = 0x80, FirstWriteShifts = 0x40, IgnoreSelect = 0x04, ClockIdlesHigh = 0x02, SampleTrailing = 0x01;
    private const byte InterruptEnable = 0x01;

    // INTFLAGS in the normal mode, then in the buffer mode
    private const byte Transferred = 0x80, Collision = 0x40;
    private const byte Received = 0x80, AllSent = 0x40, BufferEmpty = 0x20, HostLost = 0x10, Overrun = 0x01;

    /// <summary>The bytes that the buffer mode keeps for the program.</summary>
    private const int ReceiveDepth = 2;

    private static readonly int[] Divisions = [4, 16, 64, 128];

    private readonly AvrRegister controlA, controlB, flags;
    private readonly XtSpiPins pins;
    private readonly Action hostEdge;
    private readonly Queue<byte> received = new();
    private byte? waiting;
    private byte shift, incoming, lastReceived;

    /// <summary>The bits taken in of the current byte, and the edges of SCK since its start.</summary>
    private int bits, edges;
    private bool transferring, flagsRead;

    /// <summary>Whether the client's shift register holds a byte of the program's that is still to go.</summary>
    private bool loaded;

    public XtSpi(XtSystem system, int address, ClockDomain domain, int vector, XtSpiPins pins)
        : base(system, address, domain)
    {
        this.pins = pins;
        hostEdge = HostEdge;
        controlA = Register(0x00, 0x77);
        controlB = Register(0x01, 0xC7);
        var enables = Register(0x02, 0xF1);
        flags = Register(0x03, 0xF1);
        var data = Register(0x04);
        ClockSignal = new XtEventSignal(Cpu, synchronous: true);
        controlA.OnWrite(value =>
        {
            bool wasEnabled = Enabled;
            controlA.Value = value;
            if (wasEnabled && !Enabled || !IsHost && transferring && edges == 0)
            {
                Abandon();
            }
            ShowPins();
            CheckHostSelect();
        });
        controlB.OnWrite(value =>
        {
            controlB.Value = value;
            if (Buffered)
            {
                NoteBuffer();
            }
            ShowPins();
            CheckHostSelect();
        });
        flags.OnRead(() =>
        {
            flagsRead = flags.Has(Transferred | Collision);
            return flags.Value;
        });
        flags.OnWrite((value, mask) => flags.Value &= (byte)~(value & mask & (Buffered ? Received | AllSent | HostLost | Overrun : Transferred | Collision)));
        data.OnRead(ReadData);
        data.OnWrite(WriteData);
        pins.Sck.InputChanged += ClientEdge;
        pins.Select.InputChanged += SelectChanged;
        system.Interrupts.Add(vector,
            () => Buffered ? 0 != (flags.Value & enables.Value & 0xF0) : enables.Has(InterruptEnable) && flags.Has(Transferred),
            flags, enables, controlB);
        system.Interrupts.OnTaken(vector, () =>
        {
            if (!Buffered)
            {
                flags.Clear(Transferred);
            }
        });
    }

    /// <summary>The host's SCK, for the event system.</summary>
    public XtEventSignal ClockSignal { get; }

    /// <summary>MOSI and SCK as host, which the CCL can take.</summary>
    public bool HostDataLevel => Enabled && IsHost && NextOut;

    public bool ClockLevel { get; private set; }

    /// <summary>Raised when one of the two changes.</summary>
    public event Action? LevelsChanged;

    public override void Reset()
    {
        received.Clear();
        waiting = null;
        shift = incoming = lastReceived = 0;
        bits = edges = 0;
        transferring = flagsRead = loaded = false;
        ClockSignal.Level = false;
        ShowPins();
    }

    private bool Enabled => controlA.Has(Enable);

    private bool IsHost => controlA.Has(Host);

    private bool Buffered => controlB.Has(BufferMode);

    private bool Selected => Enabled && !IsHost && !pins.Select.Input;

    private int HalfPeriod => Divisions[controlA.Value >> 1 & 3] / (controlA.Has(DoubleSpeed) ? 4 : 2);

    private bool NextOut => 0 != (shift & (controlA.Has(LeastFirst) ? 0x01 : 0x80));

    private byte ReadData()
    {
        if (!Buffered)
        {
            ClearReadFlags();
            return lastReceived;
        }
        flags.Clear(Overrun);
        if (received.TryDequeue(out byte value))
        {
            lastReceived = value;
        }
        if (0 == received.Count)
        {
            flags.Clear(Received);
        }
        return lastReceived;
    }

    private void ClearReadFlags()
    {
        if (flagsRead)
        {
            flags.Clear(Transferred | Collision);
            flagsRead = false;
        }
    }

    private void WriteData(byte value)
    {
        if (!Buffered)
        {
            ClearReadFlags();
            if (transferring)
            {
                flags.Set(Collision);
            }
            else
            {
                Load(value);
            }
            return;
        }
        if (IsHost ? !transferring && Enabled : controlB.Has(FirstWriteShifts) && Enabled && pins.Select.Input && !loaded)
        {
            Load(value);
        }
        else if (null == waiting)
        {
            waiting = value;
            NoteBuffer();
        }
    }

    /// <summary>Puts a byte in the shift register, which the host begins to send.</summary>
    private void Load(byte value)
    {
        shift = value;
        loaded = true;
        if (IsHost && Enabled)
        {
            transferring = true;
            bits = edges = 0;
            ShowPins();
            After(HalfPeriod, hostEdge);
        }
        else
        {
            ShowPins();
        }
    }

    private void NoteBuffer()
    {
        if (null == waiting)
        {
            flags.Set(BufferEmpty);
        }
        else
        {
            flags.Clear(BufferEmpty);
        }
    }

    private void HostEdge()
    {
        bool leading = 0 == (edges & 1);
        ClockLevel = leading != controlB.Has(ClockIdlesHigh);
        pins.Sck.Drive(new XtPinDrive(ClockLevel));
        LevelsChanged?.Invoke();
        ClockSignal.Level = leading;
        TakeEdge(leading);
        if (16 == edges)
        {
            FinishByte();
        }
        else
        {
            After(HalfPeriod, hostEdge);
        }
    }

    private void ClientEdge()
    {
        if (!Selected)
        {
            return;
        }
        bool leading = pins.Sck.Input != controlB.Has(ClockIdlesHigh);
        if (leading != (0 == (edges & 1)))
        {
            return;
        }
        transferring = true;
        TakeEdge(leading);
        if (16 == edges)
        {
            FinishByte();
        }
    }

    /// <summary>An edge of SCK: one of the two in a bit samples the input, and the other puts the next bit out.</summary>
    private void TakeEdge(bool leading)
    {
        ++edges;
        if (leading != controlB.Has(SampleTrailing))
        {
            bool level = (IsHost ? pins.Miso : pins.Mosi).Input;
            incoming = controlA.Has(LeastFirst) ? (byte)(incoming >> 1 | (level ? 0x80 : 0)) : (byte)(incoming << 1 | (level ? 1 : 0));
            ++bits;
        }
        else if (0 < bits && 8 > bits)
        {
            shift = controlA.Has(LeastFirst) ? (byte)(shift >> 1) : (byte)(shift << 1);
            ShowData();
        }
        else if (0 == bits)
        {
            ShowData();
        }
    }

    private void FinishByte()
    {
        transferring = loaded = false;
        bits = edges = 0;
        // The register now holds what came in, which a client with nothing to send sends back.
        shift = incoming;
        if (!Buffered)
        {
            lastReceived = incoming;
            flags.Set(Transferred);
        }
        else
        {
            if (ReceiveDepth > received.Count)
            {
                received.Enqueue(incoming);
            }
            else
            {
                flags.Set(Overrun);
            }
            flags.Set(Received);
            if (waiting is { } next)
            {
                waiting = null;
                NoteBuffer();
                Load(next);
                return;
            }
            flags.Set(AllSent);
        }
        if (!IsHost && !controlB.Has(SampleTrailing))
        {
            ShowData();
        }
    }

    private void Abandon()
    {
        Cpu.Events.Remove(hostEdge);
        transferring = loaded = false;
        bits = edges = 0;
        ClockSignal.Level = false;
    }

    private void SelectChanged()
    {
        if (!Enabled)
        {
            return;
        }
        if (IsHost)
        {
            CheckHostSelect();
            return;
        }
        // High resets the client's state, and what it was receiving is lost.
        transferring = false;
        bits = edges = 0;
        ShowPins();
    }

    /// <summary>A low SS takes the bus from a host that has not set SSD, where the pin is an input.</summary>
    private void CheckHostSelect()
    {
        if (Enabled && IsHost && !controlB.Has(IgnoreSelect) && pins.Select.Pin is { PortDrives: false } && !pins.Select.Input)
        {
            controlA.Clear(Host);
            Abandon();
            flags.Set(Buffered ? HostLost : Transferred);
            ShowPins();
        }
    }

    private void ShowData()
    {
        if (IsHost)
        {
            pins.Mosi.Drive(new XtPinDrive(NextOut));
            LevelsChanged?.Invoke();
        }
        else
        {
            pins.Miso.Drive(new XtPinDrive(NextOut, Selected ? null : false));
        }
    }

    /// <summary>Takes the pins that the mode needs, or leaves them all to the port.</summary>
    private void ShowPins()
    {
        if (!Enabled)
        {
            foreach (var pin in (XtSignal[])[pins.Mosi, pins.Miso, pins.Sck, pins.Select])
            {
                pin.Release();
            }
            return;
        }
        if (IsHost)
        {
            pins.Miso.Drive(XtPinDrive.Input);
            pins.Select.Release();
            if (0 == (edges & 1))
            {
                pins.Sck.Drive(new XtPinDrive(controlB.Has(ClockIdlesHigh)));
            }
        }
        else
        {
            pins.Mosi.Drive(XtPinDrive.Input);
            pins.Sck.Drive(XtPinDrive.Input);
            pins.Select.Drive(XtPinDrive.Input);
        }
        ShowData();
    }
}
