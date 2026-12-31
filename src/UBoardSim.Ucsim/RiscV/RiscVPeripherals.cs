// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, the register descriptions of its chapters.

using UBoardSim.RiscV;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The ESP32-C3's I/O registers by peripheral, with ESP-IDF's names (<see cref="Esp32C3Names"/>), and the core's
/// control and status registers, whose addresses are their numbers.</summary>
internal static class RiscVPeripherals
{
    /// <summary>The pins a program can use. GPIO11 to GPIO17 belong to the flash chip.</summary>
    public static readonly int[] Pins = [.. Enumerable.Range(0, 11), 18, 19, 20, 21];

    /// <summary>The first address that is a register of a peripheral, not a CSR's number.</summary>
    public const int FirstAddress = 0x6000_0000;

    /// <summary>Registers of one header: the part of the names every one of them begins with, and what each is for.</summary>
    private sealed record Group(string Name, string Header, string Prefix, (string Register, string Meaning)[] Registers, string Note = "", int Instance = 0);

    public const string AnalogName = "A/D converter";

    /// <summary>Whether a read takes a byte or an entry from a FIFO: UART1's, the USB serial port's, and I2C's data registers.</summary>
    public static bool ReadingChanges(int address) => address is 0x6001_0000 or 0x6004_3000 or 0x6001_301C;

    private const string InterruptMeaning = "A bit for each cause";

    private static readonly (string, string)[] TimerRegisters =
    [
        ("T0CONFIG", "Control: the divider, the direction, and the alarm"), ("T0LO", "The count's lower 32 bits, as of the last T0UPDATE"),
        ("T0HI", "The count's upper 22 bits, as of the last T0UPDATE"), ("T0UPDATE", "A write copies the count to T0LO and T0HI"),
        ("T0ALARMLO", "The alarm's lower 32 bits"), ("T0ALARMHI", "The alarm's upper 22 bits"), ("T0LOADLO", "The lower 32 bits to start from"),
        ("T0LOADHI", "The upper 22 bits to start from"), ("T0LOAD", "A write starts the count from T0LOADLO and T0LOADHI"),
        ("INT_ENA_TIMERS", "Interrupts enabled"), ("INT_RAW_TIMERS", "What has happened"), ("INT_ST_TIMERS", "What has happened and is enabled"),
        ("INT_CLR_TIMERS", "A 1 written clears the cause"),
    ];

    private static readonly (string, string)[] UartRegisters =
        [
            ("FIFO", "Data: a byte written is sent, and a read takes a received byte (not shown here, for that would take it)"), ("STATUS", "How many bytes wait to be read and to be sent, and the lines"),
            ("CLKDIV", "The baud rate's divider, with a fraction in 16ths"), ("CLK_CONF", "The clock the divider divides"), ("CONF0", "The frame, and the lines inverted"),
            ("CONF1", "How full the FIFOs are when their interrupts come"), ("INT_ENA", "Interrupts enabled"), ("INT_RAW", "What has happened"),
            ("INT_ST", "What has happened and is enabled"), ("INT_CLR", "A 1 written clears the cause"),
        ];

