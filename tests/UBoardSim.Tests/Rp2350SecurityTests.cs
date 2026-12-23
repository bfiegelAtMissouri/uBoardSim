// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 3.1.1 (Secure and Non-secure SIO), 10.2.2 (IDAU), and 10.6 (ACCESSCTRL).

using UBoardSim.Arm;
using UBoardSim.Rp2350;
using UBoardSim.Rp2350.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The RP2350's division between the security states outside the cores: ACCESSCTRL's filters, the Non-secure SIO, and
/// the GPIOs' masks. The expected values are the data sheet's, not measured ones.</summary>
public class Rp2350SecurityTests
{
    const uint AccessControl = 0x4006_0000, Lock = AccessControl, ForceCoreNs = AccessControl + 0x04, ConfigurationReset = AccessControl + 0x08,
        NsMask0 = AccessControl + 0x0C, NsMask1 = AccessControl + 0x10, Sram8Access = AccessControl + 0x3C, IoBank0Access = AccessControl + 0x68,
        PadsBank0Access = AccessControl + 0x70, ResetsAccess = AccessControl + 0x64, Uart0Access = AccessControl + 0xA0, Password = 0xACCE_0000;
    const uint Sio = 0xD000_0000, SioNonSecure = 0xD002_0000, IoBank0 = 0x4002_8000, PadsBank0 = 0x4003_8000, Resets = 0x4002_0000,
        Uart0Control = 0x4007_0030, Clocks = 0x4001_0000, Set = 0x2000;
    const uint GpioOut = 0x10, GpioOutSet = 0x18, GpioEnableSet = 0x38, FifoStatus = 0x50, FifoWrite = 0x54, FifoRead = 0x58, Interpolator0 = 0x80,
        Interpolator1 = 0xC0, Spinlock0 = 0x100, DoorbellOutSet = 0x180, DoorbellIn = 0x188, PeripheralsNonSecure = 0x190, Mtime = 0x1B0, TmdsControl = 0x1C0;

    readonly Rp2350Chip chip = new();
    readonly CoreBus secure, nonSecure, unprivileged, dma;

    public Rp2350SecurityTests()
    {
        secure = View(0, false, true);
        nonSecure = View(0, true, true);
        unprivileged = View(0, true, false);
        dma = new CoreBus(chip.Bus, 0, true);
    }

    CoreBus View(int core, bool ofNonSecure, bool privileged)
    {
        var view = new CoreBus(chip.Bus, core);
        view.SetSecurity(ofNonSecure, privileged);
        return view;
    }

    static void Refused(Action access) => Assert.Throws<ArmBusException>(access);

    static void Refused(CoreBus bus, uint address) => Refused(() => bus.Read32(address));

    [Fact(DisplayName = "RP2350 security: by default the Non-secure state reaches memory and SYSINFO, and no other peripheral until ACCESSCTRL grants it")]
    public void DefaultPermissions()
    {
        foreach (uint open in new[] { 0x0000_0000u, 0x2000_0000u, 0x2008_1000u, 0x4000_0000u, AccessControl }) unprivileged.Read32(open);
        foreach (uint closed in new[] { Uart0Control, Clocks, 0x400E_0000u, 0x5000_0000u, 0x5020_0000u, 0x5010_0000u }) Refused(nonSecure, closed);
        Refused(() => nonSecure.Write8(Uart0Control, 0));
        Refused(View(0, false, false), Clocks);             // SP only
        View(0, false, false).Read32(Uart0Control);         // any Secure access
        Refused(dma, Clocks);
        dma.Read32(Uart0Control);

        secure.Write32(Uart0Access + Set, Password | 2);
        nonSecure.Read32(Uart0Control);
        Refused(unprivileged, Uart0Control);
        nonSecure.Write32(Uart0Access + Set, Password | 1); // the Non-secure state may pass its access on to unprivileged code
        unprivileged.Read32(Uart0Control);
    }

