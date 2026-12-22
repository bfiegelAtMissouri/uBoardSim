// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: GDB's remote serial protocol (the GDB manual, appendix "GDB Remote Serial Protocol": packets, standard
// replies, stop replies, and the 'g', 'G', 'p', 'P', 'm', 'M', 'X', 'c', 's', 'vCont', 'Z', 'z', 'q', and 'D' packets);
// avr-gdb's register layout (r0 to r31, SREG, SP, and PC as a byte address) and its address spaces (flash from 0,
// data from 0x800000, EEPROM from 0x810000).

using System.Globalization;
using System.Text;
using UBoardSim.Avr;
using UBoardSim.Core.Boards;

namespace UBoardSim.Core.Debugging;

/// <summary>
/// GDB's remote serial protocol for an AVR board, without the transport: <see cref="Handle"/> takes a packet's payload
/// and returns the reply's, or null when the reply waits for the board to halt (a continue or a step), which
/// <see cref="TakeStopReply"/> then gives. Registers 0 to 31 are r0 to r31, 32 is SREG, 33 SP (2 bytes), and 34 PC (a
/// byte address, 4 bytes), little-endian, as avr-gdb numbers them. Memory below 0x800000 is the flash, from 0x800000
/// the data space (registers, I/O, and SRAM, read and written without the side effects of an instruction's access),
/// and from 0x810000 the EEPROM. Breakpoints (Z0, Z1) are on flash byte addresses; watchpoints (Z2 write, Z3 read, Z4
/// access) on data addresses. "monitor reset" resets the board and leaves it halted at its reset address.
/// </summary>
public sealed class AvrGdbStub : IGdbStub
{
    private const int DataBase = 0x800000, EepromBase = 0x810000, SpaceSize = 0x10000;
    private const string Signal5 = "S05", SignalInterrupt = "S02";

    private readonly AvrBoard board;
    private bool waitingForStop;

    public AvrGdbStub(AvrBoard board) => this.board = board;

    private AvrExecutionControl Execution => board.Execution;

    /// <summary>
    /// Attaches the debugger: BREAK halts the board, and the board halts now, as GDB expects of a target it connects
    /// to.
    /// </summary>
    public void Attach()
    {
        Execution.Attached = true;
        if (!Execution.Halted)
        {
            Execution.Interrupt();
        }
        waitingForStop = false;
    }

    /// <summary>Detaches the debugger: no breakpoints or watchpoints, and the board runs.</summary>
    public void Detach()
    {
        Execution.Detach();
        waitingForStop = false;
    }

    /// <summary>GDB's interrupt (Ctrl-C): halts a running board.</summary>
    public void Interrupt()
    {
        if (!Execution.Halted)
        {
            Execution.Interrupt();
        }
    }

    /// <summary>The stop reply owed for a continue or a step, once the board has halted; otherwise null.</summary>
    public string? TakeStopReply()
    {
        if (!waitingForStop || !Execution.Halted)
        {
            return null;
        }
        waitingForStop = false;
        return StopReply();
    }

    /// <summary>Handles a packet's payload and returns the reply's, or null when the reply waits for a halt.</summary>
    public string? Handle(string packet)
    {
        if (0 == packet.Length)
        {
            return "";
        }
        try
        {
            return packet[0] switch
            {
                '?' => StopReply(),
                'g' => ReadRegisters(),
                'G' => WriteRegisters(packet[1..]),
                'p' => ReadRegister(Hex(packet[1..])),
                'P' => WriteRegister(packet[1..]),
                'm' => ReadMemory(packet[1..]),
                'M' => WriteMemory(packet[1..]),
                'X' => WriteBinary(packet[1..]),
                'c' => Resume(packet[1..], step: false),
                's' => Resume(packet[1..], step: true),
                'Z' => Point(packet[1..], add: true),
                'z' => Point(packet[1..], add: false),
                'D' => DetachReply(),
                'k' => Kill(),
                'H' => "OK",
                'T' => "OK",
                'v' => VPacket(packet),
                'q' => Query(packet),
                _ => "",
            };
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or OverflowException
                                              or IndexOutOfRangeException)
        {
            return "E01";
        }
    }

