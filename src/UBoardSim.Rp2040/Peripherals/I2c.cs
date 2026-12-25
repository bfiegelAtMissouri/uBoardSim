// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.3 (I2C, a Synopsys DW_apb_i2c); RP2350 Datasheet, section 12.2.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>A target's answer to a byte: acknowledged, not acknowledged, or not ready yet (the target holds SCL low
/// and the controller tries again later).</summary>
public enum I2cReply
{
    Ack,
    Nack,
    Stretch,
}

/// <summary>A target device on an I2C bus.</summary>
public interface II2cTarget
{
    /// <summary>Called with the 7-bit address of each START or repeated START; returns true to acknowledge it.
    /// </summary>
    bool Start(int address, bool read);

    /// <summary>A byte the controller writes.</summary>
    I2cReply Write(byte value);

    /// <summary>The next byte the controller reads; <see cref="I2cReply.Stretch"/> while the target has none yet.
    /// </summary>
    I2cReply Read(out byte value);

    /// <summary>The STOP that ends the transfer.</summary>
    void Stop();
}

/// <summary>The targets on one I2C bus. Controllers that share a bus object share the bus.</summary>
public sealed class I2cBus
{
    public List<II2cTarget> Targets { get; } = [];
}

/// <summary>
/// A DW_apb_i2c controller with its 16-entry transmit and receive FIFOs, as a controller (IC_CON MASTER_MODE) or a
/// target (at IC_SAR, on <see cref="Bus"/>, where another controller can reach it). As a controller, IC_DATA_CMD
/// commands go out one byte at a time: a START with the address (IC_TAR) before the first byte, a repeated START when
/// the command asks for one or the direction changes, and a STOP after a command that asks for one. Each byte (and
/// the address) takes 9 periods of SCL (see <see cref="PeriodCycles"/>, with the pull-ups' rise time), and
/// <see cref="StartCycles"/> and <see cref="StopCycles"/> give a START's and a STOP's times, all as measured on a Pico 2 W
/// (tools/measurements/rp2350_bus). A target that does not acknowledge its address or a
/// written byte aborts the transfer after that byte's acknowledge (TX_ABRT with the reason in IC_TX_ABRT_SOURCE, the
/// transmit FIFO flushed, then a STOP). As a target, written bytes go to the receive FIFO (the controller waits while
/// it is full) and a read raises RD_REQ once and waits until software writes a byte. Interrupts, IC_STATUS, and the DMA
/// requests follow the FIFO levels and the thresholds. While something in the circuit drives the controller's pins, the bus is there,
/// bit by bit (I2c.Lines.cs), and has 10-bit addresses and general calls too; otherwise it is <see cref="Bus"/>, whose devices take whole
/// bytes, with the pads' pull-ups alone.
/// </summary>
public sealed partial class I2c : IRpDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => 0x10 == offset || (0x40 <= offset && 0x68 >= offset) || 0xA8 == offset;

    public const uint Function = 3;
    public const int FifoDepth = 16;
    const uint RxUnder = 1, RxOver = 2, RxFull = 4, TxOver = 8, TxEmpty = 0x10, ReadRequest = 0x20, TxAbort = 0x40,
        RxDone = 0x80, ActivityBit = 0x100, StopDetected = 0x200, StartDetected = 0x400, RestartDetected = 0x1000;
    readonly Queue<ushort> transmit = new();

    /// <summary>The bytes received, each with <see cref="FirstDataByte"/> if it was a target's first after its address.</summary>
    readonly Queue<ushort> receive = new();
    const ushort FirstDataByte = 0x800;
    readonly TargetPort port;
    I2cBus bus;
    uint control = 0x65, targetAddress = 0x55, ownAddress = 0x55, mask = 0x8FF, raw, rxThreshold, txThreshold,
        enable, abortSource, dmaControl, dmaTransmitLevel, dmaReceiveLevel;
    readonly uint[] sclCounts = [0x28, 0x2F, 0x06, 0x0D];
    uint sdaHold = 1, sdaSetup = 0x64, spikeLength = 7, ackGeneralCall = 1, dataNack;

    // The controller's transfer: the addressed target, the direction, and the byte being shifted.
    II2cTarget? addressed;
    bool active, reading, byteInProgress, targetActive, firstByte, stopPending, addressNotAcknowledged;
    ushort command;
    ulong cyclesLeft;

    /// <summary>The time from SCL's or SDA's release until the controller sees it high, through the pads' pull-ups: a
    /// Pico 2 W's with nothing wired. Every bus is taken to have only those pull-ups.</summary>
    public const double RiseNanoseconds = 250;

    /// <summary>The cycles from a command written to an idle controller until SDA falls.</summary>
    const int LaunchCycles = 10;

    /// <summary>The cycles from SDA's rise at a STOP to STOP_DET, beyond twice the spike filter's length.</summary>
    const int StopDetectCycles = 10;

    /// <summary>The frequency of clk_sys, which the controller counts, for the rise time.</summary>
    public ulong SystemHz { get; set; }

    /// <summary>The I2C instance, 0 or 1, for its pins.</summary>
    public int Index { get; }

    /// <summary>The DREQ number of the transmit FIFO; the receive FIFO's is the next.</summary>
    public int TransmitDreq { get; }

    public I2c(int index, bool rp2350, IPinBank? pins = null)
    {
        this.pins = pins;
        Index = index;
        TransmitDreq = (rp2350 ? 44 : 32) + 2 * index;
        port = new TargetPort(this);
        bus = new I2cBus();
        bus.Targets.Add(port);
    }

    /// <summary>The bus: the targets this controller reaches, and where it is a target itself. Setting it moves the
    /// controller's own target port to the new bus.</summary>
    public I2cBus Bus
    {
        get => bus;
        set
        {
            bus.Targets.Remove(port);
            bus = value;
            if (!bus.Targets.Contains(port)) bus.Targets.Add(port);
        }
    }

    bool Enabled => 0 != (enable & 1);

    /// <summary>Whether the controller has a transfer under way or commands waiting.</summary>
    public bool Busy => Enabled && ControllerMode && (active || stopPending || 0 != transmit.Count);
    bool ControllerMode => 0 != (control & 1);
    bool TargetMode => 0 == (control & 0x40) && !ControllerMode;

    public bool TransmitDreqReady => 0 != (dmaControl & 2) && Enabled && transmit.Count <= dmaTransmitLevel;
    public bool ReceiveDreqReady => 0 != (dmaControl & 1) && receive.Count > dmaReceiveLevel;

    uint RawInterrupts
    {
        get
        {
            uint value = raw & ~(RxFull | TxEmpty | ActivityBit);
            if (receive.Count > rxThreshold) value |= RxFull;
            bool shifting = 0 != (control & 0x100) && byteInProgress;
            if (Enabled && transmit.Count <= txThreshold && !shifting) value |= TxEmpty;
            if (active || targetActive || 0 != (raw & ActivityBit)) value |= ActivityBit;
            return value;
        }
    }

    public bool Interrupt => 0 != (RawInterrupts & mask);

    /// <summary>Advances the controller by <paramref name="systemCycles"/> cycles of clk_sys, from cycle <paramref name="firstCycle"/>.
    /// </summary>
    public void Tick(ulong systemCycles, ulong firstCycle = 0)
    {
        if (null != pins)
        {
            FindPins();
            if (OnWires)
            {
                ulong end = pins.CycleCount;
                pins.CycleCount = firstCycle;
                lineCycle = firstCycle;
                FollowLines();
                if (ControllerMode) TickLines(systemCycles, firstCycle);
                else TickTarget(systemCycles, firstCycle);
                pins.CycleCount = Math.Max(end, pins.CycleCount);
                return;
            }
        }
        if (!Enabled || !ControllerMode) return;
        while (0 < systemCycles)
        {
            if (stopPending)
            {
                ulong wait = Math.Min(systemCycles, cyclesLeft);
                cyclesLeft -= wait;
                systemCycles -= wait;
                if (0 != cyclesLeft) return;
                stopPending = false;
                Stop();
                continue;
            }
            if (!byteInProgress)
            {
                if (0 == transmit.Count) return;
                if (!BeginCommand()) continue;
            }
            ulong step = Math.Min(systemCycles, cyclesLeft);
            cyclesLeft -= step;
            systemCycles -= step;
            if (0 != cyclesLeft) return;
            if (!FinishByte()) return;
        }
    }

    /// <summary>The cycles of clk_sys SCL or SDA takes to rise.</summary>
    ulong RiseCycles => (ulong)Math.Round(RiseNanoseconds * SystemHz / 1e9, MidpointRounding.AwayFromZero);

    /// <summary>HCNT of the speed in IC_CON, SS or FS.</summary>
    uint HighCount => sclCounts[1 == ((control >> 1) & 3) ? 0 : 2];

    /// <summary>LCNT of the speed in IC_CON, SS or FS.</summary>
    uint LowCount => sclCounts[1 == ((control >> 1) & 3) ? 1 : 3];

    /// <summary>One SCL period: LCNT + 1 cycles low, then the rise, then HCNT + SPKLEN + 7 cycles high.</summary>
    ulong PeriodCycles => LowCount + 1 + RiseCycles + HighCount + spikeLength + 7;

    /// <summary>A byte and its acknowledge: 9 periods of SCL.</summary>
    ulong ByteCycles => 9 * PeriodCycles;

    /// <summary>A START: SDA falls, and SCL follows HCNT + SPKLEN + 7 cycles later.</summary>
    ulong StartCycles => HighCount + spikeLength + 7;

    /// <summary>A STOP after the last acknowledge: one more period of SCL, SDA's rise, and the time until STOP_DET.
    /// </summary>
    ulong StopCycles => PeriodCycles + RiseCycles + 2 * spikeLength + StopDetectCycles;

    /// <summary>Takes the next command and sends the START and address if it needs them. Returns false after an
    /// address that no target acknowledged.</summary>
    bool BeginCommand()
    {
        command = transmit.Peek();
        bool read = 0 != (command & 0x100);
        bool restart = 0 != (command & 0x400) || (active && read != reading && 0 != (control & 0x20));
        cyclesLeft = ByteCycles + (active ? 0u : LaunchCycles);
        if (!active || restart)
        {
            int address = (int)(targetAddress & 0x7F);
            addressed = null;
            foreach (var target in bus.Targets)
            {
                if (ReferenceEquals(target, port)) continue;
                if (!target.Start(address, read)) continue;
                addressed = target;
                break;
            }
            active = true;
            reading = read;
            raw |= ActivityBit;
            cyclesLeft += StartCycles + ByteCycles;
            if (null == addressed)
            {
                // The address goes out and its acknowledge is sampled before the controller aborts.
                cyclesLeft -= ByteCycles;
                addressNotAcknowledged = true;
                byteInProgress = true;
                return true;
            }
        }
        transmit.Dequeue();
        byteInProgress = true;
        return true;
    }

    /// <summary>Completes the byte in progress. Returns false while the target stretches the clock.</summary>
    bool FinishByte()
    {
        if (addressNotAcknowledged)
        {
            addressNotAcknowledged = false;
            byteInProgress = false;
            Abort(1);
            return true;
        }
        if (reading)
        {
            var reply = addressed!.Read(out byte value);
            if (I2cReply.Stretch == reply)
            {
                cyclesLeft = 1;
                return false;
            }
            if (FifoDepth <= receive.Count) raw |= RxOver;
            else receive.Enqueue(value);
        }
        else
        {
            var reply = addressed!.Write((byte)command);
            if (I2cReply.Stretch == reply)
            {
                cyclesLeft = 1;
                return false;
            }
            if (I2cReply.Nack == reply)
            {
                byteInProgress = false;
                Abort(8);
                return true;
            }
        }
        byteInProgress = false;
        if (0 != (command & 0x200))
        {
            stopPending = true;
            cyclesLeft = StopCycles;
        }
        return true;
    }

    void Abort(uint source)
    {
        uint flushed = (uint)transmit.Count;
        transmit.Clear();
        abortSource = source | (flushed << 23);
        raw |= TxAbort;
        byteInProgress = addressNotAcknowledged = false;
        stopPending = true;
        cyclesLeft = StopCycles;
    }

    void Stop()
    {
        addressed?.Stop();
        addressed = null;
        active = false;
        raw |= StopDetected;
    }

    /// <summary>This controller as a target on its bus.</summary>
    sealed class TargetPort(I2c owner) : II2cTarget
    {
        /// <summary>RD_REQ was raised for the byte the controller waits for: it rises once for each byte, however long
        /// software takes to clear it and write the byte.</summary>
        bool requested;

        public bool Start(int address, bool read)
        {
            if (!owner.Enabled || !owner.TargetMode || (owner.ownAddress & 0x7F) != address) return false;
            owner.raw |= owner.targetActive ? RestartDetected | StartDetected : StartDetected;
            owner.targetActive = true;
            owner.firstByte = true;
            requested = false;
            return true;
        }

        public I2cReply Write(byte value)
        {
            if (FifoDepth <= owner.receive.Count) return I2cReply.Stretch;
            owner.receive.Enqueue((ushort)(value | (owner.firstByte ? FirstDataByte : 0)));
            owner.firstByte = false;
            return I2cReply.Ack;
        }

        public I2cReply Read(out byte value)
        {
            value = 0;
            if (0 == owner.transmit.Count)
            {
                if (!requested) owner.raw |= ReadRequest;
                requested = true;
                return I2cReply.Stretch;
            }
            requested = false;
            value = (byte)owner.transmit.Dequeue();
            owner.raw |= RxDone;
            return I2cReply.Ack;
        }

        public void Stop()
        {
            if (!owner.targetActive) return;
            owner.targetActive = false;
            owner.raw |= StopDetected;
        }
    }

    uint Clear(uint bits)
    {
        uint was = raw & bits;
        raw &= ~bits;
        return 0 != was ? 1u : 0;
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return control;
            case 0x04: return targetAddress;
            case 0x08: return ownAddress;
            case 0x10:
                if (0 == receive.Count)
                {
                    raw |= RxUnder;
                    return 0;
                }
                uint received = receive.Dequeue();
                ServeTarget();
                return received;
            case 0x14: return sclCounts[0];
            case 0x18: return sclCounts[1];
            case 0x1C: return sclCounts[2];
            case 0x20: return sclCounts[3];
            case 0x2C: return RawInterrupts & mask;
            case 0x30: return mask;
            case 0x34: return RawInterrupts;
            case 0x38: return rxThreshold;
            case 0x3C: return txThreshold;
            case 0x40:
                abortSource = 0;
                return Clear(RxUnder | RxOver | TxOver | ReadRequest | TxAbort | RxDone | ActivityBit | StopDetected
                    | StartDetected | 0x800 | RestartDetected);
            case 0x44: return Clear(RxUnder);
            case 0x48: return Clear(RxOver);
            case 0x4C: return Clear(TxOver);
            case 0x50: return Clear(ReadRequest);
            case 0x54:
                abortSource = 0;
                return Clear(TxAbort);
            case 0x58: return Clear(RxDone);
            case 0x5C: return Clear(ActivityBit);
            case 0x60: return Clear(StopDetected);
            case 0x64: return Clear(StartDetected);
            case 0x68: return Clear(0x800);
            case 0x6C: return enable;
            case 0x70:
                return (active || stopPending || targetActive ? 1u : 0) | (FifoDepth > transmit.Count ? 2u : 0)
                    | (0 == transmit.Count ? 4u : 0) | (0 != receive.Count ? 8u : 0) | (FifoDepth <= receive.Count ? 0x10u : 0)
                    | (active ? 0x20u : 0) | (targetActive ? 0x40u : 0);
            case 0x74: return (uint)transmit.Count;
            case 0x78: return (uint)receive.Count;
            case 0x7C: return sdaHold;
            case 0x80: return abortSource;
            case 0x84: return dataNack;
            case 0x88: return dmaControl;
            case 0x8C: return dmaTransmitLevel;
            case 0x90: return dmaReceiveLevel;
            case 0x94: return sdaSetup;
            case 0x98: return ackGeneralCall;
            case 0x9C: return enable & 1;
            case 0xA0: return spikeLength;
            case 0xA8: return Clear(RestartDetected);
            case 0xF4: return 0x00FF_FFEF;
            case 0xF8: return 0x3230_312A;
            case 0xFC: return 0x4457_0140;
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00: if (!Enabled) control = value & 0x7FF; break;
            case 0x04: targetAddress = value & 0xFFF; break;
            case 0x08: if (!Enabled) ownAddress = value & 0x3FF; break;
            case 0x10:
                if (FifoDepth <= transmit.Count)
                {
                    raw |= TxOver;
                    break;
                }
                // After an abort the FIFO is held empty until the program reads IC_CLR_TX_ABRT.
                if (0 != (raw & TxAbort)) break;
                transmit.Enqueue((ushort)(value & 0x7FF));
                ServeTarget();
                break;
            case 0x14: sclCounts[0] = value & 0xFFFF; break;
            case 0x18: sclCounts[1] = value & 0xFFFF; break;
            case 0x1C: sclCounts[2] = value & 0xFFFF; break;
            case 0x20: sclCounts[3] = value & 0xFFFF; break;
            case 0x30: mask = value & 0x1FFF; break;
            case 0x38: rxThreshold = value & 0xFF; break;
            case 0x3C: txThreshold = value & 0xFF; break;
            case 0x6C:
                if (0 != (value & 2) && active && OnWires)
                {
                    abortRequested = true;
                    enable |= value & 7;
                    break;
                }
                if (0 != (value & 2) && active)
                {
                    Abort(1u << 16);
                    value &= ~2u;
                }
                enable = value & 5;
                if (!Enabled)
                {
                    transmit.Clear();
                    receive.Clear();
                    active = byteInProgress = targetActive = stopPending = addressNotAcknowledged = false;
                    addressed = null;
                    LeaveLines();
                }
                FindPins();
                break;
            case 0x7C: sdaHold = value; break;
            case 0x84: dataNack = value & 1; break;
            case 0x88: dmaControl = value & 3; break;
            case 0x8C: dmaTransmitLevel = value & 0xF; break;
            case 0x90: dmaReceiveLevel = value & 0xF; break;
            case 0x94: sdaSetup = value & 0xFF; break;
            case 0x98: ackGeneralCall = value & 1; break;
            case 0xA0: spikeLength = value & 0xFF; break;
        }
    }
}
