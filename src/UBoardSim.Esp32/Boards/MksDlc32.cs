// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Connections from Makerbase's MKS DLC32 V2.1 schematic (github.com/makerbase-mks/MKS-DLC32, hardware/MKS DLC32
// V2.1_003) and the pin assignments in FluidNC's MKS DLC32 V2.1 configuration files.

using System.Text;
using UBoardSim.Components;
using UBoardSim.Esp32.Classic;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// A Makerbase MKS DLC32 V2.1 laser and CNC controller: an ESP32 (ESP32-WROOM-32E) whose USB port is a CH340 serial
/// converter on UART0 (GPIO1 and GPIO3), a 74HC595 shift register (I2SO.0 to I2SO.7) fed from GPIO16 (BCK, the
/// shift clock), GPIO21 (DATA), and GPIO17 (WS, the latch clock), three A4988 stepper drivers, the limit switch
/// inputs on GPIO36 (X), GPIO35 (Y), and GPIO34 (Z) with pull-up resistors, the probe input on GPIO22, and the laser
/// PWM output on GPIO32. The shift register's outputs are: I2SO.0 the drivers' shared enable (high disables them),
/// I2SO.1 and I2SO.2 the X driver's STEP and DIR, I2SO.3 and I2SO.4 Z's, I2SO.5 and I2SO.6 Y's, and I2SO.7 the
/// beeper. The microSD socket is on SPI2 (HSPI: SCK GPIO14, MOSI GPIO13, MISO GPIO12) with its chip select on
/// GPIO15. The shift register shifts in DATA at each rising edge of GPIO16 and copies its last 8 bits to its outputs at
/// each rising edge of GPIO17 (bit 0, the last shifted, is I2SO.0); when both rise together, the outputs take the bits
/// from before the shift, as the 74HC595 datasheet says of tied clocks. The pads' levels come from the GPIO output
/// registers or from whichever I2S0 signal the GPIO matrix routes to each (BCK, WS, or serial data), each I2S0 frame
/// (<see cref="I2sFrame"/>) taken one BCK period at a time, so a program that sends the wrong format or routes the
/// signals to the wrong pins gets the outputs the hardware would give. The touch screen and Wi-Fi are not modeled. <see cref="Machine"/> is the machine the drivers move, whose carriages
/// close the limit switches.
/// </summary>
public sealed partial class MksDlc32
{
    public const int BckPin = 16, WsPin = 17, DataPin = 21, TxPin = 1, LaserPin = 32, ProbePin = 22, CardSelectPin = 15;
    public const int EnableBit = 0, BeeperBit = 7;
    /// <summary>The GPIO matrix output signals of I2S0's BCK, WS, and serial data.</summary>
    const int I2sBckSignal = 23, I2sWsSignal = 25, I2sDataSignal = 163;

    /// <summary>The axes in the order <see cref="Position"/> and <see cref="Limit"/> list them.</summary>
    public static readonly string[] AxisNames = ["X", "Y", "Z"];

    /// <summary>Each axis's limit switch input.</summary>
    public static readonly int[] LimitPins = [36, 35, 34];

    static readonly (int Step, int Direction)[] DriverBits = [(1, 2), (5, 6), (3, 4)];

    public Classic.Esp32 Chip { get; }

    /// <summary>The shift register's outputs, I2SO.0 in bit 0.</summary>
    public byte Outputs { get; private set; }

    /// <summary>Each driver's position in steps from power-on: a step with DIR high counts up. The program's
    /// configuration says which direction is positive for its axis.</summary>
    public long[] Position { get; } = new long[3];

    /// <summary>Whether the drivers are enabled (I2SO.0 low).</summary>
    public bool DriversEnabled => 0 == (Outputs & (1 << EnableBit));

    public bool BeeperOn => 0 != (Outputs & (1 << BeeperBit));

    readonly bool[] limitPressed = new bool[3];