    private string StopReply()
    {
        if (!Execution.Halted)
        {
            return Signal5;
        }
        return Execution.Reason switch
        {
            AvrHaltReason.Interrupt => SignalInterrupt,
            AvrHaltReason.Watchpoint when Execution.WatchHit is { } hit =>
                $"T05{(hit.Write ? "watch" : "rwatch")}:{DataBase + hit.Address:x};",
            AvrHaltReason.Breakpoint or AvrHaltReason.BreakInstruction => "T05swbreak:;",
            _ => Signal5,
        };
    }

    private string ReadRegisters()
    {
        var text = new StringBuilder();
        for (int register = 0; 35 > register; ++register)
        {
            text.Append(ReadRegister(register));
        }
        return text.ToString();
    }

    private string WriteRegisters(string hex)
    {
        var bytes = Bytes(hex);
        for (int register = 0; 32 > register && register < bytes.Length; ++register)
        {
            board.Cpu.Data[register] = bytes[register];
        }
        if (32 < bytes.Length)
        {
            board.Cpu.Data[AvrCpu.StatusRegisterAddress] = bytes[32];
        }
        if (34 < bytes.Length)
        {
            board.Cpu.SP = bytes[33] | (bytes[34] << 8);
        }
        if (38 < bytes.Length)
        {
            board.Cpu.PC = (bytes[35] | (bytes[36] << 8) | (bytes[37] << 16) | (bytes[38] << 24)) >> 1;
        }
        return "OK";
    }

    private string ReadRegister(int register) => register switch
    {
        < 32 => $"{board.Cpu.Data[register]:x2}",
        32 => $"{board.Cpu.SREG:x2}",
        33 => Little(board.Cpu.SP, 2),
        34 => Little(2 * board.Cpu.PC, 4),
        _ => "E01",
    };

    private string WriteRegister(string text)
    {
        int equals = text.IndexOf('=');
        int register = Hex(text[..equals]);
        var bytes = Bytes(text[(equals + 1)..]);
        int value = 0;
        for (int index = bytes.Length - 1; 0 <= index; --index)
        {
            value = (value << 8) | bytes[index];
        }
        switch (register)
        {
            case < 32:
                board.Cpu.Data[register] = (byte)value;
                break;
            case 32:
                board.Cpu.Data[AvrCpu.StatusRegisterAddress] = (byte)value;
                break;
            case 33:
                board.Cpu.SP = value;
                break;
            case 34:
                board.Cpu.PC = value >> 1;
                break;
            default:
                return "E01";
        }
        return "OK";
    }

    private string ReadMemory(string text)
    {
        var (address, length) = AddressAndLength(text);
        var result = new StringBuilder(2 * length);
        for (int offset = 0; length > offset; ++offset)
        {
            if (ReadByte(address + offset) is not { } value)
            {
                return 0 == offset ? "E01" : result.ToString();
            }
            result.Append(value.ToString("x2", CultureInfo.InvariantCulture));
        }
        return result.ToString();
    }

    private string WriteMemory(string text)
    {
        int colon = text.IndexOf(':');
        var (address, length) = AddressAndLength(text[..colon]);
        var bytes = Bytes(text[(colon + 1)..]);
        return WriteBytes(address, bytes.AsSpan(0, Math.Min(length, bytes.Length)));
    }

    private string WriteBinary(string text)
    {
        int colon = text.IndexOf(':');
        var (address, length) = AddressAndLength(text[..colon]);
        var bytes = new List<byte>(length);
        for (int index = colon + 1; text.Length > index; ++index)
        {
            char character = text[index];
            bytes.Add('}' == character ? (byte)(text[++index] ^ 0x20) : (byte)character);
        }
        return WriteBytes(address, bytes.ToArray().AsSpan(0, Math.Min(length, bytes.Count)));
    }

    private string WriteBytes(int address, ReadOnlySpan<byte> bytes)
    {
        for (int offset = 0; bytes.Length > offset; ++offset)
        {
            if (!WriteByte(address + offset, bytes[offset]))
            {
                return "E01";
            }
        }
        return "OK";
    }

    private byte? ReadByte(int address)
    {
        if (DataBase > address)
        {
            return address < board.Cpu.ProgramBytesLength ? board.Cpu.ReadProgramByte(address) : null;
        }
        if (EepromBase > address)
        {
            int data = address - DataBase;
            return data < board.Cpu.Data.Length ? board.Cpu.Peek(data) : null;
        }
        int eeprom = address - EepromBase;
        return SpaceSize > eeprom && eeprom < board.Chip.Eeprom.Size ? board.EepromBackend.ReadMemory(eeprom) : null;
    }

