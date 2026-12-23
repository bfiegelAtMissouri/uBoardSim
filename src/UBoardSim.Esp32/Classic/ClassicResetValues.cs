// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// From ESP-IDF v5.5 components/soc/esp32/register/soc: syscon_reg.h, uhci_reg.h, and sdio_hinf_reg.h, sdio_slc_host_reg.h, and
// sdio_slc_reg.h.

namespace UBoardSim.Esp32.Classic;

/// <summary>The nonzero reset values of the classic ESP32's blocks that are register memory, as offsets and values.</summary>
static class ClassicResetValues
{
    /// <summary>SYSCON (0x3FF66000): the clocks' REF_TICK dividers and the digital ADC controller's pattern tables, and DATE with
    /// bit 31, which ESP-IDF reads as part of the chip revision, set as on a revision 3 chip.</summary>
    public static readonly (uint, uint)[] Syscon =
    [
        (0x00, 0x2000), (0x04, 0x27), (0x08, 0x4F), (0x0C, 0xB), (0x10, 0x7F_8240), (0x14, 0x1FE), (0x18, 0x0208_FF08),
        .. Enumerable.Range(7, 8).Select(word => (4 * (uint)word, 0x0F0F_0F0Fu)), (0x3C, 0x63), (0x7C, 0x9604_2000),
    ];

    /// <summary>The SDIO slave's link controller (0x3FF58000).</summary>
    public static readonly (uint, uint)[] Slc =
    [
        (0x00, 0xFF3C_FF30), (0x24, 0x2_0002), (0x30, 0x2_0002), (0x60, 0x30_0078), (0x74, 0xA_7720), (0x98, 0x101B_101A), (0xD8, 0x80),
        (0x114, 0x509), (0x118, 0x3FF), (0x138, 0x5400), (0x1F8, 0x1602_2500), (0x1FC, 0x100),
    ];

    static readonly (uint, uint)[] Uhci =
    [
        (0x00, 0x37_0100), (0x14, 2), (0x1C, 2), (0x28, 0x10_0000), (0x2C, 0x33), (0x64, 0x33), (0x68, 0x81_0810), (0xB0, 0xDC_DBC0),
        (0xB4, 0xDD_DBDB), (0xB8, 0xDE_DB11), (0xBC, 0xDF_DB13), (0xC0, 0x80), (0xFC, 0x1604_1001),
    ];

    static readonly (uint, uint)[] SlaveInterface =
    [
        (0x00, 0x2222_6666), (0x04, 0x0111_0011), (0x1C, 0x2_0000), .. Enumerable.Range(8, 8).Select(word => (4 * (uint)word, 0xFFFF_FFFFu)),
        (0x40, 0x3333_6666), (0xFC, 0x1503_0200),
    ];

    static readonly (uint, uint)[] SlaveHost =
        [(0x20, 1), (0x78, 0xC0), (0x7C, 0x1FF), (0x10C, 0x3_C044), (0x110, 0x3_C1E0), (0x178, 0x1602_2500), (0x17C, 0x600)];

    /// <summary>Those of the block at address bits 12 to 19 of <paramref name="block"/> that has no model: HINF, UHCI1, UHCI0, and
    /// SLCHOST.</summary>
    public static (uint, uint)[] Of(uint block) => block switch
    {
        0x4B => SlaveInterface, 0x4C or 0x54 => Uhci, 0x55 => SlaveHost, _ => [],
    };
}
