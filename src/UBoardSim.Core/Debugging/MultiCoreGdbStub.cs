// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: GDB's remote serial protocol (the GDB manual, appendix "GDB Remote Serial Protocol": packets, stop
// replies, the 'g', 'G', 'p', 'P', 'm', 'M', 'X', 'c', 's', 'vCont', 'Z', 'z', 'H', 'T', 'q', and 'D' packets, and
// qXfer:features:read).

using System.Globalization;
using System.Text;
using UBoardSim.Debug;

namespace UBoardSim.Core.Debugging;

/// <summary>
/// GDB's remote serial protocol for a chip of one or more cores, without the transport: what every chip here
/// shares. Each core is a thread: thread 1 is core 0, thread 2 core 1. Memory is the chip's address map.
/// Breakpoints (Z0, Z1) are on instruction addresses; watchpoints (Z2 write, Z3 read, Z4 access) on the addresses the
/// cores read and write. A halt stops every core. "monitor reset" (also "reset halt" and "reset init", as OpenOCD has
/// them) resets the chip and leaves it halted; "monitor halt" and "monitor gdb_sync" are OpenOCD's too. A subclass gives the registers, the memory, and the reset.
/// </summary>
public abstract class MultiCoreGdbStub : IGdbStub
{
    private const string FeaturesPrefix = "qXfer:features:read:target.xml:";

    private bool waitingForStop;

    /// <summary>After "monitor gdb_sync": the next step only reports the halt, so that GDB reads the registers again.
    /// </summary>
    private bool synchronizing;

    private int registerCore; // the core 'g', 'G', 'p', and 'P' address (GDB's Hg)
    private int resumeCore; // the core a step without a thread steps (GDB's Hc)

    /// <summary>The chip's breakpoints, watchpoints, steps, and halts.</summary>
    protected abstract CoreExecutionControl Execution { get; }

    /// <summary>The number of registers in the 'g' packet.</summary>
    protected abstract int RegisterCount { get; }

    /// <summary>True when 'p' and 'P' reach register <paramref name="index"/>: by default the registers of the 'g'
    /// packet. A target whose description numbers further registers beyond them says so here.</summary>
    protected virtual bool HasRegister(int index) => 0 <= index && RegisterCount > index;

    /// <summary>Register <paramref name="index"/> of core <paramref name="core"/>, little-endian, at its size.</summary>
    protected abstract byte[] ReadRegister(int core, int index);

    /// <summary>Writes register <paramref name="index"/> of core <paramref name="core"/> from little-endian bytes;
    /// false for a register that cannot be written.</summary>
    protected abstract bool WriteRegister(int core, int index, byte[] value);

    /// <summary>The PC of core <paramref name="core"/>.</summary>
    protected abstract uint GetPc(int core);

    protected abstract void SetPc(int core, uint value);

    /// <summary>The byte at <paramref name="address"/>, or null if nothing answers there.</summary>
    protected abstract byte? DebugRead(uint address);

    /// <summary>Writes the byte at <paramref name="address"/>; false if nothing takes it.</summary>
    protected abstract bool DebugWrite(uint address, byte value);

    /// <summary>Whether an instruction can be at <paramref name="address"/>, for a breakpoint.</summary>
    protected virtual bool CanBreakAt(uint address) => true;

    /// <summary>Whether an instruction's data access can reach <paramref name="address"/>, for a watchpoint.</summary>
    protected virtual bool CanWatch(uint address) => true;

    /// <summary>The reply to qOffsets, where the target's sections are, or "" for the program's own addresses.</summary>
    protected virtual string Offsets => "";

    /// <summary>Resets the chip as its reset pin does.</summary>
    protected abstract void DebugReset();

    /// <summary>Called when the stub sees the chip halt: what a debug probe does to a halted chip.</summary>
    protected virtual void OnHalted()
    {
    }

    /// <summary>The target description GDB reads with qXfer:features:read, or null for none (GDB then uses the
    /// register layout it has for the architecture).</summary>
    protected virtual string? TargetDescription => null;

    /// <summary>A reply owed later, for a continue or a step.</summary>
    public bool WaitingForStop => waitingForStop;

    public void Attach()
    {
        Execution.Attached = true;
        if (!Execution.Halted)
        {
            Execution.Interrupt();
        }
        OnHalted();
        waitingForStop = false;
        synchronizing = false;
        registerCore = 0;
        resumeCore = 0;
    }

    public void Detach()
    {
        Execution.Detach();
        waitingForStop = false;
    }

