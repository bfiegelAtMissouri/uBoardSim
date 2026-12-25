// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/usb_otg.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara,
// MIT License.

using UBoardSim.Esp32.Usb;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The USB-OTG controller (a Synopsys DWC2 core, full speed, 7 endpoints of which 5 IN) in device mode. With its internal
/// DMA, as CircuitPython's TinyUSB drives it, endpoint buffers move between the bus and SRAM; UsbOtg.Fifo.cs has the FIFOs that
/// Arduino's uses instead. A host attached through <see cref="Host"/> sees the cable when the core has the internal PHY, VBUS is
/// valid and the program has enabled the pull-up.
/// </summary>
public sealed partial class UsbOtg : EspDevice, IUsbFunction
{
    const uint Gsnpsid = 0x4F54_400A;
    static readonly uint[] Ghwcfg = [0, 0x224D_D930, 0x00C8_04B5, 0xD3F0_A030];
    const int Endpoints = 7, InEndpoints = 5, TransferBits = 16, PacketBits = 7;
    const uint FifoWords = 256, TxFifoWords = 256;

    // Register offsets.
    const uint GOTGCTL = 0x000, GOTGINT = 0x004, GAHBCFG = 0x008, GUSBCFG = 0x00C, GRSTCTL = 0x010, GINTSTS = 0x014,
        GINTMSK = 0x018, GRXSTSR = 0x01C, GRXSTSP = 0x020, GRXFSIZ = 0x024, GNPTXFSIZ = 0x028, GNPTXSTS = 0x02C,
        GSNPSID = 0x040, GHWCFG1 = 0x044, GDFIFOCFG = 0x05C, DIEPTXF1 = 0x104, DCFG = 0x800, DCTL = 0x804, DSTS = 0x808,
        DIEPMSK = 0x810, DOEPMSK = 0x814, DAINT = 0x818, DAINTMSK = 0x81C, DIEPEMPMSK = 0x834, DEACHINT = 0x838,
        DIEP0 = 0x900, DOEP0 = 0xB00, EpStride = 0x20, PCGCCTL = 0xE00;
    const uint EPCTL = 0x00, EPINT = 0x08, EPTSIZ = 0x10, EPDMA = 0x14, DTXFSTS = 0x18;

