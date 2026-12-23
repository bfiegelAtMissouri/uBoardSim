// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;
using UBoardSim.Rp2350;

namespace UBoardSim.Tests;

/// <summary>
/// The RP2040's and RP2350's PWM, ADC, SPI, I2C, DMA, PIO, and USB running pico-examples programs. Each test runs on
/// both chips, and on the RP2350 with its Arm and its RISC-V cores (UBOARDSIM_RP2350_RISCV_PROGRAMS, as
/// <see cref="Rp2350RiscVTests"/> has it), and needs the boot ROM and the programs, as <see cref="Rp2040Tests"/> and <see cref="Rp2350Tests"/> do
/// (UBOARDSIM_RP2040_ROM and UBOARDSIM_RP2040_PROGRAMS, UBOARDSIM_RP2350_ROM and UBOARDSIM_RP2350_PROGRAMS), with the
/// programs built for the pico and pico2 boards. Without them the tests are skipped. Some examples ask for jumper
/// wires between pins, which the tests make by driving one pin with the other's level.
/// </summary>
public class RpPeripheralProgramTests
{
    /// <summary>The RP2350 with a program built for its Hazard3 cores (UBOARDSIM_RP2350_RISCV_PROGRAMS).</summary>
    const string RiscV = "RP2350 RISC-V";

    /// <summary>One chip of either kind, with what the tests need of it.</summary>
    sealed class Chip
    {
        public required Func<ulong> Time;
        public required Action Round;
        public required Func<string> Console;
        public required Func<IPinBank> Pins;
        public required Action<int, bool?> Drive;
        public required Action<Action<int, bool>> Watch;
        public required Func<ulong> SystemHz;
        public required Func<ulong> Cycles;
        public required PeripheralConnections Connections;
        public readonly StringBuilder Usb = new();

        public void Run(double seconds)
        {
            ulong stop = Time() + (ulong)(seconds * 1e12);
            while (Time() < stop) Round();
        }

        /// <summary>Runs until <paramref name="text"/> appears in UART0's output (or <paramref name="usb"/>'s).</summary>
        public void RunUntil(string text, double limitSeconds, bool usb = false)
        {
            ulong stop = Time() + (ulong)(limitSeconds * 1e12);
            while (Time() < stop)
            {
                for (int i = 0; 64 > i; ++i) Round();
                if ((usb ? Usb.ToString() : Console()).Contains(text)) return;
            }
            Assert.Fail($"\"{text}\" did not appear in {limitSeconds} s; UART0: {Console()}; USB: {Usb}");
        }

        /// <summary>Wires pin <paramref name="from"/> to pin <paramref name="to"/>, as a jumper does.</summary>
        public void Jumper(params (int From, int To)[] wires)
        {
            Watch((pin, level) =>
            {
                foreach (var (from, to) in wires)
                    if (from == pin) Drive(to, level);
            });
            foreach (var (from, to) in wires) Drive(to, Pins().Level(from));
        }
    }

