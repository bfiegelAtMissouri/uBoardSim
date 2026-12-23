// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>The MFRC522's timer, interrupts, CRCs, commands, and the times of its frames, set up through its registers as the MFRC522 library
/// does.</summary>
public class Mfrc522Tests
{
    const double Carrier = 13.56e6, Bit = 128 / Carrier;

    sealed class SelectPin : IDigitalPin
    {
        private bool level = true;

        public string Name => "NSS";

        public PinDrive Drive => level ? PinDrive.High : PinDrive.Low;

        public event Action<IDigitalPin>? DriveChanged;

        public void Apply(bool high)
        {
            level = high;
            DriveChanged?.Invoke(this);
        }
    }

    sealed class Bench
    {
        readonly SelectPin select = new();

        public Bench()
        {
            Reader = new Mfrc522(select, now: () => Time);
            // The library's PCD_Init: the timer at 25 us a step, 25 ms after each frame; 100 % ASK; the CRC preset; the antenna.
            Write(0x2A, 0x80);
            Write(0x2B, 0xA9);
            Write(0x2C, 0x03);
            Write(0x2D, 0xE8);
            Write(0x15, 0x40);
            Write(0x11, 0x3D);
            Write(0x14, 0x83);
        }

        public double Time { get; set; }

        public Mfrc522 Reader { get; }

        public void Write(int register, params byte[] values)
        {
            select.Apply(false);
            Reader.Transfer((byte)(register << 1));
            foreach (byte value in values) Reader.Transfer(value);
            select.Apply(true);
        }

        public byte Read(int register)
        {
            select.Apply(false);
            Reader.Transfer((byte)(0x80 | register << 1));
            byte value = Reader.Transfer(0)!.Value;
            select.Apply(true);
            return value;
        }

        public byte[] Fifo() => Enumerable.Range(0, Read(0x0A)).Select(_ => Read(0x09)).ToArray();

        /// <summary>Starts a transceive, and lets no time pass.</summary>
        public void Start(int lastBits, params byte[] frame)
        {
            Write(0x01, 0x00);
            Write(0x04, 0x7F);
            Write(0x0A, 0x80);
            Write(0x09, frame);
            Write(0x01, 0x0C);
            Write(0x0D, (byte)(0x80 | lastBits));
        }

        public byte[] Transceive(int lastBits, params byte[] frame)
        {
            Start(lastBits, frame);
            Time += 0.005;
            return Fifo();
        }

        public void Wait(double seconds)
        {
            Time += seconds;
            Reader.Update();
        }
    }

    [Fact(DisplayName = "MFRC522: a request and its answer take their bits' times, and without a card the timer ends 25 ms after the request")]
    public void FrameTimes()
    {
        var bench = new Bench();
        bench.Reader.CardPresent = true;
        bench.Start(7, 0x26);
        Assert.Equal(3, bench.Read(0x08) & 7);          // ModemState: transmitting
        bench.Time = 8 * Bit - 1e-6;
        Assert.Equal(0, bench.Read(0x04) & 0x40);
        bench.Time += 2e-6;
        Assert.Equal(0x40, bench.Read(0x04) & 0x61);    // TxIRq alone
        Assert.Equal(0x08, bench.Read(0x07) & 0x08);    // TRunning
        // The frame delay after a last bit of 0, a start bit, two bytes with parity, and the end.
        double answered = 8 * Bit + 1172 / Carrier + 20 * Bit;
        bench.Time = answered - 1e-6;
        Assert.Equal(0, bench.Read(0x04) & 0x20);
        Assert.Equal(0, bench.Read(0x07) & 0x08);       // the answer's first bits have stopped the timer
        bench.Time = answered + 1e-6;
        Assert.Equal(0x20, bench.Read(0x04) & 0x31);    // RxIRq; Transceive goes on until another command
        Assert.Equal(0x0C, bench.Read(0x01) & 0x0F);
        Assert.Equal([0x04, 0x00], bench.Fifo());

        bench.Reader.CardPresent = false;
        double start = bench.Time;
        bench.Start(7, 0x26);
        double timeout = 8 * Bit + (2 * 169 + 1) * 1001.0 / Carrier;    // equation 5
        bench.Time = start + timeout - 1e-6;
        Assert.Equal(0, bench.Read(0x04) & 0x01);
        bench.Time = start + timeout + 1e-6;
        Assert.Equal(0x01, bench.Read(0x04) & 0x31);
    }