    // GOTGCTL.
    const uint AValidOverrideEnable = 1u << 4, AValidOverrideValue = 1u << 5, BValidOverrideEnable = 1u << 6,
        BValidOverrideValue = 1u << 7, ConnectorIdStatus = 1u << 16, ASessionValid = 1u << 18, OtgVersion = 1u << 20;
    const uint GotgctlWritable = 0x1FFE | 1u << 15 | OtgVersion;
    const uint SessionEndDetected = 1u << 2;
    const uint GlobalInterruptEnable = 1u << 0;
    // GUSBCFG.
    const uint GusbcfgKept = 1u << 3 | 1u << 4 | 1u << 5 | 1u << 6 | 1u << 7 | 1u << 15;
    const uint ForceHostMode = 1u << 29;
    // GRSTCTL.
    const uint CoreSoftReset = 1u << 0, TxFifoNumber = 0x1Fu << 6, AhbIdle = 1u << 31;
    // GINTSTS.
    const uint OtgInterrupt = 1u << 2, StartOfFrame = 1u << 3, GlobalInNakEffective = 1u << 6,
        GlobalOutNakEffective = 1u << 7, EarlySuspend = 1u << 10, UsbSuspend = 1u << 11, UsbReset = 1u << 12,
        EnumerationDone = 1u << 13, InEndpointInterrupt = 1u << 18, OutEndpointInterrupt = 1u << 19,
        ResetDetected = 1u << 23, SessionRequest = 1u << 30, Wakeup = 1u << 31;
    const uint GintstsWriteOneToClear = 1u << 1 | StartOfFrame | 0x3Fu << 10 | 0xFu << 20 | 0xFu << 28;
    // DCFG and DCTL.
    const uint DeviceSpeed = 3;
    const uint RemoteWakeupSignal = 1u << 0, SoftDisconnect = 1u << 1, GlobalInNakStatus = 1u << 2,
        GlobalOutNakStatus = 1u << 3, SetGlobalInNak = 1u << 7, ClearGlobalInNak = 1u << 8, SetGlobalOutNak = 1u << 9,
        ClearGlobalOutNak = 1u << 10, PowerOnProgrammingDone = 1u << 11;
    const uint DctlWritable = RemoteWakeupSignal | SoftDisconnect | 7u << 4 | PowerOnProgrammingDone | 3u << 13 | 7u << 15;
    // DIEPCTL and DOEPCTL.
    const uint MaxPacketSize = 0x7FF, ActiveEndpoint = 1u << 15, NakStatus = 1u << 17, EndpointType = 3u << 18,
        Snoop = 1u << 20, Stall = 1u << 21, TxFifo = 0xFu << 22, ClearNak = 1u << 26, SetNak = 1u << 27,
        SetData0 = 1u << 28, SetData1 = 1u << 29, Disable = 1u << 30, Enable = 1u << 31, Isochronous = 1u << 18;
    // DIEPINT and DOEPINT.
    const uint TransferComplete = 1u << 0, Disabled = 1u << 1, AhbError = 1u << 2, SetupDone = 1u << 3,
        OutTokenEndpointDisabled = 1u << 4, InNakEffective = 1u << 6, BackToBackSetup = 1u << 6,
        TxFifoEmpty = 1u << 7, Babble = 1u << 12, NakInterrupt = 1u << 13, SetupPacketReceived = 1u << 15;
    const int SetupCountShift = 29, PacketCountShift = 19;

    struct Endpoint
    {
        public uint Control, Interrupt, TransferSize, DmaAddress;
        public bool Data1;
    }

    uint gotgctl, gotgint, gahbcfg, gusbcfg, grstctl, gintsts, gintmsk, grxfsiz, gnptxfsiz, gdfifocfg, pcgcctl;
    readonly uint[] dieptxf = new uint[15];
    uint dcfg, dctl, diepmsk, doepmsk, daintmsk, diepempmsk;
    Endpoint[] epIn = new Endpoint[16], epOut = new Endpoint[16];
    RegRam other = new();
    bool vbus, suspended, setupPhase, pullupSeen, held, phy;
    byte[]? setupStash;
    UsbSpeed? speed;
    ulong? sofSince;
    ulong sofAck, frame, now;

    /// <summary>The host side of the cable, or null if nothing is plugged in.</summary>
    public UsbHostPort? Host { get; private set; }

    /// <summary>Link or host work is due: the chip runs <see cref="Run"/>.</summary>
    public bool Pending { get; private set; }

    public UsbOtg()
    {
        SetSpeed(null);
        ResetRegisters();
    }

    public void Attach(UsbHostPort host)
    {
        Host = host;
        host.PlugInto(new UsbLink(Esp32S3Peripherals.CpuHz, now));
        pullupSeen = false;
        NotifyPullup();
        Pending = true;
    }

    /// <summary>Pulls the cable out: the bus falls idle, which the controller reports as a suspend after 3 ms.</summary>
    public void Detach()
    {
        if (Host is not { Link: { } link } host || host is PulledCable) return;
        host.Unplugged();
        Host = new PulledCable();
        Host.PlugInto(link);
        Pending = true;
    }

    void ResetRegisters()
    {
        gusbcfg = 5u << 10;
        dcfg = 0;
        dctl = SoftDisconnect;
        pcgcctl = 0;
        SoftReset();
        grstctl = AhbIdle;
        grxfsiz = FifoWords;
        gnptxfsiz = TxFifoWords << 16 | FifoWords;
        for (int n = 0; dieptxf.Length > n; ++n) dieptxf[n] = TxFifoWords << 16 | (FifoWords + TxFifoWords * (uint)(n + 1));
        gdfifocfg = FifoWords << 16 | FifoWords;
        other = new RegRam();
        NotifyPullup();
    }