    private static readonly Group[] Groups =
    [
        new("Pin interrupts", "soc/gpio_reg.h", "GPIO_", [.. Pins.Select(pin => ($"PIN{pin}", $"GPIO{pin}: what raises its interrupt, and open drain"))]),
        new("Pin outputs (GPIO matrix)", "soc/gpio_reg.h", "GPIO_",
            [.. Pins.Select(pin => ($"FUNC{pin}_OUT_SEL_CFG", $"GPIO{pin}: the peripheral signal it puts out (128 is GPIO_OUT)"))],
            "soc/gpio_sig_map.h has the signals' numbers."),
        new("Interrupt controller", "soc/interrupt_core0_reg.h", "INTERRUPT_CORE0_",
        [
            ("CPU_INT_ENABLE", "The CPU's interrupts 1 to 31 enabled, a bit each"), ("CPU_INT_THRESH", "The lowest priority the CPU takes"),
            ("CPU_INT_TYPE", "A bit for each interrupt: 0 while its cause lasts, 1 at its start (an edge)"),
            ("CPU_INT_CLEAR", "A 1 written, then a 0, clears an edge interrupt"), ("CPU_INT_EIP_STATUS", "The interrupts waiting"),
            .. Enumerable.Range(1, 7).Select(n => ($"CPU_INT_PRI_{n}", $"Interrupt {n}'s priority, 1 to 15; 0 is never taken")),
            ("GPIO_INTERRUPT_PRO_MAP", "The CPU interrupt for the pins"), ("TG_T0_INT_MAP", "The CPU interrupt for timer group 0"),
            ("TG1_T0_INT_MAP", "The CPU interrupt for timer group 1"), ("SYSTIMER_TARGET0_INT_MAP", "The CPU interrupt for the system timer's alarm 0"),
            ("UART_INTR_MAP", "The CPU interrupt for UART0"), ("LEDC_INT_MAP", "The CPU interrupt for the LED PWM controller"),
            ("CPU_INTR_FROM_CPU_0_MAP", "The CPU interrupt for SYSTEM_CPU_INTR_FROM_CPU_0"),
        ], "A peripheral's interrupt goes to one of the CPU's interrupts 1 to 31, by its MAP register. The CPU takes it when it is enabled, its priority reaches the threshold, and mstatus has MIE set."),
        new("Timer group 0", "soc/timer_group_reg.h", "TIMG_", TimerRegisters, "A 54-bit timer that counts the 80 MHz APB clock, divided."),
        new("Timer group 1", "soc/timer_group_reg.h", "TIMG_", TimerRegisters, "A 54-bit timer that counts the 80 MHz APB clock, divided.", 1),
        new("System timer", "soc/systimer_reg.h", "SYSTIMER_",
        [
            ("CONF", "Counters and alarms on"), ("UNIT0_OP", "A 1 in UPDATE copies counter 0 to UNIT0_VALUE"), ("UNIT0_VALUE_HI", "Counter 0's upper 20 bits"),
            ("UNIT0_VALUE_LO", "Counter 0's lower 32 bits"), ("TARGET0_HI", "Alarm 0's upper 20 bits"), ("TARGET0_LO", "Alarm 0's lower 32 bits"),
            ("TARGET0_CONF", "Alarm 0: once, or every period"), ("COMP0_LOAD", "A 1 written takes alarm 0's new settings"),
            ("INT_ENA", "Interrupts enabled"), ("INT_RAW", "What has happened"), ("INT_ST", "What has happened and is enabled"), ("INT_CLR", "A 1 written clears the cause"),
        ], "Two 52-bit counters of 16 MHz, with three alarms."),
        new("LED PWM controller (LEDC)", "soc/ledc_reg.h", "LEDC_",
        [
            ("CONF", "The clock: APB_CLK_SEL 1 is the 80 MHz APB clock"), ("LSTIMER0_CONF", "Timer 0: the divider (in 256ths) and the resolution"), ("LSTIMER0_VALUE", "Timer 0's count"),
            .. Enumerable.Range(1, 3).SelectMany(n => new[] { ($"LSTIMER{n}_CONF", $"Timer {n}: the divider (in 256ths) and the resolution"), ($"LSTIMER{n}_VALUE", $"Timer {n}'s count") }),
            .. Enumerable.Range(0, 6).SelectMany(n => new[]
            {
                ($"LSCH{n}_CONF0", $"Channel {n}: its timer and its output"), ($"LSCH{n}_HPOINT", $"Channel {n}: the count at which the pin goes high"),
                ($"LSCH{n}_DUTY", $"Channel {n}: how long the pin is high, in 16ths of a count"), ($"LSCH{n}_CONF1", $"Channel {n}: DUTY_START takes the new duty"),
            }),
        ]),
        new("Serial port (UART0)", "soc/uart_reg.h", "UART_", UartRegisters, "TXD is GPIO21, and RXD is GPIO20."),
        new("Serial port (UART1)", "soc/uart_reg.h", "UART_", UartRegisters, "Its pins are those that the GPIO matrix gives it. The Serial Port panel shows UART0 only.", 1),
        new("USB serial port", "soc/usb_serial_jtag_reg.h", "USB_SERIAL_JTAG_",
        [
            ("EP1", "Data: a byte written is sent (not shown here, for a read takes a byte)"), ("EP1_CONF", "WR_DONE sends what was written; the other bits say what waits"),
            ("INT_ENA", "Interrupts enabled"), ("INT_RAW", "What has happened"), ("INT_ST", "What has happened and is enabled"), ("INT_CLR", "A 1 written clears the cause"),
        ], "D- is GPIO18, and D+ is GPIO19. The Serial Port panel shows UART0 only."),
        new(AnalogName, "soc/apb_saradc_reg.h", "APB_SARADC_",
        [
            ("ONETIME_SAMPLE", "One conversion: the channel, the attenuation, and START"), ("1_DATA_STATUS", "ADC1's last result, in bits 11 to 0"), ("APB_ADC_CLKM_CONF", "The converter's clock"),
            ("CTRL", "Conversions one after another"), ("CTRL2", "The timer that starts them"), ("INT_ENA", "Interrupts enabled"), ("INT_RAW", "What has happened"), ("INT_ST", "What has happened and is enabled"), ("INT_CLR", "A 1 written clears the cause"),
        ], "Channel n of ADC1 is GPIOn, 0 to 4. The attenuation sets the range: 0 to about 0.75, 1.05, 1.3, or 2.5 V. ADC2, on GPIO5, is not listed."),
        new("SPI2", "soc/spi_reg.h", "SPI_",
        [
            ("CMD", "USR starts a transfer, and stays 1 until its end"), ("CTRL", "The order of the bits"), ("CLOCK", "The bit rate"), ("USER", "The parts of a transfer"), ("USER1", "The address's length"), ("USER2", "The command and its length"),
            ("MS_DLEN", "The data's length in bits, less one"), ("MISC", "The chip select pins"), ("W0", "The first four bytes to send, and those received"), ("W1", "The next four bytes"), ("DMA_INT_RAW", "What has happened"),
        ], "Its pins are those that the GPIO matrix or the IO MUX gives it. The assembler cannot work out ESP-IDF's SPI_CMD_REG(2) and the like: write DR_REG_SPI2_BASE plus the offset."),
        new("I2C", "soc/i2c_reg.h", "I2C_",
        [
            ("CTR", "Control: controller or device, and TRANS_START"), ("SR", "What the bus does, and how many bytes wait"), ("CLK_CONF", "The clock"), ("SCL_LOW_PERIOD", "How long SCL is low"), ("SCL_HIGH_PERIOD", "How long SCL is high"),
            ("FIFO_CONF", "The FIFOs"), ("DATA", "Data: a byte written goes to the FIFO (not shown here, for a read takes a byte)"), .. Enumerable.Range(0, 8).Select(n => ($"COMD{n}", $"Command {n}: start, write, read, or stop, and how many bytes")),
            ("INT_ENA", "Interrupts enabled"), ("INT_RAW", "What has happened"), ("INT_STATUS", "What has happened and is enabled"), ("INT_CLR", "A 1 written clears the cause"),
        ], "Its pins are those that the GPIO matrix gives it."),
        new("Remote control (RMT)", "soc/rmt_reg.h", "RMT_",
        [
            ("SYS_CONF", "The clock"), .. Enumerable.Range(0, 4).Select(n => ($"CH{n}CONF0", $"Channel {n}, which {(2 > n ? "sends" : "receives")}: control")), ("CH2CONF1", "Channel 2: receiver on"), ("CH3CONF1", "Channel 3: receiver on"),
            .. Enumerable.Range(0, 4).Select(n => ($"CH{n}STATUS", $"Channel {n}: where it is in its memory")), ("INT_ENA", "Interrupts enabled"), ("INT_RAW", "What has happened"), ("INT_ST", "What has happened and is enabled"), ("INT_CLR", "A 1 written clears the cause"),
        ], "Pulses from a list of lengths, as LED strips and infrared remotes use. Its pins are those that the GPIO matrix gives it."),
        new("Clocks and software interrupts", "soc/system_reg.h", "SYSTEM_",
        [
            ("SYSCLK_CONF", "The CPU's clock source: SOC_CLK_SEL 0 is the crystal, and 1 the PLL"), ("CPU_PER_CONF", "The CPU's speed from the PLL: CPUPERIOD_SEL 0 is 80 MHz, and 1 is 160 MHz"),
            ("PERIP_CLK_EN0", "Peripherals' clocks on"), ("PERIP_RST_EN0", "Peripherals held in reset"), ("CPU_INTR_FROM_CPU_0", "A 1 raises an interrupt from the program"),
        ]),
    ];

