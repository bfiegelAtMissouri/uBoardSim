// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using UBoardSim.Hc11;

namespace UBoardSim.Mc68hc11;

/// <summary>
/// Says in plain words what most likely led to a run-time error and what to look at, from the program and the simulator's state
/// when it stopped. It names lines and variables and says only what the state shows; "" when it shows nothing more than the error.
/// </summary>
public static class ErrorExplainer
{
    public static string Explain(Simulator sim)
    {
        if (sim.LastError is not { } error || sim.Program is not { } program) return "";
        if (error.StartsWith("Illegal opcode", StringComparison.Ordinal)) return IllegalOpcode(sim, program);
        var line = LineAt(program, sim.LastErrorAddress);
        string where = null == line ? "" : $"Line {line.LineNumber}: ";
        if (error.Contains("stack undefined", StringComparison.Ordinal))
            return where + NoStack(sim, program);
        if (error.Contains("Stack underflow", StringComparison.Ordinal)) return where + Underflow(line);
        if (error.Contains("no value yet", StringComparison.Ordinal)) return where + NoValue(error);
        if (error.Contains("This is data", StringComparison.Ordinal))
            return where + "the program ran into its data. Is a STOP, RTS, or branch missing before it?";
        if (error.Contains("uninitialized memory", StringComparison.Ordinal) && null != line) return where + Unwritten(sim, program, line, AddressIn(error));
        if (error.Contains("no memory mapped", StringComparison.Ordinal) && null != line) return where + Unmapped(sim, program, line, AddressIn(error));
        return "";
    }

    /// <summary>Says after STOP that the stack still holds bytes, which a program that calls and pushes evenly never leaves.</summary>
    public static string StackNote(Simulator sim)
    {
        int left = sim.StackBase - sim.Cpu.SP;
        if (!sim.AtStop || !sim.StackDefined || sim.StackTyped || 0 >= left) return "";
        return $"{left} byte{(1 == left ? " is" : "s are")} left on the stack: something was pushed or called and not pulled or returned from.";
    }

    private static Hc11ListingLine? LineAt(Hc11AssemblyResult program, int? address) =>
        address is int a && program.LineOfAddress.TryGetValue(a, out int number) ? program.Lines.FirstOrDefault(l => number == l.LineNumber && l.IsInstruction) : null;

