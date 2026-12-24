// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 3.6 (Cortex-M33 coprocessors: GPIO, double-precision, and redundancy); pico-sdk
// src/rp2_common/hardware_gpio/include/hardware/gpio_coproc.h, hardware_rcp/include/hardware/rcp.h, and
// hardware_dcp/include/hardware/dcp_instr.inc.S (the instruction encodings).

using UBoardSim.Arm;
using UBoardSim.Rp2350.Peripherals;

namespace UBoardSim.Rp2350;

/// <summary>
/// The GPIO coprocessor (coprocessor 0): single-instruction access to the SIO GPIO output and output-enable registers
/// (CRm 0 and 1 for GPIO 0-31 and 32-47 outputs, 4 and 5 for output enables) and to the inputs (CRm 8 and 9): put,
/// XOR, set, and clear of a whole register (opc1 0-3), of one pin (opc1 4-7), and of a register chosen by index
/// (MCRR opc1 8-11).
/// </summary>
public sealed class GpioCoprocessor(Gpio gpio, QspiBank qspi) : IArmCoprocessor
{
    /// <summary>The pins the present security state reaches (datasheet section 3.6.1); null for all of them. Writes leave the
    /// others alone, and they read as zero.</summary>
    public Func<ulong>? Reachable { get; init; }

    ulong Reached => Reachable?.Invoke() ?? ulong.MaxValue;

    const ulong LowMask = 0xFFFF_FFFF, HighMask = Gpio.SioPins & ~LowMask;

    /// <summary>Called before a transfer, with whether it writes, so that the GPIOs date it as they do SIO's.</summary>
    public Action<bool>? Accessing { get; init; }

    ulong Inputs => (gpio.SynchronizedInputBits | (ulong)qspi.InputBits << 32) & Reached;

    void Update()
    {
        gpio.Update();
        qspi.Update();
    }

    ref ulong Target(int crm, out bool high)
    {
        high = 0 != (crm & 1);
        if (4 > (crm & ~1)) return ref gpio.SioOut;
        return ref gpio.SioOutputEnable;
    }

    ulong Apply(ulong current, ulong bits, ulong mask, int operation) => Combine(current, bits, mask & Reached, operation);

    static ulong Combine(ulong current, ulong bits, ulong mask, int operation) => operation switch
    {
        0 => (current & ~mask) | (bits & mask),
        1 => current ^ (bits & mask),
        2 => current | (bits & mask),
        _ => current & ~(bits & mask),
    };

    public void Write(int opc1, int crn, int crm, int opc2, uint value)
    {
        Accessing?.Invoke(true);
        ref ulong target = ref Target(crm, out bool high);
        if (4 > opc1)
        {
            ulong bits = high ? (ulong)value << 32 : value;
            target = Apply(target, bits, high ? HighMask : LowMask, opc1);
        }
        else if (8 > opc1 && 4 < opc1 && IsPin(value))
        {
            ulong bit = 1UL << (int)value;
            target = Apply(target, bit, bit, opc1 - 4);
        }
        else throw new ArmCoprocessorException($"GPIO coprocessor MCR opc1 {opc1}");
        Update();
    }

    static bool IsPin(uint number) => 64 > number && 0 != (Gpio.SioPins >> (int)number & 1);

    public uint Read(int opc1, int crn, int crm, int opc2, bool alternate)
    {
        Accessing?.Invoke(false);
        return ReadWord(crm);
    }

    uint ReadWord(int crm) => crm switch
    {
        0 => (uint)(gpio.SioOut & Reached),
        1 => (uint)((gpio.SioOut & Reached) >> 32),
        4 => (uint)(gpio.SioOutputEnable & Reached),
        5 => (uint)((gpio.SioOutputEnable & Reached) >> 32),
        8 => (uint)Inputs,
        9 => (uint)(Inputs >> 32),
        _ => throw new ArmCoprocessorException($"GPIO coprocessor MRC c{crm}"),
    };

    public void Write64(int opc1, int crm, uint low, uint high)
    {
        Accessing?.Invoke(true);
        ref ulong target = ref Target(crm, out _);
        if (4 > opc1) target = Apply(target, (ulong)high << 32 | low, Gpio.SioPins, opc1);
        else if (8 > opc1)
        {
            // Pin in the first register, value in the second: put the pin to the value, or XOR, set, or clear it if
            // the value is true.
            if (!IsPin(low)) return;
            ulong bit = 1UL << (int)low;
            if (4 == opc1) target = Apply(target, 0 != high ? bit : 0, bit, 0);
            else if (0 != high) target = Apply(target, bit, bit, opc1 - 4);
        }
        else if (12 > opc1)
        {
            // Value in the first register, register index (0 low, 1 high) in the second.
            ulong bits = 0 == high ? low : (ulong)low << 32;
            ulong mask = 0 == high ? LowMask : HighMask;
            target = Apply(target, bits, mask, opc1 - 8);
        }
        else throw new ArmCoprocessorException($"GPIO coprocessor MCRR opc1 {opc1}");
        Update();
    }

    public (uint Low, uint High) Read64(int opc1, int crm, bool alternate)
    {
        Accessing?.Invoke(false);
        return ReadPair(crm);
    }

    (uint Low, uint High) ReadPair(int crm) => crm switch
    {
        0 => ((uint)(gpio.SioOut & Reached), (uint)((gpio.SioOut & Reached) >> 32)),
        4 => ((uint)(gpio.SioOutputEnable & Reached), (uint)((gpio.SioOutputEnable & Reached) >> 32)),
        8 => ((uint)Inputs, (uint)(Inputs >> 32)),
        _ => throw new ArmCoprocessorException($"GPIO coprocessor MRRC c{crm}"),
    };

