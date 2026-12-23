// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The RP2040's time and its pins over time, for the Pin Scope, and its serial port.</summary>
public sealed partial class ArmProcessor
{
    /// <summary>The pin that the button above the List View holds low.</summary>
    private const int ButtonPin = 15;

    private const uint UartFunction = 2, PwmFunction = 4, FirstPioFunction = 6;

    /// <summary>UART0's pins: the functions table has them (RP2040 Datasheet, section 1.4.3).</summary>
    private static readonly int[] TransmitPins = [0, 12, 16, 28], ReceivePins = [1, 13, 17, 29];

    private static readonly int[] PinNumbers = [.. Enumerable.Range(0, Rp2040Peripherals.PinCount)];

    /// <summary>The bytes on their way to UART0, each with the cycle at which its frame ends.</summary>
    private readonly Queue<(long At, byte Value)> arrivals = new();

    /// <summary>The time and the chip's cycle at which the peripherals last stopped, for dating a pin's change.</summary>
    private (ulong Time, ulong Cycle) mark;

    private int receivePin = ReceivePins[0];
    private SerialPort? serial;

    // ------------------------------------------------------------------ time

    /// <summary>Counts cycles of the CPU's clock, which the peripherals have yet to be given.</summary>
    private void Pass(ulong cycles)
    {
        ulong total = cycles * PicosecondsPerSecond + cycleRemainder;
        ulong time = total / systemHz;
        cycleRemainder = total % systemHz;
        now += time;
        pending += time;
    }

    private void MarkTime() => mark = (now - pending, chip.SystemCycles);

    /// <summary>Gives the peripherals the time that has passed, up to each thing they have to do in turn, and the core their
    /// interrupts.</summary>
    private void Flush()
    {
        while (0 < pending && chip.ResetCount == resets)
        {
            uint ticks = Rp2040Internals.ReadSystemRegister(chip.Cores[0], Rp2040Peripherals.SysTickCurrent);
            chip.OutsideDeadlinePicoseconds = chip.TimePicoseconds + Math.Min(pending, Math.Max(1, untilDeadline));
            pending -= Math.Min(pending, chip.RunRound());
            MarkTime();
            ticks = ticks - Rp2040Internals.ReadSystemRegister(chip.Cores[0], Rp2040Peripherals.SysTickCurrent) & TickCounterMask;
            if (0 != ticks) core.CountSysTickReference(ticks);
            if (0 < pending) UpdateDeadline();
        }
        UpdateDeadline();
        core.SetInterruptLines(Rp2040Internals.PeripheralInterruptLines(chip)
            | (chip.Gpio.Interrupt(0) ? 1u << Rp2040.Rp2040Chip.IrqIoBank0 : 0) | (chip.Bus.Sio.Interrupt(0) ? 1u << Rp2040.Rp2040Chip.IrqSioProc0 : 0));
    }

    /// <summary>Works out how long until a peripheral next has something to do, which the clocks and its registers decide.</summary>
    private void UpdateDeadline()
    {
        const ulong BusyCycles = 16;
        systemHz = chip.Clocks.SysHz;
        if (0 == systemHz)
        {
            PendingError ??= "The CPU's clock has stopped: the program has turned off the oscillator or the PLL that clk_sys takes";
            systemHz = (ulong)FrequencyHz;
        }
        ulong cycles = chip.Peripherals.Active ? BusyCycles : LongestUnflushed;
        if (0 != ReadQuietly(Rp2040Peripherals.Pwm + 0xA0)) cycles = Math.Min(cycles, CyclesToPwmEdge(cycles));
        untilDeadline = cycles * PicosecondsPerSecond / systemHz;
        ulong? ticks = chip.Timer.TicksToNextAlarm;
        if (core.SysTickReferenceTicksToInterrupt is ulong sysTick && (ticks is not ulong alarm || alarm > sysTick)) ticks = sysTick;
        ulong referenceHz = chip.Clocks.RefHz;
        const ulong LongestTicks = 1000; // longer than LongestUnflushed at any speed the chip can run at
        if (ticks is ulong next && LongestTicks > next && 0 != referenceHz && chip.Watchdog.ReferenceCyclesToNextTick is ulong first)
        {
            ulong referenceCycles = first + (next - 1) * (chip.Watchdog.Read(0x2C) & 0x1FF);
            // How much of the current cycle of clk_ref has passed is not known, so the last one goes by in the CPU's cycles.
            untilDeadline = Math.Min(untilDeadline, 1 < referenceCycles ? (referenceCycles - 1) * PicosecondsPerSecond / referenceHz : PicosecondsPerSecond / systemHz);
        }
    }