    /// <summary>The machine's axes, in the order of <see cref="AxisNames"/>, set up for FluidNC's MKS DLC32 V2.1
    /// laser configuration: 100 steps/mm for X and Y and 80 for Z, homing toward each axis's switch. With that file's
    /// direction pins, a step with DIR low moves X toward its switch, and DIR high moves Y and Z toward theirs. The
    /// carriages start in the middle of their travel. Setting it connects another machine, such as one kept across
    /// boards, whose carriages stay where they are.</summary>
    public MachineAxis[] Machine
    {
        get => machine;
        set
        {
            if (3 != value.Length) throw new ArgumentException("The machine needs three axes.", nameof(value));
            machine = value;
            for (int axis = 0; 3 > axis; ++axis) DriveLimit(axis);
        }
    }

    MachineAxis[] machine = DefaultMachine();

    /// <summary>A machine set up as <see cref="Machine"/> describes, its carriages in the middle of their travel.
    /// </summary>
    public static MachineAxis[] DefaultMachine()
    {
        MachineAxis[] axes =
        [
            new() { StepsPerMm = 100, TravelMm = 400, DirectionHighTowardSwitch = false },
            new() { StepsPerMm = 100, TravelMm = 400, DirectionHighTowardSwitch = true },
            new() { StepsPerMm = 80, TravelMm = 80, DirectionHighTowardSwitch = true },
        ];
        foreach (var axis in axes) axis.PlaceAt(axis.TravelMm / 2);
        return axes;
    }

    /// <summary>Whether the machine is connected: its carriages move with the drivers' steps and close the limit
    /// switches. Without it, only <see cref="SetLimit"/> presses them.</summary>
    public bool MachineAttached
    {
        get => machineAttached;
        set
        {
            machineAttached = value;
            for (int axis = 0; 3 > axis; ++axis) DriveLimit(axis);
        }
    }

    bool machineAttached = true;
    bool probeTouching;
    uint shift;
    bool lastBck, lastWs;

    /// <summary>Text the board sent over USB (UART0 through the CH340), as it arrives.</summary>
    public event Action<string>? SerialReceived;

    /// <summary>Raised when a driver steps: the axis index.</summary>
    public event Action<int>? Stepped;

    readonly CardSelect cardSelect;
    readonly SpiBus cardBus = new();

    /// <summary>The card in the microSD socket, or null.</summary>
    public SdCard? Card { get; private set; }

    /// <summary>The chip select pin as the card sees it: the level the program drives on GPIO15.</summary>
    sealed class CardSelect(MksDlc32 board) : IDigitalPin
    {
        public string Name => "GPIO15";

        public PinDrive Drive => board.Peripherals.Gpio.Driven(CardSelectPin) switch
        {
            true => PinDrive.High,
            false => PinDrive.Low,
            null => PinDrive.Input,
        };

        public event Action<IDigitalPin>? DriveChanged;

        public void Raise() => DriveChanged?.Invoke(this);

        public void Apply(bool high) => board.Peripherals.Gpio.SetInput(CardSelectPin, high);
    }

    /// <summary>The SPI bus to the socket: each byte SPI2 sends reaches the card, which answers while selected.
    /// </summary>
    sealed class SpiBus : ISpiBus
    {
        readonly List<ISpiDevice> devices = [];

        public void AddDevice(ISpiDevice device) => devices.Add(device);

        public void RemoveDevice(ISpiDevice device) => devices.Remove(device);

        public byte[] Exchange(byte[] mosi)
        {
            var miso = new byte[mosi.Length];
            for (int i = 0; mosi.Length > i; ++i)
            {
                byte answer = 0xFF;
                foreach (var device in devices)
                    if (device.Transfer(mosi[i]) is byte b) answer = b;
                miso[i] = answer;
            }
            return miso;
        }
    }

    /// <summary>Puts a card holding <paramref name="image"/> (a disk image; see <see cref="SdCard"/>) in the socket,
    /// replacing any card there.</summary>
    public SdCard InsertCard(byte[] image)
    {
        RemoveCard();
        Card = new SdCard(image, cardBus, cardSelect);
        return Card;
    }

    /// <summary>Takes the card out of the socket.</summary>
    public void RemoveCard()
    {
        if (null != Card) cardBus.RemoveDevice(Card);
        Card = null;
    }

    XmodemSender? upload;
    Action<bool>? uploadFinished;

