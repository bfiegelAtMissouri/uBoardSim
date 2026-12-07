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
/// its data size times the bit period, clk_peri / (CPSDVSR × (1 + SCR)); at its end the frame is exchanged with the
/// selected devices on the bus (<see cref="Devices"/>: the first selected one answers) or, with LBM set, looped
/// back. As a device (MS set), it is itself an <see cref="ISpiDevice"/> that another
/// controller can put on its bus: each frame it receives goes to its receive FIFO and it answers from its transmit
/// FIFO. The Motorola, TI, and Microwire formats all exchange whole frames this way; their signal timing is not
/// modeled. Interrupts: transmit FIFO half empty or less, receive FIFO half full or more, receive timeout (data waiting
/// while the controller is idle), and receive overrun. DREQs: transmit while the transmit FIFO has room and receive
/// while the receive FIFO holds data, each while enabled in SSPDMACR. Its pins (GPIO 4n to 4n + 3 for RX, CSn, SCK,
/// TX) carry each frame bit by bit: SCK at the bit rate with its polarity and phase, TX the data MSB first, and CSn
/// low during the frame; with no device selected and no loopback, the controller reads its answer from the RX pin, so
/// wires to another peripheral's pins work as they would.
/// </summary>
public sealed class Spi : IRpDevice, ISpiDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => 0x08 == offset;

    public const uint Function = 1;
    public const int FifoDepth = 8;
    static readonly uint[] Identification = [0x22, 0x10, 0x34, 0x00, 0x0D, 0xF0, 0x05, 0xB1];
    readonly Queue<ushort> transmit = new(), receive = new();
    uint control0, control1, prescale, mask, dmaControl;
    bool overrun, shifting, frameChipSelect = true, pinsChanged;
    ushort shiftValue, sampled;
    int halfBit, rxPin = -1;
    ulong halfCycles, cyclesIntoHalf, pinMask;
    readonly IPinBank? pins;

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
        Devices = devices ?? [];
        TransmitDreq = (rp2350 ? 24 : 16) + 2 * index;
    }

    int Bits => Math.Max(4, (int)(control0 & 0xF) + 1);
    bool Enabled => 0 != (control1 & 2);
    bool Peripheral => 0 != (control1 & 4);

    /// <summary>Whether the controller is shifting a frame or has frames waiting.</summary>
    public bool Busy => Enabled && (shifting || 0 != transmit.Count);

    public bool TransmitDreqReady => 0 != (dmaControl & 2) && FifoDepth > transmit.Count;
    public bool ReceiveDreqReady => 0 != (dmaControl & 1) && 0 != receive.Count;

    uint RawInterrupts =>
        (overrun ? 1u : 0) | (0 != receive.Count && !Busy ? 2u : 0) | (FifoDepth / 2 <= receive.Count ? 4u : 0)
        | (FifoDepth / 2 >= transmit.Count ? 8u : 0);

    public bool Interrupt => 0 != mask && 0 != (RawInterrupts & mask);

    /// <summary>The output of a pin with the SPI function, or null if the pin is not one of this controller's.</summary>
    public (bool Output, bool Enable)? Output(int pin)
    {
        if (Index != ((pin >> 3) & 1)) return null;
        bool controller = Enabled && !Peripheral;
        return (pin & 3) switch
        {
            1 => controller ? (!shifting && frameChipSelect, true) : (false, false),
            2 => controller ? (shifting ? ClockLine : Polarity, true) : (false, false),
            3 => controller ? (shifting && TransmitLine, true) : (false, false),
            _ => (false, false),
        };
    }

    /// <summary>Advances the controller by <paramref name="peripheralCycles"/> cycles of clk_peri, from clk_sys cycle
    /// <paramref name="firstCycle"/>, with <paramref name="systemPerPeripheral"/> cycles of clk_sys to each cycle of
    /// clk_peri. Each frame's bits appear on the SCK and TX pins half a bit period at a time (MSB first, with the
    /// clock polarity and phase of SSPCR0), and with no device selected and no loopback the frame's answer is sampled
    /// from the RX pin.</summary>
    public void Tick(ulong peripheralCycles, ulong firstCycle = 0, double systemPerPeripheral = 1)
    {
        if (!Enabled || Peripheral) return;
        TickFrames(peripheralCycles, firstCycle, systemPerPeripheral);
        if (!pinsChanged || null == pins) return;
        pinsChanged = false;
        pins.CycleCount = firstCycle + (ulong)(peripheralCycles * systemPerPeripheral);
        pins.Update(pinMask);
    }

    void TickFrames(ulong peripheralCycles, ulong firstCycle, double systemPerPeripheral)
    {
        ulong elapsed = 0;
        while (elapsed < peripheralCycles)
        {
            if (!shifting)
            {
                if (0 == transmit.Count) return;
                shiftValue = transmit.Dequeue();
                shifting = true;
                halfBit = 0;
                halfCycles = Math.Max(1UL, Math.Max(2u, prescale & 0xFE) * (1 + ((control0 >> 8) & 0xFF)) / 2);
                cyclesIntoHalf = 0;
                sampled = 0;
                FindPins();
                frameChipSelect = false;
                ClockLine = Polarity;
                if (!Phase) TransmitLine = Bit(Bits - 1);
                Emit(firstCycle, elapsed, systemPerPeripheral);
            }
            ulong step = Math.Min(peripheralCycles - elapsed, halfCycles - cyclesIntoHalf);
            cyclesIntoHalf += step;
            elapsed += step;
            if (halfCycles > cyclesIntoHalf) return;
            cyclesIntoHalf = 0;
            Edge();
            ++halfBit;
            if (2 * Bits > halfBit)
            {
                Emit(firstCycle, elapsed, systemPerPeripheral);
                continue;
            }
            shifting = false;
            ushort answer = Exchange(shiftValue);
            if (FifoDepth <= receive.Count) overrun = true;
            else receive.Enqueue(answer);
            frameChipSelect = true;
            Emit(firstCycle, elapsed, systemPerPeripheral);
        }
    }

    bool Phase => 0 != (control0 & 0x80);
    bool Polarity => 0 != (control0 & 0x40);
    bool Bit(int index) => 0 != (shiftValue & (1 << index));

    /// <summary>Takes the clock edge that ends half-bit <see cref="halfBit"/>.</summary>
    void Edge()
    {
        int bit = Bits - 1 - halfBit / 2;
        bool firstHalf = 0 == (halfBit & 1);
        // The first half of each bit ends with the leading edge, the second with the trailing edge.
        ClockLine = firstHalf ? !Polarity : Polarity;
        if (firstHalf != Phase)
        {
            // Sampling edge: the leading edge with CPHA clear, the trailing edge with it set.
            if (0 <= rxPin && pins!.Input(rxPin)) sampled |= (ushort)(1 << bit);
        }
        else if (!firstHalf && 0 < bit)
            TransmitLine = Bit(bit - 1);
        else if (firstHalf && Phase)
            TransmitLine = Bit(bit);
    }

    /// <summary>Reports the pins' new levels now if something watches them; otherwise they are reported at the end of
    /// the step.</summary>
    void Emit(ulong firstCycle, ulong elapsed, double systemPerPeripheral)
    {
        if (null == pins) return;
        if (0 == (pins.WatchedPins & pinMask))
        {
            pinsChanged = true;
            return;
        }
        pins.CycleCount = firstCycle + (ulong)(elapsed * systemPerPeripheral);
        pins.Update(pinMask);
    }

    void FindPins()
    {
        rxPin = -1;
        pinMask = 0;
        if (null == pins) return;
        for (int pin = 0; pins.Count > pin; ++pin)
        {
            if (Function != pins.Function(pin) || Index != ((pin >> 3) & 1)) continue;
            pinMask |= 1UL << pin;
            if (0 == (pin & 3) && 0 > rxPin) rxPin = pin;
        }
    }

    /// <summary>The level of SCK.</summary>
    public bool ClockLine { get; private set; }

    /// <summary>The level of TX.</summary>
    public bool TransmitLine { get; private set; }

    ushort Exchange(ushort value)
    {
        ushort frameMask = (ushort)((1 << Bits) - 1);
        value &= frameMask;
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

    bool ISpiDevice.Selected => Enabled && Peripheral;

    ushort ISpiDevice.Exchange(ushort value, int bits)
    {
        if (FifoDepth <= receive.Count) overrun = true;
        else receive.Enqueue((ushort)(value & ((1 << Bits) - 1)));
        return 0 != transmit.Count ? transmit.Dequeue() : (ushort)0;
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return control0;
            case 0x04: return control1;
            case 0x08: return 0 != receive.Count ? receive.Dequeue() : 0u;
            case 0x0C:
                return (0 == transmit.Count ? 1u : 0) | (FifoDepth > transmit.Count ? 2u : 0) | (0 != receive.Count ? 4u : 0)
                    | (FifoDepth <= receive.Count ? 8u : 0) | (Busy ? 0x10u : 0);
            case 0x10: return prescale;
            case 0x14: return mask;
            case 0x18: return RawInterrupts;
            case 0x1C: return RawInterrupts & mask;
            case 0x24: return dmaControl;
            case >= 0xFE0 and <= 0xFFC: return Identification[(offset - 0xFE0) / 4];
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00: control0 = value & 0xFFFF; break;
            case 0x04: control1 = value & 0xF; break;
            case 0x08:
                if (FifoDepth > transmit.Count) transmit.Enqueue((ushort)value);
                break;
            case 0x10: prescale = value & 0xFF; break;
            case 0x14: mask = value & 0xF; break;
            case 0x20:
                if (0 != (value & 1)) overrun = false;
                break;
            case 0x24: dmaControl = value & 3; break;
        }
    }
}