    /// <summary>The cycles until a PWM output on a pin changes, or <paramref name="most"/> when none does by then.</summary>
    private ulong CyclesToPwmEdge(ulong most)
    {
        var gpio = chip.Gpio;
        var pwm = chip.Peripherals.Pwm;
        ulong soonest = most, at = gpio.CycleCount;
        foreach (int pin in PinNumbers)
        {
            const uint SliceSize = 0x14, PhaseCorrect = 2;
            if (PwmFunction != gpio.Function(pin)) continue;
            int slice = Pwm.SliceOf(pin), channel = pin & 1;
            uint registers = (uint)slice * SliceSize, control = pwm.Read(registers), divider = Math.Max(16, pwm.Read(registers + 4));
            if (0 == (control & 1)) continue;
            // The least and the most counts until the count passes one of the places where the output can change.
            uint count = pwm.Read(registers + 8), compare = pwm.Read(registers + 12) >> 16 * channel & 0xFFFF, top = pwm.Read(registers + 16);
            uint toWrap = count > top ? 0 : top - count, toCompare = compare > count ? compare - count : count - compare;
            uint counts = 0 != (control & PhaseCorrect) ? Math.Min(toCompare, Math.Min(toWrap, count)) : Math.Min(toWrap, compare > count ? toCompare : toWrap);
            ulong least = (ulong)(0 == counts ? 0 : counts - 1) * divider / 16, reach = least + divider / 8 + 2;
            if (soonest <= least) continue;
            bool level = pwm.Channel(slice, channel);
            bool ChangedAfter(ulong cycles)
            {
                gpio.CycleCount = at + cycles;
                bool changed = level != pwm.Channel(slice, channel);
                gpio.CycleCount = at;
                return changed;
            }
            if (ChangedAfter(reach))
            {
                ulong before = least;
                while (1 < reach - before)
                {
                    ulong middle = (before + reach) / 2;
                    if (ChangedAfter(middle)) reach = middle;
                    else before = middle;
                }
            }
            soonest = Math.Min(soonest, reach);
        }
        return Math.Max(1, soonest);
    }

    /// <summary>Passes the time of a waiting core up to the interrupt that wakes it, or some of it. False when the core is
    /// awake.</summary>
    private bool Wait()
    {
        Flush();
        ulong passed = 0;
        while (IdleChunk > passed && chip.ResetCount == resets)
        {
            ulong time = untilDeadline;
            if (NextReceiveLevel is long at && at > Cycles) time = Math.Min(time, (ulong)(at - Cycles) * PicosecondsPerCycle);
            ulong cycles = (ulong)core.SkipSleep((int)Math.Clamp(time * systemHz / PicosecondsPerSecond, 1, IdleChunk));
            if (0 == cycles) break;
            passed += cycles;
            Pass(cycles);
            Flush();
            DriveReceiveLine();
            ReceiveBytes();
        }
        return 0 < passed;
    }

    // ------------------------------------------------------------------ pins

    public double ClockHz => FrequencyHz;

    public string ClockText => "a CPU clock of 125 MHz";

    public IReadOnlyList<string> ScopePins { get; } = PinNumbers.Select(pin => $"GPIO{pin}").ToArray();

    public IReadOnlyList<string> InterruptLines { get; } = [$"GPIO{ButtonPin}"];

    /// <summary>Holds GPIO15 low, as a button to ground does, or lets it go, which leaves it to its pull.</summary>
    public void SetInterruptLine(string name, bool active)
    {
        if (InterruptLines[0] != name) return;
        Change(processor =>
        {
            processor.Flush();
            processor.chip.Gpio.Drive(ButtonPin, active ? false : null);
            processor.Flush();
        });
    }

    /// <summary>Whether the chip still does something with the CPU at rest: a PWM slice or a PIO state machine drives a pin, a byte is
    /// on its way out, or the watchdog will reset the chip.</summary>
    protected override bool PeripheralsActive
    {
        get
        {
            const uint WatchdogEnabled = 1u << 30;
            uint counting = ReadQuietly(Rp2040Peripherals.Pwm + 0xA0);
            var pio = chip.Peripherals.Pio;
            return chip.Uart[0].Shifting || 0 != (ReadQuietly(Rp2040Peripherals.Watchdog) & WatchdogEnabled) || PinNumbers.Any(pin => chip.Gpio.Function(pin) switch
            {
                PwmFunction => 0 != (counting >> Pwm.SliceOf(pin) & 1),
                FirstPioFunction => pio[0].Active,
                FirstPioFunction + 1 => pio[1].Active,
                _ => false,
            });
        }
    }

