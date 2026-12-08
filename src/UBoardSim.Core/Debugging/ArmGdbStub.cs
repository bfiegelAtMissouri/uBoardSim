// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: GDB's remote serial protocol (the GDB manual, appendix "GDB Remote Serial Protocol": packets, stop
// replies, the 'g', 'G', 'p', 'P', 'm', 'M', 'X', 'c', 's', 'vCont', 'Z', 'z', 'H', 'T', 'q', and 'D' packets, and
// qXfer:features:read) and the target description format (the GDB manual, appendix "Target Descriptions", with the
// feature org.gnu.gdb.arm.m-profile).

using System.Globalization;
using System.Text;
using UBoardSim.Arm;

namespace UBoardSim.Core.Debugging;

/// <summary>
/// GDB's remote serial protocol for a dual-core Arm chip (an RP2040 or RP2350), without the transport. Each core is a
/// thread: thread 1 is core 0 and thread 2 is core 1. The target description has the M-profile registers r0 to r12, sp,
/// lr, pc, and xpsr, numbered 0 to 16, 32 bits each, little-endian. Memory is the chip's address map; writes into the
/// flash's XIP window (from 0x10000000) program the flash, so GDB's "load" works. Breakpoints (Z0, Z1) are on
/// instruction addresses; watchpoints (Z2 write, Z3 read, Z4 access) on the addresses the cores read and write. A
/// halt stops both cores. "monitor reset" (also "reset halt" and "reset init") resets the chip and leaves it halted
/// in the boot ROM.
/// </summary>
public sealed class ArmGdbStub : IGdbStub
{
    private const int RegisterCount = 17, XpsrRegister = 16;
    private const string TargetDescription =
        "<?xml version=\"1.0\"?>\n<!DOCTYPE target SYSTEM \"gdb-target.dtd\">\n<target version=\"1.0\">\n"
        + "<architecture>arm</architecture>\n<feature name=\"org.gnu.gdb.arm.m-profile\">\n"
        + "<reg name=\"r0\" bitsize=\"32\"/>\n<reg name=\"r1\" bitsize=\"32\"/>\n<reg name=\"r2\" bitsize=\"32\"/>\n"
        + "<reg name=\"r3\" bitsize=\"32\"/>\n<reg name=\"r4\" bitsize=\"32\"/>\n<reg name=\"r5\" bitsize=\"32\"/>\n"
        + "<reg name=\"r6\" bitsize=\"32\"/>\n<reg name=\"r7\" bitsize=\"32\"/>\n<reg name=\"r8\" bitsize=\"32\"/>\n"
        + "<reg name=\"r9\" bitsize=\"32\"/>\n<reg name=\"r10\" bitsize=\"32\"/>\n<reg name=\"r11\" bitsize=\"32\"/>\n"
        + "<reg name=\"r12\" bitsize=\"32\"/>\n<reg name=\"sp\" bitsize=\"32\" type=\"data_ptr\"/>\n"
        + "<reg name=\"lr\" bitsize=\"32\"/>\n<reg name=\"pc\" bitsize=\"32\" type=\"code_ptr\"/>\n"
        + "<reg name=\"xpsr\" bitsize=\"32\"/>\n</feature>\n</target>\n";

    private readonly IArmDebugTarget target;
    private bool waitingForStop;
    private int registerCore; // the core 'g', 'G', 'p', and 'P' address (GDB's Hg)
    private int resumeCore; // the core a step without a thread steps (GDB's Hc)

    public ArmGdbStub(IArmDebugTarget target) => this.target = target;

    private ArmExecutionControl Execution => target.Execution;

    /// <summary>A reply owed later, for a continue or a step.</summary>
    public bool WaitingForStop => waitingForStop;

    public void Attach()
    {
        Execution.Attached = true;
        if (!Execution.Halted)
        {
            Execution.Interrupt();
        }
        waitingForStop = false;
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
    }