    [Fact(DisplayName = "RP2350 security: ACCESSCTRL refuses the DMA and unprivileged code, ignores Non-secure writes and locked managers, and CFGRESET keeps the locks")]
    public void AccessControlWrites()
    {
        Refused(() => dma.Write32(NsMask0, 1));
        Refused(() => unprivileged.Write32(NsMask0, 1));
        Refused(() => View(0, false, false).Write32(NsMask0, 1));
        Refused(() => secure.Write8(Uart0Access, 0));
        nonSecure.Write32(NsMask0, 1);
        nonSecure.Write32(Uart0Access, Password | 0xFF);
        nonSecure.Write32(ForceCoreNs, Password | 2);
        Assert.Equal(0u, secure.Read32(NsMask0));
        Assert.Equal(0xFCu, secure.Read32(Uart0Access));
        Assert.Equal(0u, secure.Read32(ForceCoreNs));

        Assert.Equal(4u, secure.Read32(Lock));
        secure.Write32(Lock, Password | 2);
        secure.Write32(Uart0Access, Password | 0xFF);
        View(1, false, true).Write32(Uart0Access, Password);
        Refused(() => View(1, false, true).Write32(Uart0Access, 0));
        Assert.Equal(0xFFu, secure.Read32(Uart0Access));
        secure.Write32(Lock, Password);
        secure.Write32(ConfigurationReset, Password | 1);
        Assert.Equal(6u, secure.Read32(Lock));
        Assert.Equal(0xFCu, secure.Read32(Uart0Access));
    }

    [Fact(DisplayName = "RP2350 security: permissions name the bus manager too, and FORCE_CORE_NS makes core 1 Non-secure")]
    public void ManagersAndForcedCore()
    {
        var other = View(1, false, true);
        secure.Write32(Uart0Access, Password | 0xDC);       // without core 1
        Refused(other, Uart0Control);
        secure.Read32(Uart0Control);
        secure.Write32(Uart0Access, Password | 0xFC);
        other.Read32(Uart0Control);
        secure.Write32(ForceCoreNs, Password | 2);
        Refused(other, Uart0Control);
        secure.Read32(Uart0Control);
        other.Write32(Sio + FifoWrite, 5);
        Assert.Equal(0u, secure.Read32(Sio + FifoStatus) & 1);
        Assert.Equal(5u, secure.Read32(SioNonSecure + FifoRead));
    }

    [Fact(DisplayName = "RP2350 security: each state has its own SIO FIFOs, doorbells, and spinlocks, the Secure state reaches both, and MTIME is the Secure state's")]
    public void SioBanks()
    {
        var other = View(1, true, true);
        nonSecure.Write32(Sio + FifoWrite, 1234);
        Assert.False(chip.Bus.Sio.FifoInterrupt(1, false));
        Assert.True(chip.Bus.Sio.FifoInterrupt(1, true));
        Assert.Equal(1234u, other.Read32(Sio + FifoRead));
        secure.Write32(SioNonSecure + DoorbellOutSet, 1);
        Assert.False(chip.Bus.Sio.DoorbellInterrupt(1, false));
        Assert.True(chip.Bus.Sio.DoorbellInterrupt(1, true));
        Assert.Equal(1u, other.Read32(Sio + DoorbellIn));
        Assert.Equal(1u, secure.Read32(Sio + Spinlock0));
        Assert.Equal(1u, nonSecure.Read32(Sio + Spinlock0));
        Assert.Equal(0u, secure.Read32(SioNonSecure + Spinlock0));
        Refused(nonSecure, SioNonSecure + Spinlock0);
        secure.Write32(Sio + Mtime, 77);
        nonSecure.Write32(Sio + Mtime, 5);
        Assert.Equal(77u, secure.Read32(Sio + Mtime));
        Assert.Equal(0u, nonSecure.Read32(Sio + Mtime));
    }

    [Fact(DisplayName = "RP2350 security: PERI_NONSEC gives a core's interpolators and TMDS encoder to one state, and the other's accesses fault")]
    public void AssignedPeripherals()
    {
        var other = View(1, false, true);
        Refused(nonSecure, Sio + Interpolator0);
        secure.Write32(Sio + PeripheralsNonSecure, 0x21);
        Assert.Equal(0x21u, secure.Read32(Sio + PeripheralsNonSecure));
        Assert.Equal(0u, nonSecure.Read32(Sio + PeripheralsNonSecure));
        nonSecure.Read32(Sio + Interpolator0);
        nonSecure.Read32(Sio + TmdsControl);
        Refused(nonSecure, Sio + Interpolator1);
        Refused(secure, Sio + Interpolator0);
        secure.Read32(SioNonSecure + Interpolator0);
        secure.Read32(Sio + Interpolator1);
        other.Read32(Sio + Interpolator0);                  // the register is each core's own
    }

