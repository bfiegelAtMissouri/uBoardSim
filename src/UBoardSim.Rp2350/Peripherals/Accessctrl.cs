// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 10.6 (access control); pico-sdk src/rp2350/hardware_regs (accessctrl.h, resets.h).

using UBoardSim.Arm;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>Who makes a bus access: core <paramref name="Core"/>, or the DMA with <paramref name="Dma"/>, and its security
/// state and privilege. A RISC-V core's Machine mode is Secure and privileged, its User mode neither. A core's number
/// alone stands for its Secure, privileged accesses.</summary>
public readonly record struct BusAccess(int Core, bool Dma = false, bool NonSecure = false, bool Privileged = true)
{
    /// <summary>The access's level, as <see cref="UBoardSim.Rp2040.Peripherals.ISecurityLevelDevice"/> counts them.</summary>
    public int Level => (NonSecure ? 0 : 2) + (Privileged ? 1 : 0);

    public static implicit operator BusAccess(int core) => new(core);
}

/// <summary>A device that shows the Non-secure state only part of its registers' bits.</summary>
public interface ISecurityFilter
{
    /// <summary>The bits of the register at <paramref name="offset"/> that Non-secure accesses reach; the others read as zero
    /// and ignore writes.</summary>
    uint NonSecureBits(uint offset);

    /// <summary>Whether writing 1 to a bit of the register clears it, so that a write must hold 0 for the bits it leaves alone.
    /// </summary>
    bool WriteClears(uint offset) => false;
}

/// <summary>
/// The access control registers. Each bus endpoint has a register of permissions by security state and privilege (NSU, NSP,
/// SU, SP) and by bus manager (core 0, core 1, DMA, debugger), which <see cref="Allows"/> checks accesses against. Anyone
/// may read the registers. A write by unprivileged code or the DMA, and one without the password 0xACCE in the upper half
/// (except to GPIO_NSMASK0 and GPIO_NSMASK1), ends in a bus fault; a Non-secure write changes nothing but an NSU bit whose
/// NSP bit is set; and LOCK makes the registers ignore a manager. CFGRESET restores every register but LOCK and
/// FORCE_CORE_NS. The simulator's debugger is not checked.
/// </summary>
public sealed class Accessctrl
{
    public const uint Base = 0x4006_0000;
    const uint Password = 0xACCE;
    const uint Lock = 0x00, ForceCoreNs = 0x04, ConfigurationReset = 0x08, GpioNsMask0 = 0x0C, GpioNsMask1 = 0x10, Rom = 0x14,
        XipMain = 0x18, Sram0 = 0x1C, Sram4 = 0x2C, Sram8 = 0x3C, Sram9 = 0x40, LastRegister = 0xE8;
    const uint NonSecureUnprivileged = 1, NonSecurePrivileged = 2, SecureUnprivileged = 4, SecurePrivileged = 8, Core0 = 0x10, DmaManager = 0x40;

    // No register: SecureOnly for the boot RAM, which is wired so, and Open for the blocks that check accesses themselves.
    const uint SecureOnly = 1, Open = 2;

    /// <summary>The permission register of each 32 KB block from 0x40000000, in the address map's order.</summary>
    static readonly byte[] peripheralRegisters =
    [
        0x60, 0xBC, 0xC0, 0xDC, 0x64, 0x68, 0x6C, 0x70,                 // SYSINFO SYSCFG CLOCKS PSM RESETS IO_BANK0 IO_QSPI PADS_BANK0
        0x74, 0xC4, 0xCC, 0xD0, (byte)Open, 0x78, 0xA0, 0xA4,           // PADS_QSPI XOSC PLL_SYS PLL_USB ACCESSCTRL BUSCTRL UART0 UART1
        0x90, 0x94, 0x84, 0x88, 0x7C, 0x8C, 0x98, 0x9C,                 // SPI0 SPI1 I2C0 I2C1 ADC PWM TIMER0 TIMER1
        0x80, 0xE0, 0xE4, 0xD8, (byte)SecureOnly, 0xC8, 0xB4, 0xB8,     // HSTX XIP_CTRL XIP_QMI WATCHDOG boot RAM ROSC TRNG SHA256
        0xB0, 0xD4, (byte)Open, (byte)Open, 0xA8, (byte)Open, 0xA8, 0xA8, // POWMAN TICKS - - OTP - OTP_DATA OTP_DATA_GUARDED
        // The data sheet names no register for DFT and the glitch detector: Secure only is an assumption.
        0x5C, 0x5C, (byte)SecureOnly, (byte)SecureOnly, 0xAC,           // CORESIGHT_PERIPH (2) DFT GLITCH_DETECTOR TBMAN
    ];