    /// <summary>What a field does, by its name after the peripheral's and the register's own parts.</summary>
    private static readonly Dictionary<string, string> FieldMeanings = new()
    {
        ["INT_ENA"] = "Bit 0 enables the pin's interrupt", ["INT_TYPE"] = "0 off, 1 rising edge, 2 falling edge, 3 any edge, 4 low, 5 high", ["PAD_DRIVER"] = "Open drain", ["WAKEUP_ENABLE"] = "The pin wakes the chip from light sleep",
        ["OUT_SEL"] = "The signal the pin puts out", ["OUT_INV_SEL"] = "Invert the signal", ["OEN_SEL"] = "1: GPIO_ENABLE turns the output on; 0: the peripheral does", ["OEN_INV_SEL"] = "Invert the output enable",
        ["T0_EN"] = "The timer counts", ["T0_INCREASE"] = "1 counts up, 0 down", ["T0_AUTORELOAD"] = "Start again from T0LOAD at the alarm", ["T0_ALARM_EN"] = "Alarm on; off again when it goes off", ["T0_USE_XTAL"] = "Count the 40 MHz crystal instead",
        ["T0_DIVCNT_RST"] = "Start the divider again", ["T0_INT"] = "Timer 0's alarm", ["WDT_INT"] = "The watchdog",
        ["TIMER_UNIT0_WORK_EN"] = "Counter 0 counts", ["TIMER_UNIT1_WORK_EN"] = "Counter 1 counts", ["TARGET0_WORK_EN"] = "Alarm 0 on", ["TARGET1_WORK_EN"] = "Alarm 1 on", ["TARGET2_WORK_EN"] = "Alarm 2 on",
        ["TIMER_UNIT0_UPDATE"] = "Copy the counter now", ["TIMER_UNIT0_VALUE_VALID"] = "The copy is ready", ["TARGET0_PERIOD_MODE"] = "1: every period", ["TARGET0_TIMER_UNIT_SEL"] = "Which counter",
        ["TIMER_COMP0_LOAD"] = "Take the new settings", ["TARGET0_INT"] = "Alarm 0", ["TARGET1_INT"] = "Alarm 1", ["TARGET2_INT"] = "Alarm 2",
        ["APB_CLK_SEL"] = "1 the APB clock, 2 the RC oscillator, 3 the crystal", ["CLK_EN"] = "Registers' clock always on", ["LSTIMER0_PAUSE"] = "Hold the count", ["LSTIMER0_RST"] = "Hold the count at 0", ["LSTIMER0_PARA_UP"] = "Take the timer's new settings",
        ["TIMER_SEL_LSCH0"] = "Which timer", ["TIMER_SEL_LSCH1"] = "Which timer", ["SIG_OUT_EN_LSCH0"] = "Output on", ["SIG_OUT_EN_LSCH1"] = "Output on", ["IDLE_LV_LSCH0"] = "The pin's level with the output off", ["IDLE_LV_LSCH1"] = "The pin's level with the output off",
        ["PARA_UP_LSCH0"] = "Take the channel's new settings", ["PARA_UP_LSCH1"] = "Take the channel's new settings", ["DUTY_START_LSCH0"] = "Take the new duty", ["DUTY_START_LSCH1"] = "Take the new duty",
        ["BIT_NUM"] = "Data bits: 3 is 8", ["STOP_BIT_NUM"] = "1 is one stop bit, 3 is two", ["PARITY"] = "0 even, 1 odd", ["PARITY_EN"] = "Parity bit", ["LOOPBACK"] = "Receive what is sent", ["RXFIFO_RST"] = "Empty the receive FIFO", ["TXFIFO_RST"] = "Empty the transmit FIFO",
        ["TXD_INV"] = "Invert TXD", ["RXD_INV"] = "Invert RXD", ["RXD"] = "The line's level", ["TXD"] = "The line's level", ["SCLK_SEL"] = "1 the APB clock, 2 the RC oscillator, 3 the crystal", ["CLKDIV_FRAG"] = "16ths",
        ["RXFIFO_FULL_INT"] = "Bytes have arrived, as many as RXFIFO_FULL_THRHD", ["TXFIFO_EMPTY_INT"] = "Fewer bytes wait to be sent than TXFIFO_EMPTY_THRHD", ["TX_DONE_INT"] = "Every byte has gone", ["RXFIFO_OVF_INT"] = "A received byte was lost",
        ["FRM_ERR_INT"] = "Frame error", ["PARITY_ERR_INT"] = "Parity error", ["RXFIFO_TOUT_INT"] = "Bytes wait, and the line has been still",
        ["SOC_CLK_SEL"] = "0 the crystal, 1 the PLL, 2 the RC oscillator", ["CPUPERIOD_SEL"] = "0 is 80 MHz, 1 is 160 MHz", ["CPU_INTR_FROM_CPU_0"] = "Raise the interrupt",
    };

