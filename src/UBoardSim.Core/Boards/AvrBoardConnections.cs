// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>A board header pin connected to one bit of an AVR GPIO port.</summary>
public sealed class AvrDigitalPin : IDigitalPin
{
    private PinDrive lastDrive;

    public AvrDigitalPin(string name, AvrIoPort port, int bit)
    {
        Name = name;
        Port = port;
        Bit = bit;
        lastDrive = Drive;
        port.AddListener((_, _) =>
        {
            var drive = Drive;
            if (drive != lastDrive)
            {
                lastDrive = drive;
                DriveChanged?.Invoke(this);
            }
        });
    }

    public string Name { get; }

    public AvrIoPort Port { get; }

    /// <summary>The bit number in the port, 0 to 7.</summary>
    public int Bit { get; }

    public PinDrive Drive => Port.GetPinState(Bit) switch
    {
        PinState.Low => PinDrive.Low,
        PinState.High => PinDrive.High,
        PinState.InputPullUp => PinDrive.InputPullUp,
        _ => PinDrive.Input,
    };

    public event Action<IDigitalPin>? DriveChanged;

    public void Apply(bool high) => Port.SetPin(Bit, high);
}

/// <summary>An AVR's SCK, MOSI, and MISO pins as a bus, for devices outside a circuit: each is on the pins' wires
/// (<see cref="SpiSlave"/>), and the first that drives MISO gives its level.</summary>
public sealed class AvrSpiBus(AvrSpi spi) : ISpiBus
{
    private readonly List<(ISpiDevice Device, SpiSlave Slave)> slaves = [];
    private readonly Dictionary<ISpiDevice, bool> driven = [];
    private bool listening;

    public void AddDevice(ISpiDevice device)
    {
        if (!listening && spi.Sck.Port is { } port)
        {
            listening = true;
            port.PinChanged += (pin, high) =>
            {
                if (spi.Sck.Pin == pin)
                {
                    for (int index = 0; slaves.Count > index; ++index)
                    {
                        slaves[index].Slave.ClockChanged(high);
                    }
                }
            };
        }
        slaves.Add((device, new SpiSlave(device, () => true == spi.Mosi.Port?.PinLevel(spi.Mosi.Pin), level =>
        {
            if (level is { } high)
            {
                driven[device] = high;
            }
            else
            {
                driven.Remove(device);
            }
            DriveMiso();
        })));
    }

    public void RemoveDevice(ISpiDevice device)
    {
        slaves.RemoveAll(entry => device == entry.Device);
        driven.Remove(device);
        DriveMiso();
    }

    private void DriveMiso()
    {
        var (port, pin) = spi.Miso;
        if (slaves.Select(entry => entry.Device).FirstOrDefault(driven.ContainsKey) is { } device)
        {
            port?.SetPin(pin, driven[device]);
        }
        else
        {
            port?.ReleasePin(pin);
        }
    }
}

/// <summary>
/// An AVR TWI peripheral as an I2C bus. The program's START, address, data, and STOP go to the device at the address,
/// and each step finishes after the time it takes at the SCL frequency. The bus also puts each step on the SDA and
/// SCL pins, as open-drain lines: the TWI drives a line low or releases it, and the addressed device drives SDA low
/// for its ACK and its 0 data bits. A released line is high if the board has pull-up resistors on it (the Mega's 10 kΩ
/// on D20 and D21), or if the pin's internal pull-up is enabled (the Wire library enables both pins' pull-ups);
/// otherwise nothing pulls it up, and it reads 0, as a floating line does in the simulator. The TWI's SCL follows the
/// wired-AND line (datasheet "Multi-master Bus Systems, Arbitration and Synchronization"): at the end of its low
/// period it releases SCL and counts its high period from when the line rises, and when the line falls during its
/// high period (another master's shorter high period) its low period starts at once. A device can hold SCL low after
/// the acknowledge bit of each byte (<see cref="II2cDevice.ClockStretchSeconds"/>) or before each bit
/// (<see cref="II2cDevice.BitClockStretchSeconds"/>), which delays the TWI the same way. When another master wins the
/// arbitration (see AvrTwi.Slave.cs), the bus clocks out the rest of the byte without driving SDA.
/// <para>With <see cref="WiredToCircuit"/>, the lines are wires of a circuit, which apply their levels to the pins: the
/// bus then leaves the pins' levels to the circuit, and an address or byte that no device here answers goes to the
/// wire. The TWI takes the acknowledge bit from SDA while SCL is high, and in a read, each data bit, so a slave
/// elsewhere on the wires (another microcontroller's TWI) answers.</para>
/// </summary>
public sealed class AvrI2cBus : II2cBus, ITwiEventHandler
{
    /// <summary>Schedules a clock event in this peripheral's clock domain, which the sleep modes and PRR can stop.</summary>
    private void AddClockEvent(Action callback, long cycles) => cpu.Events.Add(callback, cycles, ClockDomain.Twi);