    /// <summary>Records a pin's change, which can have come during the time that the peripherals are just given.</summary>
    private void PinChanged(int pin, bool level)
    {
        ulong cycle = Math.Max(chip.Gpio.CycleCount, mark.Cycle);
        NotePin(pin, level, (long)(((UInt128)(cycle - mark.Cycle) * PicosecondsPerSecond / systemHz + mark.Time) / PicosecondsPerCycle));
    }

    // ------------------------------------------------------------------ the serial port

    public ISerialPort Serial => serial ??= new SerialPort(this);

    private void SerialByteSent(byte value)
    {
        if (TransmitPins.Any(IsUartPin)) NoteSent(value);
    }

    private bool IsUartPin(int pin) => UartFunction == chip.Gpio.Function(pin);

    protected override void DriveReceivePin(bool high)
    {
        Flush();
        chip.Gpio.Drive(receivePin, high);
        Flush();
    }

    /// <summary>Gives UART0 the bytes whose frames have ended by now, if its receiver is on.</summary>
    private void ReceiveBytes()
    {
        while (arrivals.TryPeek(out var arrival) && Cycles >= arrival.At)
        {
            arrivals.Dequeue();
            if (null != ReceiverProblem) continue;
            chip.Uart[0].Receive(arrival.Value);
            Flush();
        }
    }

    private uint UartRegister(uint offset) => ReadQuietly(Rp2040Peripherals.Uart0 + offset);

    /// <summary>UART0's settings, or null before the program has set the baud rate.</summary>
    private SerialFrame? SerialSettings
    {
        get
        {
            uint divisor = UartRegister(0x24) << 6 | UartRegister(0x28), line = UartRegister(0x2C);
            ulong peripheralHz = chip.Clocks.PeriHz;
            return 0 == divisor || 0 == peripheralHz ? null
                : new SerialFrame(divisor / 4.0 * FrequencyHz / peripheralHz, (int)(line >> 5 & 3) + 5, 0 != (line & 2), 0 == (line & 4), 0 != (line & 8) ? 2 : 1);
        }
    }

    /// <summary>Why a byte that arrives now is lost, or null.</summary>
    private string? ReceiverProblem
    {
        get
        {
            const uint Enabled = 1, ReceiverOn = 1 << 9;
            if (null == SerialSettings) return "The program has not set UART0's baud rate (UARTIBRD and UARTFBRD).";
            uint control = UartRegister(0x30);
            if ((Enabled | ReceiverOn) != (control & (Enabled | ReceiverOn))) return "The program has not turned the receiver on (UARTEN and RXE in UARTCR).";
            return ReceivePins.Any(IsUartPin) ? null : $"The program has given UART0 no receive pin: set FUNCSEL to 2 for {string.Join(", ", ReceivePins[..^1].Select(pin => $"GPIO{pin}"))}, or GPIO{ReceivePins[^1]}.";
        }
    }

    private void SendBytes(byte[] bytes)
    {
        if (SerialSettings is not { } frame) return;
        receivePin = ReceivePins.FirstOrDefault(IsUartPin, ReceivePins[0]);
        double start = SendFrames(bytes, frame);
        for (int k = 0; bytes.Length > k; ++k) arrivals.Enqueue(((long)Math.Round(start + (k + 1) * frame.Bits * frame.BitCycles), bytes[k]));
    }

    private sealed class SerialPort(ArmProcessor processor) : ISerialPort
    {
        public string Name
        {
            get
            {
                string PinOf(int[] pins) => pins.Where(processor.IsUartPin).Select(pin => $"GPIO{pin}").FirstOrDefault("no pin yet");
                return $"UART0: TX is {PinOf(TransmitPins)}, and RX is {PinOf(ReceivePins)}";
            }
        }

        public string Settings => 0 == (processor.UartRegister(0x30) & 1) ? "The program has not turned the port on (UARTEN in UARTCR)."
            : processor.SerialSettings?.Text(FrequencyHz) ?? "The program has not set the baud rate (UARTIBRD and UARTFBRD).";

        public IReadOnlyList<byte> Sent => processor.Sent;

        public string? Send(IReadOnlyList<byte> bytes)
        {
            if (null != processor.Program && !processor.HasStopped && processor.ReceiverProblem is { } problem) return problem;
            return processor.SendWhileRunning(bytes, (changed, copy) => changed.SendBytes(copy));
        }
    }
}