    void SoftReset()
    {
        gotgctl = 0;
        gotgint = 0;
        gahbcfg = 0;
        gusbcfg &= GusbcfgKept | 0xFu << 10;
        gintsts = 0;
        gintmsk = 0;
        dcfg &= DeviceSpeed;
        dctl &= SoftDisconnect;
        diepmsk = doepmsk = daintmsk = diepempmsk = 0;
        epIn = new Endpoint[16];
        epOut = new Endpoint[16];
        epIn[0].Control = ActiveEndpoint;
        epOut[0].Control = ActiveEndpoint;
        setupPhase = false;
        setupStash = null;
        ClearFifos();
    }

    /// <summary>The SYSTEM reset line of the controller (PERIP_RST_EN0 bit 23).</summary>
    public void SetReset(bool asserted)
    {
        if (asserted && !held) ResetRegisters();
        held = asserted;
    }

    /// <summary>Whether the internal PHY connects the core to the cable.</summary>
    public void SetPhy(bool on)
    {
        if (on == phy) return;
        phy = on;
        NotifyPullup();
    }

    void SetSpeed(UsbSpeed? value)
    {
        speed = value;
        ulong ns = UsbSpeed.High == value ? 125_000u : 1_000_000u;
        frame = Math.Max(1, (ulong)((UInt128)ns * Esp32S3Peripherals.CpuHz / 1_000_000_000));
    }

    bool BValid => 0 != (gotgctl & BValidOverrideEnable) ? 0 != (gotgctl & BValidOverrideValue) : vbus;

    public bool Pullup => phy && BValid && 0 == (gusbcfg & ForceHostMode) && 0 == (dctl & SoftDisconnect);

    void NotifyPullup()
    {
        bool p = Pullup;
        if (p == pullupSeen || Host?.Link is not { } link) return;
        pullupSeen = p;
        link.DevicePullup(now, p);
        Pending = true;
    }

    bool SofDue
    {
        get
        {
            if (sofSince is not ulong since) return false;
            ulong last = now / frame * frame;
            return last >= since && last > sofAck;
        }
    }

    int MaxPacket(int ep, bool output)
    {
        if (0 == ep) return new[] { 64, 32, 16, 8 }[epIn[0].Control & 3];
        return (int)((output ? epOut[ep].Control : epIn[ep].Control) & MaxPacketSize);
    }

    static uint TransferMask(int ep) => 0 == ep ? 0x7Fu : (1u << TransferBits) - 1;

    static uint PacketMask(int ep, bool output) => 0 == ep ? (output ? 1u : 3u) : (1u << PacketBits) - 1;

    (uint Bytes, uint Packets) TransferSize(int ep, bool output)
    {
        uint t = output ? epOut[ep].TransferSize : epIn[ep].TransferSize;
        return (t & TransferMask(ep), (t >> PacketCountShift) & PacketMask(ep, output));
    }

    void SetTransferSize(int ep, bool output, uint bytes, uint packets)
    {
        uint xm = TransferMask(ep), pm = PacketMask(ep, output);
        ref Endpoint e = ref output ? ref epOut[ep] : ref epIn[ep];
        e.TransferSize = (e.TransferSize & ~(xm | pm << PacketCountShift)) | (bytes & xm) | (packets & pm) << PacketCountShift;
    }

    int TxFifoBytes(int ep)
    {
        int n = 0 == ep ? 0 : (int)((epIn[ep].Control & TxFifo) >> 22);
        uint f = 0 == n ? gnptxfsiz : dieptxf[n - 1];
        return (int)(f >> 16) * 4;
    }