    private readonly AvrCpu cpu;
    private readonly AvrTwi twi;

    /// <summary>The CPU clock frequency now, in hertz: the frequency given to the constructor unless the board sets it
    /// to follow CLKPR.</summary>
    public Func<double> ClockHz { get; init; }

    private readonly List<II2cDevice> devices = [];
    private II2cDevice? current;

    /// <param name="pullUpResistors">True when the board has pull-up resistors on SDA and SCL.</param>
    public AvrI2cBus(AvrCpu cpu, AvrTwi twi, long freqHz, bool pullUpResistors = true)
    {
        this.cpu = cpu;
        this.twi = twi;
        ClockHz = () => freqHz;
        this.pullUpResistors = pullUpResistors;
        twi.EventHandler = this;
        ReleaseDeviceSda();
        var (sclPort, sclPin) = twi.Scl;
        ReleaseLine(sclPort, sclPin);
        if (null != sclPort)
        {
            sclPort.PinChanged += (pin, high) =>
            {
                if (sclPin == pin)
                {
                    SclChanged(high);
                }
            };
        }
        twi.WasReset += StopClock;
    }

    /// <summary>
    /// True when the board, or a module wired to the bus, has pull-up resistors on SDA and SCL, which hold a released
    /// line high. Most I2C breakout modules have them; set this when one is wired to a board without them.
    /// </summary>
    public bool PullUpResistors
    {
        get => pullUpResistors;
        set
        {
            pullUpResistors = value;
            var (sdaPort, sdaPin) = twi.Sda;
            var (sclPort, sclPin) = twi.Scl;
            if (!busHoldsSdaLow)
            {
                ReleaseLine(sdaPort, sdaPin);
            }
            if (!busHoldsSclLow)
            {
                ReleaseLine(sclPort, sclPin);
            }
        }
    }

    private bool pullUpResistors;

    // A device on the bus holds the line low.
    private bool busHoldsSdaLow;
    private bool busHoldsSclLow;

    /// <summary>Drives a line low from the bus side (a device).</summary>
    private void HoldLineLow(AvrIoPort? port, int pin, bool sda)
    {
        if (sda)
        {
            busHoldsSdaLow = true;
        }
        else
        {
            busHoldsSclLow = true;
        }
        if (!WiredToCircuit)
        {
            port?.SetPin(pin, false);
        }
    }

    /// <summary>Stops the bus side (a device) from pulling a line low: the pull-ups, if any, hold it high.</summary>
    private void ReleaseLine(AvrIoPort? port, int pin)
    {
        if (twi.Sda == (port, pin))
        {
            busHoldsSdaLow = false;
        }
        else
        {
            busHoldsSclLow = false;
        }
        if (WiredToCircuit)
        {
            return; // the circuit applies the line's level
        }
        if (PullUpResistors)
        {
            port?.SetPin(pin, true);
        }
        else
        {
            port?.ReleasePin(pin);
        }
    }

    public void AddDevice(II2cDevice device) => devices.Add(device);

    public void RemoveDevice(II2cDevice device) => devices.Remove(device);

