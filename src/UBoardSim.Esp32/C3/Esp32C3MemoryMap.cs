// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 3 (System and Memory): section 3.3.1
// (address mapping), Table 3.3-1 (internal memory), Table 3.3-2 (external memory), and Table 3.3-3
// (modules/peripherals); chapter 1, Table 1.3-1 (the CPU's address map).

namespace UBoardSim.Esp32.C3;

/// <summary>
/// The ESP32-C3's address map, which <see cref="Esp32C3Bus"/> and <see cref="Esp32C3Peripherals"/> follow. Each region
/// is given by its first address and its size in bytes. The ranges are those of the Technical Reference Manual, except
/// the eFuse controller's (see <see cref="Efuse"/>); the manual's note that some memory is reachable only when the
/// Permission Control module allows it is not modeled.
/// </summary>
public static class Esp32C3MemoryMap
{
    // Internal memory (Table 3.3-1). Internal ROM 1 and Internal SRAM 1 appear on both buses: the same byte is at
    // the same offset from each bus's first address.

    /// <summary>Internal ROM 0 on the instruction bus: 256 KB.</summary>
    public const uint InternalRom0 = 0x4000_0000, InternalRom0Size = 256 << 10;

    /// <summary>Internal ROM 1 on the instruction bus: 128 KB.</summary>
    public const uint InternalRom1Instruction = 0x4004_0000, InternalRom1Size = 128 << 10;

    /// <summary>Internal ROM 1 on the data bus.</summary>
    public const uint InternalRom1Data = 0x3FF0_0000;

    /// <summary>Internal SRAM 0 on the instruction bus: 16 KB, which the cache can take for itself.</summary>
    public const uint InternalSram0 = 0x4037_C000, InternalSram0Size = 16 << 10;

    /// <summary>Internal SRAM 1 on the instruction bus: 384 KB.</summary>
    public const uint InternalSram1Instruction = 0x4038_0000, InternalSram1Size = 384 << 10;

    /// <summary>Internal SRAM 1 on the data bus, which GDMA also uses (section 3.3.4).</summary>
    public const uint InternalSram1Data = 0x3FC8_0000;

    /// <summary>RTC FAST memory on both buses: 8 KB, kept through deep sleep.</summary>
    public const uint RtcFastMemory = 0x5000_0000, RtcFastMemorySize = 8 << 10;

    // External memory through the cache (Table 3.3-2): flash mapped in 64 KB blocks by the MMU.

    /// <summary>The cache on the data bus (read-only): 8 MB.</summary>
    public const uint CacheData = 0x3C00_0000, CacheSize = 8 << 20;

    /// <summary>The cache on the instruction bus: 8 MB.</summary>
    public const uint CacheInstruction = 0x4200_0000;

    /// <summary>The size of a block the MMU maps.</summary>
    public const uint MmuPageSize = 64 << 10;

    /// <summary>The debug module's address range (Table 1.3-1): 0x20000000 to 0x27FFFFFF.</summary>
    public const uint DebugModule = 0x2000_0000, DebugModuleSize = 0x0800_0000;

    // Modules and peripherals (Table 3.3-3), each 4 KB, shared by the data and instruction buses (section 3.3.5).

    /// <summary>The size of each peripheral's register block.</summary>
    public const uint PeripheralSize = 4 << 10;

    public const uint Uart0 = 0x6000_0000;
    public const uint Spi1 = 0x6000_2000;
    public const uint Spi0 = 0x6000_3000;
    public const uint Gpio = 0x6000_4000;

    /// <summary>Low-Power Management (the RTC control registers).</summary>
    public const uint LowPowerManagement = 0x6000_8000;

    public const uint IoMux = 0x6000_9000;
    public const uint Uart1 = 0x6001_0000;
    public const uint I2c = 0x6001_3000;
    public const uint Uhci0 = 0x6001_4000;

    /// <summary>The Remote Control Peripheral (RMT).</summary>
    public const uint RemoteControl = 0x6001_6000;

    /// <summary>The LED PWM controller (LEDC).</summary>
    public const uint LedPwm = 0x6001_9000;

    /// <summary>The eFuse controller where the mask ROM and ESP-IDF reach it: in the second half of the Low-Power
    /// Management block. Table 3.3-3 gives 0x6001A000 (<see cref="EfuseInManual"/>), which neither uses.</summary>
    public const uint Efuse = 0x6000_8800;

    /// <summary>The eFuse controller's address in Table 3.3-3.</summary>
    public const uint EfuseInManual = 0x6001_A000;
    public const uint TimerGroup0 = 0x6001_F000;
    public const uint TimerGroup1 = 0x6002_0000;
    public const uint SystemTimer = 0x6002_3000;
    public const uint Spi2 = 0x6002_4000;
    public const uint Syscon = 0x6002_6000;

    /// <summary>The Two-wire Automotive Interface (TWAI).</summary>
    public const uint Twai = 0x6002_B000;

    public const uint I2s = 0x6002_D000;
    public const uint Aes = 0x6003_A000;
    public const uint Sha = 0x6003_B000;
    public const uint Rsa = 0x6003_C000;

    /// <summary>The RSA Digital Signature peripheral (RSA_DS).</summary>
    public const uint DigitalSignature = 0x6003_D000;

    public const uint Hmac = 0x6003_E000;
    public const uint Gdma = 0x6003_F000;

    /// <summary>The ADC controller (APB_SARADC).</summary>
    public const uint Adc = 0x6004_0000;

    public const uint UsbSerialJtag = 0x6004_3000;

    /// <summary>The system registers (SYSTEM: clocks, resets, and peripheral enables).</summary>
    public const uint SystemRegisters = 0x600C_0000;

    /// <summary>The Permission Control (PMS) registers.</summary>
    public const uint PermissionControl = 0x600C_1000;

    /// <summary>The interrupt matrix, which also holds the CPU interrupt controller's enable, type, priority,
    /// threshold, and clear registers (section 1.5).</summary>
    public const uint InterruptMatrix = 0x600C_2000;

    /// <summary>External Memory Encryption and Decryption.</summary>
    public const uint ExternalMemoryEncryption = 0x600C_C000;

    public const uint AssistDebug = 0x600C_E000;
    public const uint WorldController = 0x600D_0000;

    /// <summary>The first address after the peripherals (section 3.3.5: 0x60000000 to 0x600D0FFF).</summary>
    public const uint PeripheralsEnd = 0x600D_1000;
}