    [Fact(DisplayName = "MFRC522: the timer counts down from its reload value by command, stops, and repeats")]
    public void Timer()
    {
        var bench = new Bench();
        bench.Write(0x2A, 0x10);        // TAutoRestart
        bench.Write(0x04, 0x7F);
        bench.Write(0x0C, 0x40);        // TStartNow
        bench.Time = 0.0101;            // 404 steps of 25 us
        Assert.Equal(1000 - 404, bench.Read(0x2E) << 8 | bench.Read(0x2F));
        bench.Write(0x0C, 0x80);        // TStopNow
        bench.Time = 0.020;
        Assert.Equal(1000 - 404, bench.Read(0x2E) << 8 | bench.Read(0x2F));
        bench.Write(0x0C, 0x40);
        for (int i = 0; 3 > i; ++i)
        {
            bench.Time += 0.02503;
            Assert.Equal(1, bench.Read(0x04) & 1);
            bench.Write(0x04, 0x01);
            Assert.Equal(0, bench.Read(0x04) & 1);
        }
    }

    [Fact(DisplayName = "MFRC522: IRQ goes low for the interrupts enabled, as an open drain or push-pull, and high with IRqInv clear")]
    public void InterruptPin()
    {
        var bench = new Bench();
        bench.Reader.CardPresent = true;
        Assert.True(bench.Reader.InterruptPinHigh);
        Assert.True(bench.Reader.InterruptOpenDrain);
        Assert.True(double.IsPositiveInfinity(bench.Reader.NextChange));
        bench.Write(0x02, 0xA0);        // IRqInv, RxIEn
        bench.Write(0x03, 0x80);        // push-pull
        Assert.False(bench.Reader.InterruptOpenDrain);
        bench.Start(7, 0x26);
        int events = 0;
        while (bench.Reader.InterruptPinHigh && 10 > ++events)
        {
            bench.Time = bench.Reader.NextChange;
            bench.Reader.Update();
        }
        Assert.Equal(3, events);        // the frame's end, the answer's begin, and its end
        Assert.Equal(0x10, bench.Read(0x07) & 0x10);
        bench.Write(0x04, 0x20);
        Assert.True(bench.Reader.InterruptPinHigh);
        bench.Write(0x02, 0x40);        // TxIEn, not inverted
        Assert.True(bench.Reader.InterruptPinHigh);
    }

    [Fact(DisplayName = "MFRC522: TxModeReg and RxModeReg add and check CRC_A, and an answer without one sets CRCErr")]
    public void AutomaticCrc()
    {
        var bench = new Bench();
        bench.Reader.CardPresent = true;
        bench.Reader.Card.Uid = [1, 2, 3, 4];
        Assert.Equal([0x04, 0x00], bench.Transceive(7, 0x26));
        Assert.Equal([1, 2, 3, 4, 4], bench.Transceive(0, 0x93, 0x20));
        bench.Write(0x12, 0x80);
        bench.Write(0x13, 0x80);
        Assert.Equal([0x08], bench.Transceive(0, 0x93, 0x70, 1, 2, 3, 4, 4));
        Assert.Equal(0, bench.Read(0x06));
        // A block of a sector without authentication is not answered; a request by REQA has no CRC.
        bench.Write(0x12, 0x00);
        bench.Transceive(7, 0x26);
        bench.Transceive(7, 0x26);
        Assert.Equal(0x04, bench.Read(0x06) & 0x04);
        Assert.Equal(0x02, bench.Read(0x04) & 0x02);
        // 212 kBd: the card does not answer.
        bench.Write(0x13, 0x00);
        bench.Write(0x12, 0x10);
        bench.Transceive(7, 0x26);
        Assert.Empty(bench.Transceive(7, 0x26));
    }

    [Fact(DisplayName = "MFRC522: a card with a 7-byte UID is selected in two levels, and authenticates with the last 4 bytes")]
    public void SevenByteUid()
    {
        var bench = new Bench();
        bench.Reader.CardPresent = true;
        byte[] uid = [0x04, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66];
        bench.Reader.Card.Uid = uid;
        Assert.Equal([0x44, 0x00], bench.Transceive(7, 0x26));
        byte check = 0x88 ^ 0x04 ^ 0x11 ^ 0x22;
        Assert.Equal([0x88, 0x04, 0x11, 0x22, check], bench.Transceive(0, 0x93, 0x20));
        bench.Write(0x12, 0x80);
        bench.Write(0x13, 0x80);
        Assert.Equal([0x04], bench.Transceive(0, 0x93, 0x70, 0x88, 0x04, 0x11, 0x22, check));
        bench.Write(0x12, 0x00);
        bench.Write(0x13, 0x00);
        check = 0x33 ^ 0x44 ^ 0x55 ^ 0x66;
        Assert.Equal([0x33, 0x44, 0x55, 0x66, check], bench.Transceive(0, 0x95, 0x20));
        bench.Write(0x12, 0x80);
        bench.Write(0x13, 0x80);
        Assert.Equal([0x08], bench.Transceive(0, 0x95, 0x70, 0x33, 0x44, 0x55, 0x66, check));

        bench.Write(0x04, 0x7F);
        bench.Write(0x09, 0x60, 4, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x33, 0x44, 0x55, 0x66);
        bench.Write(0x01, 0x0E);        // MFAuthent
        Assert.Equal(0, bench.Read(0x08) & 0x08);
        bench.Wait(0.001);
        Assert.Equal(0, bench.Read(0x04) & 0x10);
        bench.Wait(0.002);
        Assert.Equal(0x10, bench.Read(0x04) & 0x70);    // IdleIRq alone
        Assert.Equal(0x08, bench.Read(0x08) & 0x08);
        Assert.Equal(new byte[16], bench.Transceive(0, 0x30, 4));
    }