    private static readonly PeripheralBit[] PadBits =
    [
        new("MCU_SEL2", 14, "What the pin is: 1 is GPIO"), new("MCU_SEL1", 13, "What the pin is: 1 is GPIO"), new("MCU_SEL0", 12, "What the pin is: 1 is GPIO"),
        new("FUN_DRV1", 11, "Drive strength: 5, 10, 20, or 40 mA"), new("FUN_DRV0", 10, "Drive strength: 5, 10, 20, or 40 mA"),
        new("FUN_IE", 9, "Input on"), new("FUN_PU", 8, "Pull-up on"), new("FUN_PD", 7, "Pull-down on"),
    ];

    private static PeripheralBit[] PinBits(string meaning) => Pins.Reverse().Select(pin => new PeripheralBit($"GPIO{pin}", pin, meaning)).ToArray();

    private static readonly Lazy<(IReadOnlyList<Peripheral> List, Dictionary<uint, string> Names)> Built = new(Build);

    public static IReadOnlyList<Peripheral> List => Built.Value.List;

    /// <summary>A register's name with _REG, as a program writes it, or null.</summary>
    public static string? NameAt(uint address) => Built.Value.Names.GetValueOrDefault(address & ~3u);

    private static (IReadOnlyList<Peripheral>, Dictionary<uint, string>) Build()
    {
        var headers = Groups.Select(group => (group.Header, group.Instance)).Append(("soc/uart_reg.h", 1)).Distinct()
            .ToDictionary(header => header, header => Esp32C3Names.Registers(header.Item1, header.Item2));
        var names = new Dictionary<uint, string>();
        foreach (var ((header, instance), registers) in headers)
        {
            bool several = header is "soc/uart_reg.h" or "soc/timer_group_reg.h";
            foreach (var register in registers)
            {
                names.TryAdd(register.Address, $"{register.Name}_REG{(several ? $"({instance})" : "")}");
            }
        }
        PeripheralRegister Pin(string name, string meaning, string bit)
        {
            var register = headers[("soc/gpio_reg.h", 0)].First(register => name == register.Name);
            return new PeripheralRegister(name, (int)register.Address, 32, meaning, PinBits(bit));
        }
        var list = new List<Peripheral>
        {
            new("Pins (GPIO)", true,
            [
                Pin("GPIO_ENABLE", "1 makes the pin an output", "1 is an output"), Pin("GPIO_OUT", "The level of each output", "The output's level"),
                Pin("GPIO_IN", "The pins' levels. Click a bit here to drive a pin from outside", "The pin's level"),
                Pin("GPIO_STATUS", "The pins whose interrupt is waiting", "1 is waiting"),
            ], "A program sets bits without changing the others through GPIO_ENABLE_W1TS_REG and GPIO_OUT_W1TS_REG, and clears them through GPIO_ENABLE_W1TC_REG, GPIO_OUT_W1TC_REG, and GPIO_STATUS_W1TC_REG. GPIO11 to GPIO17 belong to the flash chip."),
            new("Pins (IO MUX)", false, Pins.Select(pin => new PeripheralRegister($"IO_MUX_GPIO{pin}", 0x6000_9004 + 4 * pin, 32, $"GPIO{pin}: its function, pulls, and drive", PadBits)).ToArray(),
                "GPIO4 to GPIO7 start as JTAG's pins: a program that uses one sets MCU_SEL to 1. A pin that is read needs FUN_IE."),
        };
        foreach (int pin in Pins)
        {
            names[(uint)(0x6000_9004 + 4 * pin)] = $"IO_MUX_GPIO{pin}_REG";
        }
        foreach (var group in Groups)
        {
            var registers = headers[(group.Header, group.Instance)].ToDictionary(register => register.Name);
            list.Add(new Peripheral(group.Name, false, group.Registers.Select(entry => Register(group, registers[group.Prefix + entry.Register], entry.Meaning)).ToArray(), group.Note));
        }
        list.Add(new Peripheral("CPU control registers (CSRs)", false,
        [
            new("mstatus", RiscVCpu.Mstatus, 32, "Interrupts, and what they were before a trap",
                [new("MPP1", 12, "The privilege before the trap"), new("MPP0", 11, "The privilege before the trap"), new("MPIE", 7, "MIE before the trap"), new("MIE", 3, "Interrupts on")]),
            new("mtvec", RiscVCpu.Mtvec, 32, "The table of traps: exceptions jump to its start, and interrupt n to 4n bytes after it", []),
            new("mepc", RiscVCpu.Mepc, 32, "The instruction to go back to with mret", []),
            new("mcause", RiscVCpu.Mcause, 32, "Why the trap came: bit 31 for an interrupt, and its number", []),
            new("mtval", RiscVCpu.Mtval, 32, "The address or instruction that an exception is about", []),
            new("mscratch", RiscVCpu.Mscratch, 32, "For the program's use", []),
            new("mpccr", 0x7E2, 32, "The chip's cycle counter (CSR 0x7E2)", []),
        ], "csrr reads one, csrw writes it, and csrs and csrc set and clear its bits."));
        return (list, names);
    }