    public void Interrupt()
    {
        if (!Execution.Halted)
        {
            Execution.Interrupt();
        }
        OnHalted();
    }

    public string? TakeStopReply()
    {
        if (!waitingForStop || !Execution.Halted)
        {
            return null;
        }
        waitingForStop = false;
        OnHalted();
        return StopReply();
    }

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
                'p' => ReadRegisterReply((int)Hex(packet[1..])),
                'P' => WriteRegisterReply(packet[1..]),
                'm' => ReadMemory(packet[1..]),
                'M' => WriteMemory(packet[1..]),
                'X' => WriteBinary(packet[1..]),
                'c' => Resume(packet[1..], step: false, resumeCore),
                's' => Resume(packet[1..], step: true, resumeCore),
                'Z' => Point(packet[1..], add: true),
                'z' => Point(packet[1..], add: false),
                'D' => DetachReply(),
                'k' => Kill(),
                'H' => SelectThread(packet),
                'T' => null == Core(packet[1..]) ? "E01" : "OK",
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
            return "S05";
        }
        int core = Execution.HaltedCore;
        registerCore = core;
        resumeCore = core;
        string thread = $"thread:{core + 1:x};";
        return Execution.Reason switch
        {
            HaltReason.Interrupt => $"T02{thread}",
            HaltReason.Watchpoint when Execution.WatchHit is { } hit =>
                $"T05{thread}{(hit.Write ? "watch" : "rwatch")}:{hit.Address:x};",
            HaltReason.Breakpoint or HaltReason.BreakInstruction => $"T05{thread}swbreak:;",
            _ => $"T05{thread}",
        };
    }

    /// <summary>The core of a thread id: 1 is core 0, 2 core 1; 0 (any) and -1 (all) are null here.</summary>
    private int? Core(string threadId)
    {
        if ("-1" == threadId || "0" == threadId)
        {
            return null;
        }
        long thread = Hex(threadId);
        return 1 <= thread && Execution.Cores >= thread ? (int)thread - 1 : null;
    }

    private string SelectThread(string packet)
    {
        string id = packet[2..];
        if (Core(id) is { } core)
        {
            if ('g' == packet[1])
            {
                registerCore = core;
            }
            else
            {
                resumeCore = core;
            }
            return "OK";
        }
        return "-1" == id || "0" == id ? "OK" : "E01";
    }

    private string ReadRegisters()
    {
        var text = new StringBuilder();
        for (int register = 0; RegisterCount > register; ++register)
        {
            text.Append(Convert.ToHexString(ReadRegister(registerCore, register)).ToLowerInvariant());
        }
        return text.ToString();
    }

    private string WriteRegisters(string hex)
    {
        var bytes = Bytes(hex);
        int offset = 0;
        for (int register = 0; RegisterCount > register; ++register)
        {
            int size = ReadRegister(registerCore, register).Length;
            if (offset + size > bytes.Length)
            {
                break;
            }
            WriteRegister(registerCore, register, bytes[offset..(offset + size)]);
            offset += size;
        }
        return "OK";
    }

    private string ReadRegisterReply(int register) =>
        HasRegister(register)
            ? Convert.ToHexString(ReadRegister(registerCore, register)).ToLowerInvariant()
            : "E01";

    private string WriteRegisterReply(string text)
    {
        int equals = text.IndexOf('=');
        long register = Hex(text[..equals]);
        var bytes = Bytes(text[(equals + 1)..]);
        if (int.MaxValue < register || !HasRegister((int)register))
        {
            return "E01";
        }
        return WriteRegister(registerCore, (int)register, bytes) ? "OK" : "E01";
    }

    private string ReadMemory(string text)
    {
        var (address, length) = AddressAndLength(text);
        var result = new StringBuilder(2 * length);
        for (int offset = 0; length > offset; ++offset)
        {
            if (DebugRead(unchecked(address + (uint)offset)) is not { } value)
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

    private string WriteBytes(uint address, ReadOnlySpan<byte> bytes)
    {
        for (int offset = 0; bytes.Length > offset; ++offset)
        {
            if (!DebugWrite(unchecked(address + (uint)offset), bytes[offset]))
            {
                return "E01";
            }
        }
        return "OK";
    }

    private uint[] Pcs()
    {
        var pcs = new uint[Execution.Cores];
        for (int core = 0; pcs.Length > core; ++core)
        {
            pcs[core] = GetPc(core);
        }
        return pcs;
    }

    private string? Resume(string text, bool step, int core)
    {
        if (0 < text.Length)
        {
            SetPc(core, (uint)Hex(text)); // continue or step at an address
        }
        if (step && synchronizing)
        {
            // Nothing runs; the halt there is reports itself.
        }
        else if (step)
        {
            Execution.Step(core, Pcs());
        }
        else
        {
            Execution.Continue(Pcs());
        }
        synchronizing = false;
        waitingForStop = true;
        return null;
    }

    private string Point(string text, bool add)
    {
        var fields = text.Split(',');
        long type = Hex(fields[0]);
        uint address = (uint)Hex(fields[1]);
        int length = 2 < fields.Length ? (int)Hex(fields[2].Split(';')[0]) : 1;
        switch (type)
        {
            case 0:
            case 1:
                if (!CanBreakAt(address))
                {
                    return "E01";
                }
                if (add)
                {
                    Execution.AddBreakpoint(address);
                }
                else
                {
                    Execution.RemoveBreakpoint(address);
                }
                return "OK";
            case 2:
            case 3:
            case 4:
                if (!CanWatch(address))
                {
                    return "E01";
                }
                foreach (bool write in WatchKinds(type))
                {
                    if (add)
                    {
                        Execution.AddWatch(address, length, write);
                    }
                    else
                    {
                        Execution.RemoveWatch(address, length, write);
                    }
                }
                return "OK";
            default:
                return "";
        }
    }

    private static bool[] WatchKinds(long type) => type switch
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
        if (!packet.StartsWith("vCont;", StringComparison.Ordinal))
        {
            return "";
        }
        // Actions such as "s:2;c": the first action naming a thread to step steps that core; with no step, all run.
        foreach (string action in packet[6..].Split(';'))
        {
            if (0 == action.Length || ('s' != action[0] && 'S' != action[0]))
            {
                continue;
            }
            int colon = action.IndexOf(':');
            int core = -1 == colon ? resumeCore : Core(action[(colon + 1)..]) ?? resumeCore;
            return Resume("", step: true, core);
        }
        return Resume("", step: false, resumeCore);
    }

    private string Query(string packet)
    {
        if (packet.StartsWith("qSupported", StringComparison.Ordinal))
        {
            return null == TargetDescription
                ? "PacketSize=1000;swbreak+;hwbreak+"
                : "PacketSize=1000;qXfer:features:read+;swbreak+;hwbreak+";
        }
        if (packet.StartsWith(FeaturesPrefix, StringComparison.Ordinal) && TargetDescription is { } description)
        {
            var (offset, length) = AddressAndLength(packet[FeaturesPrefix.Length..]);
            if (offset >= description.Length)
            {
                return "l";
            }
            int count = Math.Min(length, description.Length - (int)offset);
            bool last = offset + count >= description.Length;
            return (last ? "l" : "m") + description.Substring((int)offset, count);
        }
        if (packet.StartsWith("qXfer:features:read:", StringComparison.Ordinal))
        {
            return null == TargetDescription ? "" : "E00";
        }
        if (packet.StartsWith("qThreadExtraInfo,", StringComparison.Ordinal))
        {
            return Core(packet[17..]) is { } core ? Convert.ToHexString(Encoding.ASCII.GetBytes($"core {core}")) : "E01";
        }
        if (packet.StartsWith("qRcmd,", StringComparison.Ordinal))
        {
            return Monitor(Encoding.ASCII.GetString(Bytes(packet[6..])).Trim());
        }
        return packet switch
        {
            "qAttached" => "1",
            "qC" => $"QC{registerCore + 1:x}",
            "qfThreadInfo" => "m" + string.Join(',', Enumerable.Range(1, Execution.Cores).Select(n => n.ToString("x"))),
            "qsThreadInfo" => "l",
            "qOffsets" => Offsets,
            _ => "",
        };
    }

    /// <summary>OpenOCD's commands that the Arduino IDE's and Espressif's settings send with "monitor"; another one is not
    /// supported ("").</summary>
    private string Monitor(string command)
    {
        switch (command)
        {
            case "reset":
            case "reset halt":
            case "reset init":
                DebugReset();
                Execution.Interrupt();
                OnHalted();
                return "OK";
            case "halt":
                Interrupt();
                return "OK";
            case "gdb_sync":
                synchronizing = true;
                return "OK";
            default:
                return "";
        }
    }

    private static (uint Address, int Length) AddressAndLength(string text)
    {
        int comma = text.IndexOf(',');
        return ((uint)Hex(text[..comma]), (int)Hex(text[(comma + 1)..]));
    }

    private static long Hex(string text) =>
        long.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static byte[] Bytes(string hex) => Convert.FromHexString(hex);
}
