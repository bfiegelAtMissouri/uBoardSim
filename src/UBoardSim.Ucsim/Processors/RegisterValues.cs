// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Ucsim.Processors;

/// <summary>Where an instruction takes the program, as far as calls and returns matter.</summary>
public enum InstructionFlow
{
    Onward,

    /// <summary>It calls a subroutine and leaves a return address.</summary>
    Call,

    /// <summary>It goes to an address from a register or the stack, as a return does.</summary>
    Return,
}

/// <summary>
/// What an instruction does with the registers and the flags, each a bit of a mask that its processor numbers.
/// </summary>
/// <param name="Uses">The ones whose values it needs.</param>
/// <param name="Sets">The ones it gives a value.</param>
/// <param name="Copied">The registers whose values the ones in <paramref name="Sets"/> are copies of, for a move.</param>
/// <param name="Moved">The registers it stores or loads, lowest first at the lowest address.</param>
/// <param name="ByStack">Whether it finds the data by the stack pointer.</param>
/// <param name="Base">The register or registers that hold the data's address.</param>
public readonly record struct RegisterUse(ulong Uses, ulong Sets, ulong Copied = 0, ulong Moved = 0, bool ByStack = false, ulong Base = 0,
    InstructionFlow Flow = InstructionFlow.Onward);

/// <summary>
/// Which registers and flags a program has given a value. A chip's reset and start-up code leave anything in most of them, and the
/// simulator zeros, so a program that forgets to set one could work here by luck. This finds the first use of such a value. Moving a
/// register, and saving it on the stack and restoring it, are no use of it: a subroutine may save registers its caller never set.
/// </summary>
internal sealed class RegisterValues
{
    /// <summary>The places of the stack that hold a register without a value.</summary>
    private readonly Dictionary<int, ulong> saved = [];

    /// <summary>The registers and flags without a value.</summary>
    public ulong Missing { get; private set; }

    public void Reset(ulong missing)
    {
        Missing = missing;
        saved.Clear();
    }

    public void Define(ulong registers) => Missing &= ~registers;

    /// <summary>Restores what an interrupt's hardware saved.</summary>
    public void Restore(ulong registers, ulong missing) => Missing = (Missing & ~registers) | (missing & registers);

    /// <summary>Bytes of memory got a new value.</summary>
    public void Written(int address, int size)
    {
        for (int k = 0; 0 < saved.Count && size > k; ++k) saved.Remove(address + k);
    }

    /// <summary>
    /// Follows an instruction that ran. Returns the registers it used without a value, or 0. What it used counts as set from then on, so
    /// that each is reported once.
    /// </summary>
    public ulong Executed(in RegisterUse use, IReadOnlyList<(int Address, int Size, bool Write)> accesses)
    {
        ulong used = use.Uses & Missing;
        if ((0 == saved.Count || 0 == accesses.Count) && 0 == ((use.Uses | use.Copied | use.Moved) & Missing))
        {
            Missing &= ~use.Sets;
            return 0;
        }
        ulong copied = use.Copied & Missing, sets = 0 == copied ? 0 : use.Sets;
        int count = BitOperations.PopCount(use.Moved);
        ulong left = use.Moved;
        foreach (var (address, size, write) in 1 == count ? accesses.Take(1) : accesses.Take(count).OrderBy(access => access.Address))
        {
            ulong register = left & (0 - left);
            left &= left - 1;
            if (write)
            {
                Written(address, size);
                if (0 == (register & Missing)) continue;
                if (use.ByStack) saved[address] = register;
                else used |= register;
            }
            else if (saved.TryGetValue(address, out ulong origin))
            {
                if (use.ByStack) sets |= register;
                else used |= origin;
                if (!use.ByStack) saved.Remove(address);
            }
        }
        foreach (var (address, size, write) in accesses.Skip(count))
        {
            if (write) Written(address, size);
        }
        Missing = (Missing & ~(use.Sets | used)) | sets;
        return used;
    }
}
