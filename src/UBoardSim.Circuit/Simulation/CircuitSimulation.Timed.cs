// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

// Parts whose protocols are timed pulses on their pins: they measure the pulses a program makes with the design's time
// (CircuitSimulation.Time), and make theirs with timers (CircuitSimulation.After). The design's time while a
// microcontroller runs is its clock's, to the cycle, with one microcontroller or several.

/// <summary>Reads a pin through thresholds that suit 3.3 V and 5 V logic: low at 1.0 V or less, high at 2.3 V or more.</summary>
internal static class TimedInputs
{
    public static readonly LogicFamily Family = new("Timed", 1.0, 2.3);
}

/// <summary>
/// An HC-SR04 ultrasonic distance sensor. With 4.5 V or more on VCC, a pulse of 10 µs or more on TRIG starts a
/// measurement when it ends: about 0.5 ms later ECHO goes high (5 V from VCC) for the sound's round trip, 58.3 µs a
/// centimeter (343 m/s); with no echo (past 400 cm), for 38 ms. A trigger during a measurement is ignored.
/// </summary>
public sealed class UltrasonicSensor : IPartControls
{
    private readonly CircuitSimulation simulation;
    private readonly Node vcc, ground;
    private readonly Driver echo;
    private double triggerRose = double.NaN;
    private bool measuring;

    public UltrasonicSensor(CircuitSimulation simulation, Node vcc, Node ground, Node trigger, Driver echo,
        double distance)
    {
        this.simulation = simulation;
        this.vcc = vcc;
        this.ground = ground;
        this.echo = echo;
        Distance = distance;
        echo.Drive(0, 50);
        var signal = TimedInputs.Family.Input(trigger);
        signal.Changed += changed =>
        {
            if (changed.Level)
            {
                triggerRose = simulation.Time;
            }
            else if (simulation.Time - triggerRose >= 9.5e-6 && !measuring && 4.5 <= vcc.Volts - ground.Volts)
            {
                Measure();
            }
        };
    }

    /// <summary>The distance to the target, in centimeters.</summary>
    public double Distance { get; private set; }

    /// <summary>True while ECHO is high.</summary>
    public bool Echoing { get; private set; }

    private void Measure()
    {
        measuring = true;
        double seconds = 400 < Distance ? 0.038 : Distance * 2 / 34_300;
        simulation.After(500e-6, () =>
        {
            Echoing = true;
            echo.Drive(vcc.Volts, 50);
            simulation.After(seconds, () =>
            {
                Echoing = false;
                echo.Drive(ground.Volts, 50);
                measuring = false;
            });
        });
    }

    public double Get(int control) => Distance;

    public void Set(int control, double value) => Distance = value;
}

/// <summary>
/// A DHT22 (AM2302) temperature and humidity sensor on its one data line, which the module pulls up to VCC through
/// 10 kΩ. After the host holds the line low for 0.8 ms or more and releases it, the sensor answers: 30 µs later it
/// pulls the line low for 80 µs and releases it for 80 µs, then sends 40 bits, each 50 µs low and then high for 26 µs
/// (a 0) or 70 µs (a 1): humidity and temperature in tenths (the temperature's top bit its sign), and a checksum, the
/// sum of the four bytes; then 50 µs low. It needs 3 V or more on VCC.
/// </summary>
public sealed class Dht22Sensor : IPartControls
{
    private readonly CircuitSimulation simulation;
    private readonly Node vcc, ground;
    private readonly Driver line;
    private double fell = double.NaN;
    private bool answering;

    public Dht22Sensor(CircuitSimulation simulation, Node vcc, Node ground, Node data, double temperature,
        double humidity)
    {
        this.simulation = simulation;
        this.vcc = vcc;
        this.ground = ground;
        Temperature = temperature;
        Humidity = humidity;
        line = simulation.Network.Add(new Driver(data));
        var signal = TimedInputs.Family.Input(data);
        signal.Changed += changed =>
        {
            if (answering)
            {
                return;
            }
            if (!changed.Level)
            {
                fell = simulation.Time;
            }
            else if (simulation.Time - fell >= 0.8e-3 && 3.0 <= vcc.Volts - ground.Volts)
            {
                Answer();
            }
        };
    }

    public double Temperature { get; private set; }

    public double Humidity { get; private set; }

    /// <summary>The 5 bytes of a reading: humidity and temperature in tenths, most significant byte first, and the
    /// checksum.</summary>
    public byte[] Reading()
    {
        int humidity = (int)Math.Round(Math.Clamp(Humidity, 0, 100) * 10);
        int tenths = (int)Math.Round(Math.Clamp(Temperature, -40, 80) * 10);
        int temperature = 0 > tenths ? 0x8000 | -tenths : tenths;
        byte[] bytes = [(byte)(humidity >> 8), (byte)humidity, (byte)(temperature >> 8), (byte)temperature, 0];
        bytes[4] = (byte)(bytes[0] + bytes[1] + bytes[2] + bytes[3]);
        return bytes;
    }

    private void Answer()
    {
        answering = true;
        double at = 30e-6;
        // Each segment holds the line low (pulled) or high (released) for its time, one after another.
        void Segment(double seconds, bool low)
        {
            simulation.After(at, () =>
            {
                if (low)
                {
                    line.Drive(ground.Volts, 50);
                }
                else
                {
                    line.Release();
                }
            });
            at += seconds;
        }
        Segment(80e-6, true);
        Segment(80e-6, false);
        foreach (byte value in Reading())
        {
            for (int bit = 7; 0 <= bit; --bit)
            {
                Segment(50e-6, true);
                Segment(0 != (value >> bit & 1) ? 70e-6 : 26e-6, false);
            }
        }
        Segment(50e-6, true);
        simulation.After(at, () =>
        {
            line.Release();
            answering = false;
        });
    }

