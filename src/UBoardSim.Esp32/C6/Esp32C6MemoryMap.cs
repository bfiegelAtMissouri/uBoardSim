// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2, chapter 5 (System and Memory): Table 5.3-1 (memory
// address mapping) and Table 5.3-2 (module/peripheral address mapping); chapter 1, Table 1.4-1 (the CPU's address map)
// and section 1.7.5 (CLINT). ESP-IDF components/soc/esp32c6/register/soc/reg_base.h for the blocks the manual does not
// list.

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The ESP32-C6's address map, which <see cref="Esp32C6Bus"/> and <see cref="Esp32C6Peripherals"/> follow. Each region
/// is given by its first address and its size in bytes. The instruction and data buses see the same addresses (TRM
/// section 5.3.1). The ranges are those of the Technical Reference Manual, except the SPI memory controllers and the
/// interrupt controller's registers in the CPU subsystem, which the manual does not list and which are where ESP-IDF's
/// reg_base.h and the mask ROM reach them. The manual's note that internal memory is reachable only when the
/// Permission Control module allows it is not modeled.
/// </summary>
public static class Esp32C6MemoryMap
{
    // Internal memory (Table 5.3-1).

    /// <summary>The mask ROM: 320 KB.</summary>
    public const uint Rom = 0x4000_0000, RomSize = 320 << 10;

    /// <summary>HP SRAM: 512 KB.</summary>
    public const uint HpSram = 0x4080_0000, HpSramSize = 512 << 10;

    /// <summary>LP SRAM: 16 KB, kept through deep sleep, which both cores reach at the same address.</summary>
    public const uint LpSram = 0x5000_0000, LpSramSize = 16 << 10;

    /// <summary>External memory through the cache, on both buses: 16 MB (section 5.3.3.1).</summary>
    public const uint Cache = 0x4200_0000, CacheSize = 16 << 20;

    /// <summary>The CPU subsystem region (Table 1.4-1): 0x20000000 to 0x2FFFFFFF.</summary>
    public const uint CpuSubsystem = 0x2000_0000, CpuSubsystemSize = 0x1000_0000;

    /// <summary>The machine-mode interrupt controller registers in the CPU subsystem (ESP-IDF's PLIC_MX), where the
    /// mask ROM and ESP-IDF configure the CPU interrupts.</summary>
    public const uint InterruptControllerMachine = 0x2000_1000;

    /// <summary>The user-mode interrupt controller registers (ESP-IDF's PLIC_UX).</summary>
    public const uint InterruptControllerUser = 0x2000_1400;

    /// <summary>The core local interrupts' machine-mode registers (section 1.7.5: MSIP at 0x1800 to
    /// MTIMECMP).</summary>
    public const uint ClintMachine = 0x2000_1800;

    /// <summary>The core local interrupts' user-mode registers (section 1.7.5: USIP at 0x1C00 to UTIMECMP).</summary>
    public const uint ClintUser = 0x2000_1C00;

    /// <summary>The end of the interrupt controller and CLINT registers.</summary>
    public const uint CpuRegistersEnd = 0x2000_2000;

    // Modules and peripherals (Table 5.3-2), 4 KB each unless noted.

    public const uint Uart0 = 0x6000_0000;
    public const uint Uart1 = 0x6000_1000;

    /// <summary>SPI0, the cache's SPI memory controller. Table 5.3-2 gives this block to External Memory Encryption and
    /// Decryption (XTS_AES); ESP-IDF's reg_base.h and the mask ROM put SPI0 here, with its MMU registers.</summary>
    public const uint Spi0 = 0x6000_2000;

    /// <summary>SPI1, the SPI memory controller software commands the flash through. Table 5.3-2 marks this block
    /// reserved; ESP-IDF's reg_base.h and the mask ROM put SPI1 here.</summary>
    public const uint Spi1 = 0x6000_3000;

    public const uint I2c = 0x6000_4000;
    public const uint Uhci = 0x6000_5000;

    /// <summary>The Remote Control Peripheral (RMT).</summary>
    public const uint RemoteControl = 0x6000_6000;

    /// <summary>The LED PWM controller (LEDC).</summary>
    public const uint LedPwm = 0x6000_7000;

    public const uint TimerGroup0 = 0x6000_8000;
    public const uint TimerGroup1 = 0x6000_9000;
    public const uint SystemTimer = 0x6000_A000;
    public const uint Twai0 = 0x6000_B000;
    public const uint I2s = 0x6000_C000;
    public const uint Twai1 = 0x6000_D000;

