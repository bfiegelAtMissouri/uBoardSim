// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Net.Sockets;
using System.Text;
using UBoardSim.Avr;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Debugging;

namespace UBoardSim.Tests;

/// <summary>
/// The GDB server: GDB's remote serial protocol against an Uno. Reference: the GDB manual, appendix "GDB Remote Serial
/// Protocol" (packets, checksums, stop replies, and the register, memory, breakpoint, and watchpoint packets);
/// avr-gdb's register numbers and address spaces.
/// </summary>
public class GdbServerTests
{
    // ldi r16,0x55 (word 0); sts 0x0100,r16 (words 1-2); loop: inc r17 (word 3); rjmp loop (word 4)
    private const string Program = "ldi r16, 0x55\nsts 0x0100, r16\nloop: inc r17\nrjmp loop";

    private static (ArduinoUno Uno, AvrGdbStub Stub) Attached()
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble(Program);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        var stub = new AvrGdbStub(uno);
        stub.Attach();
        return (uno, stub);
    }

    [Fact(DisplayName = "GDB server: attaching halts the board; registers, SREG, SP, and PC read in avr-gdb's layout, and a register writes")]
    public void Registers()
    {
        var (uno, stub) = Attached();
        Assert.True(uno.Execution.Halted);
        Assert.Equal("T02thread:1;", stub.Handle("?"));
        string registers = stub.Handle("g")!;
        Assert.Equal(2 * 39, registers.Length);
        Assert.Equal("ff08", registers[66..70]); // SP 0x08FF, little-endian
        Assert.Equal("00000000", registers[70..78]); // PC 0
        Assert.Equal("OK", stub.Handle("P10=a5"));
        Assert.Equal(0xA5, uno.Cpu.Data[16]);
        Assert.Equal("a5", stub.Handle("p10"));
        Assert.Equal("OK", stub.Handle("P22=08000000")); // PC = byte address 8
        Assert.Equal(4, uno.Cpu.PC);
    }

    [Fact(DisplayName = "GDB server: memory reads and writes reach the flash from 0, the data space from 0x800000, and the EEPROM from 0x810000")]
    public void Memory()
    {
        var (uno, stub) = Attached();
        Assert.Equal("05e5", stub.Handle("m0,2")); // ldi r16,0x55: 0xE505
        Assert.Equal("OK", stub.Handle("M800100,2:1234"));
        Assert.Equal(0x12, uno.Cpu.Data[0x100]);
        Assert.Equal("1234", stub.Handle("m800100,2"));
        Assert.Equal("OK", stub.Handle("M810004,1:7e"));
        Assert.Equal(0x7E, uno.EepromBackend.ReadMemory(4));
        Assert.Equal("OK", stub.Handle("X800102,2:" + "}\u0003a")); // '#' escaped as '}' 0x03, then 'a'
        Assert.Equal((byte)'#', uno.Cpu.Data[0x102]);
        Assert.Equal((byte)'a', uno.Cpu.Data[0x103]);
        Assert.Equal("E01", stub.Handle("m810400,1")); // past the 1 KB EEPROM
    }

    [Fact(DisplayName = "GDB server: a continue runs to a breakpoint, a step runs one instruction, and the stop reply comes once the board halts")]
    public void BreakpointAndStep()
    {
        var (uno, stub) = Attached();
        Assert.Equal("OK", stub.Handle("Z0,8,2")); // rjmp loop, word 4
        Assert.Null(stub.Handle("c"));
        Assert.Null(stub.TakeStopReply());
        uno.RunCycles(100);
        Assert.True(uno.Execution.Halted);
        Assert.Equal("T05thread:1;swbreak:;", stub.TakeStopReply());
        Assert.Equal(4, uno.Cpu.PC);
        Assert.Equal(1, uno.Cpu.Data[17]);
        long cycles = uno.Cpu.Cycles;
        uno.RunCycles(1000);
        Assert.Equal(cycles, uno.Cpu.Cycles); // halted: no time passes

        Assert.Null(stub.Handle("s"));
        uno.RunCycles(100);
        Assert.Equal("T05thread:1;", stub.TakeStopReply());
        Assert.Equal(3, uno.Cpu.PC); // the rjmp ran, not stopping at its own breakpoint
        Assert.Equal("OK", stub.Handle("z0,8,2"));
        Assert.Null(stub.Handle("vCont;c")); // the reply waits for the halt
        uno.RunCycles(100);
        Assert.False(uno.Execution.Halted);
        stub.Interrupt();
        Assert.Equal("T02thread:1;", stub.TakeStopReply());
    }

    [Fact(DisplayName = "GDB server: a write watchpoint stops after the instruction that writes the address, with its data address in the reply")]
    public void Watchpoint()
    {
        var (uno, stub) = Attached();
        Assert.Equal("OK", stub.Handle("Z2,800100,1"));
        Assert.Null(stub.Handle("c"));
        uno.RunCycles(100);
        Assert.Equal("T05thread:1;watch:800100;", stub.TakeStopReply());
        Assert.Equal(3, uno.Cpu.PC);
        Assert.Equal(0x55, uno.Cpu.Data[0x100]);
    }

    [Fact(DisplayName = "GDB server: BREAK halts the board with a debugger attached and runs as NOP without one; detaching lets the board run")]
    public void BreakAndDetach()
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble("nop\nbreak\nloop: rjmp loop");
        uno.LoadProgram(result.ToBinary());
        uno.RunCycles(100);
        Assert.False(uno.Execution.Halted); // no debugger: BREAK is NOP
        uno.PowerOn();
        uno.RunCycles(uno.ResetTimeout);
        var stub = new AvrGdbStub(uno);
        stub.Attach();
        stub.Handle("c");
        uno.RunCycles(100);
        Assert.Equal("T05thread:1;swbreak:;", stub.TakeStopReply());
        Assert.Equal(1, uno.Cpu.PC);
        Assert.Equal("OK", stub.Handle("D"));
        Assert.False(uno.Execution.Halted);
        uno.RunCycles(100);
        Assert.False(uno.Execution.Halted);
    }

    [Fact(DisplayName = "GDB server: \"monitor reset\" resets the board and leaves it halted at address 0")]
    public void MonitorReset()
    {
        var (uno, stub) = Attached();
        stub.Handle("c");
        uno.RunCycles(100);
        stub.Interrupt();
        stub.TakeStopReply();
        Assert.Equal("OK", stub.Handle("qRcmd," + Convert.ToHexString(Encoding.ASCII.GetBytes("reset"))));
        Assert.True(uno.Execution.Halted);
        Assert.Equal(0, uno.Cpu.PC);
    }

    [Fact(DisplayName = "GDB server: over TCP, a packet is acknowledged with '+' and answered in a checksummed packet; 0x03 interrupts")]
    public void Tcp()
    {
        var uno = new ArduinoUno();
        uno.LoadProgram(AvrAssembler.Assemble(Program).ToBinary());
        using var server = new GdbServer(new AvrGdbStub(uno), 0);
        using var client = new TcpClient("127.0.0.1", server.Port);
        var stream = client.GetStream();
        string Exchange(string send, int expected)
        {
            stream.Write(Encoding.ASCII.GetBytes(send));
            var text = new StringBuilder();
            var buffer = new byte[256];
            var deadline = DateTime.UtcNow.AddSeconds(60); // long enough beside the suite's other tests
            while (text.Length < expected && DateTime.UtcNow < deadline)
            {
                server.Poll();
                if (client.Available > 0)
                {
                    int count = stream.Read(buffer);
                    text.Append(Encoding.ASCII.GetString(buffer, 0, count));
                }
                else
                {
                    Thread.Sleep(5);
                }
            }
            return text.ToString();
        }
        Assert.Equal("+$T02thread:1;#d4", Exchange("$?#3f", 17));
        Assert.True(server.Connected);
        Assert.Equal("+$05e5#ff", Exchange("$m0,2#fb", 9));
        Assert.Equal("+", Exchange("$c#63", 1));
        uno.RunCycles(100);
        Assert.Equal("$T02thread:1;#d4", Exchange("\u0003", 16));
    }

    [Fact(DisplayName = "GDB server: a halted board's time stands still")]
    public void HaltedDesign()
    {
        var (uno, _) = Attached();
        double before = uno.TimeSeconds;
        uno.RunMilliseconds(10);
        Assert.Equal(before, uno.TimeSeconds);
    }
}
