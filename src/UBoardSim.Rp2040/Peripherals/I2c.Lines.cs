// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.3 (I2C); RP2350 Datasheet, section 12.2; UM10204, the I2C-bus specification.

using System.Numerics;

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The controller on its pins, bit by bit, while something in the circuit drives them. As a controller it takes the times that a
/// Pico 2 W showed (tools/measurements/rp2350_bus): SDA falls for a START, and SCL follows HCNT + SPKLEN + 7 cycles later; each
/// period of SCL is LCNT + 1 cycles low and, once the line is high, HCNT + SPKLEN + 7 cycles more; SDA changes IC_SDA_HOLD's cycles
/// after SCL falls. While SCL is held low by a target, the controller waits. With no command after a byte it holds SCL low: before the
/// acknowledge of a byte read, since the next command decides whether it is the last. SDA low where the controller let it go loses
/// the arbitration. As a target it follows the lines' edges, holds SCL low for a byte to send until the program writes one, and lets
/// it go IC_SDA_SETUP cycles after that. Both take addresses of 7 and 10 bits and the general call.
/// </summary>
public sealed partial class I2c
{
    const uint GeneralCall = 0x800;
    const uint AbortAddress = 1, AbortTenBitFirst = 2, AbortTenBitSecond = 4, AbortData = 8, AbortGeneralCall = 0x10,
        AbortArbitration = 1u << 12, AbortFlushed = 1u << 13, AbortUser = 1u << 16;
    const uint ControlTenBitTarget = 8, ControlTenBitController = 0x10, ControlRestart = 0x20, ControlStopIfAddressed = 0x80, ControlHoldWhenFull = 0x200;
    const uint CommandRead = 0x100, CommandStop = 0x200, CommandRestart = 0x400;
    const int AcknowledgeBit = 8;

    /// <summary>What the controller waits for: a command, the bus and the start of a transfer, the time after SDA's fall, the
    /// moment in SCL's low time when SDA changes, its end, SCL's rise, the end of its high time, a command after a byte, and
    /// STOP_DET.</summary>
    enum Step { Idle, Launch, StartHold, DataHold, Low, Rise, High, NextCommand, ReadCommand, StopDetect }

    /// <summary>What the present period of SCL carries.</summary>
    enum Content { Bit, Restart, Stop }

    /// <summary>The byte on the lines.</summary>
    enum Phase { Idle, Address, SecondAddress, Write, Read, Ignore }

    readonly IPinBank? pins;
    ulong sdaPins, sclPins;
    bool sdaLow, sclLow, sdaSeen = true, sclSeen = true, busBusy;

    Step step;
    Content content;
    Phase sendPhase;
    ulong stepCycles, lineCycle;
    int sendBit;
    uint sendShift, abortReason;
    bool tenBitRead, abortRequested;

    Phase targetPhase;
    int targetBit;
    uint targetShift;
    bool restarted, tenBitMatched, controllerAcknowledged, awaitsByte, awaitsRoom;

    /// <summary>The cycles until the target lets SCL go, or 0.</summary>
    ulong releaseCycles;

    /// <summary>Whether the pins carry the bus: something in the circuit drives them, and no simulated target stands on
    /// <see cref="Bus"/>.</summary>
    bool OnWires { get; set; }

    /// <summary>Whether the bus is on the pins and something happens there that takes time.</summary>
    public bool BusyOnWires => OnWires && (Busy || 0 != releaseCycles);

    void FindPins()
    {
        (sdaPins, sclPins) = (0, 0);
        if (null == pins || !Enabled)
        {
            OnWires = false;
            return;
        }
        bool driven = false;
        for (int pin = 0; pins.Count > pin; ++pin)
        {
            if (Function != pins.Function(pin) || Index != ((pin >> 1) & 1)) continue;
            if (0 == (pin & 1)) sdaPins |= 1UL << pin;
            else sclPins |= 1UL << pin;
            driven |= pins.IsDriven(pin);
        }
        bool was = OnWires;
        OnWires = driven && 0 != sdaPins && 0 != sclPins && bus.Targets.TrueForAll(target => target is TargetPort);
        pins.Watch(this, OnWires ? sdaPins | sclPins : 0, FollowLines);
        if (OnWires && !was) (sdaSeen, sclSeen, busBusy) = (High(sdaPins), High(sclPins), false);
    }

