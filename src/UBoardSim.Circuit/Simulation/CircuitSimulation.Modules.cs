// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using UBoardSim.Circuit.Chips;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Circuit.Modules;
using UBoardSim.Components;
using UBoardSim.Components.Sound;
using UBoardSim.Components.Storage;

namespace UBoardSim.Circuit.Simulation;

/// <summary>A running part's controls (<see cref="ModuleSpec.Controls"/>), by index: a switch is 0 or 1, a momentary
/// button 1 while held, a slider its value.</summary>
public interface IPartControls
{
    double Get(int control);

    void Set(int control, double value);
}

public sealed partial class CircuitSimulation
{
    /// <summary>A switch contact's closed resistance.</summary>
    public const double ContactOhms = 0.05;

    /// <summary>A CAN bus with more than this between its lines goes back to recessive too slowly.</summary>
    private const double LeastBusTerminationOhms = 1000;

    /// <summary>The I2C devices on the circuit's wires.</summary>
    private readonly List<WireI2cSlave> wireDevices = [];

    /// <summary>The infrared receivers, which every infrared remote sends to.</summary>
    private readonly List<InfraredReceiver> infraredReceivers = [];

    /// <summary>A 48-bit serial number from a part's id (FNV-1a), the same at every run.</summary>
    private static long StableSerial(string id)
    {
        ulong hash = 14695981039346656037;
        foreach (char c in id)
        {
            hash = (hash ^ c) * 1099511628211;
        }
        return (long)(hash & 0xFFFF_FFFF_FFFF);
    }

    /// <summary>The touch controllers of the touch screens, by part id.</summary>
    private readonly Dictionary<string, Ft6206> touchScreens = [];

    /// <summary>The touch controller of a touch screen part, or null.</summary>
    public Ft6206? TouchScreen(string id) => touchScreens.GetValueOrDefault(id);