    public double Get(int control) => 0 == control ? Temperature : Humidity;

    public void Set(int control, double value)
    {
        if (0 == control)
        {
            Temperature = value;
        }
        else
        {
            Humidity = value;
        }
    }
}

/// <summary>
/// A DS18B20 1-Wire temperature sensor on its DQ line, powered from VDD or, with VDD at GND, from DQ. The host's time slots
/// start when it pulls the line low: a reset (low 480 µs or more) is answered, 30 µs after the line is released, by a
/// presence pulse (low 120 µs); in a write slot, the sensor reads the line 30 µs after it fell (low: a 0); in a read
/// slot, the sensor holds the line low for 30 µs to send a 0. Bits go least significant first. Modeled: the ROM
/// commands Read ROM (0x33), Match ROM (0x55), Skip ROM (0xCC), Search ROM (0xF0), and Alarm Search (0xEC, a search that
/// it answers when its last conversion gave TH or more, or TL or less, in whole degrees), and the function commands Convert T (0x44),
/// Write Scratchpad (0x4E), Read Scratchpad (0xBE), Copy Scratchpad (0x48), Recall E² (0xB8), and Read Power Supply
/// (0xB4, which reads 1 with VDD and 0 without). The scratchpad holds the temperature (to the resolution set), TH, TL, and the configuration,
/// with its CRC; the ROM holds family code 0x28, the serial number, and its CRC. The temperature register reads 85 °C from
/// power-on until the first conversion ends. A conversion takes the data sheet's longest time for the resolution, 750 ms
/// at 12 bits (it gives no typical one), and Copy Scratchpad its typical 2 ms; read slots after either command read 0 until
/// it is done.
/// <para>
/// With VDD at GND ("parasite power"), a conversion or a copy to the EEPROM draws its current, 1 mA at 5 V, from DQ. If DQ is
/// below 3.0 V 10 µs after the command's last slot, or at any time until it is done, the sensor loses its power and starts
/// again: the command has no result, and the temperature register reads 85 °C. So does a low longer than 960 µs. That the loss
/// of power always resets it is a simplification: the data sheet says only that the supply is then not enough.
/// </para>
/// </summary>
/// <remarks>Reference: Maxim's DS18B20 data sheet, REV 042208: Operation, Powering the DS18B20, 1-Wire Bus System, and the
/// electrical characteristics.</remarks>
public sealed class OneWireThermometer : IPartControls
{
    private enum Stage
    {
        Idle,
        RomCommand,
        MatchRom,
        Search,
        FunctionCommand,
        WriteScratchpad,
        Sending,
    }

    private readonly CircuitSimulation simulation;
    /// <summary>The least voltage on VDD, or on DQ under parasite power.</summary>
    private const double LeastVolts = 3.0;

    /// <summary>What the sensor draws from DQ under parasite power while it converts or writes its EEPROM: 1 mA at 5 V.</summary>
    private const double ActiveOhms = 5000;

    private readonly Node vdd, ground, data;
    private readonly Driver line, load;
    private readonly byte[] rom = new byte[8];
    private readonly byte[] scratchpad = new byte[9];
    private byte savedHigh = 0x4B, savedLow = 0x46, savedConfiguration = 0x7F;
    private double fell = double.NaN;
    private bool pulling, lineHigh = true;
    private Stage stage;
    private int bitIndex, incoming;
    private readonly List<byte> received = [];
    private readonly Queue<bool> outgoing = new();
    private Stage afterSending;
    private int searchBit, searchStep;
    private bool powered, showsProgress;
    private double busyUntil;
    private int conversion, powerUps;
    private bool alarm;

    /// <summary>True from a parasite-powered sensor's Convert T or Copy Scratchpad until it is done, when it takes no slots, and
    /// from 10 µs after the command, when DQ must supply it.</summary>
    private bool working, needsSupply;

    public OneWireThermometer(CircuitSimulation simulation, Node vdd, Node ground, Node data, double temperature,
        long serial)
    {
        this.simulation = simulation;
        this.vdd = vdd;
        this.ground = ground;
        this.data = data;
        Temperature = temperature;
        rom[0] = 0x28;
        for (int i = 1; 7 > i; ++i)
        {
            rom[i] = (byte)(serial >> 8 * (i - 1));
        }
        rom[7] = Crc8(rom.AsSpan(0, 7));
        scratchpad[5] = 0xFF;
        scratchpad[7] = 0x10;
        PowerOn();
        powered = Powered;
        vdd.Changed += _ =>
        {
            if (powered != Powered)
            {
                powered = !powered;
                if (powered) PowerOn();
            }
        };
        line = simulation.Network.Add(new Driver(data));
        load = simulation.Network.Add(new Driver(data));
        data.Changed += _ => CheckSupply();
        var signal = TimedInputs.Family.Input(data);
        lineHigh = signal.Level;
        signal.Changed += changed =>
        {
            lineHigh = changed.Level;
            if (pulling)
            {
                return;
            }
            if (!changed.Level)
            {
                fell = simulation.Time;
                if (Parasite)
                {
                    LosePowerIfStillLow(fell);
                }
                if (!working)
                {
                    SlotStarted();
                }
            }
            else if (working)
            {
                DrawFromLine();
            }
            else if (simulation.Time - fell >= 470e-6)
            {
                Reset();
            }
        };
    }

    public double Temperature { get; private set; }

    /// <summary>The ROM code: family code, serial number, CRC.</summary>
    public ReadOnlySpan<byte> Rom => rom;

    private bool Powered => LeastVolts <= vdd.Volts - ground.Volts;