    [Fact(DisplayName = "MFRC522: the digital self-test gives version 2.0's bytes, by the library's steps")]
    public void SelfTest()
    {
        var bench = new Bench();
        bench.Write(0x01, 0x0F);        // SoftReset
        Assert.Equal(0x21, bench.Read(0x07));
        bench.Write(0x0A, 0x80);
        bench.Write(0x09, new byte[25]);
        bench.Write(0x01, 0x01);        // Mem
        Assert.Equal(0, bench.Read(0x0A));
        bench.Write(0x36, 0x09);
        bench.Write(0x09, 0x00);
        bench.Write(0x01, 0x03);
        var result = bench.Fifo();
        Assert.Equal(64, result.Length);
        Assert.Equal([0x00, 0xEB, 0x66, 0xBA], result[..4]);
        Assert.Equal([0x3E, 0x7D, 0x95, 0x3B, 0x2F], result[^5..]);
    }

    [Fact(DisplayName = "MFRC522: the FIFO's levels, overflow, and CRC presets, and soft power-down's 37.8 us to wake")]
    public void FifoCrcAndPowerDown()
    {
        var bench = new Bench();
        bench.Write(0x01, 0x00);
        bench.Write(0x04, 0x7F);
        bench.Write(0x09, new byte[55]);
        Assert.Equal(0, bench.Read(0x07) & 3);
        bench.Write(0x09, 0);
        Assert.Equal(2, bench.Read(0x07) & 3);          // HiAlert at 56 of 64, with a water level of 8
        Assert.Equal(0x08, bench.Read(0x04) & 0x0C);
        bench.Write(0x09, new byte[9]);
        Assert.Equal(0x10, bench.Read(0x06));           // BufferOvfl
        bench.Write(0x0A, 0x80);
        Assert.Equal(0, bench.Read(0x06));
        Assert.Equal(0x04, bench.Read(0x04) & 0x04);    // LoAlertIRq

        // CRC_B's register before its inversion: preset FFFFh over 00 00 00 (ISO/IEC 14443-3, annex B: CC C6).
        bench.Write(0x11, 0x3F);
        bench.Write(0x01, 0x03);
        bench.Write(0x09, 0, 0, 0);
        Assert.Equal([0x33, 0x39], new[] { bench.Read(0x22), bench.Read(0x21) });

        bench.Write(0x01, 0x10);        // PowerDown
        bench.Wait(1);
        Assert.Equal(0x10, bench.Read(0x01) & 0x10);
        bench.Write(0x01, 0x00);
        bench.Wait(37e-6);
        Assert.Equal(0x10, bench.Read(0x01) & 0x10);
        bench.Wait(1e-6);
        Assert.Equal(0, bench.Read(0x01) & 0x10);
    }

    [Fact(DisplayName = "MFRC522: on a breadboard, IRQ needs a pull-up until it is push-pull")]
    public void OnBreadboard()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "supply", Type = "dc-supply", X = 0, Y = 0, Params = new() { ["volts"] = Project.Value(3.3) } });
        project.Parts.Add(new PartInstance { Id = "m", Type = "rfid-rc522", X = 20, Y = 0 });
        project.Parts.Add(new PartInstance
        {
            Id = "load", Type = "resistor", X = 60, Y = 0,
            Legs = new() { ["1"] = new(60, 0), ["2"] = new(70, 0) }, Params = new() { ["ohms"] = Project.Value(100_000) },
        });
        foreach (var (from, to) in new[]
            {
                ("supply.+", "m.3.3V"), ("supply.-", "m.GND"), ("m.SDA", "m.GND"), ("m.RST", "m.3.3V"), ("m.IRQ", "load.1"), ("load.2", "m.GND"),
            })
            project.Wires.Add(new Wire { From = from, To = to });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
        simulation.PowerOn();
        simulation.RunMilliseconds(1);
        var reader = simulation.Part<RfidControls>("m").Reader;
        double Pin() => simulation.Volts(new PinRef("m", "IRQ"));
        Assert.InRange(Pin(), 0, 0.01);
        reader.Transfer(0x03 << 1);
        reader.Transfer(0x80);
        simulation.RunMilliseconds(1);
        Assert.InRange(Pin(), 3.2, 3.31);
    }
}