    /// <summary>A UID written as hexadecimal bytes ("DE AD BE EF"); four or seven bytes, or the default card's.</summary>
    private static byte[] ParseUid(string text)
    {
        var bytes = text.Split([' ', ':', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => byte.TryParse(part, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out byte value) ? (byte?)value : null).ToList();
        return bytes.Count is 4 or 7 && bytes.All(value => null != value)
            ? bytes.Select(value => value!.Value).ToArray()
            : [0xDE, 0xAD, 0xBE, 0xEF];
    }

    private static double Setting(PartInstance part, ModuleSpec spec, string name)
    {
        if (null != part.Params && part.Params.TryGetValue(name, out var value) && JsonValueKind.Number == value.ValueKind)
        {
            return value.GetDouble();
        }
        if (spec.Controls.FirstOrDefault(control => name == control.Param) is { } control)
        {
            return control.Default;
        }
        return spec.Settings.TryGetValue(name, out object? setting) && setting is double number ? number : 0;
    }

    private static string TextSetting(PartInstance part, ModuleSpec spec, string name) =>
        null != part.Params && part.Params.TryGetValue(name, out var value) && JsonValueKind.String == value.ValueKind
            ? value.GetString() ?? ""
            : spec.Settings.TryGetValue(name, out object? setting) && setting is string text ? text : "";

    private void AddModule(PartInstance part, ModuleSpec spec)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        double S(string name) => Setting(part, spec, name);
        switch (part.Type)
        {
            case UsbConnector:
                AddUsbConnector(part);
                break;
            case LithiumBattery:
                AddBattery(part, S(BatteryChargeParam));
                break;
            case Ap2112:
                AddAp2112(part);
                break;
            case Mcp73831:
                AddMcp73831(part);
                break;
            case "slide-switch":
                behaviors[part.Id] = new SlideSwitchState(this, N("1"), N("2"), N("3"), S("position"), S(SwitchContact.BounceParam));
                break;
            case "dip-switch-8":
                behaviors[part.Id] = new DipSwitchState(Enumerable.Range(1, 8)
                    .Select(i => new SwitchContact(this, Network.Add(new Conductance(N($"{i}a"), N($"{i}b"), OpenOhms)), ContactOhms)).ToList(),
                    [.. Enumerable.Range(1, 8).Select(i => S($"s{i}")), S(SwitchContact.BounceParam)]);
                break;
            case "slide-potentiometer":
                behaviors[part.Id] = new PotentiometerControls([new PotentiometerState(Network, N("GND"), N("SIG"),
                    N("VCC"), S("ohms"), S("position"))], null);
                break;
            case "analog-joystick":
                behaviors[part.Id] = new PotentiometerControls(
                    [
                        new PotentiometerState(Network, N("GND"), N("HORZ"), N("VCC"), 10_000, S("horz")),
                        new PotentiometerState(Network, N("GND"), N("VERT"), N("VCC"), 10_000, S("vert")),
                    ],
                    new SwitchContact(this, Network.Add(new Conductance(N("SEL"), N("GND"), OpenOhms)), ContactOhms)
                    {
                        Bounces = 0.5 <= S(SwitchContact.BounceParam),
                    });
                break;
            case "photoresistor-sensor":
                behaviors[part.Id] = new ResistiveSensor(Network, N("VCC"), N("GND"), N("AO"), N("DO"), S("lux"),
                    S("threshold"), Photoresistor.Ohms, sensorOnTop: false, lowAbove: false);
                break;
            case "ntc-temperature-sensor":
                behaviors[part.Id] = new ResistiveSensor(Network, N("VCC"), N("GND"), N("OUT"), null, S("temperature"),
                    0, Thermistor.Ohms, sensorOnTop: false, lowAbove: false);
                break;
            case "gas-sensor":
                behaviors[part.Id] = new ResistiveSensor(Network, N("VCC"), N("GND"), N("AOUT"), N("DOUT"), S("ppm"),
                    S("threshold"), GasSensor.Ohms, sensorOnTop: true, lowAbove: true);
                break;
            case "pir-motion-sensor":
                behaviors[part.Id] = new MotionSensor(this, N("VCC"), N("GND"), Network.Add(new Driver(N("OUT"))), S("delay"));
                break;
            case "rotary-encoder":
                behaviors[part.Id] = new RotaryEncoder(this, Network, N("+"), N("GND"), N("CLK"), N("DT"), N("SW"),
                    S(SwitchContact.BounceParam));
                break;
            case "rgb-led":
            {
                bool anode = "anode" == TextSetting(part, spec, "common");
                Diode Led(string pin, double volts) => Network.Add(anode
                    ? new Diode(N("COM"), N(pin), volts)
                    : new Diode(N(pin), N("COM"), volts));
                behaviors[part.Id] = new RgbLedState(Led("R", 2.0), Led("G", 3.2), Led("B", 3.2));
                break;
            }
            case "led-bar-graph":
            {
                double volts = ForwardVolts(TextSetting(part, spec, "color"));
                behaviors[part.Id] = new BarGraphState(Enumerable.Range(1, 10)
                    .Select(i => Network.Add(new Diode(N($"A{i}"), N($"C{i}"), volts))).ToList());
                break;
            }
            case "buzzer":
                Network.Add(new Conductance(N("2"), N("1"), 10_000));
                behaviors[part.Id] = new BuzzerState(this, N("2"), N("1"), 0.5 <= S(ISoundingPart.AudibleParam));
                soundingParts.Add((ISoundingPart)behaviors[part.Id]);
                break;
            case "speaker":
                behaviors[part.Id] = new SpeakerState(this, N("+"), N("-"), 0.5 <= S(ISoundingPart.AudibleParam));
                soundingParts.Add((ISoundingPart)behaviors[part.Id]);
                break;
            case "max4466" or "max9814" or "sph0645" or "mp34dt01":
                AddMicrophone(part, spec, N, S);
                break;
            case "ov5640":
                AddCamera(part, spec, N);
                break;
            case "max98357":
                behaviors[part.Id] = new I2sAmplifier(this, N("VIN"), N("GND"), N("SD"), N("GAIN"), N("DIN"), N("BCLK"), N("LRC"), N("SPK+"), N("SPK-"));
                break;
            case "pam8302":
            {
                var amplifier = new AnalogAmplifier(this, N("VIN"), N("GND"), N("SD"), N("A-"), N("A+"), N("SPK+"), N("SPK-"), S("volume"));
                behaviors[part.Id] = amplifier;
                analogUpdates.Add(amplifier.Update);
                break;
            }
            case "relay-module":
                behaviors[part.Id] = new RelayModule(Network, N("VCC"), N("GND"), N("IN"), N("COM"), N("NO"), N("NC"),
                    "low" == TextSetting(part, spec, "trigger"));
                break;
            case StemmaBreakout.Type:
                Network.Add(new Conductance(N("VIN"), N("SDA"), ModuleCatalog.I2cPullUpOhms));
                Network.Add(new Conductance(N("VIN"), N("SCL"), ModuleCatalog.I2cPullUpOhms));
                behaviors[part.Id] = new StemmaBreakout(Network, part.Id, N("VIN"), N("GND"));
                break;
            case "can-pal":
            {
                var transceiver = new CanTransceiver(this, N("VCC"), N("GND"), N("RX"), N("TX"), N("SLNT"), N("CANH"), N("CANL"),
                    0.5 <= S("termination"));
                behaviors[part.Id] = transceiver;
                analogUpdates.Add(() =>
                {
                    transceiver.Update();
                    if (LeastBusTerminationOhms < transceiver.BusOhms)
                    {
                        Warnings.Add($"{part.Id}: no resistor joins CANH and CANL, so a real bus would pass few frames. Turn the termination on " +
                            "at the two boards at the bus's ends.");
                    }
                });
                break;
            }
            case "relay-dpdt":
                behaviors[part.Id] = new DpdtRelay(Network, N("COIL1"), N("COIL2"),
                    [(N("P1"), N("NO1"), N("NC1")), (N("P2"), N("NO2"), N("NC2"))]);
                break;
            case "clock-generator":
                behaviors[part.Id] = new ClockGenerator(this, Network.Add(new Driver(N("CLK"))), N("GND"), S("frequency"));
                break;
            case "gate-not" or "gate-and" or "gate-or" or "gate-xor" or "gate-nand" or "mux-2" or "flip-flop-d"
                or "flip-flop-dsr":
                AddLogicPart(part);
                break;
            case "lcd1602" or "lcd2004":
            {
                var lcd = "lcd1602" == part.Type ? new Hd44780(16, 2, () => Time) : new Hd44780(20, 4, () => Time);
                behaviors[part.Id] = new ParallelLcd(Network, lcd, N("VDD"), N("VSS"), N("RS"), N("RW"), N("E"),
                    Enumerable.Range(0, 8).Select(i => N($"D{i}")).ToList(), N("A"), N("K"));
                if (!IsWired(new PinRef(part.Id, "V0")))
                {
                    Warnings.Add($"{part.Id}: V0 is not connected, so a real LCD shows no characters; wire it to the wiper of " +
                        "a potentiometer between VDD and VSS, or to VSS.");
                }
                break;
            }
            case "lcd1602-i2c" or "lcd2004-i2c":
            {
                var lcd = "lcd1602-i2c" == part.Type ? new Hd44780(16, 2, () => Time) : new Hd44780(20, 4, () => Time);
                var backpack = new LcdBackpack(lcd, (byte)S("address"));
                var power = AddI2cModule(part, backpack, "VCC", "GND");
                bool started = false;
                N("VCC").Changed += _ =>
                {
                    if (started == power()) return;
                    started = !started;
                    lcd.Reset();
                    backpack.Reset();
                };
                behaviors[part.Id] = new CharacterLcdState(lcd, () => power() && backpack.Backlight);
                break;
            }
            case "ssd1306":
            {
                var oled = new Ssd1306((byte)S("address"), () => Time);
                behaviors[part.Id] = oled;
                AddI2cModule(part, oled, "VCC", "GND");
                RunAtItsTimes(oled, () => { });
                break;
            }
            case "sh1107":
                behaviors[part.Id] = new Sh1107((byte)S("address"));
                AddI2cModule(part, (II2cDevice)behaviors[part.Id], "VCC", "GND");
                break;
            case "mpu6050":
            {
                var mpu = new Mpu6050(() => Time);
                var mpuPowered = AddI2cModule(part, mpu, "VCC", "GND");
                if (IsWired(new PinRef(part.Id, "INT")))
                {
                    Node supply = N("VCC");
                    var interrupt = Network.Add(new Driver(N("INT")));
                    WireInterrupt(mpu, mpuPowered, supply, powered =>
                    {
                        if (!powered || (mpu.InterruptPinHigh && mpu.InterruptOpenDrain)) interrupt.Release();
                        else interrupt.Drive(mpu.InterruptPinHigh ? Math.Min(RegulatorVolts, supply.Volts) : 0, InterruptOhms);
                    });
                }
                // The module pulls AD0 low.
                Network.Add(new Conductance(N("AD0"), N("GND"), 4_700));
                var ad0 = LogicFamily.Avr.Input(N("AD0"));
                mpu.Ad0High = ad0.Level;
                ad0.Changed += signal => mpu.Ad0High = signal.Level;
                behaviors[part.Id] = new SensorControls(spec, part, values =>
                {
                    mpu.Acceleration = (values[0], values[1], values[2]);
                    mpu.AngularRate = (values[3], values[4], values[5]);
                    mpu.Temperature = values[6];
                }, mpu);
                break;
            }
            case "bmp180":
            {
                var sensor = new Bmp180();
                AddI2cModule(part, sensor, "VIN", "GND");
                behaviors[part.Id] = new SensorControls(spec, part, values =>
                {
                    sensor.Temperature = values[0];
                    sensor.Pressure = values[1];
                }, sensor);
                break;
            }
            case "bme280":
            {
                var sensor = new Bme280(now: () => Time);
                AddI2cModule(part, sensor, "VIN", "GND");
                behaviors[part.Id] = new SensorControls(spec, part, values =>
                {
                    sensor.Temperature = values[0];
                    sensor.Pressure = values[1];
                    sensor.Humidity = values[2];
                }, sensor);
                break;
            }
            case "lsm6dsox" or Lsm6dsr:
            {
                const double AddressPullDownOhms = 10_000;
                bool bare = Lsm6dsr == part.Type;
                var sensor = new Lsm6dsox(now: () => Time, model: bare ? Lsm6dsModel.Lsm6dsr : Lsm6dsModel.Lsm6dsox);
                string addressPin = bare ? "SA0" : "DO";
                var powered = bare ? AddBareLsm6dsr(part, sensor) : AddI2cModule(part, sensor, "VIN", "GND");
                if (!bare) Network.Add(new Conductance(N(addressPin), N("GND"), AddressPullDownOhms));
                var address = LogicFamily.Avr.Input(N(addressPin));
                sensor.Sa0High = address.Level;
                address.Changed += signal => sensor.Sa0High = signal.Level;
                WireInterrupt(part, "INT1", sensor, () => sensor.Interrupt1, powered);
                WireInterrupt(part, "INT2", sensor, () => sensor.Interrupt2, powered);
                const int Steps = 7, Tap = 8;
                bool tapped = false;
                behaviors[part.Id] = new SensorControls(spec, part, values =>
                {
                    sensor.StepsPerMinute = values[Steps];
                    if (0 != values[Tap] && !tapped) sensor.Tap();
                    tapped = 0 != values[Tap];
                    sensor.Acceleration = (values[0], values[1], values[2]);
                    sensor.AngularRate = (values[3], values[4], values[5]);
                    sensor.Temperature = values[6];
                }, sensor);
                break;
            }
            case "vl53l1x":
            {
                var sensor = new Vl53l1x(now: () => Time);
                AddI2cModule(part, sensor, "VIN", "GND");
                behaviors[part.Id] = new SensorControls(spec, part, values => sensor.Distance = values[0], sensor);
                break;
            }
            case "pmsa003i":
            {
                var sensor = new Pmsa003i(now: () => Time);
                AddI2cModule(part, sensor, "VIN", "GND");
                behaviors[part.Id] = new SensorControls(spec, part, values =>
                {
                    sensor.Concentration = (values[0], values[1], values[2]);
                    for (int i = 0; 6 > i; ++i) sensor.Counts[i] = values[3 + i];
                    sensor.SpoilsReads = 0.5 <= values[9];
                }, sensor);
                break;
            }
            case "ltr390":
            {
                var sensor = new Ltr390(() => Time);
                var powered = AddI2cModule(part, sensor, "VIN", "GND");
                if (IsWired(new PinRef(part.Id, "INT"))) WireInterrupt(sensor, powered, N("VIN"), Network.Add(new Driver(N("INT"))));
                behaviors[part.Id] = new SensorControls(spec, part, values =>
                {
                    sensor.Lux = values[0];
                    sensor.UvIndex = values[1];
                }, sensor);
                break;
            }
            case "drv2605l":
            {
                var chip = new Drv2605(() => Time);
                var powered = AddI2cModule(part, chip, "VIN", "GND");
                behaviors[part.Id] = new HapticMotorDriver(this, chip, powered, N("VIN"), N("GND"), N("IN"),
                    Network.Add(new Driver(N("OUT+"))), Network.Add(new Driver(N("OUT-"))));
                break;
            }
            case "max7219-matrix":
            {
                var chain = new Max7219Chain(Math.Clamp((int)S("chain"), 1, 8), InputPin(part, "CS"));
                var din = InputSignal(part, "DIN");
                InputSignal(part, "CLK").Changed += clock =>
                {
                    if (clock.Level)
                    {
                        chain.ShiftIn(din.Level);
                    }
                };
                behaviors[part.Id] = chain;
                break;
            }
            case "nokia5110":
            {
                var lcd = new Pcd8544(InputPin(part, "CE"), InputPin(part, "DC"), InputSignal(part, "RST"));
                AddSpi(part, lcd, "DIN", "CLK", "CE", null);
                var backlight = N("BL");
                behaviors[part.Id] = new GlcdState(lcd, () => 2.0 <= backlight.Volts - N("GND").Volts);
                break;
            }
            case "ili9341" or "ili9341-cap-touch":
            {
                var display = new St7789Display(null, InputPin(part, "CS"), InputPin(part, "DC"),
                    InputSignal(part, "RST"))
                {
                    MirrorRows = false, PanelNeedsInversion = false, PanelIsBgr = true, Readable = true,
                };
                AddSpi(part, display, "MOSI", "SCK", "CS", "MISO");
                behaviors[part.Id] = display;
                if ("ili9341-cap-touch" == part.Type)
                {
                    var touch = new Ft6206();
                    AddI2cModule(part, touch, "VCC", "GND");
                    touchScreens[part.Id] = touch;
                }
                break;
            }
            case "epaper-29":
                AddEpaper(part);
                break;
            case "microsd":
            {
                byte[] image = Remembered(part, CardBytes) is { } kept ? [.. kept] : NewCard();
                // The socket's card-detect switch, closed with a card in.
                Network.Add(new Conductance(N("CD"), N("GND"), ContactOhms));
                var card = new SdCard(image, null, InputPin(part, "CS"));
                AddSpi(part, card, "DI", "SCK", "CS", "DO");
                behaviors[part.Id] = card;
                cards[part.Id] = card;
                break;
            }
            case QspiFlashChip:
                AddSpiFlash(part);
                break;
            case "rfid-rc522":
            {
                var reader = new Mfrc522(InputPin(part, "SDA"), InputSignal(part, "RST"), () => Time);
                if (IsWired(new PinRef(part.Id, "IRQ")))
                {
                    Node supply = N("3.3V"), ground = N("GND");
                    var interrupt = Network.Add(new Driver(N("IRQ")));
                    WireInterrupt(reader, () => 1.8 <= supply.Volts - ground.Volts, supply, powered =>
                    {
                        if (!powered || (reader.InterruptPinHigh && reader.InterruptOpenDrain)) interrupt.Release();
                        else interrupt.Drive(reader.InterruptPinHigh ? supply.Volts : ground.Volts, InterruptOhms);
                    });
                }
                reader.Card.Uid = ParseUid(TextSetting(part, spec, "uid"));
                AddSpi(part, reader, "MOSI", "SCK", "SDA", "MISO");
                behaviors[part.Id] = new RfidControls(reader, S("card"));
                break;
            }
            case "hc-sr04":
                behaviors[part.Id] = new UltrasonicSensor(this, N("VCC"), N("GND"), N("TRIG"),
                    Network.Add(new Driver(N("ECHO"))), S("distance"));
                break;
            case "dht22":
                Network.Add(new Conductance(N("VCC"), N("SDA"), 10_000));
                behaviors[part.Id] = new Dht22Sensor(this, N("VCC"), N("GND"), N("SDA"), S("temperature"),
                    S("humidity"));
                break;
            case "ds18b20":
                behaviors[part.Id] = new OneWireThermometer(this, N("VDD"), N("GND"), N("DQ"), S("temperature"),
                    StableSerial(part.Id));
                break;
            case "neopixel":
                behaviors[part.Id] = new NeoPixelChain(this, 1, N("VDD"), N("VSS"), N("DIN"), N("DOUT"));
                break;
            case "led-ring":
                behaviors[part.Id] = new NeoPixelChain(this, Math.Clamp((int)S("pixels"), 1, 256), N("VCC"), N("GND"),
                    N("DIN"), N("DOUT"));
                break;
            case "neopixel-matrix":
                behaviors[part.Id] = new NeoPixelChain(this,
                    Math.Clamp((int)S("rows"), 1, 32) * Math.Clamp((int)S("columns"), 1, 32), N("VCC"), N("GND"),
                    N("DIN"), N("DOUT"));
                break;
            case "tm1637-7segment":
                Network.Add(new Conductance(N("VCC"), N("CLK"), 10_000));
                Network.Add(new Conductance(N("VCC"), N("DIO"), 10_000));
                behaviors[part.Id] = new Tm1637Display(this, N("CLK"), N("DIO"));
                break;
            case "hx711":
                behaviors[part.Id] = new LoadCellAmplifier(this, N("VCC"), N("GND"), N("SCK"), N("DT"), S("load"));
                break;
            case "ir-receiver":
            {
                var receiver = new InfraredReceiver(this, N("VCC"), N("GND"), N("DAT"));
                infraredReceivers.Add(receiver);
                behaviors[part.Id] = receiver;
                break;
            }
            case "ir-remote":
                behaviors[part.Id] = new InfraredRemote(infraredReceivers,
                    ModuleCatalog.RemoteButtons.Select(button => button.Command).ToList());
                break;
            case "servo":
                behaviors[part.Id] = new ServoMotor(this, N("V+"), N("GND"), N("PWM"));
                break;
            case "a4988":
                Network.Add(new Conductance(N("GND"), N("GND2"), ContactOhms));
                behaviors[part.Id] = new StepperDriver(this, N);
                break;
            case "stepper-motor":
                behaviors[part.Id] = new StepperMotor(this, N("A+"), N("A-"), N("B+"), N("B-"));
                break;
            case "ds1307":
            {
                var clock = new Ds1307(() => Time);
                behaviors[part.Id] = clock;
                var powered = AddI2cModule(part, clock, "5V", "GND");
                if (IsWired(new PinRef(part.Id, "SQW")))
                {
                    var squareWave = Network.Add(new Driver(N("SQW")));
                    WireInterrupt(clock, powered, N("5V"), on =>
                    {
                        if (on && clock.OutputLow) squareWave.Drive(N("GND").Volts, SquareWaveOhms);
                        else squareWave.Release();
                    });
                }
                break;
            }
        }
    }

