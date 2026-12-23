// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: the GDB manual, appendix "Target Descriptions" (the format, the regnum attribute, and the RISC-V features
// org.gnu.gdb.riscv.cpu, org.gnu.gdb.riscv.csr, and org.gnu.gdb.riscv.virtual); GDB's RISC-V register numbers (x0 to
// x31 are 0 to 31, the PC 32, the floating-point registers 33 to 64, CSR n 65 + n, and priv 65 + 4096); OpenOCD's
// RISC-V target (the registers of its 'g' packet: x0 to x31 and the PC); Espressif's OpenOCD, tcl/target/esp32c3.cfg
// (the names it gives the ESP32-C3's own CSRs with "riscv expose_csrs") and tcl/target/esp_common.cfg (its halted
// event disables the watchdogs); GDB's features/riscv/32bit-cpu.xml (the register types).

using System.Globalization;
using System.Text;
using UBoardSim.Debug;
using UBoardSim.RiscV;

namespace UBoardSim.Core.Debugging;

/// <summary>
/// GDB's remote serial protocol for a chip of RV32 cores (an ESP32-C3, an ESP32-C6, or an RP2350 with its Hazard3s), without the transport (see
/// <see cref="MultiCoreGdbStub"/>). The target description numbers the registers as GDB does for RISC-V: x0 to x31
/// (with their ABI names zero, ra, sp, and so on) 0 to 31 and the PC 32 in org.gnu.gdb.riscv.cpu; each CSR the core
/// has, n, at 65 + n in org.gnu.gdb.riscv.csr; and the privilege level, priv, at 4161 in org.gnu.gdb.riscv.virtual.
/// The 'g' packet holds x0 to x31 and the PC, as OpenOCD's does; 'p' and 'P' reach the CSRs and priv. The cores have no
/// floating-point registers. A CSR is named as RISC-V names it, or by the names the stub is given for a chip's own
/// CSRs, or otherwise csr and its number in decimal, as OpenOCD names a CSR it has no name for. Writing a read-only
/// CSR, or priv, fails. At each halt the chip's watchdogs are disabled, as Espressif's OpenOCD disables them. "monitor
/// reset" leaves the chip halted at its reset vector.
/// </summary>
public sealed class RiscVGdbStub : MultiCoreGdbStub
{
    /// <summary>The registers of the 'g' packet: x0 to x31 and the PC.</summary>
    private const int PacketRegisters = 33;

    /// <summary>GDB's number for priv, the privilege level.</summary>
    public const int PrivilegeRegister = RiscVCpu.GdbCsrBase + 4096;

    /// <summary>The ESP32-C3's own CSRs, by the names Espressif's OpenOCD gives them, with ustatus and tcontrol, which
    /// the core also has.</summary>
    public static readonly IReadOnlyDictionary<int, string> Esp32C3CsrNames = new Dictionary<int, string>
    {
        [0x000] = "ustatus", [0x7A5] = "tcontrol", [0x7E0] = "mpcer", [0x7E1] = "mpcmr", [0x7E2] = "mpccr",
        [0x803] = "cpu_gpio_oen", [0x804] = "cpu_gpio_in", [0x805] = "cpu_gpio_out",
    };

    /// <summary>The ESP32-C6 HP core's own CSRs: the ESP32-C3's, the user trap CSRs, and the PMA checker's pma_cfg0 to
    /// 15 and pma_addr0 to 15, by the names of the ESP32-C6 Technical Reference Manual's section 1.5.1 (Espressif's
    /// OpenOCD names are not checked against them).</summary>
    public static readonly IReadOnlyDictionary<int, string> Esp32C6CsrNames = Esp32C3CsrNames
        .Concat(new Dictionary<int, string>
        {
            [0x004] = "uie", [0x005] = "utvec", [0x040] = "uscratch", [0x041] = "uepc", [0x042] = "ucause",
            [0x044] = "uip",
        })
        .Concat(Enumerable.Range(0, 16).Select(n => KeyValuePair.Create(0xBC0 + n, $"pma_cfg{n}")))
        .Concat(Enumerable.Range(0, 16).Select(n => KeyValuePair.Create(0xBD0 + n, $"pma_addr{n}")))
        .ToDictionary();

    /// <summary>The RP2350's Hazard3 cores' own CSRs, by the names of the RP2350 Datasheet's section 3.8.9.</summary>
    public static readonly IReadOnlyDictionary<int, string> Hazard3CsrNames = new Dictionary<int, string>
    {
        [Hazard3Pmp.Pmpcfgm0] = "pmpcfgm0", [Hazard3InterruptController.Meiea] = "meiea",
        [Hazard3InterruptController.Meipa] = "meipa", [Hazard3InterruptController.Meifa] = "meifa",
        [Hazard3InterruptController.Meipra] = "meipra", [Hazard3InterruptController.Meinext] = "meinext",
        [Hazard3InterruptController.Meicontext] = "meicontext", [Hazard3Csrs.Msleep] = "msleep",
        [Hazard3Csrs.Menvcfg] = "menvcfg", [Hazard3Csrs.Menvcfgh] = "menvcfgh", [Hazard3Csrs.Tselect] = "tselect",
        [Hazard3Csrs.Tdata1] = "tdata1", [Hazard3Csrs.Tdata2] = "tdata2", [Hazard3Csrs.Tinfo] = "tinfo",
        [Hazard3Csrs.Tcontrol] = "tcontrol",
    };