    /// <summary>True with VDD at GND (or open, which no data sheet allows, but which leaves the sensor the same supply).</summary>
    private bool Parasite => 1.0 > vdd.Volts - ground.Volts;

    /// <summary>The Dallas/Maxim CRC-8 (polynomial x^8 + x^5 + x^4 + 1, bits least significant first).</summary>
    public static byte Crc8(ReadOnlySpan<byte> data)
    {
        int crc = 0;
        foreach (byte value in data)
        {
            int bits = value;
            for (int i = 0; 8 > i; ++i)
            {
                bool mix = 0 != ((crc ^ bits) & 1);
                crc >>= 1;
                if (mix)
                {
                    crc ^= 0x8C;
                }
                bits >>= 1;
            }
        }
        return (byte)crc;
    }

    private void PowerOn()
    {
        stage = Stage.Idle;
        busyUntil = 0;
        ++conversion; // ends one under way
        ++powerUps;
        alarm = false;
        outgoing.Clear();
        StopDrawing();
        Recall();
        StoreTemperature(85);
    }

    /// <summary>A parasite-powered sensor starts to convert or to write its EEPROM: it takes its current once the line is
    /// high.</summary>
    private void StartWork()
    {
        if (!Parasite)
        {
            return;
        }
        working = true;
        if (lineHigh)
        {
            DrawFromLine();
        }
    }

    private void DrawFromLine()
    {
        if (needsSupply)
        {
            return;
        }
        int powerUp = powerUps;
        load.Drive(ground.Volts, ActiveOhms);
        // The host has 10 µs to connect its strong pull-up.
        simulation.After(10e-6, () =>
        {
            if (working && powerUp == powerUps)
            {
                needsSupply = true;
                CheckSupply();
            }
        });
    }

    private void StopDrawing()
    {
        if (working)
        {
            working = needsSupply = false;
            load.Release();
        }
    }

    private void CheckSupply()
    {
        if (needsSupply && LeastVolts > data.Volts - ground.Volts)
        {
            PowerOn();
        }
    }

    /// <summary>What the sensor stores from the line lasts it through a low of 960 µs.</summary>
    private void LosePowerIfStillLow(double since) => simulation.After(960e-6, () =>
    {
        if (since == fell && !lineHigh)
        {
            PowerOn();
        }
    });

    /// <summary>Loads TH, TL, and the configuration from the EEPROM.</summary>
    private void Recall()
    {
        scratchpad[2] = savedHigh;
        scratchpad[3] = savedLow;
        scratchpad[4] = savedConfiguration;
        UpdateCrc();
    }

    private void Convert()
    {
        int resolution = scratchpad[4] >> 5 & 3, thisConversion = ++conversion;
        double seconds = 0.750 / (1 << (3 - resolution));
        busyUntil = simulation.Time + seconds;
        StartWork();
        simulation.After(seconds, () =>
        {
            if (thisConversion == conversion)
            {
                StopDrawing();
                StoreTemperature(Temperature);
                // The register's bits 11 to 4 against TH and TL.
                int degrees = (short)(scratchpad[1] << 8 | scratchpad[0]) >> 4;
                alarm = (sbyte)scratchpad[2] <= degrees || (sbyte)scratchpad[3] >= degrees;
            }
        });
    }

    /// <summary>Writes TH, TL, and the configuration to the EEPROM, which takes its typical 2 ms.</summary>
    private void Copy()
    {
        const double seconds = 2e-3;
        byte high = scratchpad[2], low = scratchpad[3], configuration = scratchpad[4];
        int powerUp = powerUps;
        busyUntil = simulation.Time + seconds;
        StartWork();
        simulation.After(seconds, () =>
        {
            if (powerUp == powerUps)
            {
                StopDrawing();
                (savedHigh, savedLow, savedConfiguration) = (high, low, configuration);
            }
        });
    }

    /// <summary>Holds the line low for <paramref name="seconds"/>.</summary>
    private void Hold(double seconds)
    {
        pulling = true;
        line.Drive(ground.Volts, 50);
        simulation.After(seconds, () =>
        {
            line.Release();
            pulling = false;
        });
    }

    private void Reset()
    {
        if (!Powered && !(Parasite && LeastVolts <= data.Volts - ground.Volts))
        {
            return;
        }
        stage = Stage.RomCommand;
        bitIndex = 0;
        incoming = 0;
        outgoing.Clear();
        // The presence pulse: 30 µs after the reset ends, low for 120 µs.
        simulation.After(30e-6, () => Hold(120e-6));
    }

    /// <summary>The host pulled the line low to start a slot: the sensor sends its next bit, or reads the host's 30 µs
    /// into the slot.</summary>
    private void SlotStarted()
    {
        switch (stage)
        {
            case Stage.Idle:
                return;
            case Stage.Sending:
            {
                // Compared with a microsecond to spare, for the rounding of the times.
                bool bit = 0 < outgoing.Count ? outgoing.Dequeue() : !showsProgress || busyUntil <= simulation.Time + 1e-6;
                if (!bit)
                {
                    Hold(30e-6);
                }
                if (0 == outgoing.Count && Stage.Sending != afterSending)
                {
                    stage = afterSending;
                }
                return;
            }
            case Stage.Search when 2 > searchStep:
            {
                bool mine = RomBit(searchBit);
                if ((0 == searchStep) != mine)
                {
                    Hold(30e-6);
                }
                ++searchStep;
                return;
            }
        }
        double slot = fell;
        simulation.After(30e-6, () =>
        {
            if (slot == fell)
            {
                Received(lineHigh);
            }
        });
    }

    private bool RomBit(int index) => 0 != (rom[index / 8] >> (index % 8) & 1);

