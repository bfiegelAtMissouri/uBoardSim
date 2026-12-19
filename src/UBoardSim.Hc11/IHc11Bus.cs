// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

/// <summary>
/// The 68HC11's view of memory: 8-bit reads and writes on a 16-bit address bus. A 16-bit operand is two 8-bit
/// accesses, high byte first. The chip implements this; it refuses an access by throwing
/// <see cref="Hc11BusException"/>.
/// </summary>
public interface IHc11Bus
{
    /// <summary>A data read by an instruction, a pull from the stack, or a vector fetch.</summary>
    byte Read8(ushort address);

    /// <summary>A data write by an instruction, or a push onto the stack.</summary>
    void Write8(ushort address, byte value);

    /// <summary>An instruction-stream read: an opcode, prebyte, or operand byte.</summary>
    byte Fetch8(ushort address) => Read8(address);
}

/// <summary>
/// What the CPU reports besides its memory accesses, for a simulator's run-time checks (Wookie's stack checks and its
/// illegal opcode trap): which instructions use the stack, the source of each byte pushed, each pull before it reads,
/// and each change of SP that is not a push or pull. An implementation may throw <see cref="Hc11BusException"/> to
/// stop before the instruction.
/// </summary>
public interface IHc11ExecutionObserver
{
    /// <summary>Called before an instruction (or interrupt entry) that uses the stack executes.</summary>
    void StackInstruction(ushort instructionAddress);

    /// <summary>Called before a push writes <paramref name="address"/>, so the bus write that follows is known to be a
    /// push; <paramref name="tag"/> names the byte's source, such as "A", "XH", or "RetL".</summary>
    void Pushing(ushort address, string tag);

    /// <summary>Called before a pull reads <paramref name="address"/> (SP after its increment).</summary>
    void Pulling(ushort address);

    /// <summary>
    /// Called when SP is loaded by LDS (<paramref name="setsBase"/> true) or by TXS or TYS (false). TXS and TYS define
    /// the stack only if it was undefined; LDS always sets the stack base.
    /// </summary>
    void StackPointerLoaded(ushort sp, bool setsBase);

    /// <summary>Called when INS or DES moves SP without a pull or push.</summary>
    void StackPointerAdjusted(ushort oldSp, ushort newSp);

    /// <summary>True when both bytes of the illegal opcode trap's vector hold a value the program wrote; false stops the
    /// simulation with the illegal opcode error instead of trapping to an arbitrary address.</summary>
    bool TrapVectorSet(ushort vector) => true;
}

/// <summary>A refused access or a run-time error that stops the simulation, worded as Wookie words it.</summary>
public sealed class Hc11BusException(string message, ushort address, bool illegalOpcode = false) : Exception(message)
{
    public ushort Address { get; } = address;

    /// <summary>True for "Illegal opcode fetched": the CPU takes the illegal opcode trap when its vector is set.</summary>
    public bool IllegalOpcode { get; } = illegalOpcode;
}
