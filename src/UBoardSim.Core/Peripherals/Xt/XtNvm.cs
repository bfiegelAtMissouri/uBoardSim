// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "NVMCTRL - Nonvolatile Memory Controller" and
// "Programming Time".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The nonvolatile memory controller (NVMCTRL) of the megaAVR 0-series and the tinyAVR 0-, 1-, and 2-series. A store to the
/// flash, the EEPROM, or the user row puts a byte in the page buffer, and a command then erases or writes the page of the last
/// one. A flash command halts the CPU; an EEPROM command does not, and only the bytes loaded in the buffer change.
/// </summary>
public sealed class XtNvm : XtPeripheral, IXtNonvolatileMemory
{
    private const byte WritePage = 1, ErasePage = 2, EraseWritePage = 3, ClearBuffer = 4, EraseChip = 5, EraseEeprom = 6;
    private const byte FlashBusy = 0x01, EepromBusy = 0x02, WriteError = 0x04;
    private const byte BootLock = 0x02, ApplicationWriteProtect = 0x01;
    private const byte EepromReady = 0x01;

    /// <summary>The bytes of a block, in which the fuses count the flash's sections.</summary>
    private const int SectionBlockBytes = 256;

    private const int ClearBufferCycles = 7;
    private const double PageNanos = 2e6, EraseWriteNanos = 4e6, EraseEepromNanos = 4e6;

    private enum Memory { Flash, Eeprom, UserRow }

    /// <summary>The flash's sections, by what the code in each may write.</summary>
    private enum Section { Boot, ApplicationCode, ApplicationData }

    private readonly XtMemoryMap map;
    private readonly byte[] signatureRow;
    private readonly IEepromBackend eeprom, userRow;
    private readonly AvrRegister protection, status, flags;
    private readonly XtWordRegister lastAddress;
    private readonly XtAlarm eepromDone;

    /// <summary>The page buffer, and which of its bytes were loaded.</summary>
    private readonly byte[] buffer;
    private readonly bool[] loaded;
    private Memory bufferMemory;
    private int bufferOffset;
    private XtFuses fuses = new();

    /// <param name="vector">The number of the EEPROM ready interrupt's vector.</param>
    /// <param name="signatureRow">The signature row, from its first byte.</param>
    public XtNvm(XtSystem system, int address, int vector, byte[] signatureRow, IEepromBackend eeprom, IEepromBackend userRow)
        : base(system, address)
    {
        map = system.Space.Map;
        this.signatureRow = signatureRow;
        this.eeprom = eeprom;
        this.userRow = userRow;
        buffer = new byte[map.FlashPageBytes];
        loaded = new bool[map.FlashPageBytes];
        ForgetBuffer();
        var command = Register(0x00, 0x07);
        protection = Register(0x01, BootLock | ApplicationWriteProtect);
        status = Register(0x02, 0);
        var enables = Register(0x03, EepromReady);
        flags = Register(0x04, EepromReady);
        flags.AddFlags(EepromReady);
        var temp = new AvrRegister(0); // which no address reaches
        _ = Word(0x06, temp);
        lastAddress = Word(0x08, temp);
        system.Space.Protect(command, XtProtectionKey.SelfProgramming);
        system.Space.Protect(protection, XtProtectionKey.IoRegister);
        system.Interrupts.Add(vector, flags, enables, EepromReady);
        command.OnWrite(Run);
        protection.OnWrite(value => protection.Value |= (byte)(Section.Boot == SectionOf(2 * Cpu.PC) ? value : value & ApplicationWriteProtect));
        // The flag is set all the time the EEPROM is not busy: clearing it does not last.
        flags.OnWrite(_ => flags.Value = status.Has(EepromBusy) ? (byte)0 : EepromReady);
        eepromDone = Alarm(() =>
        {
            status.Clear(EepromBusy);
            flags.Set(EepromReady);
        });
        Cpu.SpmHook = _ =>
        {
            if (system.Protection.IsOpen(XtProtectionKey.SelfProgramming))
            {
                LoadBuffer(Memory.Flash, Cpu.Z & ~1, Cpu.GeneralRegisters[0]);
                LoadBuffer(Memory.Flash, Cpu.Z | 1, Cpu.GeneralRegisters[1]);
            }
            system.Protection.Close();
        };
        Cpu.LpmHook = byteAddress => IsLockedBoot(byteAddress) ? (byte)0 : null;
        system.Space.Nonvolatile = this;
    }