    /// <summary>A bit the host wrote.</summary>
    private void Received(bool bit)
    {
        if (Stage.Search == stage)
        {
            // The host's choice of direction: a sensor whose bit differs drops out until the next reset.
            if (bit != RomBit(searchBit))
            {
                stage = Stage.Idle;
                return;
            }
            searchStep = 0;
            if (64 == ++searchBit)
            {
                stage = Stage.FunctionCommand;
            }
            return;
        }
        incoming |= (bit ? 1 : 0) << bitIndex;
        if (8 > ++bitIndex)
        {
            return;
        }
        byte value = (byte)incoming;
        bitIndex = 0;
        incoming = 0;
        ByteReceived(value);
    }

    private void ByteReceived(byte value)
    {
        switch (stage)
        {
            case Stage.RomCommand:
                switch (value)
                {
                    case 0x33:
                        Send(rom, Stage.FunctionCommand);
                        break;
                    case 0x55:
                        received.Clear();
                        stage = Stage.MatchRom;
                        break;
                    case 0xCC:
                        stage = Stage.FunctionCommand;
                        break;
                    case 0xF0:
                    case 0xEC when alarm:
                        searchBit = 0;
                        searchStep = 0;
                        stage = Stage.Search;
                        break;
                    default:
                        // Alarm Search with no alarm and unknown commands: quiet until the next reset.
                        stage = Stage.Idle;
                        break;
                }
                break;
            case Stage.MatchRom:
                received.Add(value);
                if (8 == received.Count)
                {
                    stage = received.SequenceEqual(rom) ? Stage.FunctionCommand : Stage.Idle;
                }
                break;
            case Stage.FunctionCommand:
                Function(value);
                break;
            case Stage.WriteScratchpad:
                received.Add(value);
                scratchpad[1 + received.Count] = value;
                if (3 == received.Count)
                {
                    scratchpad[4] = (byte)(value & 0x60 | 0x1F);
                    UpdateCrc();
                    stage = Stage.Idle;
                }
                break;
        }
    }

    private void Function(byte command)
    {
        showsProgress = command is 0x44 or 0x48;
        switch (command)
        {
            case 0x44:
                Convert();
                Send([], Stage.Sending);
                break;
            case 0x4E:
                received.Clear();
                stage = Stage.WriteScratchpad;
                break;
            case 0xBE:
                Send(scratchpad, Stage.Sending);
                break;
            case 0x48:
                Copy();
                Send([], Stage.Sending);
                break;
            case 0xB8:
                Recall();
                Send([], Stage.Sending);
                break;
            case 0xB4:
                Send([], Stage.Sending);
                if (Parasite)
                {
                    outgoing.Enqueue(false);
                }
                break;
            default:
                stage = Stage.Idle;
                break;
        }
    }

    /// <summary>Sends bytes, least significant bit first, in the read slots that follow, then goes to
    /// <paramref name="next"/>; while it stays sending, later read slots read 1.</summary>
    private void Send(ReadOnlySpan<byte> bytes, Stage next)
    {
        outgoing.Clear();
        foreach (byte value in bytes)
        {
            for (int bit = 0; 8 > bit; ++bit)
            {
                outgoing.Enqueue(0 != (value >> bit & 1));
            }
        }
        afterSending = next;
        stage = 0 < outgoing.Count ? Stage.Sending : next;
    }

    /// <summary>Puts a temperature in the scratchpad, in 1/16 °C, with the bits below the resolution cleared.</summary>
    private void StoreTemperature(double celsius)
    {
        int sixteenths = (int)Math.Round(Math.Clamp(celsius, -55, 125) * 16);
        int resolution = scratchpad[4] >> 5 & 3; // 0: 9 bits ... 3: 12 bits
        sixteenths &= ~((1 << (3 - resolution)) - 1);
        scratchpad[0] = (byte)sixteenths;
        scratchpad[1] = (byte)(sixteenths >> 8);
        UpdateCrc();
    }

    private void UpdateCrc() => scratchpad[8] = Crc8(scratchpad.AsSpan(0, 8));

    public double Get(int control) => Temperature;

    public void Set(int control, double value) => Temperature = value;
}

/// <summary>
/// A chain of WS2812 (NeoPixel) RGB LEDs on one data line, at 800 kHz: each bit is a high pulse, 0.4 µs for a 0 or
/// 0.8 µs for a 1 (a pulse longer than 0.6 µs reads 1), and each LED takes the first 24 bits that reach it (green, red,
/// blue, most significant bit first) and passes the rest on, so a part's DOUT drives the next part's DIN with the bits
/// its LEDs did not take. A low of 50 µs or more latches the colors taken and starts the next frame. It needs 3.5 V
/// or more from VSS to VDD. The pulse widths are measured with the design's time, so they need a microcontroller that
/// runs alone in the design.
/// </summary>
public sealed class NeoPixelChain
{
    private readonly CircuitSimulation simulation;
    private readonly Node vdd, ground;
    private readonly Driver? dout;
    private readonly int[] latched, pending;
    private double rose = double.NaN;
    private int bits;
    private long frame;

    public NeoPixelChain(CircuitSimulation simulation, int count, Node vdd, Node ground, Node din, Node? doutNode)
    {
        this.simulation = simulation;
        this.vdd = vdd;
        this.ground = ground;
        latched = new int[count];
        pending = new int[count];
        if (null != doutNode)
        {
            dout = simulation.Network.Add(new Driver(doutNode));
            dout.Drive(0, 50);
        }
        var signal = TimedInputs.Family.Input(din);
        signal.Changed += changed =>
        {
            if (3.5 > vdd.Volts - ground.Volts)
            {
                return;
            }
            if (changed.Level)
            {
                Rise();
            }
            else
            {
                Fall();
            }
        };
    }

    public int Count => latched.Length;