    private bool WriteByte(int address, byte value)
    {
        if (DataBase > address)
        {
            if (address >= board.Cpu.ProgramBytesLength)
            {
                return false;
            }
            board.Cpu.WriteProgramByte(address, value);
            return true;
        }
        if (EepromBase > address)
        {
            int data = address - DataBase;
            if (data >= board.Cpu.Data.Length)
            {
                return false;
            }
            board.Cpu.Poke(data, value);
            return true;
        }
        int eeprom = address - EepromBase;
        if (SpaceSize <= eeprom || eeprom >= board.Chip.Eeprom.Size)
        {
            return false;
        }
        board.EepromBackend.EraseMemory(eeprom);
        board.EepromBackend.WriteMemory(eeprom, value);
        return true;
    }

    private string? Resume(string text, bool step)
    {
        if (0 < text.Length)
        {
            board.Cpu.PC = Hex(text) >> 1; // continue or step at an address
        }
        if (step)
        {
            Execution.Step();
        }
        else
        {
            Execution.Continue();
        }
        waitingForStop = true;
        return null;
    }

    private string Point(string text, bool add)
    {
        var fields = text.Split(',');
        int type = Hex(fields[0]);
        int address = Hex(fields[1]);
        int length = 2 < fields.Length ? Hex(fields[2].Split(';')[0]) : 1;
        switch (type)
        {
            case 0:
            case 1:
                if (0 != (address & 1) || DataBase <= address)
                {
                    return "E01";
                }
                if (add)
                {
                    Execution.AddBreakpoint(address >> 1);
                }
                else
                {
                    Execution.RemoveBreakpoint(address >> 1);
                }
                return "OK";
            case 2:
            case 3:
            case 4:
            {
                if (DataBase > address || EepromBase <= address)
                {
                    return "E01";
                }
                for (int offset = 0; Math.Max(1, length) > offset; ++offset)
                {
                    int data = address - DataBase + offset;
                    foreach (bool write in WatchKinds(type))
                    {
                        if (add)
                        {
                            Execution.AddWatch(data, write);
                        }
                        else
                        {
                            Execution.RemoveWatch(data, write);
                        }
                    }
                }
                return "OK";
            }
            default:
                return "";
        }
    }

    private static bool[] WatchKinds(int type) => type switch
    {
        2 => [true],
        3 => [false],
        _ => [true, false],
    };

    private string DetachReply()
    {
        Detach();
        return "OK";
    }

    private string? Kill()
    {
        Detach();
        return null;
    }

    private string? VPacket(string packet)
    {
        if ("vCont?" == packet)
        {
            return "vCont;c;C;s;S";
        }
        if (packet.StartsWith("vCont;", StringComparison.Ordinal))
        {
            char action = packet[6];
            return Resume("", step: 's' == action || 'S' == action);
        }
        return "";
    }

    private string Query(string packet)
    {
        if (packet.StartsWith("qSupported", StringComparison.Ordinal))
        {
            return "PacketSize=1000;swbreak+;hwbreak+";
        }
        if (packet.StartsWith("qRcmd,", StringComparison.Ordinal))
        {
            string command = Encoding.ASCII.GetString(Bytes(packet[6..])).Trim();
            if ("reset" == command)
            {
                board.PowerOn();
                Execution.Interrupt();
                return "OK";
            }
            return "";
        }
        return packet switch
        {
            "qAttached" => "1",
            "qC" => "QC1",
            "qfThreadInfo" => "m1",
            "qsThreadInfo" => "l",
            "qOffsets" => "Text=0;Data=0;Bss=0",
            _ => "",
        };
    }

    /// <summary>A reply to a packet with an empty reply is "" (not supported); this marks a reply owed later.</summary>
    public bool WaitingForStop => waitingForStop;

    private static (int Address, int Length) AddressAndLength(string text)
    {
        int comma = text.IndexOf(',');
        return (Hex(text[..comma]), Hex(text[(comma + 1)..]));
    }

    private static int Hex(string text) => int.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static byte[] Bytes(string hex) => Convert.FromHexString(hex);

    private static string Little(int value, int bytes)
    {
        var text = new StringBuilder(2 * bytes);
        for (int index = 0; bytes > index; ++index)
        {
            text.Append(((value >> (8 * index)) & 0xFF).ToString("x2", CultureInfo.InvariantCulture));
        }
        return text.ToString();
    }
}