    public void Operate(int opc1, int crd, int crn, int crm, int opc2) =>
        throw new ArmCoprocessorException("GPIO coprocessor CDP");
}

/// <summary>
/// The redundancy coprocessor (coprocessor 7), which the boot ROM uses to check its own control flow: the per-core
/// 64-bit salts (MCRR opc1 8), the canary values derived from the salt and a tag (MRC/MCR opc1 0), the boolean checks
/// (true 0xA500A500, false 0x00C300C3), the integer checks, the step counter (MCR opc1 4 sets, 5 checks and
/// increments), and the salt status (MRC opc1 1, whose top four bits an MRC to APSR_nzcv makes the flags: 1010
/// once salted). A failed check is a fault (<see cref="Failures"/> records it) where the hardware would stop the
/// core. The canary values are a hash of the salt and tag of this model's own, as the datasheet does not specify the
/// function; software only compares a canary with the value read for the same tag. Random delays are not modeled.
/// </summary>
public sealed class RedundancyCoprocessor(int core) : IArmCoprocessor
{
    public const uint True = 0xA500_A500, False = 0x00C3_00C3;
    readonly ulong[] salt = new ulong[2];
    readonly bool[] salted = new bool[2];
    uint count;

    /// <summary>The checks that failed, for diagnosis.</summary>
    public List<string> Failures { get; } = [];

    /// <summary>Shares the salts with the other core's coprocessor, as the hardware's are one unit with a salt
    /// register per core.</summary>
    public RedundancyCoprocessor? Peer { get; set; }

    public void Reset()
    {
        Array.Clear(salt);
        Array.Clear(salted);
        count = 0;
        Failures.Clear();
    }

    void Fail(string check)
    {
        Failures.Add(check);
        throw new ArmCoprocessorException("RCP check failed: " + check);
    }

    static bool Valid(uint value) => True == value || False == value;

    bool Salted => salted[core];

    void RequireSalt()
    {
        if (!Salted) Fail("salt not initialized");
    }

    uint Canary(int crn, int crm)
    {
        ulong value = salt[core] ^ (uint)(crn << 4 | crm) * 0x9E37_79B9_7F4A_7C15UL;
        value ^= value >> 29;
        value *= 0xBF58_476D_1CE4_E5B9UL;
        return (uint)(value ^ (value >> 32));
    }

    public void Write(int opc1, int crn, int crm, int opc2, uint value)
    {
        RequireSalt();
        uint tag = (uint)(crn << 4 | crm);
        switch (opc1)
        {
            case 0:
                if (Canary(crn, crm) != value) Fail($"canary {tag:X2}");
                break;
            case 1:
                if (!Valid(value)) Fail($"bvalid {value:X8}");
                break;
            case 2:
                if (True != value) Fail($"btrue {value:X8}");
                break;
            case 3:
                if (False != value) Fail($"bfalse {value:X8}");
                break;
            case 4: count = tag; break;
            case 5:
                if (count != tag) Fail($"count {count:X2}, expected {tag:X2}");
                ++count;
                break;
            default: Fail($"MCR opc1 {opc1}"); break;
        }
    }

    public uint Read(int opc1, int crn, int crm, int opc2, bool alternate)
    {
        switch (opc1)
        {
            case 0:
                RequireSalt();
                return Canary(crn, crm);
            case 1: return Salted ? True : False;
            case 2:
                RequireSalt();
                return (uint)(salt[core] >> 40) & 0xFF;
            default:
                Fail($"MRC opc1 {opc1}");
                return 0;
        }
    }

    public void Write64(int opc1, int crm, uint low, uint high)
    {
        if (8 == opc1)
        {
            int target = crm & 1;
            salt[target] = (ulong)high << 32 | low;
            salted[target] = true;
            if (null != Peer)
            {
                Peer.salt[target] = salt[target];
                Peer.salted[target] = true;
            }
            return;
        }
        RequireSalt();
        switch (opc1)
        {
            case 0:
                if (!Valid(low) || !Valid(high)) Fail($"b2valid {low:X8} {high:X8}");
                break;
            case 1:
                if (True != low || True != high) Fail($"b2and {low:X8} {high:X8}");
                break;
            case 2:
                if (!Valid(low) || !Valid(high) || (True != low && True != high)) Fail($"b2or {low:X8} {high:X8}");
                break;
            case 3:
                if (!Valid(low ^ high)) Fail($"bxorvalid {low:X8} {high:X8}");
                break;
            case 4:
                if (True != (low ^ high)) Fail($"bxortrue {low:X8} {high:X8}");
                break;
            case 5:
                if (False != (low ^ high)) Fail($"bxorfalse {low:X8} {high:X8}");
                break;
            case 6:
                if (0x9600_9600 != (low ^ high)) Fail($"ivalid {low:X8} {high:X8}");
                break;
            case 7:
                if (low != high) Fail($"iequal {low:X8} {high:X8}");
                break;
            default: Fail($"MCRR opc1 {opc1}"); break;
        }
    }

    public (uint Low, uint High) Read64(int opc1, int crm, bool alternate)
    {
        Fail($"MRRC opc1 {opc1}");
        return (0, 0);
    }

    /// <summary>CDP: the panic instruction, which stops the core.</summary>
    public void Operate(int opc1, int crd, int crn, int crm, int opc2) => Fail("panic");
}