    /// <summary>An LED's color as 0xRRGGBB.</summary>
    public int Color(int index) => latched[index];

    /// <summary>Raised when a frame latches.</summary>
    public event Action? Changed;

    private void Rise()
    {
        rose = simulation.Time;
        if (Count * 24 <= bits)
        {
            dout?.Drive(vdd.Volts, 50);
        }
    }

    private void Fall()
    {
        double width = simulation.Time - rose;
        if (Count * 24 <= bits)
        {
            dout?.Drive(ground.Volts, 50);
        }
        else
        {
            int led = bits / 24, bit = 23 - bits % 24;
            if (0.6e-6 < width)
            {
                pending[led] |= 1 << bit;
            }
            else
            {
                pending[led] &= ~(1 << bit);
            }
            ++bits;
        }
        long thisFrame = ++frame;
        simulation.After(50e-6, () =>
        {
            if (thisFrame == frame)
            {
                Latch();
            }
        });
    }

    /// <summary>The colors taken (as green, red, blue) show; the next bits start a new frame.</summary>
    private void Latch()
    {
        int complete = Math.Min(Count, bits / 24);
        for (int i = 0; complete > i; ++i)
        {
            int grb = pending[i];
            latched[i] = (grb >> 8 & 0xFF) << 16 | (grb >> 16 & 0xFF) << 8 | (grb & 0xFF);
        }
        bits = 0;
        Changed?.Invoke();
    }
}

/// <summary>
/// A 4-digit 7-segment display with a TM1637 driver (as the Grove and the common modules), on CLK and DIO, which the
/// module pulls up to VCC through 10 kΩ. Like I2C but without an address: a START is DIO falling while CLK is high,
/// and a STOP DIO rising while CLK is high; each byte comes least significant bit first, a bit read as CLK rises, and
/// the driver acknowledges it by pulling DIO low from the eighth clock's falling edge to the ninth's. Modeled: the
/// data command (0x40, or 0x44 for a fixed address), the address command (0xC0 to 0xC5) and the bytes after it, and
/// the display control command (0x80 to 0x8F: bit 3 on, bits 0 to 2 the brightness). Each digit's byte lights segments
/// A to G with bits 0 to 6; bit 7 of the second digit is the colon. The module has no keys, so the command that reads them
/// (0x42) leaves DIO to its pull-up: 0xFF, no key.
/// </summary>
public sealed class Tm1637Display
{
    private readonly Driver dio;
    private readonly DigitalSignal clock, data;
    private readonly byte[] digits = new byte[6];
    private bool fixedAddress;
    private int clocks, shift, address;
    private bool firstByte, receiving, readingKeys;

    public Tm1637Display(CircuitSimulation simulation, Node clockNode, Node dioNode)
    {
        dio = simulation.Network.Add(new Driver(dioNode));
        clock = TimedInputs.Family.Input(clockNode);
        data = TimedInputs.Family.Input(dioNode);
        data.Changed += _ =>
        {
            if (!clock.Level)
            {
                return;
            }
            if (data.Level)
            {
                receiving = false;
                dio.Release();
            }
            else
            {
                receiving = true;
                firstByte = true;
                readingKeys = false;
                clocks = 0;
                shift = 0;
            }
        };
        clock.Changed += _ =>
        {
            if (!receiving)
            {
                return;
            }
            if (clock.Level)
            {
                if (8 > clocks)
                {
                    shift |= (data.Level ? 1 : 0) << clocks;
                }
                ++clocks;
            }
            else if (8 == clocks && !readingKeys)
            {
                ByteReceived((byte)shift);
                dio.Drive(0, 20);
            }
            else if (9 == clocks)
            {
                dio.Release();
                clocks = 0;
                shift = 0;
            }
        };
    }

    public bool On { get; private set; }

    public int Brightness { get; private set; }

    /// <summary>The segments of a digit (0 to 3, from the left): bits 0 to 6 are A to G, bit 7 the point or colon.</summary>
    public byte Digit(int index) => digits[index];

    /// <summary>Raised after each byte.</summary>
    public event Action? Changed;

    private void ByteReceived(byte value)
    {
        if (firstByte)
        {
            firstByte = false;
            switch (value & 0xC0)
            {
                case 0x40:
                    fixedAddress = 0 != (value & 0x04);
                    readingKeys = 0 != (value & 0x02);
                    break;
                case 0x80:
                    On = 0 != (value & 0x08);
                    Brightness = value & 7;
                    break;
                case 0xC0:
                    address = value & 7;
                    break;
            }
        }
        else
        {
            if (6 > address)
            {
                digits[address] = value;
            }
            if (!fixedAddress)
            {
                ++address;
            }
        }
        Changed?.Invoke();
    }
}

/// <summary>
/// An HX711 load cell amplifier with its load cell, on DT (DOUT) and SCK, at 10 readings a second (RATE low, as on the
/// common modules). DT goes low when a reading is ready; each of the next 24 rising edges of SCK puts the reading's next
/// bit on DT, most significant first (two's complement), and one to three more pulses choose the channel and gain of the
/// readings that follow. A reading not taken gives way to the next. The first reading comes 400 ms after power-up, a
/// reset, or a change of channel or gain. SCK high for 60 µs powers the chip down, and its fall resets it to channel A at
/// gain 128. The load cell is on channel A, at 100 counts a gram (gain 128; gain 64 halves it), and channel B reads 0; a
/// program calibrates it, as with a real cell. It needs 2.6 V or more on VCC. The data sheet does not say what a reading
/// that ends while a program clocks out the last one does: here it is dropped.
/// </summary>
public sealed class LoadCellAmplifier : IPartControls
{
    private const double PeriodSeconds = 0.1, SettlingSeconds = 0.4, PowerDownSeconds = 60e-6;