    bool High(ulong of)
    {
        for (ulong rest = of; 0 != rest; rest &= rest - 1)
            if (pins!.Input(BitOperations.TrailingZeroCount(rest))) return true;
        return false;
    }

    /// <summary>The output of a pin with the I2C function: the lines are open-drain, pulled low or released.</summary>
    public (bool Output, bool Enable)? Output(int pin) => Index == ((pin >> 1) & 1) ? (false, 0 == (pin & 1) ? sdaLow : sclLow) : null;

    void DriveSda(bool low)
    {
        if (low == sdaLow) return;
        sdaLow = low;
        pins!.CycleCount = Math.Max(pins.CycleCount, lineCycle);
        pins.Update(sdaPins);
        FollowLines();
    }

    void DriveScl(bool low)
    {
        if (low == sclLow) return;
        sclLow = low;
        pins!.CycleCount = Math.Max(pins.CycleCount, lineCycle);
        pins.Update(sclPins);
        FollowLines();
    }

    /// <summary>Lets the lines go, SCL first, as the block is turned off.</summary>
    void LeaveLines()
    {
        (step, sendPhase, targetPhase) = (Step.Idle, Phase.Idle, Phase.Idle);
        abortRequested = awaitsByte = awaitsRoom = false;
        releaseCycles = 0;
        if (null == pins || (!sclLow && !sdaLow)) return;
        DriveScl(false);
        DriveSda(false);
    }

    // ------------------------------------------------------------------ the controller

    ulong HighCycles => HighCount + spikeLength + 7;

    ulong HoldCycles => Math.Clamp(sdaHold & 0xFFFF, 1, Math.Max(1, LowCount));

    void TickLines(ulong cycles, ulong firstCycle)
    {
        ulong end = firstCycle + cycles, at = firstCycle;
        while (true)
        {
            lineCycle = at;
            switch (step)
            {
                case Step.Idle:
                    if (0 == transmit.Count || busBusy || !High(sclPins) || !High(sdaPins)) return;
                    Await(Step.Launch, LaunchCycles);
                    break;
                case Step.Rise:
                    if (!High(sclPins)) return;
                    Await(Step.High, HighCycles);
                    break;
                case Step.NextCommand:
                    if (0 == transmit.Count && !abortRequested) return;
                    NextCommand();
                    break;
                case Step.ReadCommand:
                    if (0 == transmit.Count && !abortRequested) return;
                    AcknowledgeRead();
                    break;
            }
            ulong run = Math.Min(end - at, stepCycles);
            at += run;
            stepCycles -= run;
            if (0 != stepCycles) return;
            lineCycle = at;
            // SCL's rise and a missing command are looked for again from where they stand.
            if (step is not (Step.Idle or Step.Rise or Step.NextCommand or Step.ReadCommand)) EndStep();
            if (at == end && 0 != stepCycles) return;
        }
    }

    void Await(Step next, ulong cycles) => (step, stepCycles) = (next, cycles);

    void EndStep()
    {
        switch (step)
        {
            case Step.Launch:
                active = true;
                raw |= ActivityBit;
                Start();
                break;
            case Step.StartHold:
                DriveScl(true);
                Await(Step.DataHold, HoldCycles);
                break;
            case Step.DataHold:
                DriveSda(content switch
                {
                    Content.Restart => false,
                    Content.Stop => true,
                    _ => SendsLow(),
                });
                Await(Step.Low, LowCount + 1 - HoldCycles);
                break;
            case Step.Low:
                DriveScl(false);
                Await(Step.Rise, 0);
                break;
            case Step.High:
                EndPeriod();
                break;
            case Step.StopDetect:
                active = false;
                raw |= StopDetected;
                step = Step.Idle;
                break;
        }
    }