    /// <summary>The address at the end of "... memory at b012" or in "access memory at b000, but ...".</summary>
    private static int AddressIn(string error)
    {
        int at = error.IndexOf("memory at ", StringComparison.Ordinal) + "memory at ".Length;
        int end = at;
        while (error.Length > end && char.IsAsciiHexDigit(error[end])) ++end;
        return int.Parse(error[at..end], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static string IllegalOpcode(Simulator sim, Hc11AssemblyResult program)
    {
        if (null == program.StartAddress) return "The program has no instructions yet. Write them after ORG $C000, each starting with a tab.";
        var last = LineAt(program, sim.LastInstructionAddress);
        int at = sim.LastErrorAddress ?? 0;
        if (LineAt(program, at) is { } missing && sim.UnmappedProgramBytes.Contains(at))
        {
            string move = ProcessorMode.Briefcase == sim.Mode ? " Put it at $C000 or above, or choose Rug Warrior Expanded in Settings." : " Move it with ORG.";
            return $"Line {missing.LineNumber} belongs at ${at:X4}, where this processor mode has no memory, so it was not loaded.{move}";
        }
        if (null == last)
        {
            return ProcessorMode.RugWarriorBootstrap == sim.Mode && 0 == sim.InstructionCount
                ? "In Rug Warrior Bootstrap mode a program starts at $0000, and this one has no instruction there. The labs' programs need Rug Warrior Expanded (Settings)."
                : "";
        }
        string text = $"{last.Mnemonic} {last.OperandText}".Trim();
        if (at == ((last.Address ?? 0) + last.Bytes.Count & 0xFFFF))
            return $"The program ran past line {last.LineNumber} ({text}), and no instruction comes after it. End the program with STOP, and a subroutine with RTS.";
        return last.Instruction?.Mnemonic switch
        {
            "RTS" => $"The RTS on line {last.LineNumber} went to ${at:X4}, which is no return address. Pull everything the subroutine pushed before its RTS, and pull no more than that.",
            "RTI" => $"The RTI on line {last.LineNumber} went to ${at:X4}, which is no return address. Pull everything the interrupt routine pushed before its RTI.",
            _ => $"Line {last.LineNumber} ({text}) went to ${at:X4}, where the program has no instruction.",
        };
    }

    private static string NoStack(Simulator sim, Hc11AssemblyResult program)
    {
        var load = program.Lines.FirstOrDefault(l => "LDS" == l.Instruction?.Mnemonic);
        if (null == load) return "the program must say where its stack is before it uses it. Start it with LDS #$01FF.";
        return 0 == sim.InstructionCount
            ? $"the program starts here, at the first instruction in the file, and the LDS on line {load.LineNumber} has not run. Put the main program above its subroutines."
            : $"the LDS on line {load.LineNumber} has not run yet. It must come before the first push, pull, or call.";
    }

    private static string Underflow(Hc11ListingLine? line) => line?.Instruction?.Mnemonic switch
    {
        "RTS" => "RTS found no return address on the stack. Without a STOP before the subroutine, the program runs into it with no JSR; a subroutine that pulls too much loses the address as well.",
        "RTI" => "RTI found too little on the stack. Only an interrupt may enter an interrupt routine: put a STOP or a loop before it.",
        _ => "the program takes more bytes off the stack than it put there. Count the pushes and the pulls: X and Y are 2 bytes each.",
    };

    private static string NoValue(string error)
    {
        if (error.Contains("the carry flag", StringComparison.Ordinal)) return "nothing has set the carry yet. Start with CLC if the first step should have no carry.";
        if (error.Contains(" flag", StringComparison.Ordinal)) return "no instruction has set the flags yet. Compare or test a value first (CMPA, TST, ...).";
        string register = error.Contains("register D", StringComparison.Ordinal) ? "D" : error[error.IndexOf("register ", StringComparison.Ordinal) + "register ".Length].ToString();
        string load = register switch { "X" or "Y" => $"LD{register} #TABLE", "D" => "LDD #0", _ => $"CLR{register}" };
        return $"a real 68HC11 starts with anything in {register}, not 0. Load it first, for example with {load}.";
    }

    /// <summary>The operand as a number an instruction may have been meant to load: a plain number, or an EQU's name.</summary>
    private static string? Constant(Hc11AssemblyResult program, Hc11ListingLine line)
    {
        if (line.Instruction is not { Mode: Hc11AddressingMode.Direct or Hc11AddressingMode.Extended, Bit: Hc11BitOperand.None } instruction) return null;
        if (!Hc11OpcodeTable.All.Any(o => o.Mnemonic == instruction.Mnemonic && Hc11AddressingMode.Immediate == o.Mode)) return null;
        string operand = line.OperandText;
        if (0 == operand.Length) return null;
        if (char.IsAsciiDigit(operand[0]) || operand[0] is '$' or '%' or '\'') return operand;
        return program.Lines.Any(l => operand == l.Label && "EQU" == l.Mnemonic?.ToUpperInvariant()) ? operand : null;
    }

    private static (string Name, Hc11ListingLine Line)? Variable(Hc11AssemblyResult program, int address)
    {
        string? label = null;
        foreach (var line in program.Lines)
        {
            if (null != line.Label) label = line.Label;
            if (line.Mnemonic?.ToUpperInvariant() is not ("RMB" or "FCB" or "FDB" or "FCC" or "BSZ" or "ZMB" or "FILL") || line.Address is not int start) continue;
            int size = 0 < line.Bytes.Count ? line.Bytes.Count : program.Variables.Where(v => line.Label == v.Name || start <= v.Address && "RMB" == v.Directive).Select(v => v.Address + v.Size - start).DefaultIfEmpty(1).First();
            if (start <= address && start + size > address && null != (line.Label ?? label)) return ((line.Label ?? label)!, line);
        }
        return null;
    }

    private static string Unwritten(Simulator sim, Hc11AssemblyResult program, Hc11ListingLine line, int address)
    {
        string mnemonic = line.Instruction!.Mnemonic;
        if (Constant(program, line) is { } constant)
            return $"{mnemonic} {constant} reads the memory at address ${address:X4}. To use the number itself, write {mnemonic} #{constant}.";
        if (Variable(program, address) is { } variable)
        {
            string name = variable.Name;
            bool twoBytes = "FCB" != variable.Line.Mnemonic?.ToUpperInvariant() && (variable.Line.Address ?? address) + 1 == address && mnemonic is "LDD" or "ADDD" or "SUBD" or "LDX" or "LDY" or "CPX" or "CPY" or "CPD";
            return twoBytes ? $"{name} has 2 bytes, and the second, at ${address:X4}, has no value yet. Store both, for example with STD {name}."
                : $"{name} (line {variable.Line.LineNumber}) has no value yet; RMB only reserves room. Store one before reading it, for example with CLR {name}.";
        }
        string? before = program.Variables.Any(v => address == v.Address + v.Size) ? program.Variables.First(v => address == v.Address + v.Size).Name : null;
        if (null != before)
            return Hc11AddressingMode.IndexedX == line.Instruction.Mode || Hc11AddressingMode.IndexedY == line.Instruction.Mode
                ? $"${address:X4} is just past the end of {before}. Does the loop stop at the last element?"
                : $"{mnemonic} reads 2 bytes, and {before} ends before the second, at ${address:X4}.";
        return Pointer(sim, line, $"nothing was ever stored at ${address:X4}.");
    }

    private static string Unmapped(Simulator sim, Hc11AssemblyResult program, Hc11ListingLine line, int address)
    {
        if (Constant(program, line) is { } constant)
            return $"{line.Instruction!.Mnemonic} {constant} uses the memory at address ${address:X4}. To use the number itself, write {line.Instruction.Mnemonic} #{constant}.";
        if (ProcessorMode.Briefcase == sim.Mode && 0x8000 <= address)
            return $"Briefcase mode has no memory at ${address:X4}. Put the data at $C000 or above, or choose Rug Warrior Expanded in Settings if the program uses no ports.";
        return Pointer(sim, line, $"there is no memory at ${address:X4} in this processor mode.");
    }

    private static string Pointer(Simulator sim, Hc11ListingLine line, string fact)
    {
        string? register = line.Instruction!.Mode switch { Hc11AddressingMode.IndexedX => "X", Hc11AddressingMode.IndexedY => "Y", _ => null };
        if (null == register) return fact;
        int value = "X" == register ? sim.Last?.Before.X ?? sim.Cpu.X : sim.Last?.Before.Y ?? sim.Cpu.Y;
        return fact + $" {register} holds ${value:X4}: does it hold the address you meant? LD{register} #TABLE loads a table's address; LD{register} TABLE loads what is in the table.";
    }
}