    /// <param name="romElf">The ESP32 mask ROM (<see cref="FirmwareStore.Esp32Rom"/>).</param>
    /// <param name="plan">The images to write into the flash.</param>
    public MksDlc32(byte[] romElf, FlashPlan plan) : this(Prepare(romElf, plan))
    {
    }

    static Classic.Esp32 Prepare(byte[] romElf, FlashPlan plan)
    {
        var chip = new Classic.Esp32();
        chip.LoadRom(romElf);
        foreach (var part in plan.Parts) chip.LoadFlash(part.Offset, part.Data);
        return chip;
    }

    /// <param name="romElf">The ESP32 mask ROM.</param>
    /// <param name="flash">The whole flash's contents (4 MB), as a board keeps them between power-ons.</param>
    public MksDlc32(byte[] romElf, byte[] flash) : this(PrepareFlash(romElf, flash))
    {
    }

    static Classic.Esp32 PrepareFlash(byte[] romElf, byte[] flash)
    {
        var chip = new Classic.Esp32();
        chip.LoadRom(romElf);
        chip.LoadFlash(0, flash);
        return chip;
    }

    /// <summary>The flash's contents now, including what the program has written.</summary>
    public byte[] Flash => Chip.Bus.Flash;

    /// <summary>The board around <paramref name="chip"/>, whose ROM and flash are loaded already.</summary>
    public MksDlc32(Classic.Esp32 chip)
    {
        Chip = chip;
        cardSelect = new CardSelect(this);
        Chip.ConsoleWritten += b =>
        {
            if (upload is { } sender)
            {
                sender.Receive(b);
                if (sender.Done || sender.Cancelled)
                {
                    upload = null;
                    uploadFinished?.Invoke(sender.Done);
                }
                return;
            }
            SerialReceived?.Invoke(((char)b).ToString());
        };
        Chip.Rebooted += Connect;
        Connect();
    }

    /// <summary>Emulated time since power-on, in seconds.</summary>
    public double Seconds => (double)Chip.Cycles / Esp32Peripherals.ReferenceHz;

    Esp32Peripherals Peripherals => Chip.Bus.Peripherals;

    void Connect()
    {
        Peripherals.I2s0.FrameSent = OnI2sFrame;
        Peripherals.I2s0.FrameTimed = OnI2sTimed;
        Peripherals.Gpio.PadChanged = PadChanged;
        FollowPads();
        Peripherals.Gpio.Written = () => probe?.DrawLaser();
        Peripherals.Ledc.Written = () => probe?.DrawLaser();
        Peripherals.Uart[0].HostByteReceived = (b, lag) => probe?.Received(b, lag);
        Peripherals.Spi[0].Device = mosi =>
        {
            byte[] miso = cardBus.Exchange(mosi);
            probe?.Spi(mosi, miso);
            return miso;
        };
        for (int axis = 0; 3 > axis; ++axis) DriveLimit(axis);
        DriveProbe();
        lastBck = Peripherals.Gpio.Level(BckPin);
        lastWs = Peripherals.Gpio.Level(WsPin);
    }

    /// <summary>The pads on which a peripheral's edges matter: the card's chip select, which SPI2 can drive, and UART0's TXD while
    /// the probe draws it.</summary>
    void FollowPads() =>
        Peripherals.Gpio.FollowedPins = 1ul << CardSelectPin | (true == probe?.Records(ChannelTx) ? 1ul << TxPin : 0);

    static bool IsI2sSignal(int signal) => I2sBckSignal == signal || I2sWsSignal == signal || I2sDataSignal == signal;

    int SignalAt(int pin) => (int)(Peripherals.Gpio.OutSelect[pin] & 0x1FF);

    bool InvertedAt(int pin) => 0 != (Peripherals.Gpio.OutSelect[pin] & (1u << 9));