    /// <summary>The permission register of each 1 MB block from 0x50000000: DMA, USBCTRL, PIO0 to PIO2, XIP_AUX, the HSTX FIFO,
    /// and CORESIGHT_TRACE.</summary>
    static readonly byte[] fastRegisters = [0x44, 0x48, 0x4C, 0x50, 0x54, 0xE8, 0x80, 0x58];

    /// <summary>The permission register of the peripheral at each bit of the RESETS registers; 0 for JTAG, which has none.</summary>
    static readonly byte[] resetRegisters =
    [
        0x7C, 0x78, 0x44, 0x80, 0x84, 0x88, 0x68, 0x6C, 0, 0x70, 0x74, 0x4C, 0x50, 0x54, 0xCC, 0xD0, 0x8C, 0xB8, 0x90, 0x94, 0xBC,
        0x60, 0xAC, 0x98, 0x9C, 0xB4, 0xA0, 0xA4, 0x48,
    ];

    readonly RegisterBlock registers = new(RegisterTables.Accessctrl);

    /// <summary>Called when a register changes.</summary>
    public Action? Changed { get; set; }

    /// <summary>Whether some permission is taken from the Secure state's privileged code, whose accesses need no check otherwise.
    /// </summary>
    public bool RestrictsSecure { get; private set; }

    /// <summary>The GPIOs that the Non-secure state reaches: bits 0 to 47, and at 56 to 63 the USB and QSPI pins.</summary>
    public ulong NonSecureGpios => registers[GpioNsMask0] | (ulong)registers[GpioNsMask1] << 32;

    /// <summary>FORCE_CORE_NS: whether the accesses of <paramref name="core"/> are Non-secure whatever its state.</summary>
    public bool ForcesNonSecure(int core) => 0 != (registers[ForceCoreNs] & (1u << core));

    /// <summary>Whether the endpoint of a permission register is open to the Non-secure state.</summary>
    public bool NonSecureMayUse(uint register) => 0 != (registers[register] & NonSecurePrivileged);

    /// <summary>The bits of the RESETS registers whose peripherals the Non-secure state may use.</summary>
    public uint NonSecureResets
    {
        get
        {
            uint bits = 0;
            for (int i = 0; resetRegisters.Length > i; ++i)
                if (0 != resetRegisters[i] && NonSecureMayUse(resetRegisters[i])) bits |= 1u << i;
            return bits;
        }
    }

    /// <summary>The permission registers of the PIO blocks.</summary>
    const uint FirstPio = 0x4C;

    /// <summary>Whether the Non-secure state may use PIO block <paramref name="block"/>.</summary>
    public bool NonSecureMayUsePio(int block) => NonSecureMayUse(FirstPio + 4 * (uint)block);

    /// <summary>The permission register of the peripheral that raises a DREQ (datasheet section 12.6.4.1). The XIP stream's and the
    /// QMI's requests are taken to belong to XIP_AUX, which holds their FIFOs.</summary>
    static uint DreqRegister(int dreq)
    {
        const uint adc = 0x7C, hstx = 0x80, i2c0 = 0x84, pwm = 0x8C, spi0 = 0x90, uart0 = 0xA0, sha256 = 0xB8, coreSightTrace = 0x58, xipAux = 0xE8;
        uint number = (uint)dreq;
        return number switch
        {
            < 24 => FirstPio + 4 * (number / 8),
            < 28 => spi0 + 4 * ((number - 24) / 2),
            < 32 => uart0 + 4 * ((number - 28) / 2),
            < 44 => pwm,
            < 48 => i2c0 + 4 * ((number - 44) / 2),
            48 => adc,
            49 or 50 or 51 => xipAux,
            52 => hstx,
            53 => coreSightTrace,
            54 => sha256,
            _ => Open,
        };
    }

