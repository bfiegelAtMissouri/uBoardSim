// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The 68HC11's serial port (SCI) with a terminal on it, and the voltages on port E's pins.</summary>
public sealed partial class Hc11Processor
{
    private static readonly AnalogInput[] InputList =
        [.. Enumerable.Range(0, 8).Select(pin => new AnalogInput($"PE{pin}", Hc11Peripherals.AnalogName, IoPorts.SupplyVolts))];

    private SerialPort? serial;

    public IReadOnlyList<AnalogInput> AnalogInputs => Hc11Behavior.Wookie == Simulator.Behavior ? [] : InputList;

    public double AnalogVoltage(int input) => Simulator.Ports.AnalogVoltage(input);

    public void SetAnalogVoltage(int input, double volts) => Simulator.Ports.SetAnalogVoltage(input, volts, (long)Simulator.Cpu.Cycles);

    private sealed class SerialPort(Hc11Processor processor) : ISerialPort
    {
        private IoPorts Ports => processor.Simulator.Ports;

        public string Name => "SCI: TxD is PD1, and RxD is PD0";

        public string Settings
        {
            get
            {
                string directions = (Ports.SciSends, Ports.SciReceives) switch
                {
                    (true, true) => "Transmitter and receiver on",
                    (true, false) => "Transmitter on, receiver off",
                    (false, true) => "Transmitter off, receiver on",
                    _ => "",
                };
                return "" == directions ? "The program has not turned the port on (TE and RE in SCCR2)."
                    : FormattableString.Invariant($"{directions}, {processor.ClockHz / Ports.SciBitCycles:N0} baud, {Ports.SciDataBits}N1");
            }
        }

        public IReadOnlyList<byte> Sent => Ports.Sent;

        public string? Send(IReadOnlyList<byte> bytes)
        {
            if (null == processor.Program) return "Assemble the program first.";
            if (!Ports.SciReceives && 0 < processor.InstructionCount) return "The program has not turned the receiver on (RE in SCCR2).";
            Ports.Type(bytes);
            return null;
        }
    }
}
