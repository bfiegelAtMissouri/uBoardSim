// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 13.1, 13.3, and 13.5 (OTP), and errata RP2350-E28.

using UBoardSim.Arm;
using UBoardSim.Rp2350;
using UBoardSim.Rp2350.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The RP2350's OTP page locks, access keys, and access failures. The expected values are the data sheet's, not measured ones.
/// </summary>
public class Rp2350OtpLockTests
{
    const uint Base = 0x4012_0000, Corrected = 0x4013_0000, Raw = 0x4013_4000, Guarded = 0x4013_8000, GuardedRaw = 0x4013_C000;
    const uint UserInterface = Base + 0x128, EnteredKey = Base + 0x138, KeyValid = Base + 0x14C, Interrupts = Base + 0x164, InterruptEnable = Base + 0x168;
    const int Page = 5, Row = Page * 64, LockWord = 0xF80 + 2 * Page;
    const uint ReadOnly = 1, Inaccessible = 3;

    readonly Rp2350Chip chip = new();
    readonly CoreBus secure, nonSecure;

    public Rp2350OtpLockTests()
    {
        secure = View(false);
        nonSecure = View(true);
        chip.Otp.Program(Row, Otp.EccEncode(0x1234));
        GrantOtp();
    }

    void GrantOtp() => secure.Write32(0x4006_00A8, 0xACCE_00FF);

    CoreBus View(bool ofNonSecure)
    {
        var view = new CoreBus(chip.Bus, 0);
        view.SetSecurity(ofNonSecure, true);
        return view;
    }

    static void Refused(Action access) => Assert.Throws<ArmBusException>(access);

    static uint Tripled(uint value) => value * 0x01_0101;

    /// <summary>Programs a row through the SBPI bridge, as the boot ROM does.</summary>
    void Program(int row, uint value)
    {
        void Write(uint target, uint register, uint data) => secure.Write32(Base + 0x100, 1u << 30 | target << 16 | (0xC0 | register) << 8 | data);
        const uint dap = 2, pmc = 0x3A;
        secure.Write32(UserInterface, 0);
        Write(dap, 0x3C, (uint)row & 0xFF);
        Write(dap, 0x3D, (uint)row >> 8);
        Write(dap, 0x00, value & 0xFF);
        Write(dap, 0x01, value >> 8 & 0xFF);
        Write(dap, 0x20, value >> 16);
        secure.Write32(Base + 0x100, 1u << 30 | pmc << 16 | 1u << 8);
        secure.Write32(UserInterface, 1);
    }

    [Fact(DisplayName = "RP2350 OTP: SW_LOCK only rises, the Non-secure state raises its own level only, and a reset loads the lock words again")]
    public void SoftwareLocks()
    {
        const uint register = Base + 4 * Page;
        nonSecure.Write32(register, 0xF & ~0xAu);
        Assert.Equal(ReadOnly << 2, secure.Read32(register));
        secure.Write32(register, ReadOnly);
        secure.Write32(register + 0x3000, 0xF);             // the clear alias cannot lower it
        Assert.Equal(ReadOnly << 2 | ReadOnly, nonSecure.Read32(register));
        chip.Otp.Program(LockWord + 1, Tripled(ReadOnly << 2) & 0x00_FFFF); // one copy lost
        chip.Reset();
        Assert.Equal(ReadOnly << 2, secure.Read32(register));
        Assert.Equal(new uint[] { 5, 4, 4, 0 }, new uint[] { 0, 1, 2, 3 }.Select(page => secure.Read32(Base + 4 * page)));
        Assert.Equal(4u, secure.Read32(Base + 4 * 63));
    }

    [Fact(DisplayName = "RP2350 OTP: an inaccessible page reads as ones, faults through the guarded windows, and raises OTP_IRQ, in each state alone")]
    public void InaccessiblePage()
    {
        secure.Write32(InterruptEnable, 0x1F);
        secure.Write32(Base + 4 * Page, Inaccessible << 2);
        Assert.Equal(0x1234u, secure.Read32(Guarded + 2 * (uint)Row));
        Assert.False(chip.Otp.Interrupt);
        Assert.Equal(uint.MaxValue, nonSecure.Read32(Corrected + 2 * (uint)Row));
        Assert.Equal(uint.MaxValue, nonSecure.Read32(Raw + 4 * (uint)Row));
        Refused(() => nonSecure.Read32(Guarded + 2 * (uint)Row));
        Refused(() => nonSecure.Read32(GuardedRaw + 4 * (uint)Row));
        Assert.True(chip.Otp.Interrupt);
        Assert.Equal(0x10u, secure.Read32(Interrupts));
        secure.Write32(Interrupts, 0x10);
        Assert.False(chip.Otp.Interrupt);
        secure.Write32(Base + 4 * Page, Inaccessible);
        Assert.Equal(uint.MaxValue, secure.Read32(Raw + 4 * (uint)Row));
        Assert.Equal(8u, secure.Read32(Interrupts));
        Assert.Equal(Tripled(0), secure.Read32(GuardedRaw + 4 * (uint)LockWord)); // lock words stay readable
    }