    /// <summary>Pulls SDA low for a START and takes the address and the direction of the command that waits.</summary>
    void Start()
    {
        bool general = 0x800 == (targetAddress & 0xC00);
        bool read = 0 != transmit.Count && 0 != (transmit.Peek() & CommandRead);
        uint address = general ? 0 : targetAddress & 0x3FF;
        reading = read;
        sendPhase = Phase.Address;
        if (0 != (control & ControlTenBitController) && !general)
        {
            sendShift = 0xF0 | (address >> 7 & 6) | (tenBitRead ? 1u : 0);
        }
        else
        {
            sendShift = (address & 0x7F) << 1 | (read ? 1u : 0);
        }
        abortReason = general ? AbortGeneralCall : 0 != (control & ControlTenBitController) ? AbortTenBitFirst : AbortAddress;
        sendBit = 0;
        content = Content.Bit;
        DriveSda(true);
        Await(Step.StartHold, HighCycles);
    }

    bool SendsLow() => Phase.Read == sendPhase ? AcknowledgeBit == sendBit && 0 != sendShift
        : AcknowledgeBit != sendBit && 0 == (sendShift >> (7 - sendBit) & 1);

    void NextPeriod(Content carries)
    {
        content = carries;
        Await(Step.DataHold, HoldCycles);
    }

    /// <summary>The end of SCL's high time.</summary>
    void EndPeriod()
    {
        bool sda = High(sdaPins);
        if (Content.Restart == content)
        {
            Start();
            return;
        }
        if (Content.Stop == content)
        {
            DriveSda(false);
            Await(Step.StopDetect, 2 * spikeLength + StopDetectCycles);
            return;
        }
        if (Phase.Read != sendPhase && AcknowledgeBit != sendBit && !sda && !SendsLow())
        {
            // Another controller sends a 0 where this one sends a 1.
            Flush(AbortArbitration);
            LeaveLines();
            active = false;
            return;
        }
        DriveScl(true);
        if (AcknowledgeBit == sendBit)
        {
            EndByte(!sda);
            return;
        }
        if (Phase.Read == sendPhase) sendShift = sendShift << 1 | (sda ? 1u : 0);
        ++sendBit;
        if (Phase.Read == sendPhase && AcknowledgeBit == sendBit)
        {
            if (FifoDepth <= receive.Count) raw |= RxOver;
            else receive.Enqueue((byte)sendShift);
            if (0 != (command & CommandStop)) AcknowledgeRead();
            else Await(Step.ReadCommand, 0);
            return;
        }
        NextPeriod(Content.Bit);
    }

    /// <summary>Acknowledges the byte read, unless it is the last of its transfer.</summary>
    void AcknowledgeRead()
    {
        bool last = 0 != (command & CommandStop) || abortRequested || 0 != (transmit.Peek() & CommandRestart) || 0 == (transmit.Peek() & CommandRead);
        sendShift = last ? 0u : 1u;
        NextPeriod(Content.Bit);
    }

    /// <summary>The end of a byte's acknowledge, SCL low.</summary>
    void EndByte(bool acknowledged)
    {
        if (Phase.Read != sendPhase && !acknowledged)
        {
            Flush(abortReason);
            NextPeriod(Content.Stop);
            return;
        }
        bool tenBits = 0 != (control & ControlTenBitController) && AbortGeneralCall != abortReason;
        switch (sendPhase)
        {
            case Phase.Address when tenBits && !tenBitRead:
                sendPhase = Phase.SecondAddress;
                sendShift = targetAddress & 0xFF;
                abortReason = AbortTenBitSecond;
                sendBit = 0;
                NextPeriod(Content.Bit);
                return;
            case Phase.SecondAddress when reading:
                // A 10-bit address is written, then its first byte is sent again after a repeated START, to read.
                tenBitRead = true;
                NextPeriod(Content.Restart);
                return;
            case Phase.Address or Phase.SecondAddress:
                tenBitRead = false;
                BeginByte();
                return;
        }
        byteInProgress = false;
        if (0 != (command & CommandStop) && !abortRequested) NextPeriod(Content.Stop);
        else Await(Step.NextCommand, 0);
    }