    /// <summary>The shift register's clocks and data during an I2S0 frame: each BCK period's low half, then its high
    /// half, with each pad carrying its I2S0 signal or its steady GPIO level.</summary>
    void OnI2sFrame(I2sFrame frame)
    {
        int bckSignal = SignalAt(BckPin), wsSignal = SignalAt(WsPin), dataSignal = SignalAt(DataPin);
        if (!IsI2sSignal(bckSignal) && !IsI2sSignal(wsSignal) && !IsI2sSignal(dataSignal)) return;
        var gpio = Peripherals.Gpio;
        bool bckSteady = gpio.Level(BckPin), wsSteady = gpio.Level(WsPin), dataSteady = gpio.Level(DataPin);
        bool bckInvert = InvertedAt(BckPin), wsInvert = InvertedAt(WsPin), dataInvert = InvertedAt(DataPin);
        bool Level(int signal, bool steady, bool invert, int period, bool highHalf) => signal switch
        {
            I2sBckSignal => highHalf ^ invert,
            I2sWsSignal => frame.WsAt(period) ^ invert,
            I2sDataSignal => frame.DataAt(period) ^ invert,
            _ => steady,
        };
        for (int period = 0; frame.Length > period; ++period)
        {
            for (int half = 0; 2 > half; ++half)
            {
                bool highHalf = 1 == half;
                bool bck = Level(bckSignal, bckSteady, bckInvert, period, highHalf);
                bool ws = Level(wsSignal, wsSteady, wsInvert, period, highHalf);
                bool data = Level(dataSignal, dataSteady, dataInvert, period, highHalf);
                // RCLK before SRCLK: with both rising, the outputs take the bits from before the shift.
                if (ws && !lastWs) Latch((byte)shift, I2sTime(period, half));
                if (bck && !lastBck) shift = (shift << 1) | (data ? 1u : 0);
                lastBck = bck;
                lastWs = ws;
            }
        }
    }

    void PadChanged(int pin, bool? level)
    {
        RecordPad(pin, level);
        if (CardSelectPin == pin) cardSelect.Raise();
        // Levels the program drives as GPIO clock the shift register here; pads carrying I2S0's signals change only
        // within its frames.
        if (null == level || BckPin != pin && WsPin != pin || IsI2sSignal(SignalAt(pin))) return;
        if (BckPin == pin)
        {
            if (level.Value && !lastBck) shift = (shift << 1) | (Peripherals.Gpio.Level(DataPin) ? 1u : 0);
            lastBck = level.Value;
        }
        else
        {
            if (level.Value && !lastWs) Latch((byte)shift, Seconds);
            lastWs = level.Value;
        }
    }

    void Latch(byte outputs, double seconds)
    {
        byte before = Outputs;
        Outputs = outputs;
        RecordOutputs(before, outputs, seconds);
        if (0 != (before & (1 << EnableBit))) return;
        for (int axis = 0; 3 > axis; ++axis)
        {
            var (step, direction) = DriverBits[axis];
            bool rising = 0 == (before & (1 << step)) && 0 != (outputs & (1 << step));
            if (!rising) continue;
            bool directionHigh = 0 != (outputs & (1 << direction));
            Position[axis] += directionHigh ? 1 : -1;
            var carriage = machine[axis];
            bool wasClosed = carriage.SwitchClosed;
            carriage.Step(directionHigh);
            if (machineAttached && wasClosed != carriage.SwitchClosed) DriveLimit(axis);
            Stepped?.Invoke(axis);
        }
    }

    /// <summary>Whether the STEP input of <paramref name="axis"/>'s driver is high.</summary>
    public bool StepHigh(int axis) => 0 != (Outputs & (1 << DriverBits[axis].Step));

    /// <summary>Whether the DIR input of <paramref name="axis"/>'s driver is high.</summary>
    public bool DirectionHigh(int axis) => 0 != (Outputs & (1 << DriverBits[axis].Direction));

    /// <summary>Whether <paramref name="axis"/>'s limit switch is pressed, by <see cref="SetLimit"/> or by the
    /// machine's carriage. A pressed switch pulls its input to ground; a released one leaves the pull-up resistor
    /// holding it high.</summary>
    public bool Limit(int axis) => limitPressed[axis] || (machineAttached && machine[axis].SwitchClosed);

    public void SetLimit(int axis, bool pressed)
    {
        limitPressed[axis] = pressed;
        DriveLimit(axis);
    }

