// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.RiscV;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Network;

/// <summary>How a kind of core calls functions, for <see cref="FirmwareHooks"/>: where the arguments of a function just
/// entered are, and how to call another from there, return, or go on.</summary>
public abstract class HookedCore
{
    /// <summary>Calls <paramref name="reached"/> when the core is at the beginning of <paramref name="function"/>, with its
    /// arguments in place, and again when a function that <see cref="Call"/> called from there returns. True means it has
    /// taken the core somewhere else.</summary>
    public abstract void SetHook(uint function, Func<bool> reached);

    public abstract uint StackPointer { get; }

    /// <summary>The arguments the function was entered with, as many as the core passes in registers.</summary>
    public abstract uint[] Arguments();

    /// <summary>The address the function returns to, where the core loses it by calling another; else 0.</summary>
    public abstract uint ReturnAddress { get; }

    /// <summary>The result of the function that <see cref="Call"/> called.</summary>
    public abstract uint Result { get; }

    /// <summary>Whether the core can call now. If not, it has something to do first, after which it reaches the hook
    /// again.</summary>
    public abstract bool ReadyToCall();

    /// <summary>Calls <paramref name="target"/>, which returns to the hook in <paramref name="function"/>.</summary>
    public abstract void Call(uint target, uint function, uint[] arguments);

    /// <summary>Returns from the hooked function; false if the core has no way to.</summary>
    /// <param name="returnInstruction">Finds a RETW.N in the program; 0 for none.</param>
    public abstract bool Return(uint value, uint returnAddress, Func<uint> returnInstruction);

    /// <summary>Puts the arguments and the return address back, before the hooked function itself runs.</summary>
    public abstract void Continue(uint[] arguments, uint returnAddress);
}

/// <summary>An Xtensa core with the windowed ABI, as ESP-IDF builds for it. The hook is after the function's ENTRY, where the
/// arguments are in a2 to a7. A call is CALL8 from there, and a return goes through a RETW.N of the program's.</summary>
public sealed class XtensaHookedCore(XtensaCpu cpu, Func<uint, byte> read, Action<uint, byte> write) : HookedCore
{
    private const int EntrySize = 3, ArgumentRegister = 2, RegisterArguments = 6;

    public override void SetHook(uint function, Func<bool> reached) =>
        // ENTRY is opcode 0x36 in its first byte; anything else means the symbol does not match the code.
        cpu.SetHook(function + EntrySize, _ => 0x36 == (read(function) & 0x3F) && reached());

    public override uint StackPointer => cpu.GetA(1);

    public override uint[] Arguments()
    {
        var arguments = new uint[RegisterArguments];
        for (int i = 0; RegisterArguments > i; ++i) arguments[i] = cpu.GetA(ArgumentRegister + i);
        return arguments;
    }

    public override uint ReturnAddress => 0;

    public override uint Result => cpu.GetA(10);

    // A call writes a8 to a15, which may hold another function's registers: the core's own handlers save those first.
    public override bool ReadyToCall() => !cpu.SpillForCall();

    public override void Call(uint target, uint function, uint[] arguments)
    {
        // Arguments after the sixth are on the stack, at the caller's stack pointer.
        for (int i = RegisterArguments; arguments.Length > i; ++i)
            for (int part = 0; 4 > part; ++part)
                write(StackPointer + (uint)(4 * (i - RegisterArguments) + part), (byte)(arguments[i] >> (8 * part)));
        cpu.CallFunction(target, function + EntrySize, arguments.Length > RegisterArguments ? arguments[..RegisterArguments] : arguments);
    }

    public override bool Return(uint value, uint returnAddress, Func<uint> returnInstruction)
    {
        uint at = returnInstruction();
        if (0 == at) return false;
        cpu.SetA(2, value);
        cpu.Pc = at;
        return true;
    }

    public override void Continue(uint[] arguments, uint returnAddress)
    {
        for (int i = 0; RegisterArguments > i; ++i) cpu.SetA(ArgumentRegister + i, arguments[i]);
    }
}

/// <summary>A RISC-V core with the standard calling convention. The hook is at the function's first instruction, where the
/// arguments are in a0 to a7 and the return address in ra; a call from there returns to that instruction.</summary>
public sealed class RiscVHookedCore(RiscVCpu cpu) : HookedCore
{
    private const int ReturnAddressRegister = 1, StackPointerRegister = 2, ArgumentRegister = 10, RegisterArguments = 8;

    public override void SetHook(uint function, Func<bool> reached) => cpu.SetHook(function, _ => reached());

    public override uint StackPointer => cpu.GetX(StackPointerRegister);

    public override uint[] Arguments()
    {
        var arguments = new uint[RegisterArguments];
        for (int i = 0; RegisterArguments > i; ++i) arguments[i] = cpu.GetX(ArgumentRegister + i);
        return arguments;
    }

    public override uint ReturnAddress => cpu.GetX(ReturnAddressRegister);

    public override uint Result => cpu.GetX(ArgumentRegister);

    public override bool ReadyToCall() => true;

    public override void Call(uint target, uint function, uint[] arguments)
    {
        if (RegisterArguments < arguments.Length) throw new ArgumentException("At most 8 arguments go in registers.", nameof(arguments));
        for (int i = 0; arguments.Length > i; ++i) cpu.SetX(ArgumentRegister + i, arguments[i]);
        cpu.SetX(ReturnAddressRegister, function);
        cpu.Pc = target;
    }

    public override bool Return(uint value, uint returnAddress, Func<uint> returnInstruction)
    {
        cpu.SetX(ArgumentRegister, value);
        cpu.SetX(ReturnAddressRegister, returnAddress);
        cpu.Pc = returnAddress;
        return true;
    }

    public override void Continue(uint[] arguments, uint returnAddress)
    {
        for (int i = 0; RegisterArguments > i; ++i) cpu.SetX(ArgumentRegister + i, arguments[i]);
        cpu.SetX(ReturnAddressRegister, returnAddress);
    }
}
