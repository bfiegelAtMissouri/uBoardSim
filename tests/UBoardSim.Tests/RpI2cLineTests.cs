// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The RP2040's and RP2350's I2C blocks on their pins, wired to one another by two lines with pull-ups.</summary>
public class RpI2cLineTests
{
    const uint Data = 0x10, RawInterrupts = 0x34, ClearAbort = 0x54, Enable = 0x6C, AbortSource = 0x80, ReceiveLevel = 0x78;
    const uint ReadCommand = 0x100, Stop = 0x200;
    const uint RxOver = 2, ReadRequest = 0x20, TxAbort = 0x40, RxDone = 0x80, StopDetected = 0x200, GeneralCall = 0x800, RestartDetected = 0x1000;

    /// <summary>Two open-drain lines, SDA on pin 0 and SCL on pin 1 of every chip on them.</summary>
    sealed class Lines
    {
        public List<Pins> Chips { get; } = [];

        /// <summary>Lines that something else holds low, bit 0 SDA and bit 1 SCL.</summary>
        public int HeldLow { get; private set; }

        public bool Level(int pin) => 0 == (HeldLow >> pin & 1)
            && Chips.TrueForAll(chip => chip.Block?.Output(pin) is not (_, true));

        public void Hold(int lines)
        {
            HeldLow = lines;
            Changed();
        }

        public void Changed()
        {
            foreach (var chip in Chips) chip.Changed?.Invoke();
        }
    }

    sealed class Pins(Lines lines) : IPinBank
    {
        public I2c? Block { get; set; }
        public Action? Changed { get; private set; }
        public int Count => 2;
        public ulong WatchedPins => 3;
        public ulong CycleCount { get; set; }
        public ulong LastInputChange => 0;
        public uint Function(int pin) => I2c.Function;
        public bool Level(int pin) => lines.Level(pin);
        public bool Input(int pin) => lines.Level(pin);
        public bool IsDriven(int pin) => true;
        public void Update() => lines.Changed();
        public void Update(ulong mask) => lines.Changed();
        public void RecordInputs(ulong mask) { }
        public ulong InputsAt(ulong cycle, ulong current) => current;
        public void Watch(object watcher, ulong mask, Action changed) => Changed = 0 == mask ? null : changed;
    }

    readonly Lines lines = new();
    readonly List<I2c> blocks = [];
    ulong now;

    I2c Add(uint control, uint own = 0x55, uint target = 0x17)
    {
        var pins = new Pins(lines);
        var block = new I2c(0, true, pins) { SystemHz = 150_000_000 };
        pins.Block = block;
        lines.Chips.Add(pins);
        blocks.Add(block);
        block.Write(0x00, control);
        block.Write(0x04, target);
        block.Write(0x08, own);
        block.Write(0x30, 0);
        block.Write(Enable, 1);
        return block;
    }

    I2c Controller(uint more = 0, uint target = 0x17) => Add(0x65 | more, target: target);

    I2c Target(uint more = 0, uint own = 0x17) => Add(more, own);

    void Run(ulong cycles, ulong turn = 16)
    {
        for (ulong done = 0; cycles > done; done += turn, now += turn)
            foreach (var block in blocks) block.Tick(turn, now);
    }

    static uint[] Received(I2c block)
    {
        var bytes = new List<uint>();
        while (0 != block.Read(ReceiveLevel)) bytes.Add(block.Read(Data) & 0xFF);
        return [.. bytes];
    }

    static bool Raised(I2c block, uint interrupt) => 0 != (block.Read(RawInterrupts) & interrupt);

    [Fact(DisplayName = "I2C on pins: bytes written to a target, a repeated START, and bytes read back while the target holds SCL for its program")]
    public void WriteThenRead()
    {
        var target = Target();
        var controller = Controller();
        controller.Write(Data, 0xA5);
        controller.Write(Data, 0x3C);
        controller.Write(Data, ReadCommand);
        controller.Write(Data, ReadCommand | Stop);
        Run(20_000);
        Assert.Equal([0xA5u, 0x3Cu], Received(target));
        Assert.True(Raised(target, ReadRequest));
        Assert.True(Raised(target, RestartDetected));
        Assert.False(lines.Level(1));
        Assert.False(Raised(controller, StopDetected));
        target.Write(Data, 0x81);
        target.Write(Data, 0x7E);
        Run(20_000);
        Assert.Equal([0x81u, 0x7Eu], Received(controller));
        Assert.True(Raised(controller, StopDetected));
        Assert.True(Raised(target, RxDone));
        Assert.True(Raised(target, StopDetected));
        Assert.True(lines.Level(0) && lines.Level(1));
    }

    [Fact(DisplayName = "I2C on pins: an address nobody acknowledges aborts, and the FIFO takes nothing until IC_CLR_TX_ABRT is read")]
    public void AddressNotAcknowledged()
    {
        Target(own: 0x18);
        var controller = Controller();
        controller.Write(Data, 1);
        controller.Write(Data, 2 | Stop);
        Run(10_000);
        Assert.True(Raised(controller, TxAbort));
        Assert.True(Raised(controller, StopDetected));
        Assert.Equal(1u | 2u << 23, controller.Read(AbortSource));
        controller.Write(Data, 3);
        Assert.Equal(0u, controller.Read(0x74));
        controller.Read(ClearAbort);
        controller.Write(Data, 3);
        Assert.Equal(1u, controller.Read(0x74));
    }