    private static PeripheralRegister Register(Group group, ChipRegister register, string meaning)
    {
        // A register of large fields holds a number; a small field's bits have buttons.
        var bits = register.Fields.Where(field => 4 > field.Size).SelectMany(field =>
        {
            string name = field.Name.StartsWith(group.Prefix, StringComparison.Ordinal) ? field.Name[group.Prefix.Length..] : field.Name;
            string own = register.Name[group.Prefix.Length..] + "_";
            name = name.StartsWith(own, StringComparison.Ordinal) ? name[own.Length..] : name;
            // PIN5_INT_TYPE and FUNC5_OUT_INV_SEL, without the pin.
            name = System.Text.RegularExpressions.Regex.Replace(name, @"^(PIN|FUNC)\d+_", "");
            string does = FieldMeanings.GetValueOrDefault(name) ?? FieldMeanings.GetValueOrDefault(System.Text.RegularExpressions.Regex.Replace(name, "_(RAW|ST|ENA|CLR)$", ""), "");
            return Enumerable.Range(0, field.Size).Select(k => new PeripheralBit(1 == field.Size ? name : $"{name}{k}", field.Bit + k, does));
        }).Where(bit => 32 > bit.Position).OrderByDescending(bit => bit.Position).ToArray();
        return new PeripheralRegister(register.Name, (int)register.Address, 32, meaning, bits);
    }
}