    [Fact(DisplayName = "RP2350 security: GPIO_NSMASK limits the Non-secure state's SIO, IO_BANK0, and PADS_BANK0 registers to its pins, and moves their interrupts")]
    public void GpioMasks()
    {
        const uint sioFunction = 5, edgeHighEnable = 0x248, summary = 0x200, inputEnable = 0x40;
        secure.Write32(IoBank0Access + Set, Password | 2);
        secure.Write32(PadsBank0Access + Set, Password | 2);
        secure.Write32(NsMask0, 1u << 3);
        secure.Write32(Sio + GpioOutSet, 1u << 2);
        nonSecure.Write32(Sio + GpioOutSet, 0xFF);
        Assert.Equal(0xCu, secure.Read32(Sio + GpioOut));
        Assert.Equal(8u, nonSecure.Read32(Sio + GpioOut));
        nonSecure.Write32(Sio + GpioOut, 0);
        Assert.Equal(4u, secure.Read32(Sio + GpioOut));

        for (uint pin = 2; 4 > pin; ++pin)
        {
            nonSecure.Write32(IoBank0 + 8 * pin + 4, sioFunction);
            nonSecure.Write32(PadsBank0 + 4 + 4 * pin, inputEnable);
        }
        Assert.Equal(0x1Fu, secure.Read32(IoBank0 + 8 * 2 + 4));
        Assert.Equal(sioFunction, secure.Read32(IoBank0 + 8 * 3 + 4));
        Assert.Equal(0u, nonSecure.Read32(PadsBank0 + 4 + 4 * 2));
        Assert.Equal(inputEnable, nonSecure.Read32(PadsBank0 + 4 + 4 * 3));

        // Edge-high interrupts of pins 2 (Secure) and 3 (Non-secure).
        secure.Write32(PadsBank0 + 4 + 4 * 2, inputEnable);
        secure.Write32(IoBank0 + edgeHighEnable, 0x800);
        nonSecure.Write32(IoBank0 + edgeHighEnable, 0x8800);
        Assert.Equal(0x8800u, secure.Read32(IoBank0 + edgeHighEnable));
        Assert.Equal(0x8000u, nonSecure.Read32(IoBank0 + edgeHighEnable));
        chip.Gpio.Drive(3, false);
        chip.Gpio.Drive(3, true);
        Assert.True(chip.Gpio.Interrupt(0, true));
        Assert.False(chip.Gpio.Interrupt(0, false));
        Assert.Equal(0u, nonSecure.Read32(IoBank0 + summary));
        Assert.Equal(8u, nonSecure.Read32(IoBank0 + summary + 8));
        chip.Gpio.Drive(2, false);
        chip.Gpio.Drive(2, true);
        Assert.True(chip.Gpio.Interrupt(0, false));
        const uint raw = 0x230;
        nonSecure.Write32(IoBank0 + raw, 0x8800);           // acknowledges its own pin's edge only
        Assert.False(chip.Gpio.Interrupt(0, true));
        Assert.True(chip.Gpio.Interrupt(0, false));
    }

    [Fact(DisplayName = "RP2350 security: a Non-secure pin cannot select a Secure peripheral, and loses one it had")]
    public void NullFunction()
    {
        const uint uart = 2, pwm = 4, nullFunction = 0x1F, control0 = IoBank0 + 4;
        secure.Write32(control0, uart);
        secure.Write32(Uart0Access + Set, Password | 2);
        secure.Write32(NsMask0, 1);
        Assert.Equal(uart, secure.Read32(control0));
        secure.Write32(Uart0Access + 0x3000, Password | 2);
        Assert.Equal(nullFunction, secure.Read32(control0));
        secure.Write32(control0, pwm);
        Assert.Equal(nullFunction, secure.Read32(control0));
        secure.Write32(NsMask0, 0);
        secure.Write32(control0, pwm);
        Assert.Equal(pwm, secure.Read32(control0));
    }