    [Fact(DisplayName = "I2C on pins: a target that refuses data (IC_SLV_DATA_NACK_ONLY) ends the write with a data abort")]
    public void DataNotAcknowledged()
    {
        var target = Target();
        target.Write(0x84, 1);
        var controller = Controller();
        controller.Write(Data, 1 | Stop);
        Run(10_000);
        Assert.Equal(8u, controller.Read(AbortSource) & 0x1FFFF);
        Assert.Empty(Received(target));
    }

    [Fact(DisplayName = "I2C on pins: a 10-bit address, written and then read after a repeated START")]
    public void TenBitAddress()
    {
        var other = Target(8, 0x2A5);
        var target = Target(8, 0x2A6);
        var controller = Controller(0x10, 0x2A6);
        controller.Write(Data, 0x42);
        controller.Write(Data, ReadCommand | Stop);
        Run(20_000);
        Assert.Equal([0x42u], Received(target));
        Assert.True(Raised(target, ReadRequest));
        target.Write(Data, 0x99);
        Run(20_000);
        Assert.Equal([0x99u], Received(controller));
        Assert.False(Raised(controller, TxAbort));
        Assert.Empty(Received(other));
    }

    [Fact(DisplayName = "I2C on pins: a general call reaches the targets that answer it")]
    public void GeneralCallReachesTargets()
    {
        var first = Target();
        var second = Target(own: 0x18);
        var third = Target(own: 0x19);
        third.Write(0x98, 0);
        var controller = Controller(target: 0x800);
        controller.Write(Data, 6 | Stop);
        Run(10_000);
        Assert.True(Raised(first, GeneralCall) && Raised(second, GeneralCall));
        Assert.False(Raised(third, GeneralCall));
        Assert.Equal([6u], Received(first));
        Assert.Equal([6u], Received(second));
        Assert.Empty(Received(third));
    }

    [Fact(DisplayName = "I2C on pins: two controllers that start together, the one that sends the first 1 losing the arbitration")]
    public void Arbitration()
    {
        var low = Target(own: 0x17);
        var high = Target(own: 0x57);
        var winner = Controller(target: 0x17);
        var loser = Controller(target: 0x57);
        winner.Write(Data, 0x11 | Stop);
        loser.Write(Data, 0x22 | Stop);
        // Cycle by cycle, or the first would have the bus before the second looks at it.
        Run(5_000, 1);
        Assert.Equal([0x11u], Received(low));
        Assert.Empty(Received(high));
        Assert.False(Raised(winner, TxAbort));
        Assert.Equal(1u << 12, loser.Read(AbortSource) & 0x1FFFF);
        loser.Read(ClearAbort);
        loser.Write(Data, 0x22 | Stop);
        Run(20_000);
        Assert.Equal([0x22u], Received(high));
    }

    [Fact(DisplayName = "I2C on pins: a full receive FIFO loses bytes with RX_OVER, or holds SCL with RX_FIFO_FULL_HLD_CTRL")]
    public void FullReceiveFifo()
    {
        foreach (bool holds in new[] { false, true })
        {
            lines.Chips.Clear();
            blocks.Clear();
            var target = Target(holds ? 0x200u : 0);
            var controller = Controller();
            for (uint i = 0; 16 > i; ++i) controller.Write(Data, i);
            Run(5_000);
            controller.Write(Data, 16 | Stop);
            Run(60_000);
            Assert.Equal(!holds, Raised(target, RxOver));
            Assert.Equal(!holds, Raised(controller, StopDetected));
            Assert.Equal(!holds, lines.Level(1));
            Assert.Equal(0u, target.Read(Data) & 0xFF);
            Run(5_000);
            Assert.True(Raised(controller, StopDetected));
            Assert.Equal(holds ? 16u : 15u, Received(target)[^1]);
        }
    }

    [Fact(DisplayName = "I2C on pins: SCL held low by something else stretches the clock, and SDA held low keeps the bus busy")]
    public void HeldLines()
    {
        var target = Target();
        var controller = Controller();
        controller.Write(Data, 0x5A | Stop);
        Run(208);
        lines.Hold(2);
        Run(50_000);
        Assert.Empty(Received(target));
        lines.Hold(0);
        Run(10_000);
        Assert.Equal([0x5Au], Received(target));
        lines.Hold(1);
        controller.Write(Data, 0x5B | Stop);
        Run(10_000);
        Assert.Empty(Received(target));
        lines.Hold(0);
        Run(10_000);
        Assert.Equal([0x5Bu], Received(target));
    }

    [Fact(DisplayName = "I2C on pins: IC_ENABLE's ABORT ends a transfer with a STOP and the user's abort, and clears itself")]
    public void AbortByProgram()
    {
        var target = Target();
        var controller = Controller();
        controller.Write(Data, 1);
        controller.Write(Data, 2);
        controller.Write(Data, 3);
        Run(400);
        controller.Write(Enable, 3);
        Run(10_000);
        Assert.Equal(1u << 16, controller.Read(AbortSource) & 0x1FFFF);
        Assert.Equal(1u, controller.Read(Enable));
        Assert.True(Raised(controller, StopDetected));
        Assert.True(3 > Received(target).Length);
        Assert.True(lines.Level(0) && lines.Level(1));
    }
}
