// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: 2.9inch e-Paper Module schematic (Waveshare); TXS0108E data sheet (Texas Instruments, SCES642), sections 7.3.1 and 7.3.5.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// Waveshare's 2.9 inch e-paper module: an <see cref="Ssd1680"/> behind a TXS0108E level shifter and a 3.3 V regulator. RST also
/// switches the module's supply, through a transistor: while it is low the controller lives on the 3.3 V rail's capacitors, so a
/// short pulse resets it and a long one takes its power, and with it the RAMs. Left open, RST is low.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The level shifter's pull-ups while a high passes and while none does, and its switch, for a low.</summary>
    private const double ShifterHighOhms = 4_000, ShifterIdleOhms = 40_000, ShifterLowOhms = 400;

    /// <summary>The supply that Waveshare asks for at least.</summary>
    private const double EpaperLeastVolts = 2.5;

    /// <summary>How long the 3.3 V rail lasts with RST low. A guess: longer than the 5 ms of Waveshare's library, which keeps the RAMs, and
    /// shorter than the 200 ms at which ESPHome says that such modules can fail.</summary>
    private const double EpaperHoldSeconds = 0.050;

    /// <summary>The e-paper modules' controllers, by part id, whose glasses keep their pictures from one run to the next.</summary>
    private readonly Dictionary<string, Ssd1680> epapers = [];

    private void AddEpaper(PartInstance part)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        Node supply = N("VCC"), ground = N("GND");
        var reset = InputSignal(part, "RST");
        var dataCommand = InputPin(part, "DC");
        var controller = new Ssd1680(InputPin(part, "CS"), dataCommand, reset, () => Time) { Powered = false };
        if (Remembered(part, controller.Glass.SavedBytes) is { } picture) controller.Glass.Restore(picture);
        epapers[part.Id] = controller;
        behaviors[part.Id] = controller;

        // R35 and the base of Q32, which switches the supply.
        const double BaseVolts = 0.7, BaseOhms = 1_000;
        Network.Add(new Diode(N("RST"), ground, BaseVolts, BaseOhms));

        Driver busy = Network.Add(new Driver(N("BUSY"))), data = Network.Add(new Driver(N("DIN")));
        var inputs = new[] { "CLK", "CS", "DC" }.Select(pin => Network.Add(new Driver(N(pin)))).ToArray();
        bool? sent = null;
        void Pass(Driver pin, bool high)
        {
            if (high) pin.Drive(supply.Volts, ShifterHighOhms);
            else pin.Drive(ground.Volts, ShifterLowOhms);
        }
        void DriveOutputs()
        {
            if (!controller.Powered)
            {
                foreach (var pin in inputs.Append(busy).Append(data)) pin.Release();
                return;
            }
            Pass(busy, controller.Busy);
            foreach (var pin in inputs) pin.Drive(supply.Volts, ShifterIdleOhms);
            if (sent is { } high) Pass(data, high);
            else data.Drive(supply.Volts, ShifterIdleOhms);
        }

        var mosi = InputSignal(part, "DIN");
        var slave = new SpiSlave(controller, () => mosi.Level, level =>
        {
            sent = level;
            DriveOutputs();
        });
        InputSignal(part, "CS").Changed += _ => slave.SelectChanged();
        dataCommand.DriveChanged += _ => slave.AnswerChanged();
        InputSignal(part, "CLK").Changed += signal => slave.ClockChanged(signal.Level);

        var apply = RunAtItsTimes(controller, DriveOutputs);
        bool emptying = false;
        double emptiesAt = 0;
        bool Supplied() => reset.Level && EpaperLeastVolts <= supply.Volts - ground.Volts;
        void SupplyChanged()
        {
            if (Supplied())
            {
                controller.SupplyVolts = Math.Min(RegulatorVolts, supply.Volts - ground.Volts);
                controller.Powered = true;
                emptying = false;
            }
            else if (controller.Powered && !emptying)
            {
                emptying = true;
                double emptyAt = Time + EpaperHoldSeconds;
                emptiesAt = emptyAt;
                After(EpaperHoldSeconds, () =>
                {
                    if (emptying && emptyAt == emptiesAt) controller.Powered = false;
                });
            }
            apply();
        }
        reset.Changed += _ => SupplyChanged();
        supply.Changed += _ => SupplyChanged();
        analogUpdates.Add(SupplyChanged);
    }
}