    /// <summary>
    /// Puts an I2C device on a module's SDA and SCL pins, with the module's 10 kΩ pull-ups to its supply pin and a
    /// 1 kΩ load across its supply (5 mA at 5 V), so that a module whose supply pin is left open is not powered through
    /// its pull-ups. Returns whether the module is powered: 1.8 V or more from <paramref name="groundPin"/> to
    /// <paramref name="supplyPin"/>. The device starts over when its supply comes back.
    /// </summary>
    private Func<bool> AddI2cModule(PartInstance part, II2cDevice device, string supplyPin, string groundPin)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        Node supply = N(supplyPin), ground = N(groundPin), sda = N("SDA"), scl = N("SCL");
        Network.Add(new Conductance(supply, sda, ModuleCatalog.I2cPullUpOhms));
        Network.Add(new Conductance(supply, scl, ModuleCatalog.I2cPullUpOhms));
        Network.Add(new Conductance(supply, ground, 1_000));
        bool Powered() => 1.8 <= supply.Volts - ground.Volts;
        wireDevices.Add(new WireI2cSlave(Network, sda, scl, device, Powered));
        bool wasPowered = false;
        void FollowSupply(Node node)
        {
            if (wasPowered == Powered()) return;
            wasPowered = !wasPowered;
            if (wasPowered) device.PowerOn();
            else device.PowerOff();
        }
        supply.Changed += FollowSupply;
        ground.Changed += FollowSupply;
        return Powered;
    }

    /// <summary>The output of a sensor module's 3.3 V regulator, and an interrupt pin's resistance when driven.</summary>
    private const double RegulatorVolts = 3.3, InterruptOhms = 50;

    /// <summary>The DS1307's SQW/OUT pulling low: 0.4 V at 5 mA, the data sheet's largest VOL.</summary>
    private const double SquareWaveOhms = 80;

    /// <summary>Puts the LTR-390's open-drain INT on its net, with the breakout's 10 kΩ to its 3.3 V regulator.</summary>
    private void WireInterrupt(Ltr390 sensor, Func<bool> powered, Node supply, Driver pin)
    {
        const double PullUpOhms = 10_000;
        WireInterrupt(sensor, powered, supply, on =>
        {
            if (!on) pin.Release();
            else if (sensor.InterruptLow) pin.Drive(0, InterruptOhms);
            else pin.Drive(Math.Min(RegulatorVolts, supply.Volts), PullUpOhms);
        });
    }

    /// <summary>An LSM6DSOX's interrupt pin, when it is wired: 3.3 V or low, open, or INT1's pull-down.</summary>
    private void WireInterrupt(PartInstance part, string pin, Lsm6dsox sensor, Func<Lsm6dsoxPin> state, Func<bool> powered)
    {
        const double PullDownOhms = 40_000;     // data sheet, table 20
        if (!IsWired(new PinRef(part.Id, pin))) return;
        Node supply = NodeOf(new PinRef(part.Id, Lsm6dsr == part.Type ? "VDDIO" : "VIN")), ground = NodeOf(new PinRef(part.Id, "GND"));
        var driver = Network.Add(new Driver(NodeOf(new PinRef(part.Id, pin))));
        WireInterrupt(sensor, powered, supply, on =>
        {
            var driven = on ? state() : Lsm6dsoxPin.Open;
            if (Lsm6dsoxPin.Open == driven) driver.Release();
            else if (Lsm6dsoxPin.High == driven) driver.Drive(Math.Min(RegulatorVolts, supply.Volts), InterruptOhms);
            else driver.Drive(ground.Volts, Lsm6dsoxPin.Low == driven ? InterruptOhms : PullDownOhms);
        });
    }

    /// <summary>Has <paramref name="drive"/> set a part's output pin, given whether the part is powered, whenever the part
    /// or its supply changes, and runs the part at each of its times.</summary>
    private void WireInterrupt(ISelfTimedPart part, Func<bool> powered, Node supply, Action<bool> drive)
    {
        var apply = RunAtItsTimes(part, () => drive(powered()));
        supply.Changed += _ => apply();
        analogUpdates.Add(apply);
    }

    /// <summary>Runs a part at each of its times, and <paramref name="changed"/> at each of its changes. Returns what it
    /// does at a change.</summary>
    private Action RunAtItsTimes(ISelfTimedPart part, Action changed)
    {
        double due = double.PositiveInfinity;
        void Apply()
        {
            changed();
            if (due == part.NextChange)
            {
                return;
            }
            double at = due = part.NextChange;
            if (double.IsPositiveInfinity(at))
            {
                return;
            }
            After(at - Time, () => RunPart(at));
        }
        void RunPart(double at)
        {
            // A timer can run less than a clock cycle before its time: the part, which then has nothing to do yet, runs again after.
            const double RetrySeconds = 1e-6;
            if (at != due) return;
            part.Update();
            if (at == part.NextChange) After(RetrySeconds, () => RunPart(at));
        }
        part.Changed += Apply;
        return Apply;
    }

    /// <summary>An LED color's forward voltage, as for the LED part.</summary>
    private static double ForwardVolts(string color) => color switch
    {
        "red" => 1.8,
        "yellow" or "green" => 2.0,
        _ => 3.0,
    };

    private void AddLogicPart(PartInstance part)
    {
        LogicChip chip = part.Type switch
        {
            "gate-not" => new Gates([("OUT", ["A"], GateKind.Not)]),
            "gate-and" => new Gates([("OUT", ["A", "B"], GateKind.And)]),
            "gate-or" => new Gates([("OUT", ["A", "B"], GateKind.Or)]),
            "gate-xor" => new Gates([("OUT", ["A", "B"], GateKind.Xor)]),
            "gate-nand" => new Gates([("OUT", ["A", "B"], GateKind.Nand)]),
            "mux-2" => new Multiplexer2(),
            _ => new DFlipFlop("flip-flop-dsr" == part.Type),
        };
        var definition = library.Definition(part.Type);
        string[] outputs = part.Type switch
        {
            "flip-flop-d" or "flip-flop-dsr" => ["Q", "NOTQ"],
            _ => ["OUT"],
        };
        var io = new IdealLogicIo(Network, pin => NodeOf(new PinRef(part.Id, pin)),
            definition.Pins.Select(pin => pin.Name).Where(name => !outputs.Contains(name)).ToList(), outputs);
        chip.Attach(io);
        io.Changed += chip.Evaluate;
        chip.Evaluate();
        behaviors[part.Id] = chip;
    }
}

