// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The SD/MMC host controller (SDHOST, a Synopsys DesignWare mobile storage host; ESP-IDF soc/esp32s3/include/soc/sdmmc_reg.h) with two
/// card slots (<see cref="Cards"/>). Commands, replies, and blocks take their clocks of the card's clock, and RINTSTS and STATUS change
/// when a Feather's did (tools/measurements/s3_sd_host). A command that the program starts waits for the one before, and with
/// WAIT_PRVDATA_COMPLETE for its data. Data goes through a FIFO of 512 words, which the program or the internal DMA controller empties and
/// fills; the DMA follows descriptors (DES0 OWN, LD, ER, CH; DES1 the buffer's size; DES2 the buffer; DES3 the next descriptor) from
/// DBADDR, and stops at one the CPU owns until PLDMND. The card's lines are not on the pins.
/// </summary>
public sealed class SdHost : EspDevice
{
    const uint Control = 0x00, Dividers = 0x08, DividerOfCard = 0x0C, ClockEnable = 0x10, Timeouts = 0x14, BusWidth = 0x18, BlockSize = 0x1C, ByteCount = 0x20;
    const uint IntMask = 0x24, Argument = 0x28, Command = 0x2C, Response0 = 0x30, MaskedStatus = 0x40, RawStatus = 0x44, Status = 0x48, Watermarks = 0x4C;
    const uint CardDetect = 0x50, WriteProtect = 0x54, CardBytes = 0x5C, FifoBytes = 0x60, UserId = 0x68, VersionId = 0x6C, HardwareConfig = 0x70;
    const uint BusMode = 0x80, PollDemand = 0x84, DescriptorBase = 0x88, DmaStatus = 0x8C, DmaInterruptEnable = 0x90, CurrentDescriptor = 0x94;
    const uint CurrentBuffer = 0x98, Fifo = 0x200, ModuleClock = 0x800;
    const int FifoWords = 512;
    const double ApbHz = 80_000_000;

    // CMD's bits.
    const uint StartCommand = 1u << 31, UpdateClock = 1u << 21, SendInitialization = 1u << 15, StopAbort = 1u << 14, WaitPreviousData = 1u << 13,
        SendAutoStop = 1u << 12, ReadWrite = 1u << 10, DataExpected = 1u << 9, ResponseLength = 1u << 7, ResponseExpect = 1u << 6;

    // RINTSTS's.
    const uint CommandDone = 1u << 2, DataOver = 1u << 3, TransmitRequest = 1u << 4, ReceiveRequest = 1u << 5, ResponseTimeout = 1u << 8,
        DataTimeout = 1u << 9, HardwareLocked = 1u << 12, AutoCommandDone = 1u << 14, EndBitError = 1u << 15, CardInterrupts = 3u << 16;

    // IDSTS's.
    const uint TransmitDone = 1, ReceiveDone = 2, FatalBusError = 1u << 2, DescriptorUnavailable = 1u << 4, NormalSummary = 1u << 8, AbnormalSummary = 1u << 9;

    // The command path's states in STATUS.
    const uint Idle = 0, Initialization = 1, StartBit = 2, TransmissionBit = 3, IndexAndArgument = 4, Crc = 5, EndBit = 6, ReplyStart = 7, ReplyIrq = 9,
        ReplyTransmission = 10, ReplyIndex = 11, ReplyData = 12, ReplyCrc = 13, WaitBeforeNext = 14, WaitForReply = 15;

    // Clocks: of the SEND_INITIALIZATION sequence, a command, from its end to the wait for a reply, from a block's end bit to its end in the
    // controller when read and when written (where the card's answer comes between), and from a reply's end to a written block's start.
    const int InitializationClocks = 80, CommandClocks = 48, TurnClocks = 3, ReadEndClocks = 1, WriteEndClocks = 23, WriteStartClocks = 5;

    // Clocks from an automatic CMD12's start to the end of the data before it, and between two blocks.
    const int AutoStopLead = 40, BlockGap = 2;

    readonly RegRam registers = new();
    readonly uint[] response = new uint[4];
    readonly PriorityQueue<Action, (double At, long Order)> events = new();
    readonly Queue<uint> fifo = new();
    double now;
    long order;
    int run;
    uint rawStatus = CardInterrupts, dmaStatus, commandState, replyIndex, descriptor, dmaState, activeDividers, activeEnable;
    bool commandBusy, dataBusy, dataPathBusy, queued;