    private readonly CircuitSimulation simulation;
    private readonly Node vcc, ground;
    private readonly Driver dout;
    private int pulses, reading, gainPulses = 1, schedule;
    private long rises;
    private bool powered, poweredDown, clockHigh;
    private double fell;

    public LoadCellAmplifier(CircuitSimulation simulation, Node vcc, Node ground, Node clockNode, Node doutNode,
        double load)
    {
        this.simulation = simulation;
        this.vcc = vcc;
        this.ground = ground;
        Load = load;
        dout = simulation.Network.Add(new Driver(doutNode));
        dout.Drive(0, 50);
        vcc.Changed += _ => PowerChanged();
        PowerChanged();
        var clock = TimedInputs.Family.Input(clockNode);
        clock.Changed += signal =>
        {
            clockHigh = signal.Level;
            if (!powered)
            {
                return;
            }
            if (signal.Level)
            {
                Rise();
                return;
            }
            fell = simulation.Time;
            if (poweredDown)
            {
                Reset();
            }
        };
    }

    /// <summary>The load on the cell, in kilograms.</summary>
    public double Load { get; private set; }

    private void PowerChanged()
    {
        bool now = 2.6 <= vcc.Volts - ground.Volts;
        if (powered == now)
        {
            return;
        }
        powered = now;
        if (powered)
        {
            Reset();
        }
        else
        {
            ++schedule;
            dout.Drive(ground.Volts, 50);
        }
    }

    private void Reset()
    {
        poweredDown = false;
        pulses = 0;
        gainPulses = 1;
        Level(true);
        ConvertAfter(SettlingSeconds);
    }

    /// <summary>Ends the next conversion after <paramref name="seconds"/>, in place of the one under way.</summary>
    private void ConvertAfter(double seconds)
    {
        int thisSchedule = ++schedule;
        simulation.After(Math.Max(0, seconds), () =>
        {
            if (thisSchedule == schedule)
            {
                Converted();
            }
        });
    }

    private void Rise()
    {
        long thisRise = ++rises;
        simulation.After(PowerDownSeconds, () =>
        {
            if (thisRise == rises && clockHigh && powered)
            {
                poweredDown = true;
                ++schedule;
                Level(true);
            }
        });
        ++pulses;
        Level(24 < pulses || 0 != (reading >> (24 - pulses) & 1));
    }

    private void Level(bool high) => dout.Drive(high ? vcc.Volts : ground.Volts, 50);

    private void Converted()
    {
        if (24 < pulses)
        {
            if (clockHigh || PowerDownSeconds > simulation.Time - fell)
            {
                ConvertAfter(PowerDownSeconds); // more pulses may come
                return;
            }
            int selected = Math.Min(pulses - 24, 3);
            pulses = 0;
            if (selected != gainPulses)
            {
                gainPulses = selected;
                double settled = fell + SettlingSeconds - simulation.Time;
                if (0 < settled)
                {
                    ConvertAfter(settled);
                    return;
                }
            }
        }
        if (0 == pulses)
        {
            double counts = Load * 1000 * 100 * gainPulses switch { 1 => 1, 2 => 0, _ => 0.5 };
            reading = (int)Math.Clamp(Math.Round(counts), -0x800000, 0x7FFFFF) & 0xFFFFFF;
            Level(false);
        }
        ConvertAfter(PeriodSeconds);
    }

    public double Get(int control) => Load;

    public void Set(int control, double value) => Load = value;
}

/// <summary>
/// An infrared receiver (a 38 kHz demodulator, as the VS1838B): DAT is high (from VCC) at rest and low while it
/// receives a burst. <see cref="Send"/> puts an NEC frame on DAT: a 9 ms burst, 4.5 ms of space, 32 bits (the address,
/// its complement, the command, and its complement, least significant bit first), each a 562.5 µs burst and a space of
/// 562.5 µs (a 0) or 1687.5 µs (a 1), and a final burst. Repeat codes are not sent.
/// </summary>
public sealed class InfraredReceiver
{
    private readonly CircuitSimulation simulation;
    private readonly Node vcc, ground;
    private readonly Driver output;
    private double busyUntil;

    public InfraredReceiver(CircuitSimulation simulation, Node vcc, Node ground, Node dat)
    {
        this.simulation = simulation;
        this.vcc = vcc;
        this.ground = ground;
        output = simulation.Network.Add(new Driver(dat));
        Idle();
    }

    private void Idle() => output.Drive(vcc.Volts, 1000);

    /// <summary>How many frames the receiver has put on DAT.</summary>
    public int FramesSent { get; private set; }

    /// <summary>Sends an NEC frame with <paramref name="address"/> and <paramref name="command"/>; a frame that starts
    /// while one is being sent waits for it.</summary>
    public void Send(byte address, byte command)
    {
        if (2.5 > vcc.Volts - ground.Volts)
        {
            return;
        }
        double at = Math.Max(0, busyUntil - simulation.Time);
        void Burst(double seconds)
        {
            simulation.After(at, () => output.Drive(ground.Volts, 50));
            at += seconds;
        }
        void Space(double seconds)
        {
            simulation.After(at, Idle);
            at += seconds;
        }
        Burst(9e-3);
        Space(4.5e-3);
        uint frame = (uint)(address | (byte)~address << 8 | command << 16 | (byte)~command << 24);
        for (int bit = 0; 32 > bit; ++bit)
        {
            Burst(562.5e-6);
            Space(0 != (frame >> bit & 1) ? 1687.5e-6 : 562.5e-6);
        }
        Burst(562.5e-6);
        Space(0);
        busyUntil = simulation.Time + at;
        ++FramesSent;
    }
}

