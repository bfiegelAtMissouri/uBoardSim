// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.2 (UART, an Arm PrimeCell PL011), and the PL011 Technical Reference Manual.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// A PL011 UART. Time is kept in ticks of baud16, the clock the divisor (IBRD + FBRD / 64 cycles of clk_peri) makes,
/// sixteen to a bit. A byte written to UARTDR enters the transmit FIFO (32 deep, or one deep with LCR_H.FEN clear) and
/// moves to the shift register as soon as the transmitter is free; each character takes 16 ticks for each of its start
/// bit, data bits (WLEN), parity bit, and stop bits, and back-to-back characters follow each other without a gap. A
/// transmitter that starts from idle adds 3 ticks before the start bit, so UARTFR.BUSY lasts from the write until 3
/// ticks after the stop bit of a lone character ends, as a Raspberry Pi Pico measured. The TX pin follows the bits,
/// and <see cref="Transmit"/> is called with each character as its stop bit ends. The RX input and the modem inputs
/// (nUARTCTS, nUARTDSR, nUARTDCD, nUARTRI) read 0 when no pin selects them, as on the chip; the modem inputs are
/// active low, so they show as asserted in UARTFR, and an RX input held at 0 is a break, which loads one 0 character
/// with BE and FE set. While a pin selects the RX function, the line idles high and characters arrive through
/// <see cref="Receive"/>. Received characters wait in a 32-deep FIFO; RXRIS and RTRIS rise with each one.
/// </summary>
public sealed class Uart : IRpDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => 0x00 == offset;

    const uint FunctionUart = 2, FunctionUartAux = 11;
    const int RoleRx = 1, RoleCts = 2;
    const int FifoDepth = 32;
    /// <summary>The baud16 ticks a transmitter starting from idle waits before the start bit.</summary>
    const ulong StartLatencyTicks = 3;
    const uint InterruptReceive = 0x10, InterruptTransmit = 0x20, InterruptReceiveTimeout = 0x40,
        InterruptFraming = 0x80, InterruptBreak = 0x200;
    const ushort ErrorFraming = 0x100, ErrorBreak = 0x400;

    static readonly uint[] Identification = [0x11, 0x10, 0x34, 0x00, 0x0D, 0xF0, 0x05, 0xB1];
    static readonly int[] TriggerLevels = [4, 8, 16, 24, 28];

    readonly int index;
    readonly IPinBank? pins;
    readonly bool rp2350;
    readonly Queue<ushort> receive = new();
    readonly Queue<byte> transmitFifo = new();
    readonly RegisterMemory registers = new((0x30, 0x300), (0x34, 0x12));
    uint raw, receiveStatus;

    /// <summary>A character in the shift register: when its start bit begins and its bits, in sixty-fourths of a
    /// clk_peri cycle.</summary>
    readonly record struct Frame(ulong Start, ulong BitTime, int Bits, uint Pattern, byte Value)
    {
        public ulong End => Start + (ulong)Bits * BitTime;
    }

    Frame? shifting;
    ulong clock;
    ulong? rxLowSince;
    bool breakLoaded;

    /// <summary>UART <paramref name="index"/> of a chip whose GPIO function selects <paramref name="pins"/> gives
    /// (none: no pin selects its inputs); <paramref name="rp2350"/> adds the RP2350's auxiliary UART function.
    /// </summary>
    public Uart(int index = 0, IPinBank? pins = null, bool rp2350 = false)
    {
        this.index = index;
        this.pins = pins;
        this.rp2350 = rp2350;
    }

    /// <summary>The level of the TX pin.</summary>
    public bool TxLine { get; private set; } = true;

    /// <summary>The level of the nUARTRTS output: low while UARTCR.RTS is set.</summary>
    public bool RtsLine => 0 == (registers[0x30] & 0x800);

    /// <summary>Whether a character is in the shift register.</summary>
    public bool Shifting => null != shifting;

    /// <summary>Whether the UART is doing something the cores sleeping through would delay: shifting a character
    /// out, or timing a break on the RX input.</summary>
    public bool Active => Shifting || (ReceiverEnabled && !breakLoaded && null != rxLowSince);

    /// <summary>Called with each byte sent, as its stop bit ends.</summary>
    public Action<byte>? Transmit { get; set; }

    /// <summary>Every byte sent.</summary>
    public List<byte> Transmitted { get; } = [];

    bool Enabled => 0 != (registers[0x30] & 1);
    bool ReceiverEnabled => Enabled && 0 != (registers[0x30] & 0x200);
    bool FifosEnabled => 0 != (registers[0x2C] & 0x10);
    int TransmitDepth => FifosEnabled ? FifoDepth : 1;

    /// <summary>The transmit FIFO level at or below which TXRIS rises: UARTIFLS.TXIFLSEL, or 0 (the holding register
    /// empty) with the FIFOs disabled.</summary>
    int TransmitTrigger => FifosEnabled ? TriggerLevels[Math.Min(4, (int)(registers[0x34] & 7))] : 0;

    /// <summary>The interrupt line: raw interrupts that UARTIMSC lets through.</summary>
    public bool Interrupt => 0 != (raw & registers[0x38]);

    /// <summary>The transmit DREQ: TXDMAE in UARTDMACR with room in the transmit FIFO.</summary>
    public bool TransmitDreqReady => 0 != (registers[0x48] & 2) && TransmitDepth > transmitFifo.Count;

    /// <summary>The receive DREQ: RXDMAE in UARTDMACR with data in the receive FIFO.</summary>
    public bool ReceiveDreqReady => 0 != (registers[0x48] & 1) && 0 != receive.Count;

    /// <summary>The bytes waiting in the receive FIFO.</summary>
    public int ReceiveCount => receive.Count;

    /// <summary>The bytes waiting in the transmit FIFO, not counting the one in the shift register.</summary>
    public int TransmitCount => transmitFifo.Count;

    /// <summary>A byte arriving on RX; dropped (overrun) when the FIFO is full.</summary>
    public void Receive(byte value) => Load(value);

    void Load(ushort value)
    {
        if (FifoDepth <= receive.Count) return;
        receive.Enqueue(value);
        raw |= InterruptReceive | InterruptReceiveTimeout;
    }

    /// <summary>One baud16 tick, in sixty-fourths of a clk_peri cycle (0 with no divisor set).</summary>
    ulong TickTime => 64UL * registers[0x24] + (registers[0x28] & 0x3F);

    /// <summary>The bits in a character as UARTLCR_H sets them: start, data, parity, and stop.</summary>
    int FrameBits
    {
        get
        {
            uint lineControl = registers[0x2C];
            int dataBits = 5 + (int)((lineControl >> 5) & 3);
            return 1 + dataBits + (0 != (lineControl & 2) ? 1 : 0) + (0 != (lineControl & 8) ? 2 : 1);
        }
    }

    /// <summary>The level of a UART input: the OR of the inputs of the pins whose function selects it, or 0 when none
    /// does. A selected RX pin counts as high, since <see cref="Receive"/> carries its characters.</summary>
    bool InputLevel(int role)
    {
        if (null == pins) return false;
        bool level = false;
        for (int pin = 0; pins.Count > pin; ++pin)
        {
            uint function = pins.Function(pin);
            bool selected = (FunctionUart == function && role == (pin & 3) && index == (((pin + 4) >> 3) & 1))
                || (rp2350 && FunctionUartAux == function && RoleRx == role && 3 == (pin & 3)
                    && index == (((pin + 2) >> 3) & 1));
            if (!selected) continue;
            if (RoleRx == role || pins.Input(pin)) level = true;
        }
        return level;
    }

    /// <summary>Whether nUARTCTS is low (asserted).</summary>
    bool ClearToSend => !InputLevel(RoleCts);

    /// <summary>Whether the transmitter may start a character: UARTEN and TXE, and CTS asserted under CTSEN.</summary>
    bool CanTransmit => Enabled && 0 != (registers[0x30] & 0x100) && (0 == (registers[0x30] & 0x8000) || ClearToSend);

    /// <summary>Moves the next byte of the transmit FIFO to the shift register, its start bit beginning at
    /// <paramref name="start"/>. Returns whether it did.</summary>
    bool StartNext(ulong start)
    {
        if (0 == transmitFifo.Count || !CanTransmit) return false;
        ulong tick = TickTime;
        if (0 == tick) return false;
        int before = transmitFifo.Count;
        byte value = transmitFifo.Dequeue();
        int trigger = TransmitTrigger;
        if (trigger < before && trigger >= transmitFifo.Count) raw |= InterruptTransmit;
        uint lineControl = registers[0x2C];
        int dataBits = 5 + (int)((lineControl >> 5) & 3);
        uint data = value & ((1u << dataBits) - 1);
        uint pattern = data << 1;
        int bits = 1 + dataBits;
        if (0 != (lineControl & 2))
        {
            // EPS selects even parity, SPS a stuck parity bit (the inverse of EPS).
            bool even = 0 != (lineControl & 4);
            bool odd = 0 != (System.Numerics.BitOperations.PopCount(data) & 1);
            bool parity = 0 != (lineControl & 0x80) ? !even : even ? odd : !odd;
            if (parity) pattern |= 1u << bits;
            ++bits;
        }
        int stopBits = 0 != (lineControl & 8) ? 2 : 1;
        for (int i = 0; stopBits > i; ++i) pattern |= 1u << (bits + i);
        bits += stopBits;
        shifting = new Frame(start, 16 * tick, bits, pattern, value);
        return true;
    }

    /// <summary>Ends the characters whose stop bits have ended by now and starts the ones waiting.</summary>
    void Service()
    {
        while (true)
        {
            if (shifting is { } frame)
            {
                if (clock < frame.End) return;
                shifting = null;
                Transmitted.Add(frame.Value);
                Transmit?.Invoke(frame.Value);
                if (!StartNext(frame.End)) return;
            }
            else if (!StartNext(clock + StartLatencyTicks * TickTime)) return;
        }
    }

    /// <summary>Times a low RX input: after a whole character of 0s, a break loads one 0 character with BE and FE
    /// set, and no more until the input returns high. A low input first seen now counts from <paramref name="since"/>.
    /// </summary>
    void WatchBreak(ulong since)
    {
        if (!ReceiverEnabled)
        {
            rxLowSince = null;
            return;
        }
        if (InputLevel(RoleRx))
        {
            rxLowSince = null;
            breakLoaded = false;
            return;
        }
        if (breakLoaded) return;
        rxLowSince ??= since;
        ulong tick = TickTime;
        if (0 == tick || clock - rxLowSince.Value < (ulong)(16 * FrameBits) * tick) return;
        breakLoaded = true;
        rxLowSince = null;
        if (FifoDepth <= receive.Count) return;
        Load(ErrorBreak | ErrorFraming);
        raw |= InterruptBreak | InterruptFraming;
    }

    /// <summary>The TX pin's level now: low during a break (LCR_H.BRK), else the bit being shifted out, else high.
    /// </summary>
    bool LineLevel()
    {
        if (0 != (registers[0x2C] & 1)) return false;
        if (shifting is not { } frame || clock < frame.Start) return true;
        ulong bit = (clock - frame.Start) / frame.BitTime;
        return (ulong)frame.Bits <= bit || 0 != (frame.Pattern & (1u << (int)bit));
    }

    /// <summary>Advances the UART by <paramref name="peripheralCycles"/> cycles of clk_peri. Returns whether the TX
    /// pin's level changed.</summary>
    public bool Tick(ulong peripheralCycles)
    {
        ulong since = clock;
        clock += 64 * peripheralCycles;
        Service();
        WatchBreak(since);
        bool level = LineLevel();
        if (level == TxLine) return false;
        TxLine = level;
        return true;
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00:
                if (0 == receive.Count) return 0;
                ushort value = receive.Dequeue();
                receiveStatus = (uint)(value >> 8) & 0xF;
                if (0 == receive.Count) raw &= ~(InterruptReceive | InterruptReceiveTimeout);
                return value;
            case 0x04: return receiveStatus;
            case 0x18: return FlagRegister;
            case 0x3C: return raw;
            case 0x40: return raw & registers[0x38];
            case >= 0xFE0 and <= 0xFFC: return Identification[(offset - 0xFE0) / 4];
            default: return registers[offset];
        }
    }

    /// <summary>UARTFR. DSR, DCD, and RI read asserted, since no pin carries them.</summary>
    uint FlagRegister
    {
        get
        {
            uint flags = 0x106;
            if (ClearToSend) flags |= 1;
            if (null != shifting || 0 != transmitFifo.Count) flags |= 0x08;
            if (0 == receive.Count) flags |= 0x10;
            if (TransmitDepth <= transmitFifo.Count) flags |= 0x20;
            if (FifoDepth <= receive.Count) flags |= 0x40;
            if (0 == transmitFifo.Count) flags |= 0x80;
            return flags;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                // A write to a full transmit FIFO is lost.
                if (TransmitDepth <= transmitFifo.Count) return;
                transmitFifo.Enqueue((byte)value);
                if (TransmitTrigger < transmitFifo.Count) raw &= ~InterruptTransmit;
                if (null == shifting) StartNext(clock + StartLatencyTicks * TickTime);
                return;
            case 0x04:
                receiveStatus = 0;
                return;
            case 0x44:
                raw &= ~value;
                return;
            default:
                // UARTIBRD has 16 bits and UARTFBRD 6.
                registers[offset] = offset switch { 0x24 => value & 0xFFFF, 0x28 => value & 0x3F, _ => value };
                if (0x30 == offset && null == shifting) StartNext(clock + StartLatencyTicks * TickTime);
                return;
        }
    }
}