    /// <summary>True when SDA and SCL are wires of a circuit, which sets the pins' levels (see the class
    /// summary).</summary>
    public bool WiredToCircuit { get; set; }

    /// <summary>The level of SDA as the TWI reads it.</summary>
    private bool SdaHigh
    {
        get
        {
            var (port, pin) = twi.Sda;
            return port?.PinLevel(pin) ?? true;
        }
    }

    /// <summary>Whether the transfer goes to a slave on the wire: a circuit, and no device here addressed.</summary>
    private bool ToWire => WiredToCircuit && null == current;

    /// <summary>CPU cycles per SCL period.</summary>
    private long BitCycles => Math.Max(4, (long)Math.Round(ClockHz() / twi.SclFrequency));

    /// <summary>Half an SCL period, the time between edges.</summary>
    private long Half => BitCycles / 2;

    /// <summary>A quarter period: SDA changes this long after SCL falls, so it never changes while SCL is high.</summary>
    private long Quarter => Math.Max(1, BitCycles / 4);

    /// <summary>One SCL clock cycle that the TWI drives as master: a low period, then a high period.</summary>
    private sealed class ClockCycle
    {
        /// <summary>Runs when the low period starts.</summary>
        public Action? AtLowStart { get; init; }

        /// <summary>Runs <see cref="DataOffset"/> cycles into the low period: puts a bit on SDA.</summary>
        public Action? Data { get; init; }

        public long DataOffset { get; init; }

        /// <summary>Runs <see cref="HighOffset"/> cycles after SCL rises, unless SCL falls first.</summary>
        public Action? High { get; init; }

        public long HighOffset { get; init; } = 1;

        /// <summary>The TWI's high period, in cycles; 0 for half an SCL period.</summary>
        public long HighCycles { get; init; }

        /// <summary>True for a STOP: the TWI leaves SCL high at the end of the high period.</summary>
        public bool EndsHigh { get; init; }

        /// <summary>Runs when SCL falls at the end of the cycle, with the cycle of the fall.</summary>
        public Action<long>? AtFall { get; init; }
    }

    private enum ClockState
    {
        /// <summary>The TWI is not clocking the bus.</summary>
        Idle,

        /// <summary>The TWI drives SCL low and counts its low period.</summary>
        Low,

        /// <summary>The TWI has released SCL and waits for the line to go high.</summary>
        WaitingHigh,

        /// <summary>SCL is high and the TWI counts its high period.</summary>
        High,
    }

    private ClockState clockState;
    private readonly Queue<ClockCycle> cycles = new();
    private ClockCycle? cycle;
    private Action? stepDone;
    private long stepDoneOffset;

    /// <summary>Counts the clock's scheduled events, so an event of a period that ended early does nothing.</summary>
    private int clockGeneration;

    /// <summary>The cycle at which the TWI releases SCL; the high period starts then if the line rises at once.</summary>
    private long releaseCycle;
    private bool releasing;
    /// <summary>The high action of the current high period, until it runs.</summary>
    private Action? pendingHighAction;

    /// <summary>Runs <paramref name="action"/> at CPU cycle <paramref name="at"/>, or at once if that has passed.</summary>
    private void AtCycle(long at, Action action)
    {
        long delay = at - cpu.Cycles;
        if (0 >= delay)
        {
            action();
        }
        else
        {
            AddClockEvent(action, delay);
        }
    }

    /// <summary>Runs <paramref name="action"/> at CPU cycle <paramref name="at"/> if the clock has not moved on to
    /// another period by then.</summary>
    private void AtCycleInPeriod(long at, Action action)
    {
        int generation = clockGeneration;
        AtCycle(at, () =>
        {
            if (generation == clockGeneration)
            {
                action();
            }
        });
    }

    /// <summary>The TWI's reset: it stops clocking the bus.</summary>
    private void StopClock()
    {
        ++clockGeneration;
        clockState = ClockState.Idle;
        cycles.Clear();
        cycle = null;
        stepDone = null;
        pendingHighAction = null;
    }

