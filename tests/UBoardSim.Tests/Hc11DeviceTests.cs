// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>The 68HC11's peripherals that act on pins: STRB, the output compares, the SCI, the SPI, and the A/D converter, by the M68HC11
/// Reference Manual.</summary>
public class Hc11DeviceTests
{
    private static Hc11Processor Load(string source, Action<Hc11Processor>? before = null)
    {
        var processor = (Hc11Processor)ProcessorCatalog.Create("hc11")!;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => message.Text)));
        processor.Load(program);
        before?.Invoke(processor);
        return processor;
    }

    private static List<(long Cycle, int Level)> Edges(Hc11Processor processor, PortId port, int bit)
    {
        var edges = new List<(long, int)>();
        foreach (var change in processor.Simulator.Ports.PinLog.Where(change => port == change.Port))
        {
            int level = change.Pins >> bit & 1;
            if (0 == edges.Count || edges[^1].Item2 != level) edges.Add((change.Cycle, level));
        }
        return edges;
    }

    private static Hc11Processor LoadBriefcase(string source)
    {
        var processor = (Hc11Processor)ProcessorCatalog.Create("hc11")!;
        processor.ModeIndex = processor.Modes.ToList().FindIndex(mode => "Briefcase" == mode.Name);
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => message.Text)));
        processor.Load(program);
        return processor;
    }

    [Theory]
    [InlineData(0x00, 0)]
    [InlineData(0x01, 1)]
    [InlineData(0x0C, 0)] // OIN and PLS mean nothing without HNDS
    public void StrobeBPulsesAfterAWriteToPortB(int pioc, int active)
    {
        var processor = LoadBriefcase($"\tORG $C000\n\tLDAA #${pioc:X2}\n\tSTAA $1002\n\tLDAA #$5A\n\tSTAA $1004\n\tNOP\n\tLDAB $1005\n\tSTAA $1005\n\tSTOP\n");
        for (int k = 0; 4 > k; ++k) processor.Step();
        Assert.Equal(1 == active, processor.Simulator.Ports.StrbLevel); // seen right after the write
        processor.Step();
        Assert.Equal(1 != active, processor.Simulator.Ports.StrbLevel);
        Assert.True(processor.StepBack());
        Assert.Equal(1 == active, processor.Simulator.Ports.StrbLevel);
        processor.Run(100);
        var pulse = Edges(processor, IoPorts.StrobePort, 0).Where(edge => 6 < edge.Cycle).ToList();
        Assert.Equal([(12, active), (14, 1 - active)], pulse); // 2 + 4 + 2 + 4 cycles; PORTCL does not strobe in this mode
    }

    [Theory]
    [InlineData(0x11, "LDAB $1005")] // full-input handshake
    [InlineData(0x19, "STAB $1005")] // full-output handshake
    public void HandshakesStrobeAtPortCl(int pioc, string access)
    {
        string Program(int control) => $"\tORG $C000\n\tLDAA #${control:X2}\n\tSTAA $1002\n\tLDAB #1\n\tSTAB $1004\n\t{access}\nLOOP\tBRA LOOP\n";
        var interlocked = LoadBriefcase(Program(pioc));
        var ports = interlocked.Simulator.Ports;
        for (int k = 0; 4 > k; ++k) interlocked.Step();
        Assert.False(ports.StrbLevel); // port B is an ordinary port here
        interlocked.Run(50);
        Assert.True(ports.StrbLevel);
        ports.PulseStra();
        Assert.False(ports.StrbLevel);
        Assert.NotEqual(0, ports.Peek(IoPorts.PIOC) & IoPorts.STAF);

        var pulsed = LoadBriefcase(Program(pioc | 0x04));
        pulsed.Run(50);
        var edges = Edges(pulsed, IoPorts.StrobePort, 0);
        Assert.Equal([0, 1, 0], edges.Select(edge => edge.Level));
        Assert.Equal(2, edges[2].Cycle - edges[1].Cycle);
    }

    [Fact]
    public void StrobeBIsTheBusSignalInExpandedModes()
    {
        var processor = Load("\tORG $C000\n\tCLR $1002\n\tLDAA #1\n\tSTAA $1004\n\tSTOP\n");
        processor.Run(10);
        Assert.False(processor.Simulator.Ports.HasStrb);
        Assert.Single(Edges(processor, IoPorts.StrobePort, 0));
    }

    [Fact]
    public void OutputCompareTogglesItsPin()
    {
        // OC2 toggles PA6 every 500 counts.
        var processor = Load("""
            	ORG	$C000
            	LDX	#$1000
            	LDAA	#$40
            	STAA	$20,X
            	LDD	#1000
            	STD	$18,X
            LOOP	BRCLR	$23,X $40 LOOP
            	LDD	$18,X
            	ADDD	#500
            	STD	$18,X
            	LDAA	#$40
            	STAA	$23,X
            	BRA	LOOP
            """);
        processor.Run(5000);
        Assert.Null(processor.LastError);
        var edges = Edges(processor, PortId.A, 6);
        Assert.True(5 < edges.Count);
        Assert.Equal((998, 1), edges[1]); // TCNT is the cycles plus 2
        Assert.All(edges.Skip(2).Zip(edges.Skip(1)), pair => Assert.Equal(500, pair.First.Cycle - pair.Second.Cycle));
    }

    [Fact]
    public void OutputCompare1OverridesAndForcesWithoutAFlag()
    {
        var processor = Load("""
            	ORG	$C000
            	LDX	#$1000
            	LDAA	#$60
            	STAA	$0C,X	OC1 has PA6 and PA5
            	LDAA	#$20
            	STAA	$0D,X	PA5 high, PA6 low
            	LDAA	#$C0
            	STAA	$20,X	OC2 sets PA6
            	LDAA	#$40
            	STAA	$0B,X	force OC2
            	NOP
            	LDAA	0,X
            	LDAB	#$C0
            	STAB	$0B,X	force both: OC1 wins
            	NOP
            	LDAB	0,X
            	LDY	$22,X	TFLG1 is the low byte
            	STOP
            """);
        processor.Run(1000);
        var cpu = processor.Simulator.Cpu;
        Assert.Equal(0x40, cpu.A);
        Assert.Equal(0x20, cpu.B);
        Assert.Equal(0, cpu.Y & 0xF8);
        Assert.Equal(0, processor.Simulator.Ports.Peek(IoPorts.CFORC));
    }

    private const string Echo = """
        	ORG	$C000
        	LDS	#$01FF
        	LDX	#$1000
        	LDAA	#$30
        	STAA	$2B,X
        	LDAA	#$0C
        	STAA	$2D,X
        NEXT	BRCLR	$2E,X $20 NEXT
        	LDAA	$2F,X
        	ADDA	#1
        WAIT	BRCLR	$2E,X $80 WAIT
        	STAA	$2F,X
        	BRA	NEXT
        """;

    [Fact]
    public void SerialPortEchoes()
    {
        var processor = Load(Echo);
        Assert.Contains("not turned the port on", processor.Serial!.Settings);
        Assert.Null(processor.Serial.Send("HAL"u8.ToArray()));
        processor.Run(5_000); // fewer than the instructions that Step Back keeps
        Assert.Null(processor.LastError);
        Assert.Equal("Transmitter and receiver on, 9,615 baud, 8N1", processor.Serial.Settings);
        Assert.Equal("IBM"u8.ToArray(), processor.Serial.Sent);
        // The frame on PD1 has 208 E cycles a bit: the start bit of $49 is low, and its bit 0 is high.
        var edges = Edges(processor, PortId.D, 1);
        int start = edges.FindIndex(edge => 0 == edge.Level && 1000 < edge.Cycle);
        Assert.Equal(208, edges[start + 1].Cycle - edges[start].Cycle);
        Assert.Equal(0, edges[start].Cycle % 208);
        // Stepping back takes the last byte back.
        while (3 == processor.Serial.Sent.Count && processor.StepBack()) { }
        Assert.Equal("IB"u8.ToArray(), processor.Serial.Sent);
        processor.Run(20_000);
        Assert.Equal("IBM"u8.ToArray(), processor.Serial.Sent);
    }

    [Fact]
    public void SerialPortLosesBytesNotRead()
    {
        // The program looks only once both bytes have come: the second is lost, and OR says so.
        var processor = Load("""
            	ORG	$C000
            	LDX	#$1000
            	LDAA	#$30
            	STAA	$2B,X
            	LDAA	#$0C
            	STAA	$2D,X
            	LDY	#2000
            WAIT	DEY
            	BNE	WAIT
            	LDAA	$2E,X
            	LDAB	$2F,X
            	LDY	$2D,X	SCSR is the low byte
            	STOP
            """);
        processor.Serial!.Send("AB"u8.ToArray());
        processor.Run(100_000);
        Assert.Equal(0x28, processor.Simulator.Cpu.A & 0x2F);
        Assert.Equal((byte)'A', processor.Simulator.Cpu.B);
        Assert.Equal(0, processor.Simulator.Cpu.Y & 0x3F);
    }

    [Fact]
    public void ByteWrittenWithoutReadingStatusIsNotSent()
    {
        var processor = Load("""
            	ORG	$C000
            	LDX	#$1000
            	LDAA	#$08
            	STAA	$2D,X
            	LDAA	#'A
            	STAA	$2F,X
            	LDY	#1000
            WAIT	DEY
            	BNE	WAIT
            	STOP
            """);
        processor.Run(100_000);
        Assert.Empty(processor.Serial!.Sent);
    }

    [Fact]
    public void SerialInterruptRunsItsRoutine()
    {
        var processor = Load("""
            	ORG	$FFD6
            	FDB	GOT
            	ORG	$C000
            	LDS	#$01FF
            	LDX	#$1000
            	LDAA	#$30
            	STAA	$2B,X
            	LDAA	#$24
            	STAA	$2D,X
            	CLI
            	WAI
            	STOP
            GOT	LDAA	$1000+$2E
            	LDAA	$1000+$2F
            	STAA	$B000
            	RTI
            """);
        processor.Serial!.Send("Q"u8.ToArray());
        Assert.Equal(RunOutcome.Stopped, processor.Run(100_000));
        Assert.Equal((byte)'Q', processor.Peek(0xB000, out _));
    }

    [Theory]
    [InlineData(0x50, 0)] // CPOL 0, CPHA 0
    [InlineData(0x54, 0)]
    [InlineData(0x58, 1)]
    [InlineData(0x5C, 1)]
    public void SpiSendsAsMaster(int control, int idle)
    {
        var processor = Load($"""
            	ORG	$C000
            	LDX	#$1000
            	LDAA	#$38
            	STAA	9,X
            	LDAA	#${control:X2}
            	STAA	$28,X
            	LDAA	#$A6
            	STAA	$2A,X
            WAIT	BRCLR	$29,X $80 WAIT
            	LDAB	$2A,X
            	LDAA	$29,X
            	STOP
            """, loaded => loaded.Simulator.Ports.SetInput(PortId.D, 2, true, 0));
        processor.Run(1000);
        Assert.Null(processor.LastError);
        Assert.Equal(0xFF, processor.Simulator.Cpu.B); // MISO is held high
        Assert.Equal(0, processor.Simulator.Cpu.A);
        // A device takes MOSI at the edges of SCK that sample: the odd ones with CPHA 0, and the even ones with CPHA 1.
        var log = processor.Simulator.Ports.PinLog.Where(change => PortId.D == change.Port).ToList();
        var clock = Enumerable.Range(1, log.Count - 1).Where(k => 0 != ((log[k].Pins ^ log[k - 1].Pins) & 0x10)).Select(k => log[k]).Skip(idle).ToList();
        Assert.Equal(16, clock.Count);
        Assert.Equal(1 - idle, clock[0].Pins >> 4 & 1);
        Assert.Equal(15, clock[^1].Cycle - clock[0].Cycle); // half a bit is one E cycle
        Assert.Equal(0xA6, clock.Where((_, k) => (k & 1) == (0 == (control & 4) ? 0 : 1)).Aggregate(0, (data, edge) => data << 1 | (edge.Pins >> 3 & 1)));
        Assert.Equal(idle, processor.Simulator.Ports.Pins(PortId.D) >> 4 & 1);
    }

    [Fact]
    public void SelectHeldLowIsAModeFault()
    {
        var processor = Load("""
            	ORG	$C000
            	LDX	#$1000
            	LDAA	#$18
            	STAA	9,X
            	LDAA	#$50
            	STAA	$28,X
            	LDAA	$29,X
            	LDAB	$28,X
            	STOP
            """);
        processor.Run(100);
        Assert.Equal(0x10, processor.Simulator.Cpu.A);
        Assert.Equal(0, processor.Simulator.Cpu.B & 0x50);
    }

    private const string Convert = """
        	ORG	$C000
        	LDX	#$1000
        	LDAA	#$80
        	STAA	$39,X
        	LDAA	#$10
        	STAA	$30,X
        WAIT	TST	$30,X
        	BPL	WAIT
        	LDD	$31,X
        	LDY	$33,X
        	STOP
        """;

    [Fact]
    public void ConverterReadsFourChannels()
    {
        var processor = Load(Convert);
        double[] volts = [0, 1.25, 2.5, 5];
        for (int k = 0; 4 > k; ++k) processor.SetAnalogVoltage(k, volts[k]);
        Assert.Equal(RunOutcome.Stopped, processor.Run(1000));
        Assert.Equal(0x0040, processor.Simulator.Cpu.D);
        Assert.Equal(0x80FF, processor.Simulator.Cpu.Y);
        Assert.Equal(0x08, processor.Simulator.Ports.Pins(PortId.E) & 0x09);
        Assert.InRange(processor.Cycles, 130, 175);
        processor.Load(processor.Program!, isReset: true);
        Assert.Equal(2.5, processor.AnalogVoltage(2));
    }

    [Fact]
    public void ConverterWithoutPowerNeverFinishes()
    {
        var processor = Load(Convert.Replace("LDAA\t#$80", "LDAA\t#$00", StringComparison.Ordinal));
        Assert.Equal(RunOutcome.Running, processor.Run(10_000));
    }

    [Fact]
    public void WookieBehaviorHasNone()
    {
        var simulator = new Simulator { Behavior = Hc11Behavior.Wookie };
        simulator.Ports.Write(IoPorts.Base + IoPorts.SCCR2, 0x0C);
        simulator.Ports.Write(IoPorts.Base + IoPorts.SCDR, 0x41);
        simulator.Ports.Sample(10_000);
        Assert.Empty(simulator.Ports.Sent);
        Assert.Equal(0x41, simulator.Ports.Peek(IoPorts.SCDR));
    }
}
