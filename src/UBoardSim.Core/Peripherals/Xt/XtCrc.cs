// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "CRCSCAN - Cyclic Redundancy Check Memory Scan".

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The check of the flash (CRCSCAN): a CRC-16-CCITT over a section and the checksum at its end, which halts the CPU
/// while it runs. A fuse can ask for it before the program starts.</summary>
public sealed class XtCrc : XtPeripheral
{
    private const byte ResetScan = 0x80, NonMaskable = 0x02, Enable = 0x01, Ok = 0x02;
    private const int StartCycles = 3, CyclesPerWord = 3;
    private const int WholeFlash = 0, BootAndApplication = 1, Boot = 2;
    private const int NoStartScan = 3;

    /// <summary>The CTRLB source for each value of the CRCSRC fuse.</summary>
    private static readonly int[] FuseSources = [WholeFlash, Boot, BootAndApplication];

    private readonly AvrRegister control, source, status;

    /// <param name="vector">The vector of the non-maskable interrupt.</param>
    public XtCrc(XtSystem system, int address, int vector)
        : base(system, address)
    {
        control = Register(0x00, ResetScan | NonMaskable | Enable);
        source = Register(0x01, 0x33);
        status = Register(0x02, 0, Ok);
        control.OnWrite(value =>
        {
            if (Failed)
            {
                return;
            }
            if (0 != (value & ResetScan))
            {
                control.Value &= NonMaskable;
                source.Value = 0;
                status.Value = Ok;
                return;
            }
            control.Value |= value;
            if (0 != (value & Enable))
            {
                int words = SectionBytes(source.Value & 3) / 2;
                Cpu.StalledUntil = Math.Max(Cpu.StalledUntil, Cpu.Cycles + StartCycles + (long)words * CyclesPerWord);
                status.Value = Passes(source.Value & 3) ? Ok : (byte)0;
            }
        });
        source.OnWrite(value => { if (!Failed) { source.Value = value; } });
        system.Interrupts.SetNonMaskable(vector);
        system.Interrupts.Add(vector, () => Failed, control, status);
    }

    /// <summary>The fuses, which give the sections' ends and the scan at the start.</summary>
    public XtFuses Fuses { get; set; } = new();

    /// <summary>Whether the scan at the start has failed, and the program does not run.</summary>
    public bool HoldsStart { get; private set; }

    public override void Reset()
    {
        int fuse = Fuses.Syscfg0 >> 6;
        HoldsStart = false;
        if (NoStartScan == fuse)
        {
            return;
        }
        control.Value = Enable;
        source.Value = (byte)FuseSources[fuse];
        HoldsStart = !Passes(source.Value);
        status.Value = HoldsStart ? (byte)0 : Ok;
    }

    private bool Failed => control.Has(NonMaskable) && !status.Has(Ok);

    private int SectionBytes(int section)
    {
        int end = 256 * (Boot == section ? Fuses.Bootend : BootAndApplication == section ? Fuses.Append : 0);
        return 0 == end ? Cpu.ProgramBytesLength : Math.Min(end, Cpu.ProgramBytesLength);
    }

    private bool Passes(int section)
    {
        int crc = 0xFFFF;
        for (int address = 0; SectionBytes(section) > address; ++address)
        {
            crc ^= Cpu.ReadProgramByte(address) << 8;
            for (int bit = 0; 8 > bit; ++bit)
            {
                crc = 0 != (crc & 0x8000) ? crc << 1 ^ 0x1021 : crc << 1;
            }
            crc &= 0xFFFF;
        }
        return 0 == crc;
    }
}