    /// <summary>The least security level (3 for Secure and privileged, to 0 for Non-secure and unprivileged) of a DMA channel
    /// that sees a DREQ: the lowest permission that its peripheral grants, where the unprivileged ones count only with the
    /// privileged one of the same state (datasheet section 10.7.3). Without any, no channel sees it.</summary>
    public int DreqLevelNeeded(int dreq)
    {
        uint register = DreqRegister(dreq);
        if (Open == register) return 0;
        uint granted = registers[register] & 0xF;
        if (0 == (granted & SecurePrivileged)) granted &= ~SecureUnprivileged;
        if (0 == (granted & NonSecurePrivileged)) granted &= ~NonSecureUnprivileged;
        return System.Numerics.BitOperations.TrailingZeroCount(granted);
    }

    /// <summary>The permission register of the endpoint at an address, or <see cref="SecureOnly"/> or <see cref="Open"/>.</summary>
    static uint Register(uint address)
    {
        const uint stripedPairEnd = 0x2004_0000, stripedEnd = 0x2008_0000, sram9 = 0x2008_1000;
        uint index;
        switch (address >> 28)
        {
            case 0x0: return Rom;
            case 0x1: return XipMain;
            // SRAM0 to SRAM3 take turns by the word, and so do SRAM4 to SRAM7 (datasheet section 4.2).
            case 0x2: return stripedPairEnd > address ? Sram0 + (address & 0xC) : stripedEnd > address ? Sram4 + (address & 0xC)
                : sram9 > address ? Sram8 : Sram9;
            case 0x4:
                index = (address & 0xFFF_FFFF) >> 15;
                return peripheralRegisters.Length > index ? peripheralRegisters[index] : Open;
            case 0x5:
                index = (address & 0xFFF_FFFF) >> 20;
                return fastRegisters.Length > index ? fastRegisters[index] : Open;
            default: return Open;
        }
    }

    /// <summary>Whether the filter in front of the endpoint at <paramref name="address"/> lets an access pass.</summary>
    public bool Allows(BusAccess access, uint address)
    {
        uint register = Register(address);
        if (Open == register) return true;
        if (SecureOnly == register) return !access.NonSecure;
        uint needed = (access.Dma ? DmaManager : Core0 << access.Core) | (access.NonSecure ? NonSecurePrivileged : SecurePrivileged);
        if (!access.Privileged) needed |= access.NonSecure ? NonSecureUnprivileged : SecureUnprivileged;
        return needed == (registers[register] & needed);
    }

    public uint Read(uint offset) => registers.Read(offset);

    public void Write(BusAccess access, uint offset, uint value, int alias)
    {
        bool isMask = GpioNsMask0 == offset || GpioNsMask1 == offset;
        if (access.Dma || !access.Privileged || (!isMask && Password != value >> 16)) throw new ArmBusException(Base + offset, true);
        if (0 != (registers[Lock] & (1u << access.Core))) return;
        uint current = registers[offset], operand = isMask ? value : value & 0xFFFF;
        uint result = alias switch { 1 => current ^ operand, 2 => current | operand, 3 => current & ~operand, _ => operand };
        if (access.NonSecure)
        {
            if (Rom > offset || LastRegister < offset || !NonSecureMayUse(offset)) return;
            result = (current & ~NonSecureUnprivileged) | (result & NonSecureUnprivileged);
        }
        switch (offset)
        {
            case Lock: registers.Write(offset, current | result); break;
            case ConfigurationReset:
                if (0 == (operand & 1)) return;
                uint lockValue = registers[Lock], forced = registers[ForceCoreNs];
                registers.Reset();
                registers[Lock] = lockValue;
                registers[ForceCoreNs] = forced;
                break;
            default: registers.Write(offset, result); break;
        }
        RestrictsSecure = false;
        const uint coresSecure = SecurePrivileged | Core0 | Core0 << 1;
        for (uint register = Rom; LastRegister >= register; register += 4)
        {
            // Memory that the SAU makes Non-secure is reached with the Non-secure permissions from the Secure state too.
            uint needed = coresSecure | (Sram9 >= register ? NonSecurePrivileged : 0);
            if (needed != (registers[register] & needed)) RestrictsSecure = true;
        }
        Changed?.Invoke();
    }
}