/// <summary>An ideal logic part's pins: inputs at 1.5 V and 3.5 V thresholds, outputs at 0 V or 5 V behind 10 Ω.</summary>
internal sealed class IdealLogicIo : IChipIo
{
    private static readonly LogicFamily Family = new("Logic", 1.5, 3.5);
    private readonly Dictionary<string, DigitalSignal> inputs = [];
    private readonly Dictionary<string, Driver> outputs = [];

    public IReadOnlyList<string> InputPins { get; }

    public event Action? Changed;

    public IdealLogicIo(ElectricalNetwork network, Func<string, Node> nodeOf, IReadOnlyList<string> inputPins,
        IReadOnlyList<string> outputPins)
    {
        InputPins = inputPins;
        foreach (string pin in inputPins)
        {
            var signal = Family.Input(nodeOf(pin));
            signal.Changed += _ => Changed?.Invoke();
            inputs[pin] = signal;
        }
        foreach (string pin in outputPins)
        {
            outputs[pin] = network.Add(new Driver(nodeOf(pin)));
        }
    }

    public bool In(string pin) => inputs[pin].Level;

    public void Out(string pin, bool? level)
    {
        if (null == level)
        {
            outputs[pin].Release();
        }
        else
        {
            outputs[pin].Drive(level.Value ? 5.0 : 0, 10);
        }
    }