    uint Daint()
    {
        uint v = 0;
        for (int n = 0; Endpoints > n; ++n)
        {
            uint i = epIn[n].Interrupt;
            if (0 != (i & diepmsk & 0x7F7F) || (!UsesDma && 0 != (diepempmsk & (1u << n)) && TransmitFifoEmpty(n))) v |= 1u << n;
            if (0 != (epOut[n].Interrupt & doepmsk & 0xFFFF)) v |= 1u << (16 + n);
        }
        return v;
    }

    uint GintstsNow()
    {
        uint v = gintsts & GintstsWriteOneToClear;
        if (0 != gotgint) v |= OtgInterrupt;
        if (0 < received.Count) v |= ReceiveFifoNotEmpty;
        if (0 != (dctl & GlobalInNakStatus)) v |= GlobalInNakEffective;
        if (0 != (dctl & GlobalOutNakStatus)) v |= GlobalOutNakEffective;
        uint d = Daint() & daintmsk;
        if (0 != (d & 0xFFFF)) v |= InEndpointInterrupt;
        if (0 != (d >> 16)) v |= OutEndpointInterrupt;
        if (SofDue) v |= StartOfFrame;
        return v;
    }

    public override ulong InterruptSources =>
        0 != (gahbcfg & GlobalInterruptEnable) && 0 != (GintstsNow() & gintmsk) ? 1ul : 0ul;

    uint Dsts()
    {
        uint speedField = speed switch { UsbSpeed.Full => 3u, _ => 0u };
        uint frameNumber = sofSince is ulong s && now >= s ? (uint)((now / frame) & 0x3FFF) : 0;
        return (suspended ? 1u : 0) | speedField << 1 | frameNumber << 8;
    }

    void WriteEndpointControl(int ep, bool output, uint v)
    {
        ref Endpoint e = ref output ? ref epOut[ep] : ref epIn[ep];
        uint old = e.Control;
        uint writable = (ep, output) switch
        {
            (0, false) => 3 | Stall | TxFifo,
            (0, true) => Snoop | Stall,
            (_, false) => MaxPacketSize | ActiveEndpoint | EndpointType | Stall | TxFifo,
            _ => MaxPacketSize | ActiveEndpoint | EndpointType | Snoop | Stall,
        };
        uint control = (old & ~writable) | (v & writable);
        if (0 == ep) control |= old & Stall;
        if (0 != (v & SetNak))
        {
            control |= NakStatus;
            if (!output) e.Interrupt |= InNakEffective;
        }
        if (0 != (v & ClearNak)) control &= ~NakStatus;
        if (0 != (v & SetData0)) e.Data1 = false;
        if (0 != (v & SetData1)) e.Data1 = true;
        if (0 != (v & Enable)) control |= Enable;
        if (0 != (v & Disable) && 0 != (old & Enable) && !(output && 0 == ep)) control |= Disable;
        if (0 == ep) control |= ActiveEndpoint;
        e.Control = control & ~(SetNak | ClearNak | SetData0 | SetData1);
        FinishDisable(ep, output);
    }

    void FinishDisable(int ep, bool output)
    {
        bool globalOutNak = 0 != (dctl & GlobalOutNakStatus);
        ref Endpoint e = ref output ? ref epOut[ep] : ref epIn[ep];
        if (0 == (e.Control & Disable)) return;
        if (output ? globalOutNak : 0 != (e.Control & NakStatus))
        {
            e.Control &= ~(Enable | Disable);
            e.Interrupt |= Disabled;
        }
    }

    void WriteResetControl(uint v)
    {
        // Core versions before 4.20a clear CSRST when the reset is done, which here is at once.
        if (0 != (v & CoreSoftReset) && 0 == (grstctl & CoreSoftReset))
        {
            SoftReset();
            NotifyPullup();
        }
        FlushFifos(v);
        grstctl = (v & TxFifoNumber) | AhbIdle;
    }