    // The data transfer under way: its card, its direction, the bytes the card and the FIFO have yet to move, and the place of the DMA in its
    // descriptor's buffer.
    SdCard? dataCard;
    bool dataWrites, dataStops, cardMoving, dmaWaits;
    int cardLeft, memoryLeft, bufferAt;
    uint lastWord;
    double cardBusyUntil;
    byte[] block = [];
    int blockAt;

    public SdHost()
    {
        ResetValues =
        [
            (Timeouts, 0xFFFF_FF40), (BlockSize, 0x200), (ByteCount, 0x200), (Command, 0x2000_0000), (Watermarks, 0x1FF_0000), (0x64, 0xFF_FFFF), (0x78, 3),
            (ModuleClock, 0x2_0200),
        ];
        Clear();
    }

    /// <summary>Reads and writes memory for the internal DMA controller.</summary>
    public IXtensaBus? Memory { get; set; }

    /// <summary>The cards in slots 0 and 1, or null for an empty slot.</summary>
    public SdCard?[] Cards { get; } = new SdCard?[2];

    /// <summary>The level of a slot's card detect (false) or write protect (true) signal, or null when no pin gives it.</summary>
    public Func<int, bool, bool?>? SwitchLevel { get; set; }

    /// <summary>The clocks from a command's end to the card's reply.</summary>
    public int ReplyClocks { get; set; } = 5;

    /// <summary>The time a card takes to find data to read, and to program a block written to it, in seconds: usual figures for a card,
    /// not measured.</summary>
    public double AccessSeconds { get; set; } = 100e-6;

    public override ClockDomain? Clock => ClockDomain.Apb;

    protected override void Clear()
    {
        registers.ModuleReset();
        Array.Clear(response);
        StopAll();
        rawStatus = CardInterrupts;
        dmaStatus = dmaState = 0;
        foreach (var (offset, value) in ResetValues) registers.Write(offset, value);
    }

    bool Has(uint register, uint bit) => 0 != (registers.Read(register) & bit);

    bool UsesDma => Has(Control, 1u << 25) || Has(BusMode, 1u << 7);

    public override ulong InterruptSources =>
        (0 != (rawStatus & registers.Read(IntMask)) && Has(Control, 1u << 4)) || 0 != (dmaStatus & registers.Read(DmaInterruptEnable)) ? 1ul : 0ul;

