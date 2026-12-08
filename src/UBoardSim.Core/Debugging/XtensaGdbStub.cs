// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Espressif's GDB (xtensa-esp32-elf-gdb, xtensa-esp32s2-elf-gdb, xtensa-esp32s3-elf-gdb): the registers of
// its 'g' packet for each chip (XtensaGdbRegisters); Xtensa Instruction Set Architecture Reference Manual: the
// special and user register numbers.

using UBoardSim.Debug;
using UBoardSim.Xtensa;

namespace UBoardSim.Core.Debugging;

/// <summary>
/// GDB's remote serial protocol for an ESP32, ESP32-S2, or ESP32-S3, without the transport (see
/// <see cref="MultiCoreGdbStub"/>), for Espressif's GDB, which knows each chip's registers: the 'g' packet holds them
/// in the order of <see cref="XtensaGdbRegisters"/>. The PC, the 64 physical address registers, the special and user
/// registers the core has, and the floating-point registers read and write; registers the simulated core does not have
/// (the debug, trace, and performance-monitor registers, and the ESP32-S3's 128-bit Q registers) read 0 and ignore
/// writes. At each halt the watchdogs are disabled, as Espressif's OpenOCD disables them (and does not enable them
/// again). "monitor reset" leaves the chip halted at its reset vector.
/// </summary>
public sealed class XtensaGdbStub : MultiCoreGdbStub
{
    private enum Kind
    {
        Pc,
        Physical,
        Special,
        User,
        Float,
        Absent,
    }

    private readonly record struct Accessor(Kind Kind, int Number, int Size);

    /// <summary>User registers of the ESP32's LX6 cores that the ESP32-S3's names do not cover.</summary>
    private static readonly Dictionary<string, int> Lx6UserRegisters = new()
    {
        ["expstate"] = 230, ["f64r_lo"] = 234, ["f64r_hi"] = 235, ["f64s"] = 236,
    };

    private readonly IXtensaDebugTarget target;
    private readonly Accessor[] accessors;

    /// <param name="target">The chip.</param>
    /// <param name="registers">The chip's 'g' packet registers, from <see cref="XtensaGdbRegisters"/>.</param>
    public XtensaGdbStub(IXtensaDebugTarget target, (string Name, int Size)[] registers)
    {
        this.target = target;
        var special = new Dictionary<string, int>();
        var user = new Dictionary<string, int>(Lx6UserRegisters);
        for (int number = 0; 256 > number; ++number)
        {
            string specialName = XtensaDisassembler.SpecialRegisterName(number);
            if (!specialName.StartsWith("sr", StringComparison.Ordinal))
            {
                special[specialName] = number;
            }
            string userName = XtensaDisassembler.UserRegisterName(number);
            if (!userName.StartsWith("ur", StringComparison.Ordinal))
            {
                user[userName] = number;
            }
        }
        special["intset"] = XtensaCpu.INTERRUPT;
        accessors = registers.Select(register => Find(register.Name, register.Size, special, user)).ToArray();
    }

    private static Accessor Find(string name, int size, Dictionary<string, int> special, Dictionary<string, int> user)
    {
        if (4 != size)
        {
            return new Accessor(Kind.Absent, 0, size);
        }
        if ("pc" == name)
        {
            return new Accessor(Kind.Pc, 0, size);
        }
        if (name.StartsWith("ar", StringComparison.Ordinal) && int.TryParse(name[2..], out int ar) && 64 > ar)
        {
            return new Accessor(Kind.Physical, ar, size);
        }
        if ('f' == name[0] && int.TryParse(name[1..], out int f) && 16 > f)
        {
            return new Accessor(Kind.Float, f, size);
        }
        if (special.TryGetValue(name, out int sr))
        {
            return new Accessor(Kind.Special, sr, size);
        }
        return user.TryGetValue(name, out int ur) ? new Accessor(Kind.User, ur, size) : new Accessor(Kind.Absent, 0, size);
    }

    protected override CoreExecutionControl Execution => target.Execution;

    protected override int RegisterCount => accessors.Length;

    protected override byte[] ReadRegister(int core, int index)
    {
        var accessor = accessors[index];
        var cpu = target.DebugCores[core];
        return accessor.Kind switch
        {
            Kind.Pc => BitConverter.GetBytes(cpu.Pc),
            Kind.Physical => BitConverter.GetBytes(cpu.GetPhysical(accessor.Number)),
            Kind.Special => BitConverter.GetBytes(cpu.ReadSpecial(accessor.Number)),
            Kind.User => BitConverter.GetBytes(cpu.ReadUser(accessor.Number)),
            Kind.Float => BitConverter.GetBytes(cpu.GetF(accessor.Number)),
            _ => new byte[accessor.Size],
        };
    }

    protected override bool WriteRegister(int core, int index, byte[] value)
    {
        var accessor = accessors[index];
        if (accessor.Size > value.Length)
        {
            return false;
        }
        var cpu = target.DebugCores[core];
        uint word = 4 == accessor.Size ? BitConverter.ToUInt32(value, 0) : 0;
        switch (accessor.Kind)
        {
            case Kind.Pc:
                cpu.Pc = word;
                break;
            case Kind.Physical:
                cpu.SetPhysical(accessor.Number, word);
                break;
            case Kind.Special:
                cpu.WriteSpecial(accessor.Number, word);
                break;
            case Kind.User:
                cpu.WriteUser(accessor.Number, word);
                break;
            case Kind.Float:
                cpu.SetF(accessor.Number, word);
                break;
        }
        return true;
    }

    protected override uint GetPc(int core) => target.DebugCores[core].Pc;

    protected override void SetPc(int core, uint value) => target.DebugCores[core].Pc = value;

    protected override byte? DebugRead(uint address) => target.DebugRead(address);

    protected override bool DebugWrite(uint address, byte value) => target.DebugWrite(address, value);

    protected override void DebugReset() => target.DebugReset();

    /// <summary>Disables the watchdogs, as Espressif's OpenOCD does at each halt.</summary>
    protected override void OnHalted() => target.DisableWatchdogs();
}