    /// <summary>
    /// Clocks <paramref name="steps"/> on SCL, the first low period starting now (SCL is low), then runs
    /// <paramref name="done"/> <paramref name="doneOffset"/> cycles after the last cycle ends.
    /// </summary>
    private void RunClock(IEnumerable<ClockCycle> steps, long doneOffset, Action done)
    {
        cycles.Clear();
        foreach (var step in steps)
        {
            cycles.Enqueue(step);
        }
        stepDone = done;
        stepDoneOffset = doneOffset;
        StartLow(cpu.Cycles);
    }

    private void StartLow(long lowStart)
    {
        ++clockGeneration;
        clockState = ClockState.Low;
        cycle = cycles.Dequeue();
        cycle.AtLowStart?.Invoke();
        if (null != cycle.Data)
        {
            AtCycleInPeriod(lowStart + cycle.DataOffset, cycle.Data);
        }
        AtCycleInPeriod(lowStart + Half, () => ReleaseScl(lowStart + Half));
    }

    /// <summary>The end of the TWI's low period: it releases SCL, and its high period starts when the line rises,
    /// which another master or a device holding SCL low delays.</summary>
    private void ReleaseScl(long at)
    {
        clockState = ClockState.WaitingHigh;
        releaseCycle = at;
        releasing = true;
        twi.DriveScl(false);
        releasing = false;
        if (ClockState.WaitingHigh == clockState && SclHigh)
        {
            Rise(at);
        }
    }

    private bool SclHigh
    {
        get
        {
            var (port, pin) = twi.Scl;
            return port?.PinLevel(pin) ?? true;
        }
    }

    /// <summary>The SCL line changed: it rose after every driver released it, or another master pulled it low.</summary>
    private void SclChanged(bool high)
    {
        if (high && ClockState.WaitingHigh == clockState)
        {
            Rise(releasing ? releaseCycle : cpu.Cycles);
        }
        else if (!high && ClockState.High == clockState && !cycle!.EndsHigh)
        {
            // Another master's high period is shorter: the TWI's low period starts now (wired-AND SCL).
            Fall(cpu.Cycles);
        }
    }

    private void Rise(long at)
    {
        ++clockGeneration;
        clockState = ClockState.High;
        var current = cycle!;
        long high = 0 < current.HighCycles ? current.HighCycles : Half;
        pendingHighAction = current.High;
        if (null != current.High)
        {
            AtCycleInPeriod(at + current.HighOffset, RunHighAction);
        }
        if (current.EndsHigh)
        {
            AtCycleInPeriod(at + high, () => EndCycle(at + high));
        }
        else
        {
            AtCycleInPeriod(at + high, () => Fall(at + high));
        }
    }

    private void RunHighAction()
    {
        var action = pendingHighAction;
        pendingHighAction = null;
        action?.Invoke();
    }

    /// <summary>The end of the high period: the TWI drives SCL low, and its low period starts.</summary>
    private void Fall(long at)
    {
        RunHighAction(); // a high period cut short by another master still samples SDA
        ++clockGeneration;
        clockState = ClockState.Low;
        twi.DriveScl(true);
        cycle!.AtFall?.Invoke(at);
        EndCycle(at);
    }

    private void EndCycle(long at)
    {
        RunHighAction();
        if (0 < cycles.Count)
        {
            StartLow(at);
            return;
        }
        clockState = ClockState.Idle;
        cycle = null;
        var done = stepDone;
        stepDone = null;
        if (null != done)
        {
            AtCycle(at + stepDoneOffset, done);
        }
    }

    /// <summary>A device on the bus holds SCL low for its clock stretch after the acknowledge bit, from the fall at
    /// <paramref name="fallsAt"/>.</summary>
    private void Stretch(long fallsAt, II2cDevice? device)
    {
        double seconds = device?.ClockStretchSeconds ?? 0;
        HoldScl(fallsAt + (long)Math.Round(seconds * ClockHz()));
    }