    /// <summary>A card's clock, by the registers as the last UPDATE_CLOCK_REGISTERS_ONLY command left them: the source (the 40 MHz crystal or
    /// 160 MHz) over the module's divider and twice the card's, or 0 while the clock is off.</summary>
    public double CardClock(int card)
    {
        if (0 == (activeEnable & 1u << card)) return 0;
        uint module = registers.Read(ModuleClock);
        double source = 0 != (module & 1u << 23) ? 160_000_000 : 40_000_000;
        uint divider = activeDividers >> (int)(8 * (registers.Read(DividerOfCard) >> 2 * card & 3)) & 0xFF;
        return source / ((module >> 17 & 0xF) + 1) / (0 == divider ? 1 : 2 * divider);
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case Control: return registers.Read(Control) & ~7u;     // the resets finish at once
            case Command: return registers.Read(Command) & ~StartCommand | (queued ? StartCommand : 0);
            case >= Response0 and < Response0 + 16: return response[(offset - Response0) / 4];
            case RawStatus: return rawStatus;
            case MaskedStatus: return rawStatus & registers.Read(IntMask);
            case Status: return StatusNow;
            // The first slot's signals read high and the second's low when no pin gives them.
            case CardDetect: return Switches(false);
            case WriteProtect: return Switches(true);
            case UserId: return 0x0796_7797;
            case VersionId: return 0x5342_270A;
            case HardwareConfig: return 0x03C4_4C83;
            case DmaStatus: return dmaStatus | dmaState << 13;
            case CurrentDescriptor: return descriptor;
            case >= Fifo and < ModuleClock: return TakeFifo();
            default: return registers.Read(offset);
        }
    }

    uint Switches(bool protects)
    {
        uint levels = 0;
        for (int slot = 0; Cards.Length > slot; ++slot)
            if (SwitchLevel?.Invoke(slot, protects) ?? (protects ? 0 == slot && null == Cards[0] : null == Cards[slot])) levels |= 1u << slot;
        return levels;
    }

    uint StatusNow
    {
        get
        {
            uint marks = registers.Read(Watermarks);
            return (fifo.Count > (marks >> 16 & 0x7FF) ? 1u : 0) | (fifo.Count <= (marks & 0xFFF) ? 2u : 0) | (0 == fifo.Count ? 4u : 0)
                | (FifoWords <= fifo.Count ? 8u : 0) | commandState << 4 | 1u << 8 | (now < cardBusyUntil ? 1u << 9 : 0) | (dataPathBusy ? 1u << 10 : 0)
                | replyIndex << 11 | (uint)fifo.Count << 17;
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case Control:
                registers.Write(offset, value & ~7u);
                if (0 != (value & 1)) StopAll();
                if (0 != (value & 2)) fifo.Clear();
                break;
            case RawStatus:
                rawStatus &= ~value;
                Requests();
                break;
            case DmaStatus: dmaStatus &= ~value; break;
            case Command:
                if (queued)
                {
                    rawStatus |= HardwareLocked;
                    break;
                }
                registers.Write(offset, value & ~StartCommand);
                queued = 0 != (value & StartCommand);
                Begin();
                break;
            case DescriptorBase:
                registers.Write(offset, value);
                descriptor = value;
                bufferAt = 0;
                break;
            case PollDemand:
                dmaWaits = false;
                MoveMemory();
                break;
            case BusMode:
                registers.Write(offset, value & ~1u);
                if (0 != (value & 1)) dmaState = 0;
                break;
            case Status or MaskedStatus or CardDetect or WriteProtect or UserId or VersionId or HardwareConfig or CurrentDescriptor or CurrentBuffer
                or CardBytes or FifoBytes or (>= Response0 and < Response0 + 16):
                break;
            case >= Fifo and < ModuleClock:
                if (FifoWords <= fifo.Count) break;
                fifo.Enqueue(value);
                Requests();
                MoveCard();
                break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    // ------------------------------------------------------------------------------------------------ Time

    /// <summary>Does something at a time in APB ticks, unless the controller is reset before.</summary>
    void At(double time, Action action)
    {
        int started = run;
        events.Enqueue(() =>
        {
            if (started == run) action();
        }, (time, order++));
    }

    public override void Tick(ulong ticks)
    {
        double end = now + ticks;
        while (events.TryPeek(out var action, out var when) && when.At <= end)
        {
            events.Dequeue();
            now = Math.Max(now, when.At);
            action();
        }
        now = end;
    }

    public override ulong? NextDeadline => events.TryPeek(out _, out var when) ? (ulong)Math.Max(1, Math.Ceiling(when.At - now)) : null;

    void StopAll()
    {
        ++run;
        events.Clear();
        commandBusy = dataBusy = queued = cardMoving = dmaWaits = false;
        commandState = Idle;
        replyIndex = 0;
        activeEnable = 0; // the reset stops the cards' clocks
        EndData();
        fifo.Clear();
    }

    // ------------------------------------------------------------------------------------------------ Commands

    /// <summary>Takes the command that waits, once the one before is done.</summary>
    void Begin()
    {
        if (!queued) return;
        uint command = registers.Read(Command);
        if (0 != (command & UpdateClock))
        {
            if (commandBusy) return;
            queued = false;
            activeDividers = registers.Read(Dividers);
            activeEnable = registers.Read(ClockEnable);
            return;
        }
        int slot = (int)(command >> 16 & 1);
        double hz = CardClock(slot);
        if (commandBusy || (dataBusy && 0 != (command & WaitPreviousData)) || 0 >= hz) return;
        queued = false;
        if (0 != (command & StopAbort) && dataBusy)
        {
            EndData();
            rawStatus |= DataOver;
        }
        double clock = ApbHz / hz;
        if (0 != (command & DataExpected)) PrepareData(command);
        Send((int)(command & 0x3F), registers.Read(Argument), command, slot, now + clock, clock, false);
    }

    /// <summary>Sends a command and takes the card's reply, with STATUS's states at the clocks at which the chip has them.</summary>
    void Send(int index, uint argument, uint command, int slot, double from, double clock, bool automatic)
    {
        commandBusy = true;
        if (0 != (command & SendInitialization))
        {
            State(0, Initialization);
            from += InitializationClocks * clock;
        }
        State(0, StartBit);
        State(1, TransmissionBit);
        State(2, IndexAndArgument);
        State(40, Crc);
        State(47, EndBit);
        At(from + CommandClocks * clock, () =>
        {
            var card = Cards[slot];
            if (0 != (command & DataExpected) && !dataWrites) At(from + (CommandClocks + 1) * clock, () => dataPathBusy = dataBusy);
            uint[]? reply = card?.Command(index, argument);
            if (0 == (command & ResponseExpect))
            {
                commandState = WaitBeforeNext;
                Done(CommandClocks + 7, CommandDone);
                if (0 != (command & DataExpected)) At(from + (CommandClocks + 8) * clock, () => StartData(card, clock, from));
                return;
            }
            commandState = WaitForReply;
            const int waits = CommandClocks + TurnClocks;
            State(waits, ReplyStart);
            int patience = (int)(registers.Read(Timeouts) & 0xFF);
            if (null == reply || ReplyClocks > patience + 1)
            {
                At(from + (waits + patience) * clock, () => rawStatus |= ResponseTimeout);
                State(waits + patience + 1, WaitBeforeNext);
                Done(waits + patience + 8, CommandDone);
                At(from + (waits + patience + 1) * clock, EndData);
                return;
            }
            bool isLong = 0 != (command & ResponseLength);
            int start = CommandClocks + ReplyClocks, end = start + (isLong ? 136 : 48);
            State(start + 2, ReplyIrq);
            State(start + 3, ReplyTransmission);
            State(start + 9, ReplyIndex);
            if (!isLong) State(start + 41, ReplyData);
            At(from + (start + 41) * clock, () => replyIndex = isLong ? 0x3F : (uint)index);
            State(end, ReplyCrc);
            At(from + end * clock, () =>
            {
                if (automatic) response[1] = reply[0];
                else reply.AsSpan(0, isLong ? 4 : 1).CopyTo(response);
            });
            State(end + 1, WaitBeforeNext);
            if (0 != (command & DataExpected) && dataWrites) At(from + (end + 1) * clock, () => dataPathBusy = dataBusy);
            if (automatic) At(from + (end + 1) * clock, () => rawStatus |= AutoCommandDone);
            Done(end + 8, automatic ? 0 : CommandDone);
            if (0 != (command & DataExpected)) At(from + end * clock, () => StartData(card, clock, from));
        });

        void State(int clocks, uint state) => At(from + clocks * clock, () => commandState = state);

        void Done(int clocks, uint raises)
        {
            At(from + clocks * clock, () => rawStatus |= raises);
            At(from + (clocks + 1) * clock, () =>
            {
                commandState = Idle;
                commandBusy = false;
                Begin();
            });
        }
    }

    // ------------------------------------------------------------------------------------------------ Data

    void PrepareData(uint command)
    {
        dataWrites = 0 != (command & ReadWrite);
        dataStops = 0 != (command & SendAutoStop);
        cardLeft = memoryLeft = (int)registers.Read(ByteCount);
        registers.Write(CardBytes, 0);
        registers.Write(FifoBytes, 0);
        dataBusy = true;
        dmaWaits = cardMoving = false;
        block = [];
        blockAt = 0;
        if (Has(BusMode, 1u << 7)) dmaState = 3; // its descriptor is read
        if (dataWrites) MoveMemory();
        Requests();
    }

    int Lines(int slot)
    {
        uint width = registers.Read(BusWidth);
        return 0 != (width & 1u << 16 + slot) ? 8 : 0 != (width & 1u << slot) ? 4 : 1;
    }

    int dataSlot;
    double dataClock;

    void StartData(SdCard? card, double clock, double commandAt)
    {
        if (!dataBusy) return;
        dataSlot = Array.IndexOf(Cards, card);
        dataClock = clock;
        dataCard = card;
        if (null == card)
        {
            double late = commandAt + (CommandClocks + 1 + (registers.Read(Timeouts) >> 8)) * clock;
            At(late, () => rawStatus |= dataWrites ? EndBitError : DataTimeout);
            At(late + clock, Over);
            return;
        }
        if (dataWrites) At(now + WriteStartClocks * clock, () => WriteBlock());
        else At(now + AccessSeconds * ApbHz, ReadBlock);
    }

    int BlockBytes => Math.Max(1, (int)(registers.Read(BlockSize) & 0xFFFF));

    /// <summary>The clocks of a block with its start bit, CRC, and end bit.</summary>
    int BlockClocks => 8 * BlockBytes / Lines(dataSlot) + 18;

    void ReadBlock()
    {
        if (null == dataCard) return;
        block = dataCard.ReadData(Math.Min(BlockBytes, cardLeft));
        blockAt = 0;
        double end = now + BlockClocks * dataClock;
        cardMoving = true;
        At(now + dataClock, () => ReadWord(end));
    }

    /// <summary>Puts the next words of a block into the FIFO, each 32 bits after the one before; the clock waits while the FIFO is full.</summary>
    void ReadWord(double end)
    {
        if (null == dataCard) return;
        int words = Math.Min(UsesDma ? 8 : 1, (block.Length - blockAt + 3) / 4);
        double lasts = 32.0 * words / Lines(dataSlot) * dataClock;
        At(now + lasts, () =>
        {
            if (FifoWords < fifo.Count + words)
            {
                waitingWords = () => PutWords(words, end + (now - end > 0 ? now - end : 0));
                return;
            }
            PutWords(words, end);
        });
    }

    Action? waitingWords;

    void PutWords(int words, double end)
    {
        for (int n = 0; words > n; ++n)
        {
            uint word = lastWord;
            for (int lane = 0; 4 > lane && block.Length > blockAt; ++lane) word = word & ~(0xFFu << 8 * lane) | (uint)block[blockAt++] << 8 * lane;
            fifo.Enqueue(lastWord = word);
        }
        Requests();
        registers.Write(CardBytes, registers.Read(ByteCount) - (uint)(cardLeft - blockAt));
        MoveMemory();
        if (block.Length > blockAt)
        {
            ReadWord(end);
            return;
        }
        cardLeft -= block.Length;
        cardMoving = false;
        if (0 < cardLeft) At(Math.Max(now, end) + BlockGap * dataClock, ReadBlock);
        else
        {
            double over = Math.Max(now, end) + ReadEndClocks * dataClock;
            if (dataStops) At(Math.Max(now, over - AutoStopLead * dataClock), AutoStop);
            At(over, Over);
        }
    }

    void AutoStop() => Send(12, 0, ResponseExpect, dataSlot, now, dataClock, true);

    /// <summary>Sends the next block, once the FIFO has its first word.</summary>
    void WriteBlock()
    {
        if (null == dataCard || cardMoving || (0 == fifo.Count && blockAt == block.Length)) return;
        cardMoving = true;
        block = new byte[Math.Min(BlockBytes, cardLeft)];
        blockAt = 0;
        WriteWord(now + BlockClocks * dataClock);
    }

    void WriteWord(double end)
    {
        if (null == dataCard) return;
        int words = Math.Min(Math.Min(UsesDma ? 8 : 1, (block.Length - blockAt + 3) / 4), fifo.Count);
        if (0 == words)
        {
            waitingWords = () => WriteWord(end); // the clock waits for the FIFO
            return;
        }
        for (int n = 0; words > n; ++n)
        {
            uint word = fifo.Dequeue();
            for (int lane = 0; 4 > lane && block.Length > blockAt; ++lane) block[blockAt++] = (byte)(word >> 8 * lane);
        }
        registers.Write(CardBytes, registers.Read(ByteCount) - (uint)(cardLeft - blockAt));
        Requests();
        MoveMemory();
        double lasts = 32.0 * words / Lines(dataSlot) * dataClock;
        if (block.Length > blockAt)
        {
            At(now + lasts, () => WriteWord(end));
            return;
        }
        At(Math.Max(now + lasts, end), () =>
        {
            dataCard?.WriteData(block);
            cardLeft -= block.Length;
            cardMoving = false;
            // The card's answer, and then its busy signal on DAT0, which RINTSTS does not wait for.
            At(now + 7 * dataClock, () => cardBusyUntil = now + AccessSeconds * ApbHz);
            if (0 < cardLeft) At(now + 8 * dataClock + AccessSeconds * ApbHz, WriteBlock);
            else
                At(now + WriteEndClocks * dataClock, () =>
                {
                    if (dataStops) AutoStop();
                    Over();
                });
        });
    }

    /// <summary>Goes on with what the FIFO held up.</summary>
    void MoveCard()
    {
        if (waitingWords is { } waits)
        {
            waitingWords = null;
            At(now, waits);
        }
        else if (dataBusy && dataWrites && null != dataCard && !cardMoving && !commandBusy) WriteBlock();
    }

    /// <summary>The data's end: with the DMA, once the memory has all of it.</summary>
    void Over()
    {
        if (!dataBusy) return;
        cardMoving = false;
        if (UsesDma && !dataWrites && 0 < fifo.Count)
        {
            overWaits = true;
            return;
        }
        if (dataBusy && UsesDma && 0 == memoryLeft)
        {
            Note((dataWrites ? TransmitDone : ReceiveDone) | NormalSummary);
            dmaState = 0;
        }
        EndData();
        rawStatus |= DataOver;
        Begin();
    }

    bool overWaits;

    void EndData()
    {
        dataBusy = dataPathBusy = overWaits = false;
        dataCard = null;
        waitingWords = null;
    }

    /// <summary>RINTSTS's requests for the FIFO, by FIFOTH's levels.</summary>
    void Requests()
    {
        if (!dataBusy) return;
        uint marks = registers.Read(Watermarks);
        if (dataWrites && fifo.Count <= (marks & 0xFFF) && (0 < memoryLeft || !UsesDma)) rawStatus |= TransmitRequest;
        else if (!dataWrites && fifo.Count > (marks >> 16 & 0x7FF)) rawStatus |= ReceiveRequest;
    }

    uint TakeFifo()
    {
        if (!fifo.TryDequeue(out uint word)) return 0;
        if (dataBusy) registers.Write(FifoBytes, registers.Read(FifoBytes) + 4);
        Requests();
        if (!dataWrites) MoveCard();
        return word;
    }

    /// <summary>Sets IDSTS bits, which only the interrupts that IDINTEN enables have.</summary>
    void Note(uint bits) => dmaStatus |= bits & registers.Read(DmaInterruptEnable);

    /// <summary>Moves what can be moved between the FIFO and the memory through the descriptors that the DMA owns.</summary>
    void MoveMemory()
    {
        if (!dataBusy || dmaWaits || null == Memory || !Has(BusMode, 1u << 7)) return;
        for (int step = 0; 0 < memoryLeft && 4096 > step; ++step)
        {
            if (dataWrites ? FifoWords <= fifo.Count : 0 == fifo.Count) break;
            try
            {
                uint control = Memory.Read32(descriptor), size = Memory.Read32(descriptor + 4) & 0x1FFF;
                uint buffer = Memory.Read32(descriptor + 8), next = Memory.Read32(descriptor + 12);
                if (0 == (control & 1u << 31))
                {
                    dmaWaits = true;
                    dmaState = 1;
                    Note(DescriptorUnavailable | AbnormalSummary);
                    break;
                }
                dmaState = dataWrites ? 6u : 5u;
                while (0 < memoryLeft && size > bufferAt && (dataWrites ? FifoWords > fifo.Count : 0 < fifo.Count))
                {
                    int bytes = Math.Min(4, Math.Min(memoryLeft, (int)size - bufferAt));
                    uint word = dataWrites ? 0 : fifo.Dequeue();
                    for (int lane = 0; bytes > lane; ++lane)
                    {
                        uint at = buffer + (uint)(bufferAt + lane);
                        if (dataWrites) word |= (uint)Memory.Read8(at) << 8 * lane;
                        else Memory.Write8(at, (byte)(word >> 8 * lane));
                    }
                    if (dataWrites) fifo.Enqueue(word);
                    bufferAt += bytes;
                    memoryLeft -= bytes;
                }
                registers.Write(FifoBytes, registers.Read(ByteCount) - (uint)memoryLeft);
                registers.Write(CurrentBuffer, buffer + (uint)bufferAt);
                if (size > bufferAt && 0 < memoryLeft) break;
                Memory.Write32(descriptor, control & ~(1u << 31));
                bufferAt = 0;
                descriptor = 0 != (control & 1u << 5) ? registers.Read(DescriptorBase) : 0 != (control & 1u << 4) ? next : descriptor + 16;
                if (0 != (control & 1u << 2)) break;
            }
            catch (XtensaBusException)
            {
                Note(FatalBusError | AbnormalSummary);
                dmaWaits = true;
                break;
            }
        }
        if (dataWrites ? 0 < fifo.Count : FifoWords > fifo.Count) MoveCard();
        if (overWaits && 0 == fifo.Count)
        {
            overWaits = false;
            Over();
        }
    }
}