    public string? TakeStopReply()
    {
        if (!waitingForStop || !Execution.Halted)
        {
            return null;
        }
        waitingForStop = false;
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
                'p' => ReadRegister((int)Hex(packet[1..])),
                'P' => WriteRegister(packet[1..]),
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
            ArmHaltReason.Interrupt => $"T02{thread}",
            ArmHaltReason.Watchpoint when Execution.WatchHit is { } hit =>
                $"T05{thread}{(hit.Write ? "watch" : "rwatch")}:{hit.Address:x};",
            ArmHaltReason.Breakpoint or ArmHaltReason.BreakInstruction => $"T05{thread}swbreak:;",
            _ => $"T05{thread}",
        };
    }

    /// <summary>The core of a thread id: 1 and 2 are cores 0 and 1; 0 (any) and -1 (all) are null here.</summary>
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

    private uint Register(int index) =>
        XpsrRegister == index ? target.GetXpsr(registerCore) : target.GetRegister(registerCore, index);

    private void SetRegister(int index, uint value)
    {
        if (XpsrRegister == index)
        {
            target.SetXpsrFlags(registerCore, value);
        }
        else
        {
            target.SetRegister(registerCore, index, value);
        }
    }

    private string ReadRegisters()
    {
        var text = new StringBuilder(8 * RegisterCount);
        for (int register = 0; RegisterCount > register; ++register)
        {
            text.Append(Little(Register(register)));
        }
        return text.ToString();
    }

    private string WriteRegisters(string hex)
    {
        var bytes = Bytes(hex);
        for (int register = 0; RegisterCount > register && 4 * register + 3 < bytes.Length; ++register)
        {
            SetRegister(register, BitConverter.ToUInt32(bytes, 4 * register));
        }
        return "OK";
    }

    private string ReadRegister(int register) =>
        RegisterCount > register ? Little(Register(register)) : "E01";

    private string WriteRegister(string text)
    {
        int equals = text.IndexOf('=');
        long register = Hex(text[..equals]);
        var bytes = Bytes(text[(equals + 1)..]);
        if (RegisterCount <= register || 4 > bytes.Length)
        {
            return "E01";
        }
        SetRegister((int)register, BitConverter.ToUInt32(bytes, 0));
        return "OK";
    }

    private string ReadMemory(string text)
    {
        var (address, length) = AddressAndLength(text);
        var result = new StringBuilder(2 * length);
        for (int offset = 0; length > offset; ++offset)
        {
            if (target.DebugRead(unchecked(address + (uint)offset)) is not { } value)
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
            if (!target.DebugWrite(unchecked(address + (uint)offset), bytes[offset]))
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
            pcs[core] = target.GetRegister(core, 15);
        }
        return pcs;
    }

    private string? Resume(string text, bool step, int core)
    {
        if (0 < text.Length)
        {
            target.SetRegister(core, 15, (uint)Hex(text)); // continue or step at an address
        }
        if (step)
        {
            Execution.Step(core, Pcs());
        }
        else
        {
            Execution.Continue(Pcs());
        }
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
            return "PacketSize=1000;qXfer:features:read+;swbreak+;hwbreak+";
        }
        if (packet.StartsWith("qXfer:features:read:target.xml:", StringComparison.Ordinal))
        {
            var (offset, length) = AddressAndLength(packet["qXfer:features:read:target.xml:".Length..]);
            if (offset >= TargetDescription.Length)
            {
                return "l";
            }
            int count = Math.Min(length, TargetDescription.Length - (int)offset);
            bool last = offset + count >= TargetDescription.Length;
            return (last ? "l" : "m") + TargetDescription.Substring((int)offset, count);
        }
        if (packet.StartsWith("qXfer:features:read:", StringComparison.Ordinal))
        {
            return "E00";
        }
        if (packet.StartsWith("qThreadExtraInfo,", StringComparison.Ordinal))
        {
            return Core(packet[17..]) is { } core ? Convert.ToHexString(Encoding.ASCII.GetBytes($"core {core}")) : "E01";
        }
        if (packet.StartsWith("qRcmd,", StringComparison.Ordinal))
        {
            string command = Encoding.ASCII.GetString(Bytes(packet[6..])).Trim();
            if (command is "reset" or "reset halt" or "reset init")
            {
                target.DebugReset();
                Execution.Interrupt();
                return "OK";
            }
            return "";
        }
        return packet switch
        {
            "qAttached" => "1",
            "qC" => $"QC{registerCore + 1:x}",
            "qfThreadInfo" => 2 == Execution.Cores ? "m1,2" : "m1",
            "qsThreadInfo" => "l",
            _ => "",
        };
    }

    private static (uint Address, int Length) AddressAndLength(string text)
    {
        int comma = text.IndexOf(',');
        return ((uint)Hex(text[..comma]), (int)Hex(text[(comma + 1)..]));
    }

    private static long Hex(string text) =>
        long.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static byte[] Bytes(string hex) => Convert.FromHexString(hex);

    private static string Little(uint value) =>
        Convert.ToHexString(BitConverter.GetBytes(value)).ToLowerInvariant();
}
