// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>What a board's microcontroller does with a pin.</summary>
public enum PinDrive
{
    /// <summary>An output driven low.</summary>
    Low,

    /// <summary>An output driven high.</summary>
    High,

    /// <summary>An input with no internal pull resistor.</summary>
    Input,

    /// <summary>An input with the internal pull-up resistor enabled.</summary>
    InputPullUp,

    /// <summary>An input with the internal pull-down resistor enabled (not on AVR).</summary>
    InputPullDown,
}

/// <summary>
/// One header pin of a board, as a part wired to it sees it. A part never needs to know which board or
/// microcontroller the pin belongs to.
/// </summary>
public interface IDigitalPin
{
    /// <summary>The board's name for the pin, as printed on it, such as "D10" or "A0".</summary>
    string Name { get; }

    /// <summary>What the microcontroller does with the pin.</summary>
    PinDrive Drive { get; }

    /// <summary>Raised after <see cref="Drive"/> changes.</summary>
    event Action<IDigitalPin>? DriveChanged;

    /// <summary>Applies a level to the pin from outside, as a switch or another chip does. The microcontroller reads
    /// it while the pin is an input.</summary>
    void Apply(bool high);
}

/// <summary>
/// A device on an SPI bus, a byte at a time. It watches its own chip select pin. SPI shifts both ways at once, so the byte
/// a device answers with is settled before the one it receives with it: an answer to a command comes with a later byte.
/// <see cref="SpiSlave"/> puts a device on wires.
/// </summary>
public interface ISpiDevice
{
    /// <summary>True while the device's chip select has it take part.</summary>
    bool Selected { get; }

    /// <summary>The byte the device shifts out on MISO next, or null while it does not drive MISO. Reading it changes
    /// nothing.</summary>
    byte? Outgoing { get; }

    /// <summary>Takes the byte shifted in on MOSI, while selected, as the last bit of <see cref="Outgoing"/> went out.</summary>
    void Receive(byte mosi);
}

/// <summary>Whole bytes to and from a device, for a controller whose SPI is not on its pins.</summary>
public static class SpiDeviceBytes
{
    /// <summary>Exchanges a byte with the device: the byte it answers, or null when it is not selected or does not drive
    /// MISO.</summary>
    public static byte? Transfer(this ISpiDevice device, byte mosi)
    {
        if (!device.Selected)
        {
            return null;
        }
        byte? answer = device.Outgoing;
        device.Receive(mosi);
        return answer;
    }
}

/// <summary>A board's SPI bus, as the devices wired to it see it.</summary>
public interface ISpiBus
{
    void AddDevice(ISpiDevice device);

    void RemoveDevice(ISpiDevice device);
}

/// <summary>
/// A memory chip on a parallel address and data bus, such as a static RAM on the ATmega2560's external memory
/// interface. The bus calls it for each read and write with the address on its address lines.
/// </summary>
public interface IParallelMemory
{
    /// <summary>The byte at <paramref name="address"/>, which the chip drives on the data lines during the read.</summary>
    byte Read(int address);

    /// <summary>Stores <paramref name="value"/> at <paramref name="address"/>.</summary>
    void Write(int address, byte value);
}

/// <summary>
/// A device on an I2C bus (on Adafruit boards, also the STEMMA QT connector; SparkFun calls it Qwiic). The bus
/// calls it for the transfers addressed to it.
/// </summary>
public interface II2cDevice
{
    /// <summary>The 7-bit address.</summary>
    byte Address { get; }

    /// <summary>The controller addressed this device after a START; <paramref name="read"/> is true for a read.
    /// Returns true to acknowledge.</summary>
    bool Connect(bool read);

    /// <summary>A byte written to the device. Returns true to acknowledge.</summary>
    bool Write(byte value);

    /// <summary>A byte read from the device; <paramref name="ack"/> is true when the controller will read another.</summary>
    byte Read(bool ack);

    /// <summary>A STOP condition ended the transfer.</summary>
    void Stop();

    /// <summary>
    /// How long, in seconds, the device holds SCL low after the acknowledge bit of the byte it has just taken part in
    /// (its address, a byte written to it, or a byte read from it): clock stretching. The controller waits for SCL to
    /// go high before it goes on. The bus reads this after each such byte, so a device can stretch after some bytes
    /// only. The default is 0, no stretching.
    /// </summary>
    double ClockStretchSeconds => 0;

