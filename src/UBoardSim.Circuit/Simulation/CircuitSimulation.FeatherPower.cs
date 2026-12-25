// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: Adafruit's schematics of the Feather ESP32-S3 TFT and Reverse TFT; the data sheets named in CircuitSimulation.Power.cs.

using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// A Feather's power: its USB cable, which can be pulled out; its battery, on the JST connector or the BAT pin, which USB charges and
/// which feeds the 3.3 V regulator without USB; and the EN pin, which turns the regulator off.
/// </summary>
public sealed partial class CircuitSimulation
{
    private const double DiodeDropVolts = 0.3, RegulatorDropVolts = 0.05, LeastRegulatorInputVolts = 2.5;
    private const double EnableOnVolts = 1.5, EnableOffVolts = 0.4, EnablePullUpOhms = 100_000, ChargeProgramOhms = 5_100;

    private readonly Dictionary<string, UsbCable> boardCables = [];
    private readonly HashSet<string> unpoweredBoards = [];

    /// <summary>The USB cables of the Feathers, by part id.</summary>
    public IReadOnlyDictionary<string, UsbCable> BoardCables => boardCables;

    /// <summary>Whether a board has its 3.3 V: false for a Feather without USB and a battery.</summary>
    public bool HasPower(string id) => !unpoweredBoards.Contains(id);

    /// <summary>Whether another part of the design supplies a board's pin with a voltage of its own.</summary>
    private bool SuppliedFromOutside(PinRef pin) => Netlist.NetOf(pin).Pins.Any(other => pin.Part != other.Part && Project.TryPart(other.Part) is { } part
        && ("dc-supply" == part.Type || UsbConnector == part.Type || BoardKinds.PowersDesign(part.Type) || PicoParts.IsPico(part.Type)
            || (EspParts.IsEsp(part.Type) && EspParts.Supplies(part.Type).Any(supply => other.Pin == supply.Pin))
            || (Analog.AnalogCatalog.IsAnalog(part.Type) && "OUT" == other.Pin)));

    private void PowerFeather(PartInstance part, FeatherInCircuit esp, FeatherSession session)
    {
        PinRef usbPin = new(part.Id, "USB"), batteryPin = new(part.Id, "BAT"), enablePin = new(part.Id, "EN"), railPin = new(part.Id, "3V");
        Node usb = NodeOf(usbPin), battery = NodeOf(batteryPin), enable = NodeOf(enablePin), rail = NodeOf(railPin), ground = NodeOf(new PinRef(part.Id, "GND"));
        bool usbFromOutside = SuppliedFromOutside(usbPin), railFromOutside = SuppliedFromOutside(railPin) || SuppliedFromOutside(new PinRef(part.Id, "3V_2"));
        bool hasBattery = IsWired(batteryPin), enableWired = IsWired(enablePin);
        var cells = Project.Parts.Where(other => LithiumBattery == other.Type && battery == NodeOf(new PinRef(other.Id, "+"))).ToList();
        var enablePullUp = enableWired ? Network.Add(new Driver(enable)) : null;
        LithiumCharger? charger = null;
        if (hasBattery)
        {
            // Its resistor sets 200 mA.
            Node program = Network.AddNode($"{part.Id} PROG"), status = Network.AddNode($"{part.Id} CHG");
            Network.Add(new Conductance(program, ground, ChargeProgramOhms));
            charger = new LithiumCharger(Network, usb, ground, battery, program, status);
            analogUpdates.Add(charger.Update);
        }
        bool enabled = true, attached = true, updating = false;

        void Update()
        {
            if (updating) return;
            updating = true;
            bool cable = boardCables[part.Id].PluggedIn;
            if (!usbFromOutside) Network.MoveSupply(usb, cable ? UsbVolts : 0);
            double input = Math.Max(usb.Volts - DiodeDropVolts, hasBattery ? battery.Volts : 0) - ground.Volts;
            enablePullUp?.Drive(ground.Volts + input, EnablePullUpOhms);
            if (enableWired) enabled = (enabled ? EnableOffVolts : EnableOnVolts) < enable.Volts - ground.Volts;
            bool on = enabled && LeastRegulatorInputVolts <= input;
            if (!railFromOutside) Network.MoveSupply(rail, on ? Math.Min(Xiao3V3Volts, input - RegulatorDropVolts) : 0);
            bool powered = on || railFromOutside;
            if (powered) unpoweredBoards.Remove(part.Id);
            else unpoweredBoards.Add(part.Id);
            esp.Supply(powered, rail.Volts);
            esp.HoldInReset(!powered);
            if (attached != (cable && powered))
            {
                attached = !attached;
                if (attached) session.Board.PlugIn(session.Computer);
                else session.Board.Unplug();
            }
            charger?.Update();
            if (hasBattery) session.Board.Battery.CellVoltage = battery.Volts - ground.Volts;
            if (0 < cells.Count && behaviors.TryGetValue(cells[0].Id, out var cell)) session.Board.Battery.StateOfCharge = ((LithiumCell)cell).Get(0);
            updating = false;
        }

        boardCables[part.Id] = new UsbCable(UsbCableIn(part), Update);
        if (hasBattery) battery.Changed += _ => Update();
        if (enableWired) enable.Changed += _ => Update();
        analogUpdates.Add(() =>
        {
            Update();
            Network.SolveAll();
            Update();
            if (HasPower(part.Id)) return;
            Warnings.Add(enabled
                ? $"{part.Id}: its USB cable is out and it has no battery, so it is off. Click its USB connector to plug the cable in, or drag from a battery's JST plug to its JST socket."
                : $"{part.Id}: EN is low, which turns the board's 3.3 V off.");
        });
    }
}
