// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.4 (SPI, an Arm PrimeCell PL022); RP2350 Datasheet, section 12.3.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>A device on an SPI bus.</summary>
public interface ISpiDevice
{
    /// <summary>Whether the device's chip select is active, so it takes part in the next frame.</summary>
    bool Selected { get; }

    /// <summary>Shifts one frame of <paramref name="bits"/> bits: the controller sends <paramref name="value"/>, and the
    /// device returns what it sends back.</summary>
    ushort Exchange(ushort value, int bits);
}

/// <summary>
/// An SPI device that is selected while a GPIO is low, which subclasses or a delegate answer.
/// </summary>
public class SpiDevice(IPinBank pins, int chipSelectPin, Func<ushort, int, ushort> exchange) : ISpiDevice
{
    public virtual bool Selected => !pins.Level(chipSelectPin);

    public virtual ushort Exchange(ushort value, int bits) => exchange(value, bits);
}

/// <summary>
/// A PL022 SPI controller with its 8-frame transmit and receive FIFOs. As the controller (MS clear), each frame takes
/// its data size times the bit period, clk_peri / (CPSDVSR × (1 + SCR)), and what its format adds; after its last bit the frame is exchanged with the
/// selected devices on the bus (<see cref="Devices"/>: the first selected one answers) or, with LBM set, looped
/// back. As a device (MS set), it follows its pins (Spi.Device.cs). Interrupts: transmit FIFO half empty or less, receive FIFO half full or more, receive timeout (data waiting
/// for <see cref="TimeoutCycles"/> while no frame is under way, and again that long after SSPICR clears it), and receive overrun. DREQs: transmit while the transmit FIFO has room and receive
/// while the receive FIFO holds data, each while enabled in SSPDMACR. Its pins (GPIO 4n to 4n + 3 for RX, CSn, SCK,
/// TX) carry each frame half a bit at a time, MSB first, as a Pico 2 W's do (tools/measurements/rp2350_shared):
/// <list type="bullet">
/// <item>Motorola, SPH 0: CSn falls half a bit before the first bit, rises half a bit after the last, and stays high for
/// half a bit before the next frame.</item>
/// <item>Motorola, SPH 1: the same around a group of frames, which follow one another without a gap.</item>
/// <item>TI: CSn, idle low, is high for one period of SCK before the first bit, during the last bit of the frame before
/// if one is under way.</item>
/// <item>Microwire: 8 control bits, a bit period in which the device turns the line around, then the bits received, with CSn
/// as in SPH 1.</item>
/// </list>
/// TX is low outside the bits sent, but stays at the last bit after TI's. An RP2350 drives TX only from the write of a value to the end of
/// its frame (in TI's format from the middle of the pulse on CSn, and in Microwire's not while the device answers); an RP2040 always. With no device selected and no loopback, the controller reads its answer from the RX pin, so
/// wires to another peripheral's pins work as they would.
/// </summary>
public sealed partial class Spi : IRpDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => 0x08 == offset;

    public const uint Function = 1;
    public const int FifoDepth = 8;
    static readonly uint[] Identification = [0x22, 0x10, 0x34, 0x00, 0x0D, 0xF0, 0x05, 0xB1];
    readonly Queue<ushort> transmit = new(), receive = new();
    uint control0, control1, prescale, mask, dmaControl;
    bool overrun, shifting, frameFollows, receiveTimeout, pinsChanged;
    bool chipSelectLine, clockLine, transmitLine;
    ushort shiftValue, sampled;
    int halfBit, rxPin = -1;

    /// <summary>The half bits the frame under way takes before its first bit and for its bits.</summary>
    int leadHalves, bitHalves;
    ulong halfCycles, cyclesIntoHalf, pinMask;

    /// <summary>The cycle of clk_sys of the last change of the lines that is still to be reported.</summary>
    ulong lastChangeCycle;

    /// <summary>The cycles of clk_peri for which received data has waited with no frame under way.</summary>
    ulong waitedCycles;
    readonly IPinBank? pins;
    readonly bool rp2350;

    /// <summary>The devices on this controller's bus.</summary>
    public List<ISpiDevice> Devices { get; }

    /// <summary>The SPI instance, 0 or 1, for its pins.</summary>
    public int Index { get; }

    /// <summary>The DREQ number of the transmit FIFO; the receive FIFO's is the next.</summary>
    public int TransmitDreq { get; }

    public Spi(int index, bool rp2350, List<ISpiDevice>? devices = null, IPinBank? pins = null)
    {
        Index = index;
        this.pins = pins;
        this.rp2350 = rp2350;
        Devices = devices ?? [];
        TransmitDreq = (rp2350 ? 24 : 16) + 2 * index;
    }

    enum FrameFormat { Motorola, Ti, Microwire }

    const int ControlBits = 8, TurnaroundBits = 1, TimeoutBits = 32;

    int Bits => Math.Max(4, (int)(control0 & 0xF) + 1);
    FrameFormat Format => ((control0 >> 4) & 3) switch { 1 => FrameFormat.Ti, 2 => FrameFormat.Microwire, _ => FrameFormat.Motorola };
    bool Phase => FrameFormat.Motorola == Format && 0 != (control0 & 0x80);
    bool Polarity => FrameFormat.Motorola == Format && 0 != (control0 & 0x40);

    /// <summary>The cycles of clk_peri in half a bit period.</summary>
    ulong HalfBitCycles => Math.Max(1UL, Math.Max(2u, prescale & 0xFE) * (1 + ((control0 >> 8) & 0xFF)) / 2);
    bool Enabled => 0 != (control1 & 2);
    bool Peripheral => 0 != (control1 & 4);

    /// <summary>Whether received data waits for its timeout interrupt.</summary>
    public bool TimingReceive => Enabled && 0 != (mask & 2) && !receiveTimeout && 0 != receive.Count;

    /// <summary>Whether the controller is shifting a frame, to the end of CSn's high time after it, or has frames
    /// waiting. A device does nothing on its own.</summary>
    public bool Busy => Enabled && !Peripheral && (shifting || 0 != transmit.Count);

    /// <summary>The cycles of clk_peri for which data waits before the receive timeout: 32 periods of CPSDVSR alone, as measured as a
    /// device; SCR counts only with a CPSDVSR of 2.</summary>
    ulong TimeoutCycles
    {
        get
        {
            uint divider = Math.Max(2u, prescale & 0xFE);
            return TimeoutBits * divider * (2 == divider ? 1UL + (control0 >> 8 & 0xFF) : 1UL);
        }
    }

    public bool TransmitDreqReady => 0 != (dmaControl & 2) && FifoDepth > transmit.Count;
    public bool ReceiveDreqReady => 0 != (dmaControl & 1) && 0 != receive.Count;

    uint RawInterrupts =>
        (overrun ? 1u : 0) | (receiveTimeout ? 2u : 0) | (FifoDepth / 2 <= receive.Count ? 4u : 0)
        | (FifoDepth / 2 >= transmit.Count ? 8u : 0);

    public bool Interrupt => 0 != mask && 0 != (RawInterrupts & mask);

    /// <summary>The output of a pin with the SPI function, or null if the pin is not one of this controller's.</summary>
    public (bool Output, bool Enable)? Output(int pin)
    {
        if (Index != ((pin >> 3) & 1)) return null;
        if (0 == (pin & 3)) return (false, false);
        bool sends = 3 == (pin & 3);
        bool idleChipSelect = FrameFormat.Ti != Format;
        if (Peripheral)
            return sends ? (transmitLine, !rp2350 || (deviceDrives && 0 == (control1 & OutputDisable))) : (1 == (pin & 3) && idleChipSelect, false);
        return ((pin & 3) switch
        {
            1 => shifting ? chipSelectLine : idleChipSelect,
            2 => shifting ? clockLine : Polarity,
            _ => transmitLine,
        }, !sends || DrivesTransmit);
    }

    /// <summary>Whether the controller drives TX in the half bit under way.</summary>
    bool DrivesTransmit
    {
        get
        {
            if (!rp2350) return true;
            bool waits = Enabled && 0 != transmit.Count;
            if (!shifting) return waits && FrameFormat.Ti != Format;
            int half = halfBit - leadHalves;
            return Format switch
            {
                FrameFormat.Ti => -1 <= half,
                FrameFormat.Microwire => 2 * ControlBits >= half || (waits && bitHalves - 1 <= half),
                _ => bitHalves >= half || waits,
            };
        }
    }

    /// <summary>Advances the controller by <paramref name="peripheralCycles"/> cycles of clk_peri, from clk_sys cycle
    /// <paramref name="firstCycle"/>, with <paramref name="systemPerPeripheral"/> cycles of clk_sys to each cycle of
    /// clk_peri. Each frame's bits appear on the SCK and TX pins half a bit period at a time (MSB first, with the
    /// clock polarity and phase of SSPCR0), and with no device selected and no loopback the frame's answer is sampled
    /// from the RX pin.</summary>
    public void Tick(ulong peripheralCycles, ulong firstCycle = 0, double systemPerPeripheral = 1)
    {
        if (!Enabled) return;
        if (Peripheral)
        {
            FollowDevicePins();
            ulong end = firstCycle + (ulong)(peripheralCycles * systemPerPeripheral);
            Wait(receivedCycle <= firstCycle ? peripheralCycles
                : receivedCycle >= end ? 0 : Math.Min(peripheralCycles, (ulong)((end - receivedCycle) / systemPerPeripheral)));
            return;
        }
        TickFrames(peripheralCycles, firstCycle, systemPerPeripheral);
        if (!pinsChanged || null == pins) return;
        pinsChanged = false;
        pins.CycleCount = lastChangeCycle;
        pins.Update(pinMask);
        pins.CycleCount = firstCycle + (ulong)(peripheralCycles * systemPerPeripheral);
    }

    /// <summary>Counts <paramref name="peripheralCycles"/> cycles without a frame toward the receive timeout.</summary>
    void Wait(ulong peripheralCycles)
    {
        if (0 == receive.Count || receiveTimeout) return;
        waitedCycles += peripheralCycles;
        if (TimeoutCycles <= waitedCycles) receiveTimeout = true;
    }

    void EndTimeout()
    {
        receiveTimeout = false;
        waitedCycles = 0;
    }

    void TickFrames(ulong peripheralCycles, ulong firstCycle, double systemPerPeripheral)
    {
        ulong elapsed = 0;
        while (elapsed < peripheralCycles)
        {
            if (!shifting)
            {
                if (0 == transmit.Count)
                {
                    Wait(peripheralCycles - elapsed);
                    return;
                }
                FindPins();
                Begin(FrameFormat.Ti == Format ? 2 : 1);
                Emit(firstCycle, elapsed, systemPerPeripheral);
            }
            ulong step = Math.Min(peripheralCycles - elapsed, halfCycles - cyclesIntoHalf);
            cyclesIntoHalf += step;
            elapsed += step;
            if (halfCycles > cyclesIntoHalf) return;
            cyclesIntoHalf = 0;
            EndHalfBit();
            Emit(firstCycle, elapsed, systemPerPeripheral);
        }
    }

    /// <summary>Starts the next frame of the transmit FIFO, <paramref name="lead"/> half bits before its first
    /// bit.</summary>
    void Begin(int lead)
    {
        shiftValue = transmit.Dequeue();
        shifting = true;
        frameFollows = false;
        halfBit = 0;
        leadHalves = lead;
        bitHalves = 2 * (FrameFormat.Microwire == Format ? ControlBits + TurnaroundBits + Bits : Bits);
        halfCycles = HalfBitCycles;
        cyclesIntoHalf = 0;
        sampled = 0;
        EndTimeout();
        SetLines();
    }

    void EndHalfBit()
    {
        int half = halfBit - leadHalves;
        // Each format samples RX at the clock edge in the middle of the bit.
        if (0 <= half && bitHalves > half && 0 == (half & 1) && 0 <= rxPin && pins!.Input(rxPin))
        {
            int received = half / 2 - (FrameFormat.Microwire == Format ? ControlBits + TurnaroundBits : 0);
            if (0 <= received) sampled |= (ushort)(1 << (Bits - 1 - received));
        }
        ++halfBit;
        ++half;
        if (bitHalves == half)
        {
            ushort answer = Exchange(shiftValue);
            Receive(answer);
            bool continues = FrameFormat.Ti == Format ? frameFollows
                : 0 != transmit.Count && (Phase || FrameFormat.Microwire == Format);
            if (continues)
            {
                Begin(0);
                return;
            }
        }
        // TI's frame ends with its last bit; the others' with half a bit of CSn low and half a bit of it high.
        int trailHalves = FrameFormat.Ti == Format ? 0 : 2;
        if (bitHalves + trailHalves == half)
        {
            shifting = false;
            return;
        }
        if (FrameFormat.Ti == Format && bitHalves - 2 == half) frameFollows = 0 != transmit.Count;
        SetLines();
    }

    void Receive(ushort value)
    {
        if (FifoDepth <= receive.Count) overrun = true;
        else receive.Enqueue(value);
    }

    /// <summary>Sets the lines for the half bit that begins.</summary>
    void SetLines()
    {
        int half = halfBit - leadHalves;
        bool withinBits = 0 <= half && bitHalves > half, firstHalf = 0 == (half & 1);
        int sent = FrameFormat.Microwire == Format ? ControlBits : Bits, bit = sent - 1 - half / 2;
        transmitLine = withinBits && 0 <= bit && 0 != (shiftValue & (1 << bit));
        if (FrameFormat.Ti == Format)
        {
            chipSelectLine = !withinBits || (frameFollows && bitHalves - 2 <= half);
            clockLine = firstHalf;
            return;
        }
        chipSelectLine = bitHalves + 1 == half;
        clockLine = Polarity ^ (withinBits && firstHalf == Phase);
    }

    /// <summary>Reports the pins' new levels now if something watches them; otherwise they are reported at the end of
    /// the step.</summary>
    void Emit(ulong firstCycle, ulong elapsed, double systemPerPeripheral)
    {
        if (null == pins) return;
        ulong cycle = firstCycle + (ulong)(elapsed * systemPerPeripheral);
        if (0 == (pins.WatchedPins & pinMask))
        {
            pinsChanged = true;
            lastChangeCycle = cycle;
            return;
        }
        pins.CycleCount = cycle;
        pins.Update(pinMask);
    }

    void FindPins()
    {
        rxPin = selectPin = clockPin = -1;
        pinMask = 0;
        if (null == pins) return;
        for (int pin = 0; pins.Count > pin; ++pin)
        {
            if (Function != pins.Function(pin) || Index != ((pin >> 3) & 1)) continue;
            pinMask |= 1UL << pin;
            switch (pin & 3)
            {
                case 0 when 0 > rxPin: rxPin = pin; break;
                case 1 when 0 > selectPin: selectPin = pin; break;
                case 2 when 0 > clockPin: clockPin = pin; break;
            }
        }
    }

    ushort Exchange(ushort value)
    {
        ushort frameMask = (ushort)((1 << Bits) - 1);
        value &= FrameFormat.Microwire == Format ? (ushort)0xFF : frameMask;
        if (0 != (control1 & 1)) return value;
        ushort? answer = null;
        bool anySelected = false;
        foreach (var device in Devices)
        {
            if (!device.Selected) continue;
            anySelected = true;
            ushort reply = (ushort)(device.Exchange(value, Bits) & frameMask);
            answer ??= reply;
        }
        return anySelected ? answer ?? 0 : (ushort)(sampled & frameMask);
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return control0;
            case 0x04: return control1;
            case 0x08:
            {
                if (0 == receive.Count) return 0;
                uint value = receive.Dequeue();
                if (0 == receive.Count) EndTimeout();
                return value;
            }
            case 0x0C:
                return (0 == transmit.Count ? 1u : 0) | (FifoDepth > transmit.Count ? 2u : 0) | (0 != receive.Count ? 4u : 0)
                    | (FifoDepth <= receive.Count ? 8u : 0) | (Busy || (Peripheral && Enabled && (0 != transmit.Count || DeviceBusy)) ? 0x10u : 0);
            case 0x10: return prescale;
            case 0x14: return mask;
            case 0x18: return RawInterrupts;
            case 0x1C: return RawInterrupts & mask;
            case 0x24: return dmaControl;
            case >= 0xFE0 and <= 0xFFC: return Identification[(offset - 0xFE0) / 4];
            default: return 0;
        }
    }

    /// <summary>Reports the lines' levels after a change of format or mode.</summary>
    void UpdatePins()
    {
        FollowDevicePins();
        if (0 != pinMask) pins!.Update(pinMask);
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                control0 = value & 0xFFFF;
                UpdatePins();
                break;
            case 0x04:
                control1 = value & 0xF;
                UpdatePins();
                break;
            case 0x08:
                if (FifoDepth > transmit.Count) transmit.Enqueue((ushort)value);
                if (rp2350 && Busy && !shifting && 1 == transmit.Count) UpdatePins();
                break;
            case 0x10: prescale = value & 0xFF; break;
            case 0x14: mask = value & 0xF; break;
            case 0x20:
                if (0 != (value & 1)) overrun = false;
                if (0 != (value & 2)) EndTimeout();
                break;
            case 0x24: dmaControl = value & 3; break;
        }
    }
}