    /// <summary>The SAR ADC controller (APB_SARADC).</summary>
    public const uint Adc = 0x6000_E000;

    public const uint UsbSerialJtag = 0x6000_F000;

    /// <summary>The interrupt matrix (INTMTX).</summary>
    public const uint InterruptMatrix = 0x6001_0000;

    /// <summary>The Pulse Count Controller (PCNT).</summary>
    public const uint PulseCount = 0x6001_2000;

    /// <summary>The Event Task Matrix (SOC_ETM).</summary>
    public const uint EventTaskMatrix = 0x6001_3000;

    /// <summary>The Motor Control PWM (MCPWM).</summary>
    public const uint MotorControlPwm = 0x6001_4000;

    /// <summary>The Parallel IO Controller (PARL_IO).</summary>
    public const uint ParallelIo = 0x6001_5000;

    public const uint Gdma = 0x6008_0000;
    public const uint Spi2 = 0x6008_1000;
    public const uint Aes = 0x6008_8000;
    public const uint Sha = 0x6008_9000;
    public const uint Rsa = 0x6008_A000;
    public const uint Ecc = 0x6008_B000;

    /// <summary>The RSA Digital Signature peripheral (RSA_DS).</summary>
    public const uint DigitalSignature = 0x6008_C000;

    public const uint Hmac = 0x6008_D000;
    public const uint IoMux = 0x6009_0000;

    /// <summary>The GPIO matrix.</summary>
    public const uint Gpio = 0x6009_1000;

    /// <summary>The HP system registers (HP_SYSREG).</summary>
    public const uint HpSystem = 0x6009_5000;

    /// <summary>The Power/Clock/Reset (PCR) registers: the HP domain's clocks and resets.</summary>
    public const uint PowerClockReset = 0x6009_6000;

    /// <summary>The Trusted Execution Environment registers (TEE).</summary>
    public const uint TrustedExecution = 0x6009_8000;

    /// <summary>The HP Access Permission Management controller (HP_APM).</summary>
    public const uint HpAccessPermission = 0x6009_9000;

    // The low-power blocks (Table 5.3-2), 1 KB each.

    /// <summary>The size of each low-power block.</summary>
    public const uint LowPowerBlockSize = 1 << 10;

    /// <summary>The Power Management Unit (PMU).</summary>
    public const uint PowerManagement = 0x600B_0000;

    /// <summary>The Low-power Clock/Reset registers (LP_CLKRST).</summary>
    public const uint LowPowerClockReset = 0x600B_0400;

    public const uint Efuse = 0x600B_0800;

    /// <summary>The RTC Timer (RTC_TIMER, ESP-IDF's LP_TIMER).</summary>
    public const uint RtcTimer = 0x600B_0C00;

    /// <summary>The Low-power Always-on registers (LP_AON).</summary>
    public const uint LowPowerAlwaysOn = 0x600B_1000;

    public const uint LowPowerUart = 0x600B_1400;
    public const uint LowPowerI2c = 0x600B_1800;

    /// <summary>The RTC Watch Dog Timer (RTC_WDT, ESP-IDF's LP_WDT), with the super watchdog.</summary>
    public const uint RtcWatchdog = 0x600B_1C00;

    /// <summary>The Low-power IO MUX (LP_IO).</summary>
    public const uint LowPowerIoMux = 0x600B_2000;

    /// <summary>The Low-power Peripheral registers (LPPERI).</summary>
    public const uint LowPowerPeripheral = 0x600B_2800;

    /// <summary>The Low-power Analog Peripheral registers (LP_ANA_PERI).</summary>
    public const uint LowPowerAnalogPeripheral = 0x600B_2C00;

    /// <summary>The RISC-V Trace Encoder (TRACE).</summary>
    public const uint Trace = 0x600C_0000;

    public const uint AssistDebug = 0x600C_2000;

    /// <summary>The Interrupt Priority registers (INTPRI): the CPU-to-CPU software interrupts, and the interrupt
    /// controller registers section 1.6.2 names.</summary>
    public const uint InterruptPriority = 0x600C_5000;

    /// <summary>The cache controller (ESP-IDF's EXTMEM), which the manual's Table 5.3-2 does not list.</summary>
    public const uint CacheController = 0x600C_8000;

    /// <summary>The first address after the peripherals (Table 5.3-1: 0x60000000 to 0x600CFFFF).</summary>
    public const uint PeripheralsEnd = 0x600D_0000;
}
