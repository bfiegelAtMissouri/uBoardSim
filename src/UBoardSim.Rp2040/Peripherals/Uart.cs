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
/// and <see cref="Transmit"/> is called with each character as its stop bit ends.
/// <para>
/// The receiver samples the RX input at the ticks of baud16: a low input starts a character, which counts if the input is
/// still low 8 ticks later, and each bit after it is read 16 ticks after the one before. A wrong parity bit sets PE and a low
/// stop bit FE; a character of nothing but 0s is a break (BE and FE), after which the receiver waits for the input to return
/// high. Characters wait in the receive FIFO (32 deep, or one deep with FEN clear); one that finds it full is lost, and the
/// next that enters carries OE. RXRIS rises as the FIFO reaches UARTIFLS's level, and RTRIS once data has waited for 32 bit
/// times with nothing more received.
/// </para>
/// <para>
/// The RX input and nUARTCTS read 0 when no pin selects them, as on the chip, and so do nUARTDSR, nUARTDCD, and nUARTRI, which
/// reach no pin. A terminal of the simulator can stand at the RX pin (<see cref="SerialTerminal"/>) and give its characters by
/// <see cref="Receive"/>. The chips' data sheets say that the PL011's IrDA mode is not supported.
/// </para>
/// </summary>
public sealed class Uart : IRpDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => 0x00 == offset;

    const uint FunctionUart = 2, FunctionUartAux = 11;
    const int RoleRx = 1, RoleCts = 2;
    const int FifoDepth = 32;
    /// <summary>The baud16 ticks a transmitter starting from idle waits before the start bit.</summary>
    const ulong StartLatencyTicks = 3;
    /// <summary>The bit times without a character after which data waiting in the receive FIFO raises RTRIS.</summary>
    const ulong TimeoutBits = 32;

    /// <summary>The bits of UARTCR.</summary>
    const uint ControlEnable = 1, ControlLoopback = 1u << 7, ControlTransmit = 1u << 8, ControlReceive = 1u << 9, ControlDtr = 1u << 10,
        ControlRts = 1u << 11, ControlOut1 = 1u << 12, ControlOut2 = 1u << 13, ControlRtsFlow = 1u << 14, ControlCtsFlow = 1u << 15;

    /// <summary>The bits of UARTLCR_H.</summary>
    const uint LineBreak = 1, LineParity = 2, LineEven = 4, LineTwoStops = 8, LineFifos = 0x10, LineStickParity = 0x80;

    const uint InterruptReceive = 0x10, InterruptTransmit = 0x20, InterruptReceiveTimeout = 0x40, InterruptErrors = 0x780;

    /// <summary>A character's errors in UARTDR; UARTRSR has them 8 bits lower, and the interrupts 1 bit lower.</summary>
    const ushort ErrorFraming = 0x100, ErrorParity = 0x200, ErrorBreak = 0x400, ErrorOverrun = 0x800;

    static readonly uint[] Identification = [0x11, 0x10, 0x34, 0x00, 0x0D, 0xF0, 0x05, 0xB1];
    static readonly int[] TriggerLevels = [4, 8, 16, 24, 28];

    readonly int index;
    readonly IPinBank? pins;
    readonly bool rp2350;
    readonly Queue<ushort> receive = new();
    readonly Queue<byte> transmitFifo = new();
    readonly PeripheralConnections? connections;
    RegisterMemory registers = ResetRegisters();
    uint raw, receiveStatus;

    /// <summary>A character in the shift register: when its start bit begins and its bits, in sixty-fourths of a
    /// clk_peri cycle.</summary>
    readonly record struct Frame(ulong Start, ulong BitTime, int Bits, uint Pattern, byte Value)
    {
        public ulong End => Start + (ulong)Bits * BitTime;
    }

    Frame? shifting;
    ulong clock;

    /// <summary>The next tick of baud16 at which the receiver looks at its input.</summary>
    ulong nextSample;

    /// <summary>The bits of the character being received, its start bit among them, that have been read, or -1 between characters,
    /// and their values.</summary>
    int receivedBits = -1;
    uint receivedPattern;

    /// <summary>A break has been received, and the input has not returned high.</summary>
    bool awaitsHigh;

    /// <summary>A character was lost since the last one entered the receive FIFO.</summary>
    bool overrun;

    /// <summary>When waiting data raises RTRIS, or null.</summary>
    ulong? timeoutAt;

    /// <summary>The modem inputs at the last look (bit 0 nUARTRI, 1 nUARTCTS, 2 nUARTDCD, 3 nUARTDSR, as in UARTRIS), 1 for
    /// asserted; and the RTS output then.</summary>
    uint modemInputs = AllModemInputs;
    bool rtsShown = true;
    const uint AllModemInputs = 0xF;

    static RegisterMemory ResetRegisters() => new((0x30, 0x300), (0x34, 0x12));

    /// <summary>The block's reset by RESETS.</summary>
    public void Reset()
    {
        registers = ResetRegisters();
        receive.Clear();
        transmitFifo.Clear();
        shifting = null;
        timeoutAt = null;
        (receivedBits, awaitsHigh, overrun, raw, receiveStatus, modemInputs) = (-1, false, false, 0, 0, AllModemInputs);
        TxLine = rtsShown = true;
    }

    /// <summary>UART <paramref name="index"/> of a chip whose GPIO function selects <paramref name="pins"/> gives
    /// (none: no pin selects its inputs); <paramref name="rp2350"/> adds the RP2350's auxiliary UART function;
    /// <paramref name="connections"/> says whether a terminal stands at the RX pin.</summary>
    public Uart(int index = 0, IPinBank? pins = null, bool rp2350 = false, PeripheralConnections? connections = null)
    {
        this.connections = connections;
        this.index = index;
        this.pins = pins;
        this.rp2350 = rp2350;
    }

    /// <summary>The level of the TX pin.</summary>
    public bool TxLine { get; private set; } = true;

    /// <summary>The level of the nUARTRTS output, which is low when asserted: by UARTCR.RTS, or under RTSEN while the receive FIFO is
    /// below UARTIFLS's level.</summary>
    public bool RtsLine => 0 != (registers[0x30] & ControlRtsFlow) ? ReceiveTrigger <= receive.Count : 0 == (registers[0x30] & ControlRts);

    /// <summary>Whether a character is in the shift register.</summary>
    public bool Shifting => null != shifting;

    /// <summary>Whether the UART is doing something the cores sleeping through would delay: shifting a character
    /// out or in, or timing data that waits.</summary>
    public bool Active => Shifting || Receiving || (null != timeoutAt && 0 != (registers[0x38] & InterruptReceiveTimeout));

    /// <summary>Whether a character is on its way in.</summary>
    public bool Receiving => 0 <= receivedBits;

    /// <summary>Called with each byte sent, as its stop bit ends.</summary>
    public Action<byte>? Transmit { get; set; }

    /// <summary>Every byte sent.</summary>
    public List<byte> Transmitted { get; } = [];

    bool Enabled => 0 != (registers[0x30] & ControlEnable);
    bool ReceiverEnabled => Enabled && 0 != (registers[0x30] & ControlReceive);
    bool Loopback => 0 != (registers[0x30] & ControlLoopback);
    bool FifosEnabled => 0 != (registers[0x2C] & LineFifos);
    int Depth => FifosEnabled ? FifoDepth : 1;

    /// <summary>The transmit FIFO level at or below which TXRIS rises: UARTIFLS.TXIFLSEL, or 0 (the holding register
    /// empty) with the FIFOs disabled.</summary>
    int TransmitTrigger => FifosEnabled ? TriggerLevels[Math.Min(4, (int)(registers[0x34] & 7))] : 0;

    /// <summary>The receive FIFO level at which RXRIS rises: UARTIFLS.RXIFLSEL, or 1 with the FIFOs disabled.</summary>
    int ReceiveTrigger => FifosEnabled ? TriggerLevels[Math.Min(4, (int)((registers[0x34] >> 3) & 7))] : 1;

    /// <summary>The interrupt line: raw interrupts that UARTIMSC lets through.</summary>
    public bool Interrupt => 0 != (raw & registers[0x38]);

    /// <summary>The transmit DREQ: TXDMAE in UARTDMACR with room in the transmit FIFO.</summary>
    public bool TransmitDreqReady => 0 != (registers[0x48] & 2) && Depth > transmitFifo.Count;

    /// <summary>The receive DREQ: RXDMAE in UARTDMACR with data in the receive FIFO, and no error's interrupt under DMAONERR.
    /// </summary>
    public bool ReceiveDreqReady => 0 != (registers[0x48] & 1) && 0 != receive.Count
        && (0 == (registers[0x48] & 4) || 0 == (raw & registers[0x38] & InterruptErrors));

    /// <summary>The bytes waiting in the receive FIFO.</summary>
    public int ReceiveCount => receive.Count;

    /// <summary>The bytes waiting in the transmit FIFO, not counting the one in the shift register.</summary>
    public int TransmitCount => transmitFifo.Count;

    /// <summary>A byte from a terminal at the RX pin; lost (an overrun) when the FIFO is full.</summary>
    public void Receive(byte value) => Load(value);

    void Load(ushort value)
    {
        raw |= (uint)(value & (ErrorFraming | ErrorParity | ErrorBreak)) >> 1;
        timeoutAt = clock + 16 * TimeoutBits * TickTime;
        if (Depth <= receive.Count)
        {
            overrun = true;
            raw |= ErrorOverrun >> 1;
            receiveStatus |= ErrorOverrun >> 8;
            return;
        }
        if (overrun) value |= ErrorOverrun;
        overrun = false;
        receive.Enqueue(value);
        if (ReceiveTrigger <= receive.Count) raw |= InterruptReceive;
        ShowRts();
    }

    /// <summary>Has the pins follow RTS where it changed.</summary>
    void ShowRts()
    {
        if (rtsShown == RtsLine) return;
        rtsShown = RtsLine;
        pins?.Update();
    }

    /// <summary>One baud16 tick, in sixty-fourths of a clk_peri cycle (0 with no divisor set).</summary>
    ulong TickTime => 64UL * registers[0x24] + (registers[0x28] & 0x3F);

    int DataBits => 5 + (int)((registers[0x2C] >> 5) & 3);

    /// <summary>The parity bit of <paramref name="data"/>: EPS selects even parity, SPS a stuck parity bit (the inverse of EPS).
    /// </summary>
    bool Parity(uint data)
    {
        bool even = 0 != (registers[0x2C] & LineEven);
        bool odd = 0 != (System.Numerics.BitOperations.PopCount(data) & 1);
        return 0 != (registers[0x2C] & LineStickParity) ? !even : even ? odd : !odd;
    }

    /// <summary>The pins whose function selects an input of this UART.</summary>
    ulong SelectedPins(int role)
    {
        ulong selected = 0;
        if (null == pins) return 0;
        for (int pin = 0; pins.Count > pin; ++pin)
        {
            uint function = pins.Function(pin);
            if ((FunctionUart == function && role == (pin & 3) && index == (((pin + 4) >> 3) & 1))
                || (rp2350 && FunctionUartAux == function && RoleRx == role && 3 == (pin & 3) && index == (((pin + 2) >> 3) & 1)))
                selected |= 1UL << pin;
        }
        return selected;
    }

    /// <summary>The RX input now, the OR of the pins in <paramref name="selected"/>, with a terminal at one of them holding it high.
    /// </summary>
    ulong ReceiveLevels(ulong selected)
    {
        ulong levels = 0;
        var terminal = connections?.SerialTerminals[index] ?? SerialTerminal.None;
        for (ulong rest = selected; 0 != rest; rest &= rest - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(rest);
            if (SerialTerminal.InsteadOfPin == terminal || (SerialTerminal.AtFreePin == terminal && !pins!.IsDriven(pin)) || pins!.Input(pin))
                levels |= 1UL << pin;
        }
        return levels;
    }

    /// <summary>Whether nUARTCTS is low (asserted).</summary>
    bool ClearToSend
    {
        get
        {
            if (Loopback) return 0 != (registers[0x30] & ControlRts);
            for (ulong rest = SelectedPins(RoleCts); 0 != rest; rest &= rest - 1)
                if (pins!.Input(System.Numerics.BitOperations.TrailingZeroCount(rest))) return false;
            return true;
        }
    }

    /// <summary>The modem inputs that are asserted, as <see cref="modemInputs"/> has them. In loopback they take UARTCR's modem
    /// outputs.</summary>
    uint ModemInputs()
    {
        uint asserted = ClearToSend ? 2u : 0;
        if (!Loopback) return asserted | 0xD;
        uint control = registers[0x30];
        return asserted | (0 != (control & ControlOut1) ? 1u : 0) | (0 != (control & ControlOut2) ? 4u : 0) | (0 != (control & ControlDtr) ? 8u : 0);
    }

    /// <summary>A change of a modem input raises its interrupt.</summary>
    void WatchModemInputs()
    {
        uint now = ModemInputs();
        raw |= now ^ modemInputs;
        modemInputs = now;
    }

    /// <summary>Whether the transmitter may start a character: UARTEN and TXE, CTS asserted under CTSEN,
    /// and no break to send.</summary>
    bool CanTransmit => Enabled && 0 != (registers[0x30] & ControlTransmit) && 0 == (registers[0x2C] & LineBreak)
        && (0 == (registers[0x30] & ControlCtsFlow) || ClearToSend);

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
        int dataBits = DataBits;
        uint data = value & ((1u << dataBits) - 1);
        uint pattern = data << 1;
        int bits = 1 + dataBits;
        if (0 != (lineControl & LineParity))
        {
            if (Parity(data)) pattern |= 1u << bits;
            ++bits;
        }
        int stopBits = 0 != (lineControl & LineTwoStops) ? 2 : 1;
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
                if (Loopback && ReceiverEnabled) Load((ushort)(frame.Value & ((1 << DataBits) - 1)));
                if (!StartNext(frame.End)) return;
            }
            else if (!StartNext(clock + StartLatencyTicks * TickTime)) return;
        }
    }

    /// <summary>Runs the receiver to <see cref="clock"/>, <paramref name="cyclesEach"/> cycles of clk_sys to each of clk_peri.</summary>
    void RunReceiver(double cyclesEach)
    {
        ulong tick = TickTime;
        if (0 == tick || Loopback || (!ReceiverEnabled && !Receiving))
        {
            receivedBits = -1;
            nextSample = clock;
            return;
        }
        if (nextSample > clock) return;
        ulong selected = SelectedPins(RoleRx);
        ulong now = ReceiveLevels(selected);
        ulong cycle = pins?.CycleCount ?? 0;
        // Between characters, an input that has not changed since the last look needs no other.
        double lookedCycles = (clock - nextSample) / 64.0 * cyclesEach;
        bool changed = null != pins && pins.LastInputChange + lookedCycles + 1 >= cycle;
        while (nextSample <= clock)
        {
            if (!changed && !Receiving && (0 != now || awaitsHigh))
            {
                if (0 != now) awaitsHigh = false;
                nextSample += ((clock - nextSample) / tick + 1) * tick;
                return;
            }
            ulong before = (ulong)((clock - nextSample) / 64.0 * cyclesEach);
            ulong then = changed && before < cycle ? pins!.InputsAt(cycle - before, now) & selected : now;
            nextSample += Sample(0 != then) * tick;
        }
    }

    /// <summary>Takes one look at the RX input. Returns the ticks to the next.</summary>
    ulong Sample(bool high)
    {
        if (!Receiving)
        {
            if (high) awaitsHigh = false;
            if (high || awaitsHigh || !ReceiverEnabled) return 1;
            receivedBits = 0;
            receivedPattern = 0;
            return 8;
        }
        if (0 == receivedBits && high)
        {
            // A start bit that did not last.
            receivedBits = -1;
            return 1;
        }
        if (high) receivedPattern |= 1u << receivedBits;
        ++receivedBits;
        int dataBits = DataBits;
        bool hasParity = 0 != (registers[0x2C] & LineParity);
        if (2 + dataBits + (hasParity ? 1 : 0) > receivedBits) return 16;
        receivedBits = -1;
        uint data = (receivedPattern >> 1) & ((1u << dataBits) - 1);
        ushort value = (ushort)data;
        if (0 == receivedPattern)
        {
            awaitsHigh = true;
            value = ErrorBreak | ErrorFraming;
        }
        else
        {
            if (!high) value |= ErrorFraming;
            if (hasParity && Parity(data) != (0 != (receivedPattern & (2u << dataBits)))) value |= ErrorParity;
        }
        Load(value);
        return 1;
    }

    /// <summary>The TX pin's level now: the bit being shifted out, else low during a break (LCR_H.BRK), which waits for
    /// the character to end, else high.</summary>
    bool LineLevel()
    {
        if (shifting is not { } frame) return 0 == (registers[0x2C] & LineBreak);
        if (clock < frame.Start) return true;
        ulong bit = (clock - frame.Start) / frame.BitTime;
        return (ulong)frame.Bits <= bit || 0 != (frame.Pattern & (1u << (int)bit));
    }

    /// <summary>Advances the UART by <paramref name="peripheralCycles"/> cycles of clk_peri, <paramref name="systemCyclesEach"/> of
    /// clk_sys to each, up to the pins' <see cref="IPinBank.CycleCount"/>. Returns whether the TX pin's level changed.</summary>
    public bool Tick(ulong peripheralCycles, double systemCyclesEach = 1)
    {
        clock += 64 * peripheralCycles;
        WatchModemInputs();
        Service();
        RunReceiver(systemCyclesEach);
        if (timeoutAt <= clock)
        {
            timeoutAt = null;
            if (0 != receive.Count) raw |= InterruptReceiveTimeout;
        }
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
                receiveStatus = (receiveStatus & (ErrorOverrun >> 8)) | (uint)(value >> 8) & 0xF;
                if (ReceiveTrigger > receive.Count) raw &= ~InterruptReceive;
                if (0 == receive.Count)
                {
                    raw &= ~InterruptReceiveTimeout;
                    timeoutAt = null;
                }
                ShowRts();
                return value;
            case 0x04: return receiveStatus;
            case 0x18: return FlagRegister;
            case 0x3C: return raw;
            case 0x40: return raw & registers[0x38];
            case >= 0xFE0 and <= 0xFFC: return Identification[(offset - 0xFE0) / 4];
            default: return registers[offset];
        }
    }

    /// <summary>UARTFR.</summary>
    uint FlagRegister
    {
        get
        {
            uint modem = ModemInputs();
            uint flags = ((modem >> 1) & 1) | ((modem >> 2) & 2) | (modem & 4) | ((modem & 1) << 8);
            if (null != shifting || 0 != transmitFifo.Count) flags |= 0x08;
            if (0 == receive.Count) flags |= 0x10;
            if (Depth <= transmitFifo.Count) flags |= 0x20;
            if (Depth <= receive.Count) flags |= 0x40;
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
                if (Depth <= transmitFifo.Count) return;
                transmitFifo.Enqueue((byte)value);
                if (TransmitTrigger < transmitFifo.Count) raw &= ~InterruptTransmit;
                if (null == shifting) StartNext(clock + StartLatencyTicks * TickTime);
                return;
            case 0x04:
                receiveStatus = 0;
                return;
            case 0x44:
                raw &= ~value;
                // Data still waiting times out again.
                if (0 != (value & InterruptReceiveTimeout) && 0 != receive.Count && null == timeoutAt) timeoutAt = clock + 16 * TimeoutBits * TickTime;
                return;
            default:
                // UARTIBRD has 16 bits and UARTFBRD 6.
                registers[offset] = offset switch { 0x24 => value & 0xFFFF, 0x28 => value & 0x3F, _ => value };
                if (offset is not (0x2C or 0x30)) return;
                if (null == shifting) StartNext(clock + StartLatencyTicks * TickTime);
                WatchModemInputs();
                ShowRts();
                return;
        }
    }
}