    /// <summary>A device holds SCL low until <paramref name="until"/>.</summary>
    private void HoldScl(long until)
    {
        if (until <= cpu.Cycles)
        {
            return;
        }
        var (port, pin) = twi.Scl;
        HoldLineLow(port, pin, false);
        AddClockEvent(() => ReleaseLine(port, pin), until - cpu.Cycles);
    }

    private void DeviceSda(bool low)
    {
        var (port, pin) = twi.Sda;
        if (low)
        {
            HoldLineLow(port, pin, true);
        }
        else
        {
            ReleaseLine(port, pin);
        }
    }

    private void ReleaseDeviceSda() => DeviceSda(false);

    void ITwiEventHandler.Start(bool repeated)
    {
        if (repeated)
        {
            // SCL is low after the last byte: release SDA, then SCL; pull SDA low while SCL is high, then SCL.
            long half = Half;
            RunClock([new ClockCycle
            {
                AtLowStart = () => twi.DriveSda(false),
                HighCycles = 2 * half,
                HighOffset = half,
                High = () => twi.DriveSda(true),
            }], half, twi.CompleteStart);
        }
        else
        {
            // SDA falls while SCL is high, then SCL falls.
            long start = cpu.Cycles;
            long half = Half;
            twi.DriveSda(true);
            AtCycle(start + half, () => twi.DriveScl(true));
            AtCycle(start + 2 * half, twi.CompleteStart);
        }
    }

    void ITwiEventHandler.Stop()
    {
        current?.Stop();
        current = null;
        // SDA low while SCL is low, SCL released, then SDA released while SCL is high.
        RunClock([new ClockCycle
        {
            AtLowStart = () => twi.DriveSda(true),
            HighOffset = Half,
            High = () => twi.DriveSda(false),
            EndsHigh = true,
        }], Quarter, twi.CompleteStop);
    }

    void ITwiEventHandler.ConnectToSlave(byte address, bool write)
    {
        current = devices.FirstOrDefault(device => address == device.Address);
        bool ack = null != current && current.Connect(!write);
        if (!ack)
        {
            current = null;
        }
        byte value = (byte)((address << 1) | (write ? 0 : 1));
        if (ToWire)
        {
            SendByteToWire(value, twi.CompleteConnect);
            return;
        }
        SendByte(value, ack, current, () => twi.CompleteConnect(ack));
    }

    void ITwiEventHandler.WriteByte(byte value)
    {
        if (ToWire)
        {
            SendByteToWire(value, twi.CompleteWrite);
            return;
        }
        bool ack = null != current && current.Write(value);
        SendByte(value, ack, current, () => twi.CompleteWrite(ack), BitStretchCycles(current));
    }

    /// <summary>Puts a byte on SDA for a slave on the wire, and reads its acknowledge bit from SDA while SCL is
    /// high.</summary>
    private void SendByteToWire(byte value, Action<bool> complete)
    {
        bool acknowledged = false;
        var steps = new List<ClockCycle>();
        for (int bit = 0; 8 > bit; ++bit)
        {
            bool one = 0 != (value & (0x80 >> bit));
            steps.Add(new ClockCycle
            {
                DataOffset = Quarter,
                Data = () =>
                {
                    if (!twi.ArbitrationLost)
                    {
                        twi.DriveSda(!one);
                    }
                },
                High = () => twi.CheckArbitration(one),
            });
        }
        steps.Add(new ClockCycle
        {
            DataOffset = Quarter,
            Data = () =>
            {
                if (!twi.ArbitrationLost)
                {
                    twi.DriveSda(false); // the TWI releases SDA for the acknowledge bit
                }
            },
            High = () => acknowledged = !SdaHigh,
        });
        RunClock(steps, Quarter, () =>
        {
            if (twi.ArbitrationLost)
            {
                twi.CompleteLostArbitration();
            }
            else
            {
                complete(acknowledged);
            }
        });
    }

