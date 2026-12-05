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
    /// The SPI bus a part's device joins. When a microcontroller's SPI MOSI and SCK pins share nets with the part's
    /// <paramref name="mosiPin"/> and <paramref name="sckPin"/>, each byte that its SPI peripheral sends reaches the
    /// device, and the device's answer reaches the peripheral when <paramref name="misoPin"/> shares a net with its MISO
    /// pin. The bus also watches the part's SCK, MOSI, and (when given) chip select wires: on each rising edge of SCK
    /// while chip select is low (SPI mode 0), it takes the bit on MOSI, most significant first, and gives each 8 bits
    /// to the device as a byte, so a program that drives the pins itself (shiftOut, software SPI) works too; the bit
    /// count starts over when chip select falls. The 8 clock edges that the SPI peripheral itself puts on the pins
    /// after a byte it sent are skipped, as that byte has already arrived. A device answers on MISO only through a
    /// microcontroller's SPI.
    /// </summary>
    private ISpiBus PartSpi(PartInstance part, string mosiPin, string sckPin, string? selectPin, string? misoPin)
    {
        var bus = new CircuitSpiBus();
        foreach (var (id, board) in Boards)
        {
            string type = Project.Part(id).Type;
            var (mosi, sck) = BoardKinds.SpiPins(type);
            bool Joined(string partPin, string boardPin) => Netlist.Connected(new PinRef(part.Id, partPin),
                new PinRef(id, BoardKinds.PartPin(type, boardPin)));
            if (null != board.SpiBus && Joined(mosiPin, mosi) && Joined(sckPin, sck))
            {
                bus.Boards.Add((board.SpiBus, null != misoPin && Joined(misoPin, BoardKinds.MisoPin(type))));
            }
        }
        var clock = InputSignal(part, sckPin);
        var data = InputSignal(part, mosiPin);
        var select = null == selectPin ? null : InputSignal(part, selectPin);
        int bits = 0, value = 0;
        if (null != select)
        {
            select.Changed += signal =>
            {
                if (!signal.Level)
                {
                    bits = 0;
                    value = 0;
                }
            };
        }
        clock.Changed += signal =>
        {
            if (!signal.Level || (null != select && select.Level))
            {
                return;
            }
            if (0 < bus.PeripheralBits)
            {
                --bus.PeripheralBits;
                return;
            }
            value = value << 1 | (data.Level ? 1 : 0);
            if (8 == ++bits)
            {
                bits = 0;
                bus.Deliver((byte)value);
                value = 0;
            }
        };
        return bus;
    }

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

    /// <summary>The SPI bus of one part's device: the microcontrollers' SPI peripherals wired to it, and its own
    /// wires.</summary>
    private sealed class CircuitSpiBus : ISpiBus
    {
        private readonly List<ISpiDevice> devices = [];

        /// <summary>The microcontrollers' SPI buses wired to the part, and whether its MISO reaches each.</summary>
        public List<(ISpiBus Bus, bool Miso)> Boards { get; } = [];

        /// <summary>How many more rising edges of SCK belong to the byte a microcontroller's SPI peripheral sent.</summary>
        public int PeripheralBits { get; set; }

        public void AddDevice(ISpiDevice device)
        {
            devices.Add(device);
            foreach (var (board, miso) in Boards)
            {
                board.AddDevice(new FromPeripheral(this, device, miso));
            }
        }

        public void RemoveDevice(ISpiDevice device) => devices.Remove(device);

        /// <summary>A byte clocked in on the part's own wires.</summary>
        public void Deliver(byte value)
        {
            foreach (var device in devices)
            {
                device.Transfer(value);
            }
        }
    }

    /// <summary>A device as a microcontroller's SPI peripheral sees it: each byte the peripheral sends reaches it (and
    /// the bus skips that byte's clock edges on the wires), and its answer goes back only when its MISO is wired to
    /// the peripheral's.</summary>
    private sealed class FromPeripheral(CircuitSpiBus bus, ISpiDevice device, bool miso) : ISpiDevice
    {
        public byte? Transfer(byte mosi)
        {
            bus.PeripheralBits = 8;
            byte? answer = device.Transfer(mosi);
            return miso ? answer : null;
        }
    }
}
