// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>What a chip's peripherals find around the core they are given.</summary>
public static class AvrCpuPorts
{
    extension(AvrCpu cpu)
    {
        /// <summary>The chip's data space, with its registers.</summary>
        public AvrDataSpace Io => (AvrDataSpace)cpu.Bus;

        /// <summary>The I/O ports, in the order they were made.</summary>
        public List<AvrIoPort> GpioPorts => cpu.Io.Ports;

        /// <summary>The I/O ports by the data-space address of their PORT register.</summary>
        public Dictionary<int, AvrIoPort> GpioByPort => cpu.Io.PortsByAddress;
    }
}