    /// <summary>Reads a byte from a slave on the wire, each bit from SDA while SCL is high, then sends the TWI's ACK
    /// or NACK.</summary>
    private void ReadByteFromWire(bool ack)
    {
        int value = 0;
        var steps = new List<ClockCycle>();
        for (int bit = 0; 8 > bit; ++bit)
        {
            int mask = 0x80 >> bit;
            steps.Add(new ClockCycle
            {
                AtLowStart = 0 == bit ? () => twi.DriveSda(false) : null, // the slave drives the data bits
                High = () =>
                {
                    if (SdaHigh)
                    {
                        value |= mask;
                    }
                },
            });
        }
        steps.Add(new ClockCycle
        {
            DataOffset = Quarter,
            Data = () => twi.DriveSda(ack), // ACK: the TWI pulls SDA low; NACK: it leaves SDA high
        });
        RunClock(steps, Quarter, () => twi.CompleteRead((byte)value));
    }

    /// <summary>A device that stretches each bit holds SCL low from the start of the low period until
    /// <paramref name="stretch"/> cycles after the TWI would release it.</summary>
    private Action? BitStretch(long stretch) =>
        0 >= stretch ? null : () => HoldScl(cpu.Cycles + Half + stretch);

    void ITwiEventHandler.ReadByte(bool ack)
    {
        if (ToWire)
        {
            ReadByteFromWire(ack);
            return;
        }
        var device = current;
        byte value = device?.Read(ack) ?? 0xFF;
        long stretch = BitStretchCycles(device);
        var steps = new List<ClockCycle>();
        for (int bit = 0; 8 > bit; ++bit)
        {
            bool one = 0 != (value & (0x80 >> bit));
            var bitStretch = BitStretch(stretch);
            steps.Add(new ClockCycle
            {
                AtLowStart = 0 == bit
                    ? () =>
                    {
                        twi.DriveSda(false); // the TWI releases SDA; the device drives the data bits
                        bitStretch?.Invoke();
                    }
                    : bitStretch,
                DataOffset = Quarter,
                Data = () => DeviceSda(!one),
            });
        }
        steps.Add(new ClockCycle
        {
            DataOffset = Quarter,
            Data = () =>
            {
                ReleaseDeviceSda();
                twi.DriveSda(ack); // ACK: the TWI pulls SDA low; NACK: it leaves SDA high
            },
            AtFall = fallsAt => Stretch(fallsAt, device),
        });
        RunClock(steps, Quarter, () => twi.CompleteRead(value));
    }

    /// <summary>Puts a byte on SDA, most significant bit first, then the device's ACK or NACK, with nine SCL pulses.</summary>
    private void SendByte(byte value, bool ack, II2cDevice? device, Action complete, long stretch = 0)
    {
        var steps = new List<ClockCycle>();
        for (int bit = 0; 8 > bit; ++bit)
        {
            bool one = 0 != (value & (0x80 >> bit));
            steps.Add(new ClockCycle
            {
                AtLowStart = BitStretch(stretch),
                DataOffset = Quarter,
                Data = () =>
                {
                    if (!twi.ArbitrationLost)
                    {
                        twi.DriveSda(!one);
                    }
                },
                High = () => twi.CheckArbitration(one), // SDA as it is while SCL is high
            });
        }
        steps.Add(new ClockCycle
        {
            DataOffset = Quarter,
            Data = () =>
            {
                if (twi.ArbitrationLost)
                {
                    return; // the TWI is no longer the master; it may be the addressed slave
                }
                twi.DriveSda(false); // the TWI releases SDA for the acknowledge bit
                DeviceSda(ack);
            },
            AtFall = fallsAt => Stretch(fallsAt, device),
        });
        RunClock(steps, Quarter, () =>
        {
            ReleaseDeviceSda();
            if (twi.ArbitrationLost)
            {
                current = null;
                twi.CompleteLostArbitration();
            }
            else
            {
                complete();
            }
        });
    }

    /// <summary>The cycles a device holds SCL low before each bit of a data byte.</summary>
    private long BitStretchCycles(II2cDevice? device) =>
        Math.Max(0, (long)Math.Round((device?.BitClockStretchSeconds ?? 0) * ClockHz()));
}