/// <summary>An infrared remote: each button sends its NEC command (address 0) to every receiver in the design.</summary>
public sealed class InfraredRemote(IReadOnlyList<InfraredReceiver> receivers, IReadOnlyList<byte> commands) : IPartControls
{
    private int held = -1;

    public double Get(int control) => control == held ? 1 : 0;

    public void Set(int control, double value)
    {
        if (0.5 > value)
        {
            if (control == held)
            {
                held = -1;
            }
            return;
        }
        held = control;
        foreach (var receiver in receivers)
        {
            receiver.Send(0x00, commands[control]);
        }
    }
}

/// <summary>
/// A hobby servo (as the SG90): the width of each high pulse on PWM sets the horn's angle, 544 µs for 0° to 2400 µs
/// for 180° (the Arduino Servo library's defaults), held between pulses; a pulse outside 400 µs to 2600 µs is ignored.
/// The horn turns at a steady 60° in 0.1 s, the SG90's commonly quoted speed at 4.8 V with no load, whatever the supply.
/// It needs 4 V or more on V+, and stops where it is without it.
/// </summary>
public sealed class ServoMotor
{
    private const double DegreesPerSecond = 600;

    private readonly CircuitSimulation simulation;
    private double rose = double.NaN, from = 90, target = 90, started;

    public ServoMotor(CircuitSimulation simulation, Node supply, Node ground, Node pwm)
    {
        this.simulation = simulation;
        supply.Changed += _ =>
        {
            if (4.0 > supply.Volts - ground.Volts)
            {
                TurnTo(Angle);
            }
        };
        var signal = TimedInputs.Family.Input(pwm);
        signal.Changed += changed =>
        {
            if (changed.Level)
            {
                rose = simulation.Time;
                return;
            }
            double width = simulation.Time - rose;
            if (400e-6 <= width && 2600e-6 >= width && 4.0 <= supply.Volts - ground.Volts)
            {
                TurnTo(Math.Clamp((width - 544e-6) / (2400e-6 - 544e-6) * 180, 0, 180));
                PulseMicroseconds = width * 1e6;
            }
        };
    }

    /// <summary>The horn's angle in degrees, 0 to 180; 90 until the first pulse.</summary>
    public double Angle
    {
        get
        {
            double most = Math.Max(0, simulation.Time - started) * DegreesPerSecond;
            return from + Math.Clamp(target - from, -most, most);
        }
    }

    private void TurnTo(double angle)
    {
        from = Angle;
        started = simulation.Time;
        target = angle;
    }

    /// <summary>The width of the last pulse, in microseconds.</summary>
    public double PulseMicroseconds { get; private set; }
}

/// <summary>
/// An A4988 stepper motor driver (Pololu's carrier). It is on while ENABLE is low and RESET and SLEEP are high, with
/// 3 V or more on VDD and 8 V or more on VMOT. Each rising edge of STEP moves one microstep (full, 1/2, 1/4, 1/8, or
/// 1/16 step as MS1 to MS3 choose: 000, 100, 010, 110, 111), forward with DIR high and back with DIR low. The coil
/// outputs drive each coil with VMOT times the cosine (coil 1) or sine (coil 2) of the electrical angle, which starts
/// at 45° and turns 90° a full step: 1A and 1B (2A and 2B) at VMOT × (1 ± cos) / 2 behind 1 Ω. RESET low returns to
/// 45°; while off, the outputs are released. The current limit is not modeled.
/// </summary>
public sealed class StepperDriver
{
    private readonly Node vdd, vmot, ground;
    private readonly DigitalSignal enable, reset, sleep, direction, ms1, ms2, ms3;
    private readonly Driver a1, a2, b1, b2;

    public StepperDriver(CircuitSimulation simulation, Func<string, Node> pin)
    {
        var network = simulation.Network;
        vdd = pin("VDD");
        vmot = pin("VMOT");
        ground = pin("GND");
        DigitalSignal Input(string name) => TimedInputs.Family.Input(pin(name));
        enable = Input("EN");
        reset = Input("RST");
        sleep = Input("SLP");
        direction = Input("DIR");
        ms1 = Input("MS1");
        ms2 = Input("MS2");
        ms3 = Input("MS3");
        a1 = network.Add(new Driver(pin("1A")));
        a2 = network.Add(new Driver(pin("1B")));
        b1 = network.Add(new Driver(pin("2A")));
        b2 = network.Add(new Driver(pin("2B")));
        var step = Input("STEP");
        step.Changed += signal =>
        {
            if (signal.Level && On)
            {
                Position += (direction.Level ? 1 : -1) * 16 / Microsteps;
                Drive();
            }
        };
        foreach (var signal in new[] { enable, reset, sleep })
        {
            signal.Changed += _ =>
            {
                if (!reset.Level)
                {
                    Position = 0;
                }
                Drive();
            };
        }
        vmot.Changed += _ => Drive();
        Drive();
    }

    /// <summary>The position in sixteenths of a full step from the home state (45°).</summary>
    public int Position { get; private set; }

    /// <summary>Microsteps a full step, from MS1 to MS3.</summary>
    public int Microsteps => (ms1.Level, ms2.Level, ms3.Level) switch
    {
        (false, false, false) => 1,
        (true, false, false) => 2,
        (false, true, false) => 4,
        (true, true, false) => 8,
        _ => 16,
    };

    public bool On => !enable.Level && reset.Level && sleep.Level && 3.0 <= vdd.Volts - ground.Volts &&
        8.0 <= vmot.Volts - ground.Volts;

    private bool driving;