    [Fact(DisplayName = "RP2350 security: the Non-secure state resets only the peripherals it may use")]
    public void NonSecureResets()
    {
        const uint pwm = 1u << 16, uart0 = 1u << 26;
        secure.Write32(Resets, 0);
        secure.Write32(ResetsAccess + Set, Password | 2);
        secure.Write32(Uart0Access + Set, Password | 2);
        nonSecure.Write32(Resets + Set, pwm | uart0);
        Assert.Equal(uart0, secure.Read32(Resets));
        Assert.Equal(uart0, nonSecure.Read32(Resets));
    }

    /// <summary>Has core 0 run <paramref name="code"/> (Thumb, hexadecimal) at an address, one step for each instruction.</summary>
    CortexM33 Run(uint address, string code, int steps, uint r0, uint r1 = 0)
    {
        byte[] bytes = Convert.FromHexString(code);
        for (int i = 0; bytes.Length > i; ++i) secure.Write8(address + (uint)i, bytes[i]);
        var core = chip.Cores[0];
        core.Pc = address;
        core.SetRegister(0, r0);
        core.SetRegister(1, r1);
        for (int i = 0; steps > i; ++i) core.Step();
        return core;
    }

    [Fact(DisplayName = "RP2350 security: Non-secure code in SRAM drives its GPIO through SIO and the coprocessor, and HardFaults into the Secure state on a UART")]
    public void NonSecureCodeOnTheChip()
    {
        const uint secureCode = 0x2008_0000, nonSecureCode = 0x2000_1000, stack = 0x2008_1800, vectors = 0x2008_1000, store = 0x6001;
        const string storeWord = "0160";
        void Poke(uint address, uint value) => Run(secureCode, storeWord, 1, address, value);

        chip.Cores[0].SetRegister(13, stack);
        secure.Write32(vectors + 12, secureCode + 0x101);
        Poke(0xE000_ED08, vectors);
        // SAU region 0: SRAM0 to SRAM7 are Non-secure, SRAM8 and SRAM9 stay Secure.
        Poke(0xE000_EDD8, 0);
        Poke(0xE000_EDDC, 0x2000_0000);
        Poke(0xE000_EDE0, 0x2007_FFE1);
        Poke(0xE000_EDD0, 1);
        Poke(0xE000_ED88, 3);                               // CPACR and NSACR: coprocessor 0
        Poke(0xE000_ED8C, 1);
        Poke(0xE002_ED88, 3);
        Run(secureCode, "81F38888", 1, 0, 0x2000_8000);     // msr msp_ns, r1
        Poke(NsMask0, 1u << 3);
        var core = Run(secureCode, "8447", 1, nonSecureCode); // blxns r0
        Assert.True(core.NonSecure);

        core = Run(nonSecureCode, storeWord, 1, Sio + GpioEnableSet, 0xFF);
        Assert.Equal(0xFFu & 1u << 3, secure.Read32(Sio + 0x30));
        core = Run(nonSecureCode, "00EE1010", 1, 0, 0xFF);  // mcr p0, #0, r1, c0, c0: gpioc_lo_out_put
        Assert.Equal(1u << 3, secure.Read32(Sio + GpioOut));
        Assert.True(core.NonSecure);
        core = Run(nonSecureCode, storeWord, 1, Uart0Control);
        Assert.False(core.NonSecure);
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.Equal(Uart0Control, core.BusFaultAddress);
        Assert.Equal(store, (uint)secure.Read16(nonSecureCode));
    }

    [Fact(DisplayName = "RP2350 security: Secure code reaches memory that its SAU makes Non-secure with the Non-secure permissions")]
    public void SecureAccessToNonSecureMemory()
    {
        const uint sram8 = 0x2008_0000, code = 0x2000_1000;
        void Poke(uint address, uint value) => Run(code, "0160", 1, address, value);
        chip.Cores[0].SetRegister(13, 0x2000_8000);
        Poke(Sram8Access, Password | 0xFC);                 // Secure only
        Poke(sram8, 42);
        Assert.Equal(42u, secure.Read32(sram8));
        Poke(0xE000_EDD8, 0);
        Poke(0xE000_EDDC, sram8);
        Poke(0xE000_EDE0, sram8 | 0xFE1);
        Poke(0xE000_EDD0, 1);
        var core = Run(code, "0160", 1, sram8, 43);
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.Equal(sram8, core.BusFaultAddress);
    }
}
