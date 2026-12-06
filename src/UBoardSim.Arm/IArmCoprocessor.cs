// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Arm;

/// <summary>
/// A coprocessor a chip attaches to a Cortex-M33 core (the RP2350's GPIO, double-precision, and redundancy
/// coprocessors). The core passes it the generic coprocessor instructions; a coprocessor that refuses one throws
/// <see cref="ArmCoprocessorException"/>, which the core turns into a UsageFault.
/// </summary>
public interface IArmCoprocessor
{
    /// <summary>MCR: a write of <paramref name="value"/> to the coprocessor.</summary>
    void Write(int opc1, int crn, int crm, int opc2, uint value);

    /// <summary>MRC (or MRC2 when <paramref name="alternate"/> is set): a read from the coprocessor.</summary>
    uint Read(int opc1, int crn, int crm, int opc2, bool alternate);

    /// <summary>MCRR: a write of two registers.</summary>
    void Write64(int opc1, int crm, uint low, uint high);

    /// <summary>MRRC (or MRRC2 when <paramref name="alternate"/> is set): a read of two registers.</summary>
    (uint Low, uint High) Read64(int opc1, int crm, bool alternate);

    /// <summary>CDP: an operation inside the coprocessor.</summary>
    void Operate(int opc1, int crd, int crn, int crm, int opc2);
}

/// <summary>Thrown by a coprocessor for an instruction it refuses.</summary>
public sealed class ArmCoprocessorException(string message) : Exception(message);