    public void Switch(int index, bool closed)
    {
    }
}

/// <summary>A 2-to-1 multiplexer: OUT is A while SEL is low, B while it is high.</summary>
public sealed class Multiplexer2 : LogicChip
{
    protected override void Update() => Out("OUT", In("SEL") ? In("B") : In("A"));
}

/// <summary>A D flip-flop clocked on CLK's rising edge, with active-high asynchronous S and R when it has them.</summary>
public sealed class DFlipFlop(bool setReset) : LogicChip
{
    private bool state;

    public bool Q => state;

    protected override void Update()
    {
        bool set = setReset && In("S"), reset = setReset && In("R");
        if (set || reset)
        {
            state = set;
            Out("Q", set);
            Out("NOTQ", reset);
            return;
        }
        if (Rose("CLK"))
        {
            state = In("D");
        }
        Out("Q", state);
        Out("NOTQ", !state);
    }
}

/// <summary>A slide switch: the common pin 2 joined to pin 1 (position 0) or pin 3 (position 1).</summary>
public sealed class SlideSwitchState : IPartControls
{
    private readonly SwitchContact toOne, toThree;
    private bool onThree;

    public SlideSwitchState(CircuitSimulation simulation, Node one, Node common, Node three, double position, double bounce)
    {
        SwitchContact To(Node side) => new(simulation, simulation.Network.Add(new Conductance(common, side, CircuitSimulation.OpenOhms)),
            CircuitSimulation.ContactOhms);
        (toOne, toThree) = (To(one), To(three));
        Set(0, position);
        Set(1, bounce);
    }

    public bool OnThree => onThree;

    public double Get(int control) => (0 == control ? onThree : toOne.Bounces) ? 1 : 0;

