// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Core.Debugging;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.C6;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Network;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The ESP32 boards in a design: the Seeed Studio XIAO ESP32C3 and XIAO ESP32C6 here, the Feather ESP32-S3 boards in
/// CircuitSimulation.Feather.cs, the Arduino Nano ESP32 in CircuitSimulation.NanoEsp32.cs, and the bare chips in CircuitSimulation.BareEsp.cs. Each runs with the other microcontrollers in turns (see the class summary), a round
/// of its chip at a time. After each round the pads of the header pins that something is wired to drive their
/// nets: an output (GPIO_OUT, or an output signal the GPIO matrix routes there that is modeled as a level, such as an
/// LEDC channel) through the resistance of its drive strength, a pull-up or pull-down through its resistor. Each net's
/// voltage reaches its pin through the input thresholds while the pin is not an output, and reaches the ADC. The
/// board's 3V3 and 5V supply the design while the USB cable powers it.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The ESP32-C3's input thresholds at VDD = 3.3 V: VIL at most 0.25 VDD and VIH at least 0.75 VDD
    /// (ESP32-C3 datasheet, DC characteristics).</summary>
    public static readonly LogicFamily Esp32C3Gpio = new("ESP32-C3", 0.825, 2.475);

    /// <summary>A pad's pull-up or pull-down resistor: 45 kΩ typical in the ESP32-C3 datasheet.</summary>
    public const double Esp32C3PullOhms = 45_000;

    /// <summary>The output resistance of a pad at its drive strength: the datasheet gives VOH at least 0.8 VDD at
    /// 40 mA (FUN_DRV 3), so 0.66 V over the rated current.</summary>
    public static double Esp32C3OutputOhms(int milliamps) => 660.0 / milliamps;

    /// <summary>The 3V3 pin of an ESP32 board: its regulator's output. The ESP32-S3's pads share the ESP32-C3's
    /// thresholds, pull resistors, and drive (ESP32-S3 datasheet v2.2, DC characteristics), and the ESP32-C6's are taken to.</summary>
    public const double Xiao3V3Volts = 3.3;

    /// <summary>Every XIAO ESP32C3 that runs, by part id.</summary>
    public IReadOnlyDictionary<string, XiaoEsp32C3> EspBoards => esps.Values.OfType<XiaoC3InCircuit>()
        .ToDictionary(esp => esp.Id, esp => esp.Board);

    /// <summary>Every XIAO ESP32C6 that runs, by part id.</summary>
    public IReadOnlyDictionary<string, XiaoEsp32C6> C6Boards => esps.Values.OfType<XiaoC6InCircuit>()
        .ToDictionary(esp => esp.Id, esp => esp.Board);

    /// <summary>Every Feather ESP32-S3 board that runs, by part id.</summary>
    public IReadOnlyDictionary<string, FeatherSession> Feathers => esps.Values.OfType<FeatherInCircuit>()
        .ToDictionary(esp => esp.Id, esp => esp.Session);

    /// <summary>Every Arduino Nano ESP32 that runs, by part id.</summary>
    public IReadOnlyDictionary<string, ArduinoNanoEsp32> Nanos => esps.Values.OfType<NanoInCircuit>()
        .ToDictionary(esp => esp.Id, esp => esp.Board);

    private readonly Dictionary<string, EspInCircuit> esps = [];

    private readonly Func<FirmwareFile, byte[]?>? espFirmware;

    /// <summary>An ESP32 board in the design, and its time: its chip's header pads drive their nets and read them.
    /// </summary>
    private abstract class EspInCircuit(string id) : RoundBoard(id)
    {
        /// <summary>The header GPIOs wired to something, each with its driver on its net and the input level the net
        /// gives it.</summary>
        public readonly List<(int Gpio, Driver Driver, DigitalSignal Level)> WiredPins = [];

        private readonly (bool? Output, bool PullUp, bool PullDown, int Milliamps)?[] applied =
            new (bool?, bool, bool, int)?[UBoardSim.Esp32.Peripherals.Gpio.Pins];

        protected abstract UBoardSim.Esp32.Peripherals.Gpio Gpio { get; }

        /// <summary>IO_MUX_GPIOn of <paramref name="gpio"/>.</summary>
        protected abstract uint Pad(int gpio);

        protected abstract int DriveMilliamps(int gpio);

        /// <summary>The resistor the board has between a pad and its header pin.</summary>
        protected virtual double SeriesOhms(int gpio) => 0;

        /// <summary>Tells the chip that its interrupt inputs may have changed.</summary>
        protected abstract void MarkInterrupts();

        /// <summary>Runs one round of the chip.</summary>
        protected abstract void RunRound();

        /// <summary>A number that changes whenever what the pads drive can have changed; null for a chip that does not tell.</summary>
        protected virtual long? PadChanges => null;

        private long? padsUpdatedAt;

        /// <summary>The board's Wi-Fi and Bluetooth; null for a board whose radios are not modeled.</summary>
        public abstract BoardRadio? Radio { get; }

        /// <summary>The flash memory as the chip reaches it.</summary>
        protected abstract byte[] FlashInReach { get; }

        /// <summary>Drops the code the simulator has decoded from the flash.</summary>
        protected abstract void ForgetCode();

        /// <summary>A debugger's access to the chip.</summary>
        public abstract IGdbStub NewGdbStub();

        /// <summary>Called after each reset of the chip, when its peripherals are new.</summary>
        public abstract event Action? Rebooted;

        /// <summary>Has the ADC read the pins' voltages from <paramref name="volts"/>, until the next reset.</summary>
        public abstract void SetAdcSource(Func<int, double> volts);

        /// <summary>UART0's bytes.</summary>
        public abstract event Action<byte>? UartWritten;

        /// <summary>The bytes of the chip's USB Serial/JTAG controller.</summary>
        public abstract event Action<byte[]>? UsbWritten;

        public abstract void SendUart(byte[] data);

        public abstract void SendUsb(byte[] data);

        // The flash chip's contents while the chip does not reach it.
        private byte[]? flashOutOfReach;

        /// <summary>The flash chip's contents.</summary>
        public byte[] Flash => flashOutOfReach ?? FlashInReach;

        /// <summary>Has the flash chip answer or not. One that does not answer reads as ones, and takes no writes.</summary>
        public void ConnectFlash(bool answers)
        {
            if (answers == (null == flashOutOfReach)) return;
            if (null != flashOutOfReach)
            {
                flashOutOfReach.CopyTo(FlashInReach, 0);
                flashOutOfReach = null;
            }
            else
            {
                flashOutOfReach = [.. FlashInReach];
                Array.Fill(FlashInReach, (byte)0xFF);
            }
            ForgetCode();
        }

        /// <summary>The voltage the pads drive high.</summary>
        private double ioVolts = Xiao3V3Volts;

        /// <summary>False while a bare chip has no supply: its pads then drive nothing.</summary>
        public bool Powered { get; private set; } = true;

        /// <summary>Gives the pads their supply.</summary>
        public void Supply(bool powered, double volts)
        {
            if (powered == Powered && volts == ioVolts) return;
            (Powered, ioVolts) = (powered, volts);
            Array.Clear(applied);
            UpdatePins();
        }

        // Something besides the button holds the chip in reset.
        private bool heldInReset;

        /// <summary>Holds the chip in reset by its enable pin or for want of a supply, or lets it start.</summary>
        public void HoldInReset(bool held)
        {
            if (held && !ResetLow) AskReset();
            heldInReset = held;
        }

        /// <summary>Starts the board again, as its RESET button does.</summary>
        public abstract void PressReset();

        // A low reset line resets the chip once, which frees its pins; the chip starts when the line is high again.
        private bool resetAsked, buttonDown;

        /// <summary>How long the chip has stood in reset, which its own cycles do not count.</summary>
        protected double HeldSeconds { get; set; }

        /// <summary>Whether the chip's reset line is low.</summary>
        protected virtual bool ResetLow => buttonDown || heldInReset;

        /// <summary>The chip's reset line went low.</summary>
        protected void AskReset() => resetAsked = true;

        /// <summary>Holds the board's RESET button down (true) or lets it go.</summary>
        public virtual void HoldResetButton(bool down)
        {
            if (down && !ResetLow) AskReset();
            buttonDown = down;
        }

        /// <summary>Resets the chip when its reset line has gone low, and passes the time while it stays so: then true.</summary>
        protected bool StandsInReset()
        {
            if (resetAsked)
            {
                resetAsked = false;
                PressReset();
            }
            if (!ResetLow) return false;
            HeldSeconds += Math.Max(Limit - TimeSeconds, 1e-9);
            return true;
        }

        // The access point's and its clients' timers (DHCP, TCP) and Bluetooth's connections, in the board's time.
        private const double RadioPollSeconds = 0.001;

        private double nextRadioPoll;

        /// <summary>The time until the turn ends, the radio is polled, or a level from another microcontroller arrives.</summary>
        protected double SecondsUndisturbed => 0 < arrivals.Count ? 0 : Math.Min(Limit, nextRadioPoll) - TimeSeconds - 1e-12;

        // The pins that only give a part its clock.
        private ulong clockPins;

        /// <summary>Has a pin that only gives a part its clock leave the clock's edges out of the circuit: the part asks for its frequency.
        /// </summary>
        public void KeepClock(int gpio)
        {
            clockPins |= 1ul << gpio;
            Gpio.FollowedPins &= ~clockPins;
        }

        /// <summary>Gives the chip's new GPIO the nets' levels again after a chip reset.</summary>
        public void Reconnect()
        {
            Array.Clear(applied);
            arrivals.Clear();
            Gpio.FollowedPins = WiredPins.Aggregate(0ul, (pins, pin) => pins | 1ul << pin.Gpio) & ~clockPins;
            Gpio.SignalEdge = (signal, age) =>
            {
                EdgeAge = age;
                foreach (var (gpio, driver, level) in WiredPins)
                {
                    if (signal == Gpio.CarriedSignal(gpio))
                    {
                        UpdatePin(gpio, driver, level);
                    }
                }
                EdgeAge = 0;
            };
            UpdatePins();
        }

        /// <summary>While an edge of a peripheral's goes out to the nets, how long before the chip's time it came: SPI's
        /// and the RMT's come faster than the chip's rounds, and the parts see each at its own time.</summary>
        protected double EdgeAge { get; private set; }

        public override void RunTo(double limit)
        {
            Limit = limit;
            do
            {
                RunRound();
                TakeArrivals();
                if (nextRadioPoll <= TimeSeconds)
                {
                    nextRadioPoll = TimeSeconds + RadioPollSeconds;
                    Radio?.Poll();
                }
                if (PadChanges is not long changes || changes != padsUpdatedAt)
                {
                    padsUpdatedAt = PadChanges;
                    UpdatePins();
                }
                if (Halted)
                {
                    return;
                }
            }
            while (TimeSeconds < Limit - 1e-12);
        }

        // The levels that came from microcontrollers ahead of this one in time, until it reaches their times.
        private readonly Queue<(double Time, int Gpio, bool Level, Action? Other)> arrivals = [];

        /// <summary>Does something to the chip once it has reached a time, after the levels of the times before.</summary>
        public void At(double time, Action action)
        {
            if (0 < arrivals.Count || time > TimeSeconds + 1e-12) arrivals.Enqueue((time, 0, false, action));
            else action();
        }

        /// <summary>Applies a net's level to its pin at the time it changed, unless the pin drives the net itself: an
        /// output reads its own level back. The microcontrollers run in turns, so the change can be some time ago for this
        /// one, or still to come. A peripheral that answers the pin's edges by itself, an SPI slave, hears them at once: its answer has to be
        /// there before the other microcontroller's next edge.</summary>
        public void Apply(int gpio, bool level, double time)
        {
            if (Gpio.AnswersOn(gpio) && !arrivals.Any(arrival => null == arrival.Other && gpio == arrival.Gpio))
            {
                Arrive(gpio, level, time);
                return;
            }
            if (0 < arrivals.Count || time > TimeSeconds + 1e-12)
            {
                arrivals.Enqueue((time, gpio, level, null));
                return;
            }
            Arrive(gpio, level, time);
        }

        private void Arrive(int gpio, bool level, double time)
        {
            if (null != Gpio.DrivenLevel(gpio))
            {
                return;
            }
            Gpio.SetInput(gpio, level, Math.Max(0, TimeSeconds - time));
            MarkInterrupts();
        }

        private void TakeArrivals()
        {
            while (arrivals.TryPeek(out var next) && next.Time <= TimeSeconds + 1e-12)
            {
                arrivals.Dequeue();
                if (null != next.Other) next.Other();
                else Arrive(next.Gpio, next.Level, next.Time);
            }
        }

        /// <summary>Drives each wired pin's net as its pad drives the pin, where that changed.</summary>
        public void UpdatePins()
        {
            foreach (var (gpio, driver, level) in WiredPins)
            {
                UpdatePin(gpio, driver, level);
            }
            UpdateBoardParts();
        }

        private void UpdatePin(int gpio, Driver driver, DigitalSignal level)
        {
            if (!Powered)
            {
                driver.Release();
                return;
            }
            uint pad = Pad(gpio);
            var state = (Gpio.DrivenLevel(gpio), 0 != (pad & (1u << 8)), 0 != (pad & (1u << 7)), DriveMilliamps(gpio));
            if (applied[gpio] == state)
            {
                return;
            }
            bool wasOutput = applied[gpio]?.Output is not null;
            applied[gpio] = state;
            var (output, pullUp, pullDown, milliamps) = state;
            if (output is bool high)
            {
                if (!wasOutput)
                {
                    Gpio.ReleaseInput(gpio);
                }
                driver.Drive(high ? ioVolts : 0, Esp32C3OutputOhms(milliamps) + SeriesOhms(gpio));
                return;
            }
            if (pullUp && pullDown)
            {
                // Both pulls on: a divider at half the supply.
                driver.Drive(ioVolts / 2, Esp32C3PullOhms / 2);
            }
            else if (pullUp)
            {
                driver.Drive(ioVolts, Esp32C3PullOhms);
            }
            else if (pullDown)
            {
                driver.Drive(0, Esp32C3PullOhms);
            }
            else
            {
                driver.Release();
            }
            Gpio.SetInput(gpio, level.Level);
            MarkInterrupts();
        }

        /// <summary>Updates what the board's own parts put on the nets after the pads have.</summary>
        protected virtual void UpdateBoardParts()
        {
        }
    }

    /// <summary>The BOOT button of a XIAO.</summary>
    /// <param name="setPin">Holds the button's pin low, or lets it go.</param>
    private sealed class BootButton(Action<bool> setPin)
    {
        /// <summary>The button's contact to ground, when something is wired to its pin; null when the pin has only the button.</summary>
        public Driver? Contact { get; set; }

        /// <summary>Whether the button is down.</summary>
        public bool Held { get; private set; }

        public void Hold(bool down)
        {
            Held = down;
            if (null == Contact) setPin(down);
            else if (down) Contact.Drive(0, ClosedOhms);
            else Contact.Release();
        }

        /// <summary>The chip's pins are new after a reset.</summary>
        public void Restarted()
        {
            if (Held && null == Contact) setPin(true);
        }
    }

    /// <summary>A XIAO in the design.</summary>
    private interface IXiaoInCircuit
    {
        /// <summary>The GPIO of each header pin D0 to D10.</summary>
        int[] HeaderPins { get; }

        EspChip Kind { get; }

        /// <summary>The board, for the app.</summary>
        object Behavior { get; }

        BootButton Boot { get; }

        void LoadFlash(uint offset, byte[] image);

        void SetVoltage(int gpio, double volts);

        void SendUsbSerial(byte[] data);

        /// <summary>Calls <paramref name="sent"/> with what the board sends over USB, and has the board take its pins' levels again
        /// after each reset.</summary>
        void Connect(Action<byte[]> sent);
    }

    /// <summary>An ESP32-C3 in the design.</summary>
    private abstract class C3InCircuit(string id, Esp32C3 chip) : EspInCircuit(id)
    {
        protected Esp32C3 Chip { get; } = chip;

        private ulong origin;

        public override double TimeSeconds => (Chip.Cycles - origin) / (double)Esp32C3Peripherals.ReferenceHz - EdgeAge + HeldSeconds;

        public override bool Halted => Chip.Execution.Halted;

        protected override UBoardSim.Esp32.Peripherals.Gpio Gpio => Chip.Bus.Peripherals.Gpio;

        protected override uint Pad(int gpio) => Chip.Bus.Peripherals.IoMux.Read(0x04 + 4 * (uint)gpio);

        protected override int DriveMilliamps(int gpio) => Chip.Bus.Peripherals.DriveMilliamps(gpio);

        protected override void MarkInterrupts() => Chip.Bus.InterruptsDirty = true;

        protected override byte[] FlashInReach => Chip.Bus.Flash;

        protected override void ForgetCode() => Chip.Core.InvalidateCode();

        public override IGdbStub NewGdbStub() => new RiscVGdbStub(Chip, RiscVGdbStub.Esp32C3CsrNames);

        public override event Action? Rebooted
        {
            add => Chip.Rebooted += value;
            remove => Chip.Rebooted -= value;
        }

        public override event Action<byte>? UartWritten
        {
            add => Chip.ConsoleWritten += value;
            remove => Chip.ConsoleWritten -= value;
        }

        public override event Action<byte[]>? UsbWritten
        {
            add => Chip.UsbConsoleWritten += value;
            remove => Chip.UsbConsoleWritten -= value;
        }

        public override void SetAdcSource(Func<int, double> volts) => Chip.Bus.Peripherals.Adc.PinVolts = volts;

        public override void SendUart(byte[] data)
        {
            Chip.Bus.Peripherals.Uart[0].HostInput(data);
            Chip.Bus.InterruptsDirty = true;
        }

        public override void SendUsb(byte[] data)
        {
            Chip.Bus.Peripherals.UsbSerialJtag.HostInput(data);
            Chip.Bus.InterruptsDirty = true;
        }

        public override void PressReset() => Chip.Reset();

        protected override void RunRound()
        {
            if (!StandsInReset()) Chip.RunRound();
        }

        public override void PowerOn()
        {
            PressReset();
            origin = Chip.Cycles;
            HeldSeconds = 0;
            Reconnect();
        }
    }

    /// <summary>An ESP32-C6 in the design.</summary>
    private abstract class C6InCircuit(string id, Esp32C6 chip) : EspInCircuit(id)
    {
        protected Esp32C6 Chip { get; } = chip;

        /// <summary>The band the chip's 802.15.4 radio is on.</summary>
        public Ieee802154Air Ieee802154Air { set => Chip.Bus.Peripherals.Ieee802154.Air = value; }

        private ulong origin;

        public override double TimeSeconds => (Chip.Cycles - origin) / (double)Esp32C6Peripherals.ReferenceHz - EdgeAge + HeldSeconds;

        public override bool Halted => Chip.Execution.Halted;

        protected override UBoardSim.Esp32.Peripherals.Gpio Gpio => Chip.Bus.Peripherals.Gpio;

        protected override uint Pad(int gpio) => Chip.Bus.Peripherals.IoMux.Read(0x04 + 4 * (uint)gpio);

        protected override int DriveMilliamps(int gpio) => Chip.Bus.Peripherals.DriveMilliamps(gpio);

        protected override void MarkInterrupts() => Chip.Bus.InterruptsDirty = true;

        protected override byte[] FlashInReach => Chip.Bus.Flash;

        protected override void ForgetCode() => Chip.Core.InvalidateCode();

        public override IGdbStub NewGdbStub() => new RiscVGdbStub(Chip, RiscVGdbStub.Esp32C6CsrNames);

        public override event Action? Rebooted
        {
            add => Chip.Rebooted += value;
            remove => Chip.Rebooted -= value;
        }

        public override event Action<byte>? UartWritten
        {
            add => Chip.ConsoleWritten += value;
            remove => Chip.ConsoleWritten -= value;
        }

        public override event Action<byte[]>? UsbWritten
        {
            add => Chip.UsbConsoleWritten += value;
            remove => Chip.UsbConsoleWritten -= value;
        }

        public override void SetAdcSource(Func<int, double> volts) => Chip.Bus.Peripherals.Adc.PinVolts = volts;

        public override void SendUart(byte[] data)
        {
            Chip.Bus.Peripherals.Uart[0].HostInput(data);
            Chip.Bus.InterruptsDirty = true;
        }

        public override void SendUsb(byte[] data)
        {
            Chip.Bus.Peripherals.UsbSerialJtag.HostInput(data);
            Chip.Bus.InterruptsDirty = true;
        }

        public override void PressReset() => Chip.Reset();

        protected override void RunRound()
        {
            if (!StandsInReset()) Chip.RunRound();
        }

        public override void PowerOn()
        {
            PressReset();
            origin = Chip.Cycles;
            HeldSeconds = 0;
            Reconnect();
        }
    }

    /// <summary>A XIAO ESP32C3 in the design.</summary>
    private sealed class XiaoC3InCircuit : C3InCircuit, IXiaoInCircuit
    {
        public XiaoC3InCircuit(string id, XiaoEsp32C3 board) : base(id, board.Chip)
        {
            Board = board;
            Boot = new BootButton(board.SetBootButton);
        }

        public XiaoEsp32C3 Board { get; }

        public BootButton Boot { get; }

        public override BoardRadio Radio => Board.Radio;

        public int[] HeaderPins => XiaoEsp32C3.HeaderPins;

        public EspChip Kind => EspChip.Esp32C3;

        public object Behavior => Board;

        public void LoadFlash(uint offset, byte[] image) => Board.LoadFlash(offset, image);

        public void SetVoltage(int gpio, double volts) => Board.SetVoltage(gpio, volts);

        public void SendUsbSerial(byte[] data) => Board.SendUsbSerial(data);

        public void Connect(Action<byte[]> sent)
        {
            Chip.Rebooted += () =>
            {
                Reconnect();
                Boot.Restarted();
            };
            Chip.UsbConsoleWritten += sent;
        }
    }

    /// <summary>A XIAO ESP32C6 in the design.</summary>
    private sealed class XiaoC6InCircuit : C6InCircuit, IXiaoInCircuit
    {
        public XiaoC6InCircuit(string id, XiaoEsp32C6 board) : base(id, board.Chip)
        {
            Board = board;
            Boot = new BootButton(board.SetBootButton);
        }

        public XiaoEsp32C6 Board { get; }

        public BootButton Boot { get; }

        public override BoardRadio Radio => Board.Radio;

        public int[] HeaderPins => XiaoEsp32C6.HeaderPins;

        public EspChip Kind => EspChip.Esp32C6;

        public object Behavior => Board;

        public void LoadFlash(uint offset, byte[] image) => Board.LoadFlash(offset, image);

        public void SetVoltage(int gpio, double volts) => Board.SetVoltage(gpio, volts);

        public void SendUsbSerial(byte[] data) => Board.SendUsbSerial(data);

        public void Connect(Action<byte[]> sent)
        {
            Chip.Rebooted += () =>
            {
                Reconnect();
                Boot.Restarted();
            };
            Chip.UsbConsoleWritten += sent;
        }
    }

    /// <summary>An ESP32-S3 in the design.</summary>
    private abstract class S3InCircuit(string id, Esp32S3 chip) : EspInCircuit(id)
    {
        protected Esp32S3 Chip { get; } = chip;

        /// <summary>Clocks from a camera (<see cref="UBoardSim.Esp32.Peripherals.LcdCam.TakeClocks"/>).</summary>
        public void TakeCameraClocks(sbyte[] lineOfPin, bool frameSync, bool lineSync, byte[] data, int idle, double time) => At(time, () =>
        {
            Chip.Bus.Peripherals.LcdCam.TakeClocks(lineOfPin, frameSync, lineSync, data, idle);
            Chip.Bus.InterruptsDirty = true;
        });

        /// <summary>The levels of a camera's lines while only its clock runs, or null pins while they change
        /// (<see cref="UBoardSim.Esp32.Peripherals.LcdCam.Rest"/>).</summary>
        public void RestCamera(sbyte[]? lineOfPin, bool frameSync, bool lineSync, double time) =>
            At(time, () => Chip.Bus.Peripherals.LcdCam.Rest(lineOfPin, frameSync, lineSync));

        /// <summary>The frequency of the clock a pin gives, from the camera controller or the LED PWM controller; 0 without one.</summary>
        public double ClockHertz(int gpio)
        {
            var peripherals = Chip.Bus.Peripherals;
            if (ResetLow) return 0;
            return UBoardSim.Esp32.Peripherals.LcdCam.CameraClockSignal == peripherals.Gpio.CarriedSignal(gpio)
                ? peripherals.LcdCam.CameraClockHertz : peripherals.Ledc.Output(peripherals.Gpio, gpio) is (double hertz, > 0) ? hertz : 0;
        }

        private ulong origin;

        public override double TimeSeconds => (Chip.Cycles - origin) / (double)Esp32S3Peripherals.CpuHz - EdgeAge + HeldSeconds;

        public override bool Halted => Chip.Execution.Halted;

        protected override UBoardSim.Esp32.Peripherals.Gpio Gpio => Chip.Bus.Peripherals.Gpio;

        protected override uint Pad(int gpio) => Chip.Bus.Peripherals.IoMux.Read(0x04 + 4 * (uint)gpio);

        protected override int DriveMilliamps(int gpio) => Chip.Bus.Peripherals.DriveMilliamps(gpio);

        protected override void MarkInterrupts() => Chip.Bus.InterruptsDirty = true;

        protected override long? PadChanges => Chip.Bus.PadChanges;

        /// <summary>Whether something besides the chip works after each of its rounds.</summary>
        protected virtual bool LooksAtEachRound => false;

        protected override byte[] FlashInReach => Chip.Bus.Flash;

        protected override void ForgetCode()
        {
            foreach (var core in Chip.Cores) core.InvalidateCode();
        }

        public override IGdbStub NewGdbStub() => new XtensaGdbStub(Chip, XtensaGdbRegisters.Esp32S3);

        public override event Action? Rebooted
        {
            add => Chip.Rebooted += value;
            remove => Chip.Rebooted -= value;
        }

        public override event Action<byte>? UartWritten
        {
            add => Chip.ConsoleWritten += value;
            remove => Chip.ConsoleWritten -= value;
        }

        public override event Action<byte[]>? UsbWritten
        {
            add => Chip.UsbConsoleWritten += value;
            remove => Chip.UsbConsoleWritten -= value;
        }

        public override void SetAdcSource(Func<int, double> volts) => Chip.Bus.Peripherals.Rtc.PinVolts = volts;

        public override void SendUart(byte[] data)
        {
            Chip.Bus.Peripherals.Uart[0].HostInput(data);
            Chip.Bus.InterruptsDirty = true;
        }

        public override void SendUsb(byte[] data)
        {
            Chip.Bus.Peripherals.UsbSerialJtag.HostInput(data);
            Chip.Bus.InterruptsDirty = true;
        }

        protected override void RunRound()
        {
            if (StandsInReset()) return;
            // An idle chip skips no further than its turn.
            double left = (Limit - TimeSeconds) * Esp32S3Peripherals.CpuHz;
            Chip.IdleChunk = (ulong)Math.Clamp(left, 64, 4096);
            Chip.BusyChunk = LooksAtEachRound ? 0 : (ulong)Math.Clamp(SecondsUndisturbed * Esp32S3Peripherals.CpuHz, 0, 4096);
            Chip.RunRound();
        }

        public override void PowerOn()
        {
            origin = Chip.Cycles;
            HeldSeconds = 0;
            Reconnect();
        }
    }

    /// <summary>The supplies of the ESP32 boards, powered from USB: 3V3 from the regulator, 5V from USB, and ground.
    /// </summary>
    private void FixEspSupplies()
    {
        foreach (var part in Project.Parts.Where(part => EspParts.IsEsp(part.Type)))
        {
            foreach (var (pin, volts) in EspParts.Supplies(part.Type))
            {
                var node = NodeOf(new PinRef(part.Id, pin));
                if (null != node.FixedVolts && volts != node.FixedVolts)
                {
                    Warnings.Add($"{part.Id}: {pin} is connected to the {node.FixedVolts} V supply: a short circuit.");
                    continue;
                }
                Network.Fix(node, volts);
            }
        }
    }

    private void AddEsp(PartInstance part)
    {
        if (EspParts.FeatherLayout(part.Type) is { } layout)
        {
            AddFeather(part, layout);
            return;
        }
        if (EspParts.NanoEsp32 == part.Type)
        {
            AddNanoEsp32(part);
            return;
        }
        if (BareEspChip.Of(part.Type) is { } bare)
        {
            AddBareEsp(part, bare);
            return;
        }
        bool c6 = EspParts.XiaoEsp32C6 == part.Type;
        string name = c6 ? "XIAO ESP32C6" : "XIAO ESP32C3";
        if (espFirmware?.Invoke(EspParts.Rom(part.Type)) is not { } rom)
        {
            Warnings.Add($"{part.Id}: the mask ROM of the {name}'s chip is not available, so the board does nothing. Run downloads it.");
            return;
        }
        EspInCircuit esp = c6 ? new XiaoC6InCircuit(part.Id, new XiaoEsp32C6(rom, NextMac())) : new XiaoC3InCircuit(part.Id, new XiaoEsp32C3(rom, NextMac()));
        if (esp is C6InCircuit onAir) onAir.Ieee802154Air = Ieee802154Air;
        var xiao = (IXiaoInCircuit)esp;
        if (null == part.Program)
        {
            Warnings.Add($"{part.Id} has no program. Program > Load program gives it one compiled for the {name} " +
                "(Arduino's .ino.merged.bin, or ESP-IDF's application .bin or flasher_args.json).");
        }
        else if (!File.Exists(ProgramPath(part.Program)))
        {
            Warnings.Add($"{part.Id}'s program {part.Program} was not found.");
        }
        else
        {
            try
            {
                var plan = FlashLoader.FromFile(ProgramPath(part.Program), xiao.Kind, esp.Flash.Length);
                foreach (var flash in plan.Parts)
                {
                    xiao.LoadFlash(flash.Offset, flash.Data);
                }
                if (esp.Radio is { } radio && FirmwareSymbols.Beside(ProgramPath(part.Program)) is { } symbols)
                {
                    GiveRadio(part.Id, radio, symbols);
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
            {
                Warnings.Add($"{part.Id}'s program {part.Program} cannot be loaded: {e.Message}");
            }
        }
        esps[part.Id] = esp;
        RememberEspFlash(part, esp.Flash);
        roundBoards.Add(esp);
        behaviors[part.Id] = xiao.Behavior;
        for (int index = 0; xiao.HeaderPins.Length > index; ++index)
        {
            var partPin = new PinRef(part.Id, $"D{index}");
            if (!IsWired(partPin))
            {
                continue; // nothing on the net to drive or to read
            }
            int gpio = xiao.HeaderPins[index];
            var node = NodeOf(partPin);
            var level = Esp32C3Gpio.Input(node);
            esp.WiredPins.Add((gpio, Network.Add(new Driver(node)), level));
            if (XiaoEsp32C3.BootButton == gpio && !c6) xiao.Boot.Contact = Network.Add(new Driver(node));
            level.Changed += signal => esp.Apply(gpio, signal.Level, Time);
            // The ADC reads the net's voltage (A0 to A2 are D0 to D2; on the ESP32-C3, GPIO5, D3, is ADC2's channel 0).
            node.Changed += changed => xiao.SetVoltage(gpio, changed.Volts);
            analogUpdates.Add(() => xiao.SetVoltage(gpio, node.Volts));
        }
        // The Serial Monitor: the board's USB serial port, the computer's only link to the chip (UART0 goes to D6 and
        // D7, not to the USB connector).
        var serial = new ByteSerialConnection(text => xiao.SendUsbSerial(System.Text.Encoding.Latin1.GetBytes(text)));
        xiao.Connect(data =>
        {
            foreach (byte value in data)
            {
                serial.Receive(value);
            }
        });
        terminals[part.Id] = serial;
        Terminal ??= serial;
    }
}