    void NextCommand()
    {
        if (abortRequested)
        {
            abortRequested = false;
            enable &= ~2u;
            Flush(AbortUser);
            NextPeriod(Content.Stop);
            return;
        }
        uint next = transmit.Peek();
        bool turns = reading != (0 != (next & CommandRead));
        if (0 == (next & CommandRestart) && !turns) BeginByte();
        else NextPeriod(0 != (control & ControlRestart) ? Content.Restart : Content.Stop);
    }

    void BeginByte()
    {
        command = transmit.Dequeue();
        byteInProgress = true;
        sendPhase = reading ? Phase.Read : Phase.Write;
        sendShift = reading ? 0 : command & 0xFFu;
        abortReason = AbortData;
        sendBit = 0;
        NextPeriod(Content.Bit);
    }

    /// <summary>Raises TX_ABRT for <paramref name="reason"/> and empties the transmit FIFO.</summary>
    void Flush(uint reason)
    {
        abortSource = reason | (uint)transmit.Count << 23;
        transmit.Clear();
        raw |= TxAbort;
        byteInProgress = tenBitRead = false;
    }

    // ------------------------------------------------------------------ the target, and the bus's state

    /// <summary>Takes the lines' levels, which may have changed.</summary>
    void FollowLines()
    {
        if (!OnWires) return;
        bool scl = High(sclPins), sda = High(sdaPins);
        if (scl == sclSeen && sda == sdaSeen) return;
        bool condition = scl && sclSeen, moved = scl != sclSeen;
        (sclSeen, sdaSeen) = (scl, sda);
        lineCycle = Math.Max(lineCycle, pins!.CycleCount);
        if (condition)
        {
            if (sda) SeeStop();
            else SeeStart();
        }
        else if (moved && TargetMode && targetPhase is not (Phase.Idle or Phase.Ignore))
        {
            if (scl) TargetRise();
            else TargetFall();
        }
    }

    void SeeStart()
    {
        restarted = busBusy;
        busBusy = true;
        raw |= StartDetected;
        if (!TargetMode) return;
        if (!restarted) tenBitMatched = false;
        targetActive = false;
        (targetPhase, targetBit, targetShift) = (Phase.Address, 0, 0);
        DriveSda(false);
    }

    void SeeStop()
    {
        busBusy = false;
        if (!TargetMode) return;
        if (targetActive || 0 == (control & ControlStopIfAddressed)) raw |= StopDetected;
        targetActive = tenBitMatched = false;
        targetPhase = Phase.Idle;
    }

    void TargetRise()
    {
        if (AcknowledgeBit == targetBit) controllerAcknowledged = !High(sdaPins);
        else targetShift = targetShift << 1 | (High(sdaPins) ? 1u : 0);
        ++targetBit;
    }