    void WriteDeviceControl(uint v)
    {
        uint d = (dctl & (GlobalInNakStatus | GlobalOutNakStatus)) | (v & DctlWritable);
        if (0 != (v & SetGlobalInNak)) d |= GlobalInNakStatus;
        if (0 != (v & ClearGlobalInNak)) d &= ~GlobalInNakStatus;
        if (0 != (v & SetGlobalOutNak)) d |= GlobalOutNakStatus;
        if (0 != (v & ClearGlobalOutNak)) d &= ~GlobalOutNakStatus;
        dctl = d;
        if (0 != (d & GlobalOutNakStatus))
            for (int n = 1; Endpoints > n; ++n) FinishDisable(n, true);
        NotifyPullup();
    }

    void DeliverSetup(IUsbDmaMemory memory, byte[] packet)
    {
        ref Endpoint o = ref epOut[0];
        uint count = (o.TransferSize >> SetupCountShift) & 3;
        uint at = o.DmaAddress;
        if (0 == count)
        {
            o.Interrupt |= BackToBackSetup;
            at -= 8;
        }
        if (!memory.Write(at, packet))
        {
            o.Interrupt |= AhbError;
            return;
        }
        if (0 < count)
        {
            o.DmaAddress += 8;
            o.TransferSize = (o.TransferSize & ~(3u << SetupCountShift)) | (count - 1) << SetupCountShift;
        }
        o.Interrupt |= SetupPacketReceived;
    }

    bool EndSetupPhase(IUsbDmaMemory memory)
    {
        if (!setupPhase) return true;
        if (!UsesDma)
        {
            if (!ReceiveFifoHas(1)) return false;
            setupPhase = false;
            Receive(0, SetupComplete, false, []);
            epOut[0].Control &= ~Enable;
            return true;
        }
        if (setupStash is { } packet)
        {
            if (0 == (epOut[0].Control & Enable)) return false;
            setupStash = null;
            DeliverSetup(memory, packet);
        }
        setupPhase = false;
        epOut[0].Interrupt |= SetupDone;
        epOut[0].Control &= ~Enable;
        return true;
    }

    // The device side of the cable.

    public void Vbus(ulong time, bool on)
    {
        if (on && !vbus) gintsts |= SessionRequest;
        if (!on && vbus)
        {
            gotgint |= SessionEndDetected;
            SetSpeed(null);
            sofSince = null;
            suspended = false;
        }
        vbus = on;
    }

    public UsbSpeed SpeedCapability => UsbSpeed.Full;

    public void BusReset(ulong time)
    {
        if (suspended) gintsts |= ResetDetected;
        gintsts |= UsbReset;
        suspended = false;
        sofSince = null;
        setupPhase = false;
        setupStash = null;
        for (int n = 0; 16 > n; ++n)
        {
            epIn[n].Control &= ~ActiveEndpoint;
            epOut[n].Control &= ~ActiveEndpoint;
        }
        epIn[0].Control |= ActiveEndpoint;
        epOut[0].Control |= ActiveEndpoint;
    }

    public void Enumerated(ulong time, UsbSpeed value)
    {
        SetSpeed(value);
        gintsts |= EnumerationDone;
    }

    public void BusEvent(ulong time, UsbBusEvent busEvent)
    {
        switch (busEvent)
        {
            case UsbBusEvent.SofStart: sofSince = time; sofAck = time; break;
            case UsbBusEvent.SofStop: sofSince = null; break;
            case UsbBusEvent.EarlySuspend: gintsts |= EarlySuspend; break;
            case UsbBusEvent.Suspend: gintsts |= UsbSuspend; suspended = true; break;
            case UsbBusEvent.Resume: gintsts |= Wakeup; suspended = false; break;
        }
    }