    private static readonly string[] AbiNames =
    [
        "zero", "ra", "sp", "gp", "tp", "t0", "t1", "t2", "fp", "s1", "a0", "a1", "a2", "a3", "a4", "a5", "a6", "a7",
        "s2", "s3", "s4", "s5", "s6", "s7", "s8", "s9", "s10", "s11", "t3", "t4", "t5", "t6",
    ];

    private readonly IRiscVDebugTarget target;
    private readonly HashSet<int> csrs;
    private readonly string description;

    /// <param name="target">The chip.</param>
    /// <param name="csrNames">Names for the chip's own CSRs (for the ESP32-C3, <see cref="Esp32C3CsrNames"/>; for the
    /// ESP32-C6, <see cref="Esp32C6CsrNames"/>; for the RP2350, <see cref="Hazard3CsrNames"/>); null for none.</param>
    public RiscVGdbStub(IRiscVDebugTarget target, IReadOnlyDictionary<int, string>? csrNames = null)
    {
        this.target = target;
        var core = target.DebugCores[0];
        csrs = Enumerable.Range(0, 4096).Where(core.CsrExists).ToHashSet();
        description = Describe(csrs.Order(), csrNames ?? new Dictionary<int, string>());
    }

    private static string Describe(IEnumerable<int> csrNumbers, IReadOnlyDictionary<int, string> csrNames)
    {
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\"?>\n<!DOCTYPE target SYSTEM \"gdb-target.dtd\">\n<target version=\"1.0\">\n");
        text.Append("<architecture>riscv:rv32</architecture>\n<feature name=\"org.gnu.gdb.riscv.cpu\">\n");
        for (int register = 0; AbiNames.Length > register; ++register)
        {
            string type = register switch
            {
                1 => " type=\"code_ptr\"",
                2 or 3 or 4 => " type=\"data_ptr\"",
                _ => "",
            };
            text.Append(CultureInfo.InvariantCulture,
                $"<reg name=\"{AbiNames[register]}\" bitsize=\"32\" regnum=\"{register}\"{type}/>\n");
        }
        text.Append(CultureInfo.InvariantCulture,
            $"<reg name=\"pc\" bitsize=\"32\" regnum=\"{RiscVCpu.GdbPcRegister}\" type=\"code_ptr\"/>\n");
        text.Append("</feature>\n<feature name=\"org.gnu.gdb.riscv.csr\">\n");
        foreach (int number in csrNumbers)
        {
            int regnum = RiscVCpu.GdbCsrBase + number;
            text.Append(CultureInfo.InvariantCulture,
                $"<reg name=\"{CsrName(number, csrNames)}\" bitsize=\"32\" regnum=\"{regnum}\"/>\n");
        }
        text.Append("</feature>\n<feature name=\"org.gnu.gdb.riscv.virtual\">\n");
        text.Append(CultureInfo.InvariantCulture,
            $"<reg name=\"priv\" bitsize=\"8\" regnum=\"{PrivilegeRegister}\"/>\n");
        text.Append("</feature>\n</target>\n");
        return text.ToString();
    }

    private static string CsrName(int number, IReadOnlyDictionary<int, string> csrNames)
    {
        if (csrNames.TryGetValue(number, out string? name))
        {
            return name;
        }
        string standard = RiscVDisassembler.CsrName(number);
        return standard.StartsWith("0x", StringComparison.Ordinal)
            ? "csr" + number.ToString(CultureInfo.InvariantCulture)
            : standard;
    }

    protected override CoreExecutionControl Execution => target.Execution;

    protected override int RegisterCount => PacketRegisters;

    protected override string TargetDescription => description;

    protected override bool HasRegister(int index) =>
        (0 <= index && PacketRegisters > index) || PrivilegeRegister == index
        || csrs.Contains(index - RiscVCpu.GdbCsrBase);

    protected override byte[] ReadRegister(int core, int index)
    {
        var cpu = target.DebugCores[core];
        if (PrivilegeRegister == index)
        {
            return [(byte)cpu.Privilege];
        }
        return BitConverter.GetBytes(cpu.ReadGdbRegister(index) ?? 0);
    }

    protected override bool WriteRegister(int core, int index, byte[] value)
    {
        if (PrivilegeRegister == index || 4 > value.Length)
        {
            return false;
        }
        return target.DebugCores[core].WriteGdbRegister(index, BitConverter.ToUInt32(value, 0));
    }

    protected override uint GetPc(int core) => target.DebugCores[core].Pc;

    protected override void SetPc(int core, uint value) => target.DebugCores[core].Pc = value;

    protected override byte? DebugRead(uint address) => target.DebugRead(address);

    protected override bool DebugWrite(uint address, byte value) => target.DebugWrite(address, value);

    protected override void DebugReset() => target.DebugReset();

    /// <summary>Disables the watchdogs, as Espressif's OpenOCD does.</summary>
    protected override void OnHalted() => target.DisableWatchdogs();
}