    static Chip Boot(string chipName, string program, Action<PeripheralConnections>? connect = null)
    {
        bool riscV = RiscV == chipName, rp2350 = riscV || "RP2350" == chipName;
        string romVariable = rp2350 ? "UBOARDSIM_RP2350_ROM" : "UBOARDSIM_RP2040_ROM";
        string programsVariable = riscV ? "UBOARDSIM_RP2350_RISCV_PROGRAMS"
            : rp2350 ? "UBOARDSIM_RP2350_PROGRAMS" : "UBOARDSIM_RP2040_PROGRAMS";
        string? rom = Environment.GetEnvironmentVariable(romVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{romVariable} does not name the boot ROM image.");
        string path = Path.Combine(Environment.GetEnvironmentVariable(programsVariable) ?? "", program + ".uf2");
        Assert.SkipUnless(File.Exists(path), $"{programsVariable} does not name a folder with {program}.uf2.");
        Chip chip;
        if (rp2350)
        {
            var c = new Rp2350Chip();
            connect?.Invoke(c.Connections);
            Assert.True(0 < c.LoadUf2(File.ReadAllBytes(path)));
            c.LoadRom(File.ReadAllBytes(rom));
            // The boot ROM's reset to the RISC-V cores rebuilds the GPIO block that the tests watch and drive.
            while (riscV && !c.IsRiscV(0)) c.RunRound();
            chip = new Chip
            {
                Time = () => c.TimePicoseconds, Round = () => c.RunRound(), Console = () => c.Console.ToString(),
                Pins = () => c.Gpio, Drive = (pin, level) => c.Gpio.Drive(pin, level), Watch = h => c.Gpio.PinChanged = h,
                SystemHz = () => c.Clocks.SystemHz, Cycles = () => c.SystemCycles, Connections = c.Connections,
            };
        }
        else
        {
            var c = new Rp2040Chip();
            connect?.Invoke(c.Connections);
            Assert.True(0 < c.LoadUf2(File.ReadAllBytes(path)));
            c.LoadRom(File.ReadAllBytes(rom));
            chip = new Chip
            {
                Time = () => c.TimePicoseconds, Round = () => c.RunRound(), Console = () => c.Console.ToString(),
                Pins = () => c.Gpio, Drive = (pin, level) => c.Gpio.Drive(pin, level), Watch = h => c.Gpio.PinChanged = h,
                SystemHz = () => c.Clocks.SysHz, Cycles = () => c.SystemCycles, Connections = c.Connections,
            };
        }
        var usb = chip.Usb;
        chip.Connections.UsbHost.SerialReceived = data => usb.Append(Encoding.UTF8.GetString(data));
        return chip;
    }

    [Theory(DisplayName = "DMA: hello_dma copies a string and dma_control_blocks feeds UART0 through a control channel")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void DmaCopies(string chipName)
    {
        var chip = Boot(chipName, "hello_dma");
        chip.RunUntil("Hello, world! (from DMA)", 0.2);
        chip = Boot(chipName, "dma_control_blocks");
        chip.RunUntil("DMA finished.", 0.5);
        Assert.Contains("Transferring one word at a time.", chip.Console());
    }

    [Theory(DisplayName = "DMA: sniff_crc's sniffer computes the CRC-32 of a buffer as the software does")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void SniffCrc(string chipName) => Boot(chipName, "sniff_crc").RunUntil("CRC32 check is good", 0.2);

    [Theory(DisplayName = "PIO: pio_addition adds numbers in a state machine, each sum correct")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void PioAddition(string chipName)
    {
        var chip = Boot(chipName, "pio_addition");
        chip.Run(0.1);
        var sums = Regex.Matches(chip.Console(), @"(\d+) \+ (\d+) = (\d+)");
        Assert.Equal(10, sums.Count);
        foreach (Match sum in sums)
            Assert.Equal(int.Parse(sum.Groups[1].Value) + int.Parse(sum.Groups[2].Value), int.Parse(sum.Groups[3].Value));
    }

    [Theory(DisplayName = "PIO and DMA: pio_spi_loopback and spi_dma pass their loopback checks")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void SpiLoopback(string chipName)
    {
        Boot(chipName, "pio_spi_loopback").RunUntil("Example PASSED", 0.3);
        Boot(chipName, "spi_dma").RunUntil("All good", 0.3);
    }

    [Theory(DisplayName = "PWM: pwm_measure_duty_cycle, with GPIO 2 wired to GPIO 5, measures each duty cycle within 0.5%")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void PwmMeasuresDutyCycle(string chipName)
    {
        var chip = Boot(chipName, "pwm_measure_duty_cycle");
        chip.Jumper((2, 5));
        chip.RunUntil("Output duty cycle = 100.0%, measured input duty cycle = ", 0.3);
        chip.Run(0.001);
        var lines = Regex.Matches(chip.Console(), @"Output duty cycle = ([\d.]+)%, measured input duty cycle = ([\d.]+)%");
        Assert.Equal(5, lines.Count);
        foreach (Match line in lines)
            Assert.InRange(double.Parse(line.Groups[2].Value), double.Parse(line.Groups[1].Value) - 0.5, double.Parse(line.Groups[1].Value) + 0.5);
    }

    [Theory(DisplayName = "ADC: hello_adc reads 1.65 V on GPIO 26 and onboard_temperature reads the chip's temperature")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void AdcReads(string chipName)
    {
        var chip = Boot(chipName, "hello_adc", c => c.AdcVoltages[0] = 1.65);
        chip.RunUntil("Raw value: 0x800, voltage: 1.65", 0.6);
        chip = Boot(chipName, "onboard_temperature", c => c.TemperatureCelsius = 40);
        chip.RunUntil(" C\r\n", 0.3);
        var reading = Regex.Match(chip.Console(), @"Onboard temperature = ([\d.]+) C");
        // The conversion's 12 bits limit the reading to about half a degree.
        Assert.InRange(double.Parse(reading.Groups[1].Value), 39.5, 40.5);
    }

    sealed class RecordingTarget(int address) : II2cTarget
    {
        public bool Start(int value, bool read) => address == value;
        public I2cReply Write(byte value) => I2cReply.Ack;

        public I2cReply Read(out byte value)
        {
            value = 0x5A;
            return I2cReply.Ack;
        }

        public void Stop()
        {
        }
    }

    [Theory(DisplayName = "I2C: i2c_bus_scan finds the targets on the bus at 0x3C and 0x76 only")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void I2cBusScan(string chipName)
    {
        var chip = Boot(chipName, "i2c_bus_scan", c =>
        {
            c.I2c[0].Targets.Add(new RecordingTarget(0x3C));
            c.I2c[0].Targets.Add(new RecordingTarget(0x76));
        });
        chip.RunUntil("Done.", 0.5);
        string text = chip.Console();
        Assert.Matches(@"30 (\.  ){12}@  (\.  ){2}\.\n", text.Replace("\r", ""));
        Assert.Matches(@"70 (\.  ){6}@  ", text.Replace("\r", ""));
        Assert.Equal(2, text.Count(c => '@' == c));
    }

    [Theory(DisplayName = "I2C: slave_mem_i2c, with I2C0 and I2C1 on one bus, writes the target's memory and reads it back")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void I2cTarget(string chipName)
    {
        var chip = Boot(chipName, "slave_mem_i2c", c => c.I2c[1] = c.I2c[0]);
        // The RISC-V toolchain's memcmp then loads words from the odd address the program compares, which a Hazard3 answers
        // with an exception, so that build ends after its first round, as it must on a board (datasheet section 3.8.4.1).
        if (RiscV == chipName) chip.RunUntil("Read  at 0x05: ', I2C slave! - 0x00'", 0.5);
        else chip.RunUntil("Read  at 0x25: ', I2C slave! - 0x20'", 2.5);
        Assert.DoesNotContain("PANIC", chip.Console());
    }

    [Theory(DisplayName = "PIO and UART: pio_uart_rx reads UART1's TX pin wired to GPIO 3, bit by bit")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void PioUartReceive(string chipName)
    {
        var chip = Boot(chipName, "pio_uart_rx");
        chip.Jumper((4, 3));
        chip.RunUntil("Hello, world from PIO! (Plus 2 UARTs and 2 cores, for complex reasons)", 0.3);
    }

    [Theory(DisplayName = "PIO: pio_uart_tx's serial output on GPIO 0 reads as 115200 baud text")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void PioUartTransmit(string chipName)
    {
        var chip = Boot(chipName, "pio_uart_tx");
        var decoder = new UartPinDecoder(115200);
        var text = new StringBuilder();
        decoder.Received = value => text.Append((char)value);
        chip.Watch((pin, level) =>
        {
            if (0 == pin) decoder.Level(level, chip.Pins().CycleCount, chip.SystemHz());
        });
        chip.Run(0.1);
        decoder.Advance(chip.Cycles(), chip.SystemHz());
        Assert.Contains("Hello, world! (from PIO!)\r\n", text.ToString());
    }

    [Theory(DisplayName = "PIO and SPI: pio_clocked_input reads SPI0's clock and data on wired pins, every byte correct")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void PioClockedInput(string chipName)
    {
        var chip = Boot(chipName, "pio_clocked_input");
        chip.Jumper((2, 5), (3, 4));
        chip.RunUntil("Done.", 0.3);
        Assert.Equal(8, Regex.Matches(chip.Console(), " OK").Count);
        Assert.DoesNotContain("FAIL", chip.Console());
    }

    [Theory(DisplayName = "PIO and PWM: pio_logic_analyser captures PWM channel A at 25% and B at 75%")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void PioLogicAnalyser(string chipName)
    {
        var chip = Boot(chipName, "pio_logic_analyser");
        chip.RunUntil("17: ", 0.2);
        chip.Run(0.01);
        string text = chip.Console().Replace("\r", "");
        string a = Regex.Match(text, @"16: ([-_]+)").Groups[1].Value, b = Regex.Match(text, @"17: ([-_]+)").Groups[1].Value;
        Assert.Equal(96, a.Length);
        Assert.InRange(a.Count(c => '-' == c) / 96.0, 0.22, 0.28);
        Assert.InRange(b.Count(c => '-' == c) / 96.0, 0.72, 0.78);
    }

    [Theory(DisplayName = "PIO: pio_differential_manchester sends and receives words over GPIO 2 wired to GPIO 3")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void PioManchester(string chipName)
    {
        var chip = Boot(chipName, "pio_differential_manchester");
        chip.Jumper((2, 3));
        chip.RunUntil("12345678", 0.3);
        Assert.Contains("0ff0a55a", chip.Console());
    }

    [Theory(DisplayName = "USB: hello_usb enumerates as a CDC serial port and prints to the computer each second")]
    [InlineData("RP2040")]
    [InlineData("RP2350")]
    [InlineData(RiscV)]
    public void UsbSerial(string chipName)
    {
        var chip = Boot(chipName, "hello_usb");
        chip.RunUntil("Hello, world!\r\nHello, world!\r\n", 2.5, usb: true);
        var host = chip.Connections.UsbHost;
        Assert.True(host.SerialOpen);
        Assert.Equal("Pico", host.Product);
        Assert.Equal("Raspberry Pi", host.Manufacturer);
        Assert.Equal(0x2E8A, host.DeviceDescriptor![8] | host.DeviceDescriptor[9] << 8);
    }
}