    public void Set(int control, double value)
    {
        if (1 == control)
        {
            toOne.Bounces = toThree.Bounces = 0.5 <= value;
            return;
        }
        onThree = 0.5 <= value;
        // The side it leaves lets go for good: the lever does not bounce back to it.
        var (left, reached) = onThree ? (toOne, toThree) : (toThree, toOne);
        bool bounces = left.Bounces;
        left.Bounces = false;
        left.Set(false);
        left.Bounces = bounces;
        reached.Set(true);
    }
}

/// <summary>Eight switches, each joining its a and b pins while on; the control after them has their contacts bounce.</summary>
public sealed class DipSwitchState : IPartControls
{
    private readonly IReadOnlyList<SwitchContact> contacts;

    public DipSwitchState(IReadOnlyList<SwitchContact> contacts, IReadOnlyList<double> settings)
    {
        this.contacts = contacts;
        for (int i = 0; contacts.Count >= i; ++i)
        {
            Set(i, settings[i]);
        }
    }

    public bool IsOn(int index) => contacts[index].Closed;

    public double Get(int control) => (contacts.Count > control ? IsOn(control) : contacts[0].Bounces) ? 1 : 0;

    public void Set(int control, double value)
    {
        if (contacts.Count > control)
        {
            contacts[control].Set(0.5 <= value);
            return;
        }
        foreach (var contact in contacts) contact.Bounces = 0.5 <= value;
    }
}

/// <summary>Potentiometers as sliders (a slide potentiometer, a joystick's two axes), and a joystick's push switch as the
/// control after them, and whether that bounces as the last.</summary>
public sealed class PotentiometerControls(IReadOnlyList<PotentiometerState> pots, SwitchContact? press) : IPartControls
{
    public IReadOnlyList<PotentiometerState> Potentiometers => pots;

    public bool Pressed => press?.Closed is true;

    public double Get(int control) => pots.Count > control ? pots[control].Position
        : (pots.Count == control ? Pressed : press?.Bounces is true) ? 1 : 0;

    public void Set(int control, double value)
    {
        if (pots.Count > control)
        {
            pots[control].Position = Math.Clamp(value, 0, 1);
            return;
        }
        if (pots.Count == control) press?.Set(0.5 <= value);
        else press?.Bounces = 0.5 <= value;
    }
}

/// <summary>The photoresistor module's LDR: 50 kΩ at 10 lux, gamma 0.7 (R = 50 kΩ · (10 / lux)^0.7).</summary>
public static class Photoresistor
{
    public static double Ohms(double lux) => 50_000 * Math.Pow(10 / Math.Max(1e-3, lux), 0.7);
}

/// <summary>A 10 kΩ NTC thermistor, beta 3950: R = 10 kΩ · e^(β (1/T − 1/298.15 K)).</summary>
public static class Thermistor
{
    public static double Ohms(double celsius) => 10_000 * Math.Exp(3950 * (1 / (celsius + 273.15) - 1 / 298.15));
}

/// <summary>The MQ-2's resistance in LPG: R0 = 10 kΩ, Rs/R0 = 17.8 · ppm^−0.455.</summary>
public static class GasSensor
{
    public static double Ohms(double ppm) => 10_000 * 17.8 * Math.Pow(Math.Max(1, ppm), -0.455);
}

/// <summary>
/// A sensor whose resistance follows a reading, in a divider with a 10 kΩ resistor across the supply: the sensor
/// from VCC to the output and the resistor to GND (<paramref name="sensorOnTop"/>), or the other way round. A
/// comparator output, when the module has one, pulls low (else a 10 kΩ pull-up holds it at VCC) while the analog
/// output is above (<paramref name="lowAbove"/>) or below the threshold, a fraction of VCC.
/// </summary>
public sealed class ResistiveSensor : IPartControls
{
    private readonly Node vcc, ground, analog;
    private readonly Conductance sensor;
    private readonly Driver? digital;
    private readonly double threshold;
    private readonly Func<double, double> ohms;
    private readonly bool lowAbove;
    private double reading;

    public ResistiveSensor(ElectricalNetwork network, Node vcc, Node ground, Node analog, Node? digitalNode, double reading,
        double threshold, Func<double, double> ohms, bool sensorOnTop, bool lowAbove)
    {
        this.vcc = vcc;
        this.ground = ground;
        this.analog = analog;
        this.threshold = threshold;
        this.ohms = ohms;
        this.lowAbove = lowAbove;
        sensor = network.Add(sensorOnTop ? new Conductance(vcc, analog, ohms(reading)) : new Conductance(analog, ground, ohms(reading)));
        network.Add(sensorOnTop ? new Conductance(analog, ground, 10_000) : new Conductance(vcc, analog, 10_000));
        this.reading = reading;
        if (null != digitalNode)
        {
            digital = network.Add(new Driver(digitalNode));
            analog.Changed += _ => Compare();
            vcc.Changed += _ => Compare();
            Compare();
        }
    }

    public double Reading => reading;

    private void Compare()
    {
        double supply = vcc.Volts - ground.Volts;
        bool above = analog.Volts - ground.Volts > threshold * supply;
        digital!.Drive(above == lowAbove ? ground.Volts : vcc.Volts, above == lowAbove ? 50 : 10_000);
    }

    public double Get(int control) => reading;

    public void Set(int control, double value)
    {
        reading = value;
        sensor.SetOhms(ohms(value));
    }
}

/// <summary>The HC-SR501: OUT high (3.3 V) on motion, until <c>delay</c> seconds after the last motion, while VCC is at
/// least 4.5 V.</summary>
public sealed class MotionSensor : IPartControls
{
    private readonly CircuitSimulation simulation;
    private readonly Node vcc, ground;
    private readonly Driver output;
    private readonly double delay;
    private double lastMotion = double.NegativeInfinity;
    private bool held;

    public MotionSensor(CircuitSimulation simulation, Node vcc, Node ground, Driver output, double delay)
    {
        this.simulation = simulation;
        this.vcc = vcc;
        this.ground = ground;
        this.output = output;
        this.delay = delay;
        output.Drive(ground.Volts, 1000);
    }

    public bool Out { get; private set; }

    public double Get(int control) => held ? 1 : 0;

    public void Set(int control, double value)
    {
        held = 0.5 <= value;
        if (!held || 4.5 > vcc.Volts - ground.Volts)
        {
            return;
        }
        lastMotion = simulation.Time;
        Out = true;
        output.Drive(ground.Volts + 3.3, 1000);
        double motion = lastMotion;
        simulation.After(delay, () =>
        {
            if (motion == lastMotion && !held)
            {
                Out = false;
                output.Drive(ground.Volts, 1000);
            }
            else if (motion == lastMotion)
            {
                Set(0, 1); // still moving: the delay starts again
            }
        });
    }
}