    /// <summary>The fuses, which a reset loads.</summary>
    public XtFuses Fuses
    {
        get => fuses;
        set
        {
            fuses = value;
            System.Interrupts.ApplicationVectors = BootBytes == map.FlashBytes ? 0 : BootBytes / 2;
        }
    }

    public override void Reset()
    {
        eepromDone.Stop();
        ForgetBuffer();
        flags.Value = EepromReady;
    }

    /// <summary>Clears the page buffer, as waking from a sleep mode does.</summary>
    public void ForgetBuffer()
    {
        Array.Fill(buffer, (byte)0xFF);
        Array.Clear(loaded);
    }

    /// <summary>The end of the boot section, in bytes: all of the flash when the fuse is 0 or past its end.</summary>
    private int BootBytes
    {
        get
        {
            int end = fuses.Bootend * SectionBlockBytes;
            return 0 == end || map.FlashBytes < end ? map.FlashBytes : end;
        }
    }

    private Section SectionOf(int flashAddress)
    {
        int codeEnd = fuses.Append * SectionBlockBytes;
        return BootBytes > flashAddress ? Section.Boot
            : 0 == codeEnd || map.FlashBytes < codeEnd || codeEnd > flashAddress ? Section.ApplicationCode : Section.ApplicationData;
    }

    private bool IsLockedBoot(int flashAddress) =>
        protection.Has(BootLock) && Section.Boot == SectionOf(flashAddress) && Section.Boot != SectionOf(2 * Cpu.PC);

    private bool InFlash(int address) => map.MappedFlashStart <= address && map.MappedFlashStart + map.FlashBytes > address && 0x10000 > address;

    private bool InEeprom(int address) => map.EepromStart <= address && map.EepromStart + map.EepromBytes > address;

    private bool InUserRow(int address) => map.UserRowStart <= address && map.UserRowStart + map.UserRowBytes > address;

    private bool InFixedRows(int address) => map.SignatureRowStart <= address && map.SignatureRowStart + signatureRow.Length > address
        || map.FuseStart <= address && map.FuseStart + 0x0B > address;

    public bool Contains(int address) => InFlash(address) || InEeprom(address) || InUserRow(address) || InFixedRows(address);

    public byte Load(int address, ref long cycles)
    {
        ++cycles;
        if (InFlash(address))
        {
            return IsLockedBoot(address - map.MappedFlashStart) ? (byte)0 : Peek(address);
        }
        WaitForEeprom(ref cycles);
        return Peek(address);
    }

    public void Store(int address, byte value, ref long cycles)
    {
        ++cycles;
        WaitForEeprom(ref cycles);
        if (InFlash(address))
        {
            LoadBuffer(Memory.Flash, address - map.MappedFlashStart, value);
        }
        else if (InEeprom(address))
        {
            LoadBuffer(Memory.Eeprom, address - map.EepromStart, value);
        }
        else if (InUserRow(address))
        {
            LoadBuffer(Memory.UserRow, address - map.UserRowStart, value);
        }
        else
        {
            return; // the signature row and the fuses
        }
        lastAddress.Value = (ushort)address;
    }

    public byte Peek(int address) =>
        InFlash(address) ? Cpu.ReadProgramByte(address - map.MappedFlashStart)
        : InEeprom(address) ? eeprom.ReadMemory(address - map.EepromStart)
        : InUserRow(address) ? userRow.ReadMemory(address - map.UserRowStart)
        : map.FuseStart <= address ? fuses[address - map.FuseStart]
        : signatureRow[address - map.SignatureRowStart];

