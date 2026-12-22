// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// A chip's data space, which its core reaches as <see cref="IAvrBus"/>: the I/O registers, each an
/// <see cref="AvrRegister"/> that a peripheral can have; internal SRAM; and external memory where an interface maps it.
/// </summary>
public sealed class AvrDataSpace : IAvrBus
{
    private readonly AvrRegister[] registers;
    private readonly byte[] sram;

    /// <param name="sramBytes">The size of internal SRAM (avr8js uses 8192 when none is given).</param>
    /// <param name="registerSpace">The data addresses below SRAM: 0x100 for the ATmega328P, 0x200 for the ATmega2560.
    /// </param>
    public AvrDataSpace(int sramBytes = 8192, int registerSpace = 0x100)
    {
        registers = Enumerable.Range(0, registerSpace).Select(address => new AvrRegister(address)).ToArray();
        sram = new byte[sramBytes];
    }

    /// <summary>The first data address of internal SRAM.</summary>
    public int SramStart => registers.Length;

    public int Size => registers.Length + sram.Length;

    /// <summary>The register at a data address.</summary>
    public AvrRegister this[int address] => registers[address];

    /// <summary>The register at a data address, or null for 0, which a chip's configuration gives for a register the chip
    /// does not have.</summary>
    public AvrRegister? Find(int address) => 0 == address ? null : registers[address];

    /// <summary>The chip's I/O ports, in the order they were made.</summary>
    public List<AvrIoPort> Ports { get; } = [];

    /// <summary>The I/O ports by the data address of their PORT register.</summary>
    public Dictionary<int, AvrIoPort> PortsByAddress { get; } = [];

    /// <summary>True while MCUCR.PUD disables the pull-ups of every port.</summary>
    public bool PullUpsDisabled { get; set; }

    /// <summary>The data space above internal SRAM when an external memory interface maps it, or null.</summary>
    public IExternalDataSpace? External { get; set; }

    /// <summary>
    /// The period at which the data space repeats past its end, or 0 where accesses past the end read 0 and write nothing.
    /// With a period, an address past the end is taken modulo the period, and one past the end of SRAM within the period
    /// repeats SRAM from <see cref="SramStart"/> (the ATtiny2313A: 0x100 repeats 0x00, and 0xE0 repeats 0x60).
    /// </summary>
    public int Repeat { get; set; }

    /// <summary>One bit for each <see cref="ClockDomain"/> whose registers PRR makes inaccessible. Sleep stops clocks without
    /// this: the CPU does not run then, and a debugger can still read the registers.</summary>
    public int BlockedDomains { get; set; }

    /// <summary>Marks registers as the peripheral's that <paramref name="domain"/> clocks. Address 0 is skipped.</summary>
    public void SetDomain(ClockDomain domain, params int[] addresses)
    {
        foreach (int address in addresses)
        {
            if (0 < address && registers.Length > address)
            {
                registers[address].Domain = domain;
            }
        }
    }

    public int Decode(int address)
    {
        if (0 == Repeat || Size > address)
        {
            return address;
        }
        int inPeriod = address % Repeat;
        return SramStart > inPeriod ? inPeriod : SramStart + (inPeriod - SramStart) % sram.Length;
    }

    /// <summary>Whether PRR has shut down the peripheral of a register.</summary>
    private bool Blocked(AvrRegister register) =>
        0 != BlockedDomains && ClockDomain.System != register.Domain && 0 != (BlockedDomains & (1 << (int)register.Domain));

    private bool IsExternal(int address) => Size <= address && 0xFFFF >= address && true == External?.Enabled;

    public byte Read8(int address, ref long cycles)
    {
        if ((uint)address < (uint)registers.Length)
        {
            var register = registers[address];
            return Blocked(register) ? (byte)0 : register.Read();
        }
        if (!IsExternal(address))
        {
            return Peek(address);
        }
        cycles += External!.ByteAccessCycles(address);
        return External.Read(address);
    }

    public void Write8(int address, byte value, byte mask, ref long cycles)
    {
        if ((uint)address < (uint)registers.Length)
        {
            var register = registers[address];
            if (!Blocked(register))
            {
                register.Write(value, mask);
            }
            return;
        }
        if (!IsExternal(address))
        {
            Poke(address, value);
            return;
        }
        cycles += External!.ByteAccessCycles(address);
        External.Write(address, value);
    }

    public byte ReadStack8(int address, bool oneByte, ref long cycles)
    {
        if (!IsExternal(address))
        {
            return Peek(address);
        }
        if (oneByte)
        {
            cycles += External!.ByteAccessCycles(address);
        }
        return External!.Read(address);
    }

    public void WriteStack8(int address, byte value, bool oneByte, ref long cycles)
    {
        if (!IsExternal(address))
        {
            Poke(address, value);
            return;
        }
        if (oneByte)
        {
            cycles += External!.ByteAccessCycles(address);
        }
        External!.Write(address, value);
    }

    public int ReturnAddressCycles(int address) => IsExternal(address) ? External!.ReturnAddressCycles(address) : 0;

    public void Watch(int address, Action changed) => registers[address].Changed += changed;

    public byte Peek(int address)
    {
        int offset = address - registers.Length;
        return (uint)offset < (uint)sram.Length ? sram[offset] : (uint)address < (uint)registers.Length ? registers[address].Value : (byte)0;
    }

    public void Poke(int address, byte value)
    {
        int offset = address - registers.Length;
        if ((uint)offset < (uint)sram.Length)
        {
            sram[offset] = value;
        }
        else if ((uint)address < (uint)registers.Length)
        {
            registers[address].Value = value;
        }
    }
}
