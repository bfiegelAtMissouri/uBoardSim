// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

public sealed partial class CircuitSimulation
{
    /// <summary>The thresholds an SPI part reads its inputs with: low at 1.0 V or less, high at 2.3 V or more, so
    /// 3.3 V and 5 V signals both work.</summary>
    private static readonly LogicFamily SpiInputs = new("SPI", 1.0, 2.3);

    /// <summary>A part's input pin as a digital pin that reads its net.</summary>
    private IDigitalPin InputPin(PartInstance part, string pin) =>
        new NetInputPin($"{part.Id}.{pin}", SpiInputs.Input(NodeOf(new PinRef(part.Id, pin))));

    /// <summary>A part's input pin as a signal.</summary>
    private DigitalSignal InputSignal(PartInstance part, string pin) =>
        SpiInputs.Input(NodeOf(new PinRef(part.Id, pin)));

    /// <summary>
    /// Puts an SPI part's device on its wires, whatever drives them: a microcontroller's SPI peripheral, a program that
    /// drives the pins itself, or another chip. <paramref name="misoPin"/> is null for a part without one.
    /// </summary>
    private void AddSpi(PartInstance part, ISpiDevice device, string mosiPin, string sckPin, string selectPin, string? misoPin)
    {
        var data = InputSignal(part, mosiPin);
        var miso = null == misoPin ? null : Network.Add(new Driver(NodeOf(new PinRef(part.Id, misoPin))));
        var slave = new SpiSlave(device, () => data.Level, level =>
        {
            if (level is { } high)
            {
                miso?.Drive(high ? SpiOutputVolts : 0, SpiOutputOhms);
            }
            else
            {
                miso?.Release();
            }
        });
        InputSignal(part, selectPin).Changed += _ => slave.SelectChanged();
        InputSignal(part, sckPin).Changed += signal => slave.ClockChanged(signal.Level);
    }

    /// <summary>What an SPI part drives on MISO: the modules are 3.3 V chips, whatever their supply pin takes.</summary>
    private const double SpiOutputVolts = 3.3, SpiOutputOhms = 50;

    /// <summary>A part's pin seen as a digital pin: its level is its net's, through <paramref name="signal"/>.</summary>
    private sealed class NetInputPin : IDigitalPin
    {
        public NetInputPin(string name, DigitalSignal signal)
        {
            Name = name;
            Signal = signal;
            signal.Changed += _ => DriveChanged?.Invoke(this);
        }

        public string Name { get; }

        public DigitalSignal Signal { get; }

        public PinDrive Drive => Signal.Level ? PinDrive.High : PinDrive.Low;

        public event Action<IDigitalPin>? DriveChanged;

        public void Apply(bool high)
        {
        }
    }
}
