// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>The I/O ports of the chip a CPU is in, kept in its <see cref="AvrCpu.ChipState"/>.</summary>
public static class AvrCpuPorts
{
    private sealed class PortSet
    {
        public readonly List<AvrIoPort> All = [];
        public readonly Dictionary<int, AvrIoPort> ByAddress = [];
    }

    private static PortSet Of(AvrCpu cpu) => (PortSet)(cpu.ChipState ??= new PortSet());

    extension(AvrCpu cpu)
    {
        /// <summary>The I/O ports, in the order they were made.</summary>
        public List<AvrIoPort> GpioPorts => Of(cpu).All;

        /// <summary>The I/O ports by the data-space address of their PORT register.</summary>
        public Dictionary<int, AvrIoPort> GpioByPort => Of(cpu).ByAddress;
    }
}