/// <summary>The KY-040: CLK and DT pulled up to + through 10 kΩ, pulled to GND by the contacts in turn, 2 ms apart, for
/// each detent (clockwise, CLK first); SW joins GND while pressed.</summary>
public sealed class RotaryEncoder : IPartControls
{
    public const double PhaseSeconds = 0.002;

    private readonly CircuitSimulation simulation;
    private readonly SwitchContact clk, dt, sw;
    private double busyUntil;

    public RotaryEncoder(CircuitSimulation simulation, ElectricalNetwork network, Node plus, Node ground, Node clkNode,
        Node dtNode, Node swNode, double bounce)
    {
        SwitchContact ToGround(Node node, double mostSeconds) => new(simulation,
            network.Add(new Conductance(node, ground, CircuitSimulation.OpenOhms)), CircuitSimulation.ContactOhms) { MostSeconds = mostSeconds };
        this.simulation = simulation;
        network.Add(new Conductance(plus, clkNode, 10_000));
        network.Add(new Conductance(plus, dtNode, 10_000));
        // The knob's contacts are still again before the next one changes.
        (clk, dt, sw) = (ToGround(clkNode, PhaseSeconds / 2), ToGround(dtNode, PhaseSeconds / 2), ToGround(swNode, 1));
        Set(3, bounce);
    }

    /// <summary>Detents turned: + clockwise, − counterclockwise.</summary>
    public int Position { get; private set; }

    public bool Pressed => sw.Closed;

    public double Get(int control) => 2 == control && Pressed || 3 == control && sw.Bounces ? 1 : 0;

    public void Set(int control, double value)
    {
        if (2 == control)
        {
            sw.Set(0.5 <= value);
            return;
        }
        if (3 == control)
        {
            clk.Bounces = dt.Bounces = sw.Bounces = 0.5 <= value;
            return;
        }
        if (0.5 > value)
        {
            return;
        }
        bool clockwise = 1 == control;
        Position += clockwise ? 1 : -1;
        var (first, second) = clockwise ? (clk, dt) : (dt, clk);
        double start = Math.Max(0, busyUntil - simulation.Time);
        busyUntil = simulation.Time + start + 4 * PhaseSeconds;
        void Contact(SwitchContact contact, bool closed, double at) => simulation.After(at, () => contact.Set(closed));
        Contact(first, true, start);
        Contact(second, true, start + PhaseSeconds);
        Contact(first, false, start + 2 * PhaseSeconds);
        Contact(second, false, start + 3 * PhaseSeconds);
    }
}

/// <summary>An RGB LED's three LEDs.</summary>
public sealed class RgbLedState(Diode red, Diode green, Diode blue)
{
    public IReadOnlyList<Diode> Diodes { get; } = [red, green, blue];

    /// <summary>Each LED's current, in milliamperes: red, green, blue.</summary>
    public (double Red, double Green, double Blue) Milliamps => (red.Amps * 1000, green.Amps * 1000, blue.Amps * 1000);
}

/// <summary>An LED bar graph's ten LEDs.</summary>
public sealed class BarGraphState(IReadOnlyList<Diode> segments)
{
    public IReadOnlyList<Diode> Segments { get; } = segments;

    public bool IsOn(int index) => segments[index].Amps >= CircuitSimulation.LitAmps;
}

/// <summary>
/// A piezo buzzer: its frequency is that of the voltage across it (pin 2 less pin 1) rising through 1 V, from the last
/// two rises; it is silent when the last rise is older than two of those periods or 50 ms.
/// </summary>
public sealed class BuzzerState : ISoundingPart, IPartControls
{
    /// <summary>A 5 V square wave is played at a quarter of the loudest.</summary>
    private const double SoundPerVolt = 0.05;

    private readonly CircuitSimulation simulation;
    private double lastRise = double.NegativeInfinity, period;
    private bool high;

    public BuzzerState(CircuitSimulation simulation, Node plus, Node minus, bool audible)
    {
        this.simulation = simulation;
        Audible = audible;
        Sound = new SoundOutput(simulation, plus, minus, SoundPerVolt).Recorder;
        void Changed(Node _)
        {
            bool now = 1.0 < plus.Volts - minus.Volts;
            if (now && !high)
            {
                double time = simulation.Time;
                period = time - lastRise;
                lastRise = time;
            }
            high = now;
        }
        plus.Changed += Changed;
        minus.Changed += Changed;
    }

    public SoundRecorder Sound { get; }

    public bool Audible { get; private set; }

    public double Get(int control) => Audible ? 1 : 0;

    public void Set(int control, double value) => Audible = 0.5 <= value;

    /// <summary>The frequency it sounds at, in hertz; 0 when silent.</summary>
    public double Frequency
    {
        get
        {
            double since = simulation.Time - lastRise;
            return 0 < period && since <= Math.Max(2 * period, 0.05) ? 1 / period : 0;
        }
    }
}

/// <summary>A relay module: with VCC at 4 V or more, IN high (or low, active low) above 2.5 V energizes it, joining COM
/// to NO; otherwise COM joins NC.</summary>
public sealed class RelayModule
{
    private readonly Node vcc, ground, input;
    private readonly Conductance toNo, toNc;
    private readonly bool activeLow;

    public RelayModule(ElectricalNetwork network, Node vcc, Node ground, Node input, Node common, Node no, Node nc,
        bool activeLow)
    {
        this.vcc = vcc;
        this.ground = ground;
        this.input = input;
        this.activeLow = activeLow;
        toNo = network.Add(new Conductance(common, no, CircuitSimulation.OpenOhms));
        toNc = network.Add(new Conductance(common, nc, CircuitSimulation.ContactOhms));
        input.Changed += _ => Update();
        vcc.Changed += _ => Update();
        Update();
    }

    public bool Energized { get; private set; }

    private void Update()
    {
        bool powered = 4.0 <= vcc.Volts - ground.Volts;
        bool high = 2.5 < input.Volts - ground.Volts;
        bool on = powered && high != activeLow;
        if (on == Energized)
        {
            return;
        }
        Energized = on;
        toNo.SetOhms(on ? CircuitSimulation.ContactOhms : CircuitSimulation.OpenOhms);
        toNc.SetOhms(on ? CircuitSimulation.OpenOhms : CircuitSimulation.ContactOhms);
    }
}

/// <summary>The KS2E-M-DC5: a 178 Ω coil that pulls in at 3.75 V and drops out below 0.5 V, and two poles.</summary>
public sealed class DpdtRelay
{
    private readonly Node coil1, coil2;
    private readonly List<(Conductance No, Conductance Nc)> poles = [];