    public void Setup(IUsbDmaMemory memory, byte[] packet)
    {
        epIn[0].Control = (epIn[0].Control & ~Stall) | NakStatus;
        epOut[0].Control = (epOut[0].Control & ~Stall) | NakStatus;
        epIn[0].Data1 = true;
        epOut[0].Data1 = true;
        setupPhase = true;
        if (!UsesDma)
        {
            transmitting[0].Clear();
            uint count = (epOut[0].TransferSize >> SetupCountShift) & 3;
            epOut[0].TransferSize = (epOut[0].TransferSize & ~(3u << SetupCountShift)) | (0 < count ? count - 1 : 0) << SetupCountShift;
            Receive(0, SetupData, false, packet);
            return;
        }
        if (0 != (epOut[0].Control & Enable)) DeliverSetup(memory, packet);
        else setupStash = packet;
    }

    public UsbInReply TokenIn(IUsbDmaMemory memory, byte endpoint, int max)
    {
        int n = endpoint & 15;
        if (0 == n && !EndSetupPhase(memory)) return UsbInReply.Nak;
        if (InEndpoints <= n) return UsbInReply.Nak;
        var e = epIn[n];
        if (0 != (e.Control & Stall)) return UsbInReply.Stall;
        var (bytes, packets) = TransferSize(n, false);
        int mps = MaxPacket(n, false);
        if (0 == (e.Control & Enable) || 0 != (e.Control & NakStatus) || 0 != (dctl & GlobalInNakStatus) || 0 == packets
            || TxFifoBytes(n) < Math.Min(mps, (int)bytes))
        {
            epIn[n].Interrupt |= NakInterrupt;
            return UsbInReply.Nak;
        }
        byte[] data;
        if (UsesDma)
        {
            data = new byte[Math.Min(Math.Min((int)bytes, mps), max)];
            if (0 < data.Length && !memory.Read(e.DmaAddress, data))
            {
                epIn[n].Interrupt |= AhbError;
                return UsbInReply.Nak;
            }
            epIn[n].DmaAddress += (uint)data.Length;
            bytes -= (uint)data.Length;
        }
        else if (TakeTransmitted(n, bytes, Math.Min(mps, max)) is { } written)
        {
            data = written;
        }
        else
        {
            epIn[n].Interrupt |= NakInterrupt;
            return UsbInReply.Nak;
        }
        bool pid = e.Data1;
        if (Isochronous != (epIn[n].Control & EndpointType)) epIn[n].Data1 = !epIn[n].Data1;
        SetTransferSize(n, false, bytes, packets - 1);
        if (1 == packets)
        {
            epIn[n].Interrupt |= TransferComplete;
            epIn[n].Control &= ~Enable;
        }
        return new UsbInReply(UsbHandshake.Ack, data, pid);
    }

    public UsbHandshake TokenOut(IUsbDmaMemory memory, byte endpoint, bool data1, ReadOnlySpan<byte> data)
    {
        int n = endpoint & 15;
        if (0 == n && !EndSetupPhase(memory)) return UsbHandshake.Nak;
        if (Endpoints <= n) return UsbHandshake.Nak;
        var e = epOut[n];
        if (0 != (e.Control & Stall)) return UsbHandshake.Stall;
        var (bytes, packets) = TransferSize(n, true);
        if (0 == (e.Control & Enable) || 0 != (e.Control & NakStatus) || 0 != (dctl & GlobalOutNakStatus) || 0 == packets)
        {
            epOut[n].Interrupt |= NakInterrupt;
            if (0 == n && 0 == (e.Control & Enable)) epOut[n].Interrupt |= OutTokenEndpointDisabled;
            return UsbHandshake.Nak;
        }
        // A packet with the wrong PID is a retransmission: acknowledged and dropped.
        if (Isochronous != (e.Control & EndpointType) && data1 != e.Data1) return UsbHandshake.Ack;
        int mps = MaxPacket(n, true);
        int length = Math.Min(data.Length, (int)bytes);
        if (!UsesDma && !ReceiveFifoHas(2 + (length + 3) / 4))
        {
            epOut[n].Interrupt |= NakInterrupt;
            return UsbHandshake.Nak;
        }
        if (!UsesDma) Receive(n, OutData, data1, data[..length].ToArray());
        else if (0 < length && !memory.Write(e.DmaAddress, data[..length]))
        {
            epOut[n].Interrupt |= AhbError;
            return UsbHandshake.Nak;
        }
        ref Endpoint x = ref epOut[n];
        if (data.Length > length) x.Interrupt |= Babble;
        x.DmaAddress += (uint)length;
        if (Isochronous != (x.Control & EndpointType)) x.Data1 = !x.Data1;
        SetTransferSize(n, true, bytes - (uint)length, packets - 1);
        if (1 == packets || data.Length < mps)
        {
            if (UsesDma) epOut[n].Interrupt |= TransferComplete;
            else Receive(n, OutComplete, data1, []);
            epOut[n].Control = (epOut[n].Control & ~Enable) | NakStatus;
        }
        return UsbHandshake.Ack;
    }