    void DriveLimit(int axis)
    {
        Peripherals.Gpio.SetInput(LimitPins[axis], !Limit(axis));
        probe?.Record(ChannelLimit0 + axis, Seconds, !Limit(axis));
        Chip.Bus.InterruptsDirty = true;
    }

    /// <summary>Whether the probe touches its plate, pulling GPIO22 low.</summary>
    public bool Probe
    {
        get => probeTouching;
        set
        {
            probeTouching = value;
            DriveProbe();
        }
    }

    void DriveProbe()
    {
        Peripherals.Gpio.SetInput(ProbePin, !probeTouching);
        probe?.Record(ChannelProbe, Seconds, !probeTouching);
        Chip.Bus.InterruptsDirty = true;
    }

    /// <summary>The laser output on GPIO32: the PWM frequency in hertz (0 when the pad is a plain level) and the
    /// fraction of time it is high.</summary>
    public (double Hz, double Duty) Laser
    {
        get
        {
            var gpio = Peripherals.Gpio;
            if (gpio.Driven(LaserPin) is not bool level) return (0, 0);
            int signal = (int)(gpio.OutSelect[LaserPin] & 0x1FF);
            if (Peripherals.Ledc.SignalOutput(signal) is { } pwm)
            {
                bool inverted = 0 != (gpio.OutSelect[LaserPin] & (1u << 9));
                return (pwm.Hz, inverted ? 1 - pwm.Duty : pwm.Duty);
            }
            return (0, level ? 1 : 0);
        }
    }

    /// <summary>Text typed at the serial console, sent to UART0 at the program's baud rate.</summary>
    public void Type(string text) => Send(Encoding.UTF8.GetBytes(text));

    void Send(byte[] bytes)
    {
        Peripherals.Uart[0].HostInput(bytes);
        Chip.Bus.InterruptsDirty = true;
    }

    /// <summary>Whether a file upload is in progress.</summary>
    public bool Uploading => null != upload;

    /// <summary>Sends a file to FluidNC's local file system with its $Xmodem/Receive command and XMODEM, as
    /// fluidterm does. <paramref name="finished"/> is called with whether the transfer completed. While the upload
    /// runs, the board's serial output goes to the transfer instead of <see cref="SerialReceived"/>.</summary>
    public void Upload(string name, byte[] data, Action<bool>? finished = null)
    {
        upload = new XmodemSender(data, Send);
        uploadFinished = finished;
        Type($"$Xmodem/Receive={name}\n");
    }

    /// <summary>Presses the board's reset button.</summary>
    public void Reset()
    {
        upload = null;
        Chip.Reset();
    }

    public void Run(double seconds)
    {
        Chip.RunSeconds(seconds);
        Wifi?.Poll();
    }

    /// <summary>The computer on the board's Wi-Fi access point, once <see cref="EnableWifi"/> has joined it.</summary>
    public Network.VirtualStation? Station { get; private set; }

    /// <summary>The access point the board joins as a station, once <see cref="EnableWifi"/> has put it up.</summary>
    public Network.VirtualAccessPoint? AccessPoint { get; private set; }

    public Network.WifiBridge? Wifi { get; private set; }

    /// <summary>Joins a computer to the access point the program starts, and puts up an access point for the program
    /// to join (by default one that takes any network name and password), using the program's symbol table (see
    /// <see cref="Network.WifiBridge"/>). Returns the names the table lacks, empty if the bridge is in place.</summary>
    public IReadOnlyList<string> EnableWifi(Firmware.FirmwareSymbols symbols, Network.VirtualAccessPoint? accessPoint = null)
    {
        var station = new Network.VirtualStation();
        accessPoint ??= new Network.VirtualAccessPoint();
        var bridge = new Network.WifiBridge(Chip, symbols, station, accessPoint);
        if (0 < bridge.Missing.Count) return bridge.Missing;
        Station = station;
        AccessPoint = accessPoint;
        Wifi = bridge;
        return [];
    }

    /// <summary>Opens a TCP connection to the board's <paramref name="port"/>: from the access point the board joined,
    /// if it has, else from the computer on the board's own access point.</summary>
    public Network.VirtualTcp ConnectToBoard(ushort port) => Network.WifiBridge.ConnectToBoard(Wifi!, AccessPoint!, Station!, port);
}