    void TargetFall()
    {
        switch (targetPhase)
        {
            case Phase.Address or Phase.SecondAddress when AcknowledgeBit == targetBit:
                if (Addressed()) DriveSda(true);
                else targetPhase = Phase.Ignore;
                break;
            case Phase.Address or Phase.SecondAddress when AcknowledgeBit < targetBit:
                DriveSda(false);
                if (Phase.Address == targetPhase && tenBitMatched && 0 == (targetShift & 1))
                {
                    (targetPhase, targetBit, targetShift) = (Phase.SecondAddress, 0, 0);
                    break;
                }
                bool read = Phase.Address == targetPhase && 0 != (targetShift & 1);
                (targetPhase, targetBit, targetShift) = (read ? Phase.Read : Phase.Write, 0, 0);
                if (read) SendByte(true);
                break;
            case Phase.Write when AcknowledgeBit == targetBit:
                if (0 != (dataNack & 1)) targetPhase = Phase.Ignore;
                else if (FifoDepth <= receive.Count && 0 != (control & ControlHoldWhenFull))
                {
                    awaitsRoom = true;
                    DriveScl(true);
                }
                else TakeByte();
                break;
            case Phase.Write when AcknowledgeBit < targetBit:
                DriveSda(false);
                (targetBit, targetShift) = (0, 0);
                break;
            case Phase.Read when AcknowledgeBit > targetBit:
                DriveSda(0 == (sendShift >> (7 - targetBit) & 1));
                break;
            case Phase.Read when AcknowledgeBit == targetBit:
                DriveSda(false);
                break;
            case Phase.Read:
                targetBit = 0;
                if (controllerAcknowledged) SendByte(false);
                else
                {
                    raw |= RxDone;
                    targetPhase = Phase.Ignore;
                }
                break;
        }
    }

    /// <summary>Whether the address byte just received is this target's.</summary>
    bool Addressed()
    {
        bool tenBits = 0 != (control & ControlTenBitTarget), read = 0 != (targetShift & 1);
        if (Phase.SecondAddress == targetPhase)
        {
            if ((ownAddress & 0xFF) != targetShift) return tenBitMatched = false;
        }
        else if (0 == targetShift && 0 != ackGeneralCall)
        {
            raw |= GeneralCall;
        }
        else if (tenBits)
        {
            bool first = (0xF0 | (ownAddress >> 7 & 6)) == (targetShift & 0xFE);
            // To read, the first byte alone comes again, after a repeated START.
            if (!first || (read && !tenBitMatched)) return false;
            tenBitMatched = true;
            if (!read) return true;
        }
        else if ((ownAddress & 0x7F) != targetShift >> 1) return false;
        if (restarted) raw |= RestartDetected;
        raw |= ActivityBit;
        targetActive = firstByte = true;
        return true;
    }

    /// <summary>Puts the byte received in the FIFO, or loses it with RX_OVER where it is full, and acknowledges it.</summary>
    void TakeByte()
    {
        if (FifoDepth <= receive.Count) raw |= RxOver;
        else receive.Enqueue((ushort)(targetShift & 0xFF | (firstByte ? FirstDataByte : 0)));
        firstByte = false;
        DriveSda(true);
    }

    /// <summary>Starts the next byte to a controller that reads, or holds SCL low and asks the program for one. What the FIFO holds
    /// from before the request, <paramref name="requested"/>, is thrown away.</summary>
    void SendByte(bool requested)
    {
        if (requested && 0 != transmit.Count) Flush(AbortFlushed);
        if (0 == transmit.Count)
        {
            raw |= ReadRequest;
            awaitsByte = true;
            DriveScl(true);
            return;
        }
        LoadByte();
    }

    void LoadByte()
    {
        sendShift = transmit.Dequeue() & 0xFFu;
        DriveSda(0 == (sendShift & 0x80));
    }

    /// <summary>Goes on after the program wrote to or read from the FIFOs while SCL was held for it.</summary>
    void ServeTarget()
    {
        if (!OnWires) return;
        lineCycle = pins!.CycleCount;
        if (awaitsByte && 0 != transmit.Count)
        {
            awaitsByte = false;
            LoadByte();
            releaseCycles = Math.Max(1, sdaSetup);
        }
        if (awaitsRoom && FifoDepth > receive.Count)
        {
            awaitsRoom = false;
            TakeByte();
            releaseCycles = Math.Max(1, sdaSetup);
        }
    }

    void TickTarget(ulong cycles, ulong firstCycle)
    {
        if (0 == releaseCycles) return;
        ulong run = Math.Min(cycles, releaseCycles);
        releaseCycles -= run;
        if (0 != releaseCycles) return;
        lineCycle = firstCycle + run;
        DriveScl(false);
    }
}