    // The register block.

    static (int Endpoint, bool Output, uint Register)? EndpointRegister(uint offset) => offset switch
    {
        >= 0x900 and <= 0xAFF => ((int)((offset - DIEP0) / EpStride), false, offset & 0x1F),
        >= 0xB00 and <= 0xCFF => ((int)((offset - DOEP0) / EpStride), true, offset & 0x1F),
        _ => null,
    };

    public override uint Read(uint offset)
    {
        if (EndpointRegister(offset) is var (n, output, r))
        {
            if (n >= (output ? Endpoints : InEndpoints)) return 0;
            var e = output ? epOut[n] : epIn[n];
            return r switch
            {
                EPCTL when 0 == n && output => (e.Control & ~3u) | (epIn[0].Control & 3),
                EPCTL => e.Control | (0 < n && e.Data1 ? 1u << 16 : 0),
                EPINT => e.Interrupt | (!output && (UsesDma || TransmitFifoEmpty(n)) ? TxFifoEmpty : 0),
                EPTSIZ => e.TransferSize,
                EPDMA => e.DmaAddress,
                DTXFSTS when !output => (uint)TransmitFifoSpace(n),
                _ => 0,
            };
        }
        return offset switch
        {
            GOTGCTL => (gotgctl & GotgctlWritable) | ConnectorIdStatus | (BValid ? 1u << 19 : 0)
                | (0 != (gotgctl & AValidOverrideEnable) && 0 != (gotgctl & AValidOverrideValue) ? ASessionValid : 0),
            GOTGINT => gotgint,
            GAHBCFG => gahbcfg,
            GUSBCFG => gusbcfg,
            GRSTCTL => grstctl,
            GINTSTS => GintstsNow(),
            GINTMSK => gintmsk,
            GRXSTSR => PeekReceived(),
            GRXSTSP => PopReceived(),
            GRXFSIZ => grxfsiz,
            GNPTXFSIZ => gnptxfsiz,
            GNPTXSTS => 4u << 16 | gnptxfsiz >> 16,
            GSNPSID => Gsnpsid,
            >= GHWCFG1 and <= 0x050 => Ghwcfg[(offset - GHWCFG1) / 4],
            GDFIFOCFG => gdfifocfg,
            >= DIEPTXF1 and <= 0x13C => (offset - DIEPTXF1) / 4 + 1 < InEndpoints ? dieptxf[(offset - DIEPTXF1) / 4] : 0,
            DCFG => dcfg,
            DCTL => dctl,
            DSTS => Dsts(),
            DIEPMSK => diepmsk,
            DOEPMSK => doepmsk,
            DAINT => Daint(),
            DAINTMSK => daintmsk,
            DIEPEMPMSK => diepempmsk,
            DEACHINT => 0,
            PCGCCTL => pcgcctl,
            _ => other.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (held) return WriteEffect.None;
        if (EndpointRegister(offset) is var (n, output, r))
        {
            if (n >= (output ? Endpoints : InEndpoints)) return WriteEffect.None;
            switch (r)
            {
                case EPCTL: WriteEndpointControl(n, output, value); break;
                case EPINT:
                    if (output) epOut[n].Interrupt &= ~value;
                    else epIn[n].Interrupt &= ~value;
                    break;
                case EPTSIZ:
                {
                    uint upper = 0 == n && !output ? 0 : 3u << 29;
                    if (output) epOut[n].TransferSize = value & upper;
                    else epIn[n].TransferSize = value & upper;
                    SetTransferSize(n, output, value, value >> PacketCountShift);
                    break;
                }
                case EPDMA:
                    if (output) epOut[n].DmaAddress = value;
                    else epIn[n].DmaAddress = value;
                    break;
            }
            Pending |= null != Host;
            return WriteEffect.None;
        }
        switch (offset)
        {
            case GOTGCTL: gotgctl = value & GotgctlWritable; NotifyPullup(); break;
            case GOTGINT: gotgint &= ~value; break;
            case GAHBCFG: gahbcfg = value & 0x01E0_01BF; break;
            case GUSBCFG: gusbcfg = value; NotifyPullup(); break;
            case GRSTCTL: WriteResetControl(value); break;
            case GINTSTS:
                gintsts &= ~(value & GintstsWriteOneToClear);
                if (0 != (value & StartOfFrame)) sofAck = now;
                break;
            case GINTMSK: gintmsk = value; break;
            case GRXFSIZ: grxfsiz = value & 0xFFFF; break;
            case GNPTXFSIZ: gnptxfsiz = value; break;
            case GDFIFOCFG: gdfifocfg = value; break;
            case >= DIEPTXF1 and <= 0x13C:
                if ((offset - DIEPTXF1) / 4 + 1 < InEndpoints) dieptxf[(offset - DIEPTXF1) / 4] = value;
                break;
            case GSNPSID or (>= GHWCFG1 and <= 0x050) or GRXSTSR or GRXSTSP or GNPTXSTS or DSTS or DAINT or DEACHINT: break;
            case DCFG: dcfg = value; break;
            case DCTL: WriteDeviceControl(value); break;
            case DIEPMSK: diepmsk = value; break;
            case DOEPMSK: doepmsk = value; break;
            case DAINTMSK: daintmsk = value; break;
            case DIEPEMPMSK: diepempmsk = value & 0xFFFF; break;
            case PCGCCTL: pcgcctl = value; break;
            default: other.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    // Time.

    public override ClockDomain? Clock => ClockDomain.Cpu;

    public override void Tick(ulong ticks)
    {
        now += ticks;
        if (Host?.Link is not { } link) return;
        if (link.TickTo(now) || Host.Due(now)) Pending = true;
    }

    public override bool KeepsDeadline => true;

    public override ulong? NextDeadline
    {
        get
        {
            if (Host?.Link is not { } link) return null;
            ulong? best = link.WakeAt;
            if (Host.WakeAt is ulong h && (null == best || h < best)) best = h;
            if (null != sofSince && 0 != (gintmsk & StartOfFrame) && 0 != (gahbcfg & GlobalInterruptEnable))
            {
                ulong sof = (now / frame + 1) * frame;
                if (null == best || sof < best) best = sof;
            }
            return best is ulong t ? (t > now ? t - now : 0) : null;
        }
    }

    /// <summary>Runs the link and the host up to now.</summary>
    public void Run(IUsbDmaMemory memory)
    {
        Pending = false;
        if (Host?.Link is not { } link) return;
        for (int guard = 0; 64 > guard; ++guard)
        {
            link.Service(now, this, memory);
            NotifyPullup();
            if (!Host.Poll(now)) break;
        }
        NotifyPullup();
    }
}