    private void Drive()
    {
        bool on = On;
        if (!on)
        {
            if (driving)
            {
                a1.Release();
                a2.Release();
                b1.Release();
                b2.Release();
                driving = false;
            }
            return;
        }
        driving = true;
        double angle = (45 + Position * 90.0 / 16) * Math.PI / 180;
        double supply = vmot.Volts - ground.Volts;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        a1.Drive(ground.Volts + supply * (1 + cos) / 2, 1);
        a2.Drive(ground.Volts + supply * (1 - cos) / 2, 1);
        b1.Drive(ground.Volts + supply * (1 + sin) / 2, 1);
        b2.Drive(ground.Volts + supply * (1 - sin) / 2, 1);
    }
}

/// <summary>
/// A bipolar stepper motor (as a NEMA 17, 200 steps a revolution) with two 20 Ω coils, A (A+ to A−) and B (B+ to B−).
/// The rotor follows the coils' field: the electrical angle is the angle of (voltage across A, voltage across B), and
/// each turn of it moves the shaft 7.2° (four full steps). With less than 0.5 V across both coils, the shaft holds
/// still.
/// </summary>
public sealed class StepperMotor
{
    private readonly Node aPlus, aMinus, bPlus, bMinus;
    private double electrical = double.NaN;
    private bool pending;

    public StepperMotor(CircuitSimulation simulation, Node aPlus, Node aMinus, Node bPlus, Node bMinus)
    {
        this.aPlus = aPlus;
        this.aMinus = aMinus;
        this.bPlus = bPlus;
        this.bMinus = bMinus;
        simulation.Network.Add(new Conductance(aPlus, aMinus, 20));
        simulation.Network.Add(new Conductance(bPlus, bMinus, 20));
        // The rotor follows once the four ends have all changed, not each end's change on its way.
        void Changed()
        {
            if (!pending)
            {
                pending = true;
                simulation.After(0, () =>
                {
                    pending = false;
                    Follow();
                });
            }
        }
        foreach (var node in new[] { aPlus, aMinus, bPlus, bMinus })
        {
            node.Changed += _ => Changed();
        }
        Changed();
    }

    /// <summary>The shaft's angle in degrees, counted on from where it started (it can exceed 360).</summary>
    public double Angle { get; private set; }

    /// <summary>The shaft's angle in full steps (1.8° each).</summary>
    public double Steps => Angle / 1.8;

    private void Follow()
    {
        double a = aPlus.Volts - aMinus.Volts, b = bPlus.Volts - bMinus.Volts;
        if (0.5 > Math.Sqrt(a * a + b * b))
        {
            return;
        }
        double angle = Math.Atan2(b, a) * 180 / Math.PI;
        if (double.IsNaN(electrical))
        {
            electrical = angle;
            return;
        }
        double turn = angle - electrical;
        turn -= 360 * Math.Round(turn / 360);
        electrical = angle;
        Angle += turn / 50;
    }
}

/// <summary>
/// Adafruit's DRV2605L haptic motor driver breakout (<see cref="Drv2605"/>) with an ERM vibration motor on OUT+ and
/// OUT-. While powered (1.8 V or more on VIN), IN/TRIG is the chip's trigger input (a logic level) and, in the analog
/// or PWM input mode, its input level (its voltage over VIN's). OUT+ is driven at the drive level times the supply
/// above GND and OUT- at GND, through 1 Ω, so a meter across the motor or a logic analyzer on OUT+ shows the drive;
/// in standby or unpowered, both are pulled to GND through 15 kΩ (SLOS854 8.6.4), and with HI_Z set they are
/// released. Losing power resets the chip's registers.
/// </summary>
public sealed class HapticMotorDriver
{
    private readonly CircuitSimulation simulation;
    private readonly Func<bool> powered;
    private readonly Node supply, ground, input;
    private readonly Driver positive, negative;
    private bool wasPowered;
    private long schedule;

    public HapticMotorDriver(CircuitSimulation simulation, Drv2605 chip, Func<bool> powered, Node supply, Node ground,
        Node input, Driver positive, Driver negative)
    {
        this.simulation = simulation;
        Chip = chip;
        this.powered = powered;
        this.supply = supply;
        this.ground = ground;
        this.input = input;
        this.positive = positive;
        this.negative = negative;
        var trigger = TimedInputs.Family.Input(input);
        trigger.Changed += signal =>
        {
            if (powered()) chip.SetTrigger(signal.Level);
        };
        input.Changed += _ => chip.InputLevel = InputFraction();
        supply.Changed += _ => Update();
        ground.Changed += _ => Update();
        chip.OutputChanged += Update;
        positive.Drive(0, 15_000);
        negative.Drive(0, 15_000);
    }

    /// <summary>The DRV2605L.</summary>
    public Drv2605 Chip { get; }

    /// <summary>The motor's drive now, 0 to 1 of full scale; 0 while unpowered.</summary>
    public double DriveLevel => powered() ? Chip.DriveLevel : 0;

    private double InputFraction()
    {
        double span = supply.Volts - ground.Volts;
        return 0 < span ? Math.Clamp((input.Volts - ground.Volts) / span, 0, 1) : 0;
    }

    private void Update()
    {
        bool on = powered();
        // Losing power loses the registers: the chip comes back at its reset values.
        if (!on && wasPowered) Chip.Reset();
        wasPowered = on;
        if (!on || Chip.Standby)
        {
            positive.Drive(ground.Volts, 15_000);
            negative.Drive(ground.Volts, 15_000);
            return;
        }
        if (Chip.HighImpedance)
        {
            positive.Release();
            negative.Release();
            return;
        }
        positive.Drive(ground.Volts + Chip.DriveLevel * (supply.Volts - ground.Volts), 1);
        negative.Drive(ground.Volts, 1);
        if (Chip.NextChange is double next)
        {
            long ticket = ++schedule;
            simulation.After(Math.Max(0, next - simulation.Time), () =>
            {
                if (ticket == schedule) Update();
            });
        }
    }
}