    public void Poke(int address, byte value)
    {
        if (InFlash(address))
        {
            Cpu.WriteProgramByte(address - map.MappedFlashStart, value);
        }
        else if (InEeprom(address))
        {
            eeprom.EraseMemory(address - map.EepromStart);
            eeprom.WriteMemory(address - map.EepromStart, value);
        }
        else if (InUserRow(address))
        {
            userRow.EraseMemory(address - map.UserRowStart);
            userRow.WriteMemory(address - map.UserRowStart, value);
        }
    }

    private void WaitForEeprom(ref long cycles)
    {
        if (status.Has(EepromBusy))
        {
            cycles = Math.Max(cycles, eepromDone.DueCycle);
        }
    }

    /// <summary>Puts a byte in the page buffer, for the byte at <paramref name="offset"/> in a memory.</summary>
    private void LoadBuffer(Memory memory, int offset, byte value)
    {
        int page = Memory.Flash == memory ? map.FlashPageBytes : map.EepromPageBytes;
        buffer[offset % page] &= value;
        loaded[offset % page] = true;
        bufferMemory = memory;
        bufferOffset = offset - offset % page;
        if (Memory.Flash == memory)
        {
            lastAddress.Value = (ushort)(map.MappedFlashStart + offset);
        }
    }

    private void Run(byte command)
    {
        status.Clear(WriteError);
        if (status.Has(EepromBusy) && ClearBuffer != command)
        {
            status.Set(WriteError);
            return;
        }
        switch (command)
        {
            case WritePage or ErasePage or EraseWritePage:
                RunOnPage(command);
                break;
            case ClearBuffer:
                ForgetBuffer();
                Cpu.Cycles += ClearBufferCycles;
                break;
            case EraseEeprom:
                EraseAll(eeprom, map.EepromBytes);
                Halt(EraseEepromNanos);
                break;
            case EraseChip:
                for (int address = 0; map.FlashBytes > address; ++address)
                {
                    Cpu.WriteProgramByte(address, 0xFF);
                }
                if (0 == (fuses.Syscfg0 & 1))
                {
                    EraseAll(eeprom, map.EepromBytes);
                }
                Halt(EraseWriteNanos);
                break;
        }
    }

    private void RunOnPage(byte command)
    {
        bool erases = WritePage != command, writes = ErasePage != command;
        if (!loaded.Contains(true))
        {
            return;
        }
        var from = SectionOf(2 * Cpu.PC);
        bool allowed = Memory.Flash == bufferMemory
            ? Section.Boot != SectionOf(bufferOffset) && from < SectionOf(bufferOffset)
                && !(protection.Has(ApplicationWriteProtect) && Section.ApplicationCode == SectionOf(bufferOffset))
            : Section.ApplicationData != from;
        if (!allowed)
        {
            status.Set(WriteError);
            ForgetBuffer();
            return;
        }
        double nanos = erases && writes ? EraseWriteNanos : PageNanos;
        if (Memory.Flash == bufferMemory)
        {
            for (int offset = 0; map.FlashPageBytes > offset; ++offset)
            {
                byte now = erases ? (byte)0xFF : Cpu.ReadProgramByte(bufferOffset + offset);
                Cpu.WriteProgramByte(bufferOffset + offset, writes ? (byte)(now & buffer[offset]) : now);
            }
            ForgetBuffer();
            Halt(nanos);
            return;
        }
        var memory = Memory.Eeprom == bufferMemory ? eeprom : userRow;
        for (int offset = 0; map.EepromPageBytes > offset; ++offset)
        {
            if (!loaded[offset])
            {
                continue;
            }
            if (erases)
            {
                memory.EraseMemory(bufferOffset + offset);
            }
            if (writes)
            {
                memory.WriteMemory(bufferOffset + offset, buffer[offset]);
            }
        }
        ForgetBuffer();
        status.Set(EepromBusy);
        flags.Clear(EepromReady);
        eepromDone.Set(System.Clock.TimeNanos + nanos);
    }

    private void Halt(double nanos) => Cpu.StalledUntil = Cpu.Cycles + (long)Math.Ceiling(nanos * System.Clock.Frequency / 1e9);

    private static void EraseAll(IEepromBackend memory, int bytes)
    {
        for (int offset = 0; bytes > offset; ++offset)
        {
            memory.EraseMemory(offset);
        }
    }
}
