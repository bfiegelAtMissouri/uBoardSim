// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Winbond W25Q32JV datasheet, sections 6 to 9.

using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Rp2040.Peripherals;
using ISpiDevice = UBoardSim.Components.ISpiDevice;

namespace UBoardSim.Circuit.Simulation;

/// <summary>A W25Q flash on any microcontroller's SPI pins. One on a bare chip's own flash pins (a virtual DIP's) is that chip's program
/// memory instead (WireBareRp, WireBareEsp).</summary>
public sealed partial class CircuitSimulation
{
    private const double FlashLowestVolts = 2.7, FlashHighestVolts = 4.6, PicosecondsPerSecond = 1e12;

    private readonly Dictionary<string, QspiFlash> spiFlashes = [];

    private void AddSpiFlash(PartInstance part)
    {
        if (Project.Parts.Any(chip => VirtualDips.Is(chip.Type) && part == FlashOf(chip))) return;
        Node supply = NodeOf(new PinRef(part.Id, "VCC")), ground = NodeOf(new PinRef(part.Id, "GND"));
        var flash = new QspiFlash(FlashBytes(part)) { Connected = false, TimePicoseconds = () => (ulong)(Time * PicosecondsPerSecond) };
        Remembered(part, flash.Data.Length)?.CopyTo(flash.Data, 0);
        spiFlashes[part.Id] = flash;

        void Update()
        {
            bool powered = FlashLowestVolts <= supply.Volts - ground.Volts;
            if (powered == flash.Connected) return;
            if (!powered) flash.PowerOff();
            flash.Connected = powered;
        }

        supply.Changed += _ => Update();
        ground.Changed += _ => Update();
        // A command starts with a falling edge of /CS, so one that is low when the supply comes up starts none.
        InputSignal(part, "/CS").Changed += select =>
        {
            if (select.Level) flash.Deselect();
            else flash.Select();
        };
        AddSpi(part, new SpiFlashDevice(flash), "DI", "CLK", "/CS", "DO");
        analogUpdates.Add(() =>
        {
            Update();
            double volts = supply.Volts - ground.Volts;
            if (FlashHighestVolts < volts) Warnings.Add($"{part.Id}: {volts:0.##} V on VCC would damage a real W25Q flash. Give it 3.3 V.");
            else if (!flash.Connected) Warnings.Add($"{part.Id}: the flash has no 3.3 V between VCC and GND, so it does not answer.");
        });
    }

    private sealed class SpiFlashDevice(QspiFlash flash) : ISpiDevice
    {
        public bool Selected => flash.Selected;

        public byte? Outgoing => flash.Outgoing;

        public void Receive(byte mosi) => flash.Receive(mosi);
    }
}