    public DpdtRelay(ElectricalNetwork network, Node coil1, Node coil2, IReadOnlyList<(Node Pole, Node No, Node Nc)> contacts)
    {
        this.coil1 = coil1;
        this.coil2 = coil2;
        network.Add(new Conductance(coil1, coil2, 178));
        foreach (var (pole, no, nc) in contacts)
        {
            poles.Add((network.Add(new Conductance(pole, no, CircuitSimulation.OpenOhms)),
                network.Add(new Conductance(pole, nc, CircuitSimulation.ContactOhms))));
        }
        coil1.Changed += _ => Update();
        coil2.Changed += _ => Update();
    }

    public bool Energized { get; private set; }

    private void Update()
    {
        double across = Math.Abs(coil1.Volts - coil2.Volts);
        bool on = Energized ? 0.5 <= across : 3.75 <= across;
        if (on == Energized)
        {
            return;
        }
        Energized = on;
        foreach (var (no, nc) in poles)
        {
            no.SetOhms(on ? CircuitSimulation.ContactOhms : CircuitSimulation.OpenOhms);
            nc.SetOhms(on ? CircuitSimulation.OpenOhms : CircuitSimulation.ContactOhms);
        }
    }
}

/// <summary>A square wave on CLK, GND to GND + 5 V behind 10 Ω, at <c>frequency</c>, starting high.</summary>
public sealed class ClockGenerator
{
    public ClockGenerator(CircuitSimulation simulation, Driver output, Node ground, double frequency)
    {
        double half = 0.5 / Math.Max(1e-3, frequency);
        void Level(bool high)
        {
            High = high;
            output.Drive(ground.Volts + (high ? 5.0 : 0), 10);
            simulation.After(half, () => Level(!high));
        }
        Level(true);
    }

    public bool High { get; private set; }
}

/// <summary>A sensor module's readings as controls, by index in its <see cref="ModuleSpec.Controls"/>; each change goes
/// to the sensor model.</summary>
public sealed class SensorControls : IPartControls
{
    private readonly double[] values;
    private readonly Action<double[]> apply;

    public SensorControls(ModuleSpec spec, PartInstance part, Action<double[]> apply, object sensor)
    {
        Sensor = sensor;
        this.apply = apply;
        values = spec.Controls.Select(control => null != part.Params &&
            part.Params.TryGetValue(control.Param, out var value) && JsonValueKind.Number == value.ValueKind
                ? value.GetDouble()
                : control.Default).ToArray();
        apply(values);
    }

    /// <summary>The sensor model.</summary>
    public object Sensor { get; }

    public double Get(int control) => values[control];

    public void Set(int control, double value)
    {
        values[control] = value;
        apply(values);
    }
}

/// <summary>A character LCD's controller and whether its backlight is lit.</summary>
public class CharacterLcdState(Hd44780 lcd, Func<bool> backlight)
{
    public Hd44780 Lcd { get; } = lcd;

    public bool Backlight => backlight();
}

/// <summary>
/// An HD44780 LCD on its parallel pins: on each falling edge of E, while VDD is 2.7 V or more above VSS, the controller
/// takes RS, RW, and D7 to D0 (TTL-compatible thresholds: low at 0.6 V or less, high at 2.2 V or more). While E and RW
/// are high it drives the data pins. RS, RW, and the data pins have weak pull-ups, so an open one reads high; E has
/// none. A backlight of 100 Ω runs from A to K, lit with A 2.5 V or more above K.
/// </summary>
public sealed class ParallelLcd : CharacterLcdState
{
    private static readonly LogicFamily LcdInputs = new("HD44780", 0.6, 2.2);

    /// <summary>The pull-ups' typical 125 uA at 5 V, and the outputs' guaranteed 1.2 mA at 0.4 V and 0.205 mA at 2.4 V
    /// (electrical characteristics at 5 V).</summary>
    private const double PullUpOhms = 40_000, LowOhms = 333, HighOhms = 12_700;

    public ParallelLcd(ElectricalNetwork network, Hd44780 lcd, Node vdd, Node vss, Node rs, Node rw, Node enable,
        IReadOnlyList<Node> data, Node anode, Node cathode)
        : base(lcd, () => 2.5 <= anode.Volts - cathode.Volts)
    {
        network.Add(new Conductance(anode, cathode, 100));
        foreach (var pin in data.Append(rs).Append(rw))
        {
            network.Add(new Conductance(vdd, pin, PullUpOhms));
        }
        var rsSignal = LcdInputs.Input(rs);
        var rwSignal = LcdInputs.Input(rw);
        var dataSignals = data.Select(LcdInputs.Input).ToList();
        var drivers = data.Select(pin => network.Add(new Driver(pin))).ToList();
        var enableSignal = LcdInputs.Input(enable);
        bool powered = false, reading = false;
        bool Powered() => 2.7 <= vdd.Volts - vss.Volts;

        void UpdateOutputs()
        {
            bool read = Powered() && enableSignal.Level && rwSignal.Level;
            if (read == reading)
            {
                return;
            }
            reading = read;
            int value = read ? lcd.Read(rsSignal.Level) : 0;
            for (int i = 0; 8 > i; ++i)
            {
                if (!read || 0 == (lcd.ReadLines >> i & 1)) drivers[i].Release();
                else if (0 != (value >> i & 1)) drivers[i].Drive(vdd.Volts, HighOhms);
                else drivers[i].Drive(vss.Volts, LowOhms);
            }
        }

        vdd.Changed += _ =>
        {
            if (powered == Powered()) return;
            powered = !powered;
            lcd.Reset();
            UpdateOutputs();
        };
        rwSignal.Changed += _ => UpdateOutputs();
        enableSignal.Changed += signal =>
        {
            if (!signal.Level && Powered())
            {
                int value = 0;
                for (int i = 0; 8 > i; ++i)
                {
                    value |= (dataSignals[i].Level ? 1 : 0) << i;
                }
                lcd.Write(rsSignal.Level, rwSignal.Level, value);
            }
            UpdateOutputs();
        };
    }
}

/// <summary>A graphic LCD's controller and whether its backlight is lit.</summary>
public sealed class GlcdState(Pcd8544 lcd, Func<bool> backlight)
{
    public Pcd8544 Lcd { get; } = lcd;

    public bool Backlight => backlight();
}

/// <summary>An RFID reader's control: whether the card is held at it.</summary>
public sealed class RfidControls : IPartControls
{
    public RfidControls(Mfrc522 reader, double cardPresent)
    {
        Reader = reader;
        Set(0, cardPresent);
    }

    public Mfrc522 Reader { get; }

    public double Get(int control) => Reader.CardPresent ? 1 : 0;

    public void Set(int control, double value) => Reader.CardPresent = 0.5 <= value;
}