    /// <summary>The device's supply came on. A device without this method keeps its state while it is off.</summary>
    void PowerOn()
    {
    }

    /// <summary>The device's supply went off, for a device that shows it.</summary>
    void PowerOff()
    {
    }

    /// <summary>
    /// How long, in seconds, the device holds SCL low before each bit of a data byte it is written or read: clock
    /// stretching between bits, as some SMBus devices do. The bus reads this at the start of each data byte (not the
    /// address byte, before which a device does not know it is addressed). The default is 0.
    /// </summary>
    double BitClockStretchSeconds => 0;
}

/// <summary>A board's I2C bus, as the devices wired to it see it.</summary>
public interface II2cBus
{
    void AddDevice(II2cDevice device);

    void RemoveDevice(II2cDevice device);
}

/// <summary>A board's time, for what is connected to it.</summary>
public interface IBoardTime
{
    /// <summary>The simulated time since power-on, in seconds.</summary>
    double TimeSeconds { get; }

    /// <summary>
    /// Runs <paramref name="action"/> when <paramref name="delaySeconds"/> more seconds of simulated time have passed,
    /// for parts that change their outputs over time (a serial line, a switch that bounces). The board rounds the
    /// delay to its clock, at least one clock cycle.
    /// </summary>
    void Schedule(double delaySeconds, Action action);
}

/// <summary>
/// What a board offers the parts wired to it: named header pins, the SPI and I2C buses, analog inputs, and the reset
/// line. A part takes these, not the board, so the same part works on any board that provides them, whatever its
/// microcontroller.
/// </summary>
public interface IBoard : IBoardTime
{
    /// <summary>The board's name, such as "Arduino Uno R3".</summary>
    string Name { get; }

    /// <summary>The logic high voltage of the board's pins: 5 on an Uno, 3.3 on a Feather.</summary>
    double LogicVolts { get; }

    /// <summary>The names of the board's header pins, in header order.</summary>
    IReadOnlyList<string> PinNames { get; }

    /// <summary>The header pin named <paramref name="name"/>.</summary>
    /// <exception cref="ArgumentException">The board has no pin of that name.</exception>
    IDigitalPin Pin(string name);

    ISpiBus Spi { get; }

    II2cBus I2c { get; }

    /// <summary>The RESET line: low while the board is held in reset (power-on and the reset button), high otherwise.
    /// A part whose reset input is tied to the board's RESET watches it.</summary>
    DigitalSignal ResetLine { get; }

    /// <summary>Sets the voltage on analog input <paramref name="name"/>.</summary>
    /// <exception cref="ArgumentException">The pin is not an analog input.</exception>
    void SetAnalogVoltage(string name, double volts);
}

/// <summary>Helpers for wiring parts to board pins.</summary>
public static class DigitalPinExtensions
{
    /// <summary>
    /// A logic signal that follows what the microcontroller does with the pin, for wiring the pin to a chip input.
    /// An output gives its level; an input with a pull-up reads high and one with a pull-down reads low; an input
    /// without either reads <paramref name="undrivenLevel"/> (true when an external pull-up resistor holds the
    /// line high).
    /// </summary>
    public static DigitalSignal Signal(this IDigitalPin pin, bool undrivenLevel = false)
    {
        var signal = new DigitalSignal(Level(pin, undrivenLevel));
        pin.DriveChanged += changed => signal.Drive(Level(changed, undrivenLevel));
        return signal;
    }

    private static bool Level(IDigitalPin pin, bool undrivenLevel) => pin.Drive switch
    {
        PinDrive.High or PinDrive.InputPullUp => true,
        PinDrive.Low or PinDrive.InputPullDown => false,
        _ => undrivenLevel,
    };

    /// <summary>Applies <paramref name="signal"/> to the pin from outside, as a chip output wired to the pin does.</summary>
    public static void ConnectInput(this IDigitalPin pin, DigitalSignal signal)
    {
        pin.Apply(signal.Level);
        signal.Changed += changed => pin.Apply(changed.Level);
    }
}