    [Fact(DisplayName = "RP2350 OTP: the Non-secure state reaches none of the other control registers, and the data windows refuse writes and, without USR.DCTRL, reads")]
    public void WindowsAndRegisters()
    {
        Refused(() => nonSecure.Read32(Interrupts));
        Refused(() => nonSecure.Write32(Base + 0x100, 0));
        Refused(() => secure.Write32(Corrected, 1));
        secure.Write32(UserInterface, 0);
        Refused(() => secure.Read32(Corrected));
        secure.Write32(UserInterface, 1);
        Assert.Equal(4u, secure.Read32(Interrupts));
        secure.Read32(Corrected);
    }

    [Fact(DisplayName = "RP2350 OTP: programming a read-only page, or a lock word that is locked itself, changes nothing and sets SBPI_WR_FAIL")]
    public void ProgrammingLockedRows()
    {
        Program(Row + 1, 0x12_3456);
        Assert.Equal(0x12_3456u, chip.Otp.Row(Row + 1));
        Program(LockWord, 0);
        Assert.Equal(0u, secure.Read32(Interrupts));
        secure.Write32(Base + 4 * Page, ReadOnly);
        Program(Row + 2, 1);
        Program(LockWord + 1, 1);
        Assert.Equal(0u, chip.Otp.Row(Row + 2));
        Assert.Equal(0u, chip.Otp.Row(LockWord + 1));
        Assert.Equal(2u, secure.Read32(Interrupts));
        Program(LockWord + 3, 1);                           // page 6's own lock word is open
        Assert.Equal(1u, chip.Otp.Row(LockWord + 3));
        Program(0x20, 1);                                   // page 0 leaves the factory read only
        Assert.Equal(0u, chip.Otp.Row(0x20));
    }

    [Fact(DisplayName = "RP2350 OTP: a page with keys opens while one is in CRT_KEY, and a valid key cannot be read")]
    public void AccessKeys()
    {
        const int firstKeyRow = 0xF48, writeKey = 1, readKey = 2;
        for (int key = 0; 2 > key; ++key)
        {
            for (int i = 0; 8 > i; ++i) chip.Otp.Program(firstKeyRow + 8 * key + i, Otp.EccEncode((ushort)(0x1000 * (key + 1) + i)));
            chip.Otp.Program(0xF79 + key, Tripled(1));
        }
        chip.Otp.Program(LockWord, Tripled(0x40 | readKey << 3 | writeKey));
        chip.Reset();
        void Enter(uint number)
        {
            for (uint word = 0; 4 > word; ++word)
                secure.Write32(EnteredKey + 4 * word, 0 == number ? 0 : (number << 12 | (2 * word + 1)) << 16 | number << 12 | (2 * word));
        }
        Assert.Equal(3u, secure.Read32(KeyValid));
        Assert.Equal(uint.MaxValue, secure.Read32(Raw + 4 * firstKeyRow));
        Assert.Equal(0u, secure.Read32(Raw + 4 * (firstKeyRow + 16)));
        Assert.Equal(uint.MaxValue, secure.Read32(Corrected + 2 * (uint)Row));
        Enter(readKey);
        Assert.Equal(0u, secure.Read32(EnteredKey));
        Assert.Equal(0x1234u, secure.Read32(Corrected + 2 * (uint)Row));
        Program(Row + 1, 1);
        Assert.Equal(0u, chip.Otp.Row(Row + 1));
        Enter(writeKey);
        Program(Row + 1, 1);
        Assert.Equal(1u, chip.Otp.Row(Row + 1));
        Enter(0);
        Assert.Equal(uint.MaxValue, secure.Read32(Corrected + 2 * (uint)Row));
        Program(LockWord + 1, 1);                           // page 5's keys do not protect its lock word (RP2350-E28)
        Assert.Equal(1u, chip.Otp.Row(LockWord + 1));
    }

    [Fact(DisplayName = "RP2350 OTP: DEBUGEN_LOCK holds DEBUGEN's bits, and BOOTDIS.NEXT becomes NOW at a reset")]
    public void StickyRegisters()
    {
        const uint debugEnable = Base + 0x150, debugLock = Base + 0x154, bootDisable = Base + 0x160;
        secure.Write32(debugEnable, 1);
        secure.Write32(debugLock, 3);
        secure.Write32(debugLock, 0);
        secure.Write32(debugEnable, 0xE);
        Assert.Equal(3u, secure.Read32(debugLock));
        Assert.Equal(0xDu, secure.Read32(debugEnable));
        secure.Write32(bootDisable, 2);
        secure.Write32(bootDisable, 0);
        Assert.Equal(2u, secure.Read32(bootDisable));
        chip.Reset();
        Assert.Equal(1u, secure.Read32(bootDisable));
        secure.Write32(bootDisable, 1);
        Assert.Equal(0u, secure.Read32(bootDisable));
    }
}
