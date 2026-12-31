// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, the register descriptions of its chapters.

namespace UBoardSim.Ucsim.Processors;

/// <summary>The RP2040's I/O registers by peripheral, with the pico-sdk's names (<see cref="Rp2040Names"/>), its interrupts, and the
/// bits of RESETS.</summary>
internal static class Rp2040Peripherals
{
    public const uint Sio = 0xD000_0000, IoBank0 = 0x4001_4000, PadsBank0 = 0x4001_C000, Resets = 0x4000_C000, Uart0 = 0x4003_4000, Pwm = 0x4005_0000,
        Watchdog = 0x4005_8000, SystemControl = 0xE000_0000, SystemControlLow = 0xE000_E000, SystemControlHigh = 0xE000_F000,
        UsbRam = 0x5010_0000, UsbRamSize = 0x1000;

    public const uint GpioIn = Sio + 0x04, ResetDone = Resets + 0x08;

    /// <summary>SYST_CSR, and the registers that enable and hold the 32 interrupts.</summary>
    public const uint SysTickControl = SystemControlLow + 0x10, SysTickCurrent = SystemControlLow + 0x18, SysTickReload = SystemControlLow + 0x14,
        InterruptEnable = SystemControlLow + 0x100, VectorTable = SystemControlLow + 0xD08;

    /// <summary>The bits of an address that choose how a write to a peripheral changes the register: as it is, XOR, set, or
    /// clear.</summary>
    private const uint AtomicBits = 0x3000;

    /// <summary>GPIO0 to GPIO29.</summary>
    public const int PinCount = 30;

    /// <summary>The peripherals that RESETS can hold in reset, by address, with the bit and the header's name of it.</summary>
    public static IReadOnlyDictionary<uint, (int Bit, string Name)> ResetBits { get; } = new Dictionary<uint, (int, string)>
    {
        [0x4000_0000] = (19, "SYSINFO"), [0x4000_4000] = (18, "SYSCFG"), [IoBank0] = (5, "IO_BANK0"), [0x4001_8000] = (6, "IO_QSPI"),
        [PadsBank0] = (8, "PADS_BANK0"), [0x4002_0000] = (9, "PADS_QSPI"), [0x4002_8000] = (12, "PLL_SYS"), [0x4002_C000] = (13, "PLL_USB"),
        [0x4003_0000] = (1, "BUSCTRL"), [Uart0] = (22, "UART0"), [0x4003_8000] = (23, "UART1"), [0x4003_C000] = (16, "SPI0"), [0x4004_0000] = (17, "SPI1"),
        [0x4004_4000] = (3, "I2C0"), [0x4004_8000] = (4, "I2C1"), [0x4004_C000] = (0, "ADC"), [Pwm] = (14, "PWM"), [0x4005_4000] = (21, "TIMER"),
        [0x4005_C000] = (15, "RTC"), [0x4006_C000] = (20, "TBMAN"), [0x5000_0000] = (2, "DMA"), [UsbRam] = (24, "USBCTRL"), [0x5011_0000] = (24, "USBCTRL"),
        [0x5020_0000] = (10, "PIO0"), [0x5030_0000] = (11, "PIO1"),
    };

    private static readonly string[] InterruptNames =
    [
        "TIMER_IRQ_0", "TIMER_IRQ_1", "TIMER_IRQ_2", "TIMER_IRQ_3", "PWM_IRQ_WRAP", "USBCTRL_IRQ", "XIP_IRQ", "PIO0_IRQ_0", "PIO0_IRQ_1", "PIO1_IRQ_0",
        "PIO1_IRQ_1", "DMA_IRQ_0", "DMA_IRQ_1", "IO_IRQ_BANK0", "IO_IRQ_QSPI", "SIO_IRQ_PROC0", "SIO_IRQ_PROC1", "CLOCKS_IRQ", "SPI0_IRQ", "SPI1_IRQ",
        "UART0_IRQ", "UART1_IRQ", "ADC_IRQ_FIFO", "I2C0_IRQ", "I2C1_IRQ", "RTC_IRQ",
    ];

    /// <summary>An exception's name by its number, such as "SysTick" or "Interrupt 13 (IO_IRQ_BANK0)".</summary>
    public static string ExceptionName(int number) => number switch
    {
        2 => "NMI",
        3 => "HardFault",
        11 => "SVCall",
        14 => "PendSV",
        15 => "SysTick's interrupt",
        _ => $"Interrupt {number - 16}{(InterruptNames.Length > number - 16 ? $" ({InterruptNames[number - 16]})" : "")}",
    };

    public static bool IsRegister(uint address) =>
        (0x4000_0000 <= address && 0x4007_0000 > address) || (0x5000_0000 <= address && 0x5040_0000 > address && UsbRamSize <= address - UsbRam)
        || (Sio <= address && Sio + 0x1000 > address) || (SystemControlLow <= address && SystemControlHigh > address)
        || (0x1400_0000 <= address && 0x1400_1000 > address) || (0x1800_0000 <= address && 0x1800_1000 > address);

    /// <summary>Whether a register's address chooses a write's effect by <see cref="AtomicBits"/>.</summary>
    private static bool HasAtomicAccess(uint address) => 0x4000_0000 <= address && 0x5040_0000 > address;

    /// <summary>Whether a register takes a byte or a halfword: a data register, whose upper bits hold nothing to lose.</summary>
    public static bool TakesPart(uint address) => (address & ~AtomicBits & ~3u) is Uart0 or 0x4003_8000 or 0x4003_C008 or 0x4004_0008 or 0x4004_4010 or 0x4004_8010
        || (0x5020_0000 <= address && 0x5040_0000 > address && 0x10 <= (address & 0xFFF) && 0x30 > (address & 0xFFF));

    /// <summary>Whether reading a register changes something in the chip, so that only the program reads it.</summary>
    public static bool ReadingChanges(uint address)
    {
        uint offset = address & 0xFFC;
        return (address & ~0xFFFu) switch
        {
            Sio => 0x58 == offset || 0x70 == offset || (0x90 <= offset && 0xA0 > offset) || (0xD0 <= offset && 0xE0 > offset) || 0x100 <= offset, // the FIFO, the divider, the interpolators' POPs, and the spinlocks
            Uart0 or 0x4003_8000 => 0 == offset,
            0x4003_C000 or 0x4004_0000 => 8 == offset,
            0x4004_4000 or 0x4004_8000 => 0x10 == offset || (0x40 <= offset && 0x6C > offset),
            0x4004_C000 => 0x0C == offset, // the ADC's FIFO
            0x4005_4000 => 0x0C == offset, // TIMELR, which holds TIMEHR
            0x5020_0000 or 0x5030_0000 => 0x20 <= offset && 0x30 > offset,
            0x1800_0000 => 0x60 <= offset && 0xF0 > offset,
            _ => false,
        };
    }

    /// <summary>What a field does, by its name.</summary>
    private static readonly Dictionary<string, string> FieldMeanings = new()
    {
        ["IRQOVER"] = "The pin's interrupt: 0 as it is, 1 inverted, 2 low, 3 high", ["INOVER"] = "The input: 0 as it is, 1 inverted, 2 low, 3 high",
        ["OEOVER"] = "The output enable: 0 the function's, 1 inverted, 2 off, 3 on", ["OUTOVER"] = "The output: 0 the function's, 1 inverted, 2 low, 3 high",
        ["OD"] = "Output off, whatever the function does", ["IE"] = "Input on", ["DRIVE"] = "Drive strength: 2, 4, 8, or 12 mA", ["PUE"] = "Pull-up on", ["PDE"] = "Pull-down on",
        ["SCHMITT"] = "Schmitt trigger on", ["SLEWFAST"] = "Fast edges",
        ["LEVEL_LOW"] = "The pin is low", ["LEVEL_HIGH"] = "The pin is high", ["EDGE_LOW"] = "The pin went from high to low", ["EDGE_HIGH"] = "The pin went from low to high",
        ["PH_ADVANCE"] = "A 1 written moves the count on by 1", ["PH_RETARD"] = "A 1 written holds the count back by 1", ["DIVMODE"] = "What counts: 0 the clock, 1 the clock while B is high, 2 B's rising edges, 3 its falling edges",
        ["B_INV"] = "Invert B", ["A_INV"] = "Invert A", ["PH_CORRECT"] = "Count up and then down", ["EN"] = "On",
        ["WLEN"] = "Data bits: 3 is 8", ["FEN"] = "FIFOs on", ["STP2"] = "Two stop bits", ["EPS"] = "Even parity", ["PEN"] = "Parity bit", ["BRK"] = "Hold TX low", ["SPS"] = "The parity bit is always the same",
        ["RXE"] = "Receiver on", ["TXE"] = "Transmitter on", ["LBE"] = "Receive what is sent", ["UARTEN"] = "UART on", ["CTSEN"] = "Send only while CTS is low", ["RTSEN"] = "RTS says whether there is room",
        ["TXFE"] = "Nothing waits to be sent", ["RXFF"] = "The receive FIFO is full", ["TXFF"] = "The transmit FIFO is full", ["RXFE"] = "No byte has arrived", ["BUSY"] = "A byte is on its way out",
        ["COUNTFLAG"] = "The count has reached 0 since the last read", ["CLKSOURCE"] = "1 counts the CPU's clock, 0 the watchdog's tick of 1 MHz", ["TICKINT"] = "Interrupt at 0", ["ENABLE"] = "The counter counts",
        ["TRIGGER"] = "A 1 written resets the chip", ["PAUSE_DBG1"] = "Stop while a debugger halts core 1", ["PAUSE_DBG0"] = "Stop while a debugger halts core 0", ["PAUSE_JTAG"] = "Stop while JTAG uses the bus",
        ["START_ONCE"] = "Convert once", ["START_MANY"] = "Convert again and again", ["READY"] = "The conversion is done", ["ERR"] = "The conversion failed", ["TS_EN"] = "Temperature sensor on",
        ["RXIM"] = "Bytes have arrived", ["TXIM"] = "There is room for bytes to send", ["RTIM"] = "Bytes wait, and the line has been still",
        ["RXMIS"] = "Bytes have arrived", ["TXMIS"] = "There is room for bytes to send", ["RTMIS"] = "Bytes wait, and the line has been still",
    };

    public const string AnalogName = "Analog input (ADC)";

    /// <summary>Registers of one header: the part of the names every one of them begins with, and what each is for.</summary>
    private sealed record Group(string Name, string Header, uint Address, string Prefix, (string Register, string Meaning)[] Registers, string Note = "");

    private static readonly (string Register, string Meaning)[] UartRegisters =
        [
            ("UARTDR", "Data: a byte written is sent, and a read takes a received byte (not shown here, for that would take it)"), ("UARTFR", "Flags: what waits"),
            ("UARTIBRD", "The baud rate's divider: clk_peri / (16 × baud), the whole part"), ("UARTFBRD", "Its fraction, in 64ths"), ("UARTLCR_H", "The frame, and the FIFOs. A write takes the new divider"),
            ("UARTCR", "Control"), ("UARTIFLS", "How full the FIFOs are when their interrupts come"), ("UARTIMSC", "Interrupts enabled"), ("UARTRIS", "What has happened"), ("UARTMIS", "What has happened and is enabled"), ("UARTICR", "A 1 written clears the cause"),
        ];

    private static readonly (string Register, string Meaning)[] SpiRegisters =
        [
            ("SSPCR0", "The frame, and the bit rate's second divider"), ("SSPCR1", "SPI on, and controller or device"), ("SSPDR", "Data: a write sends, and a read takes what has arrived (not shown here, for that would take it)"),
            ("SSPSR", "Flags: what waits"), ("SSPCPSR", "The bit rate's first divider, an even number"), ("SSPIMSC", "Interrupts enabled"), ("SSPRIS", "What has happened"), ("SSPMIS", "What has happened and is enabled"), ("SSPICR", "A 1 written clears the cause"),
        ];

    private static readonly (string Register, string Meaning)[] I2cRegisters =
        [
            ("IC_CON", "Control: controller or device, and the speed"), ("IC_TAR", "The address of the device to talk to"), ("IC_SAR", "The chip's own address as a device"),
            ("IC_DATA_CMD", "Data and commands: a write sends a byte or asks for one (not shown here, for a read takes a byte)"), ("IC_FS_SCL_HCNT", "How long SCL is high, in clocks"), ("IC_FS_SCL_LCNT", "How long SCL is low, in clocks"),
            ("IC_ENABLE", "I2C on"), ("IC_STATUS", "What waits, and whether the bus is in use"), ("IC_INTR_MASK", "Interrupts enabled"), ("IC_RAW_INTR_STAT", "What has happened"), ("IC_INTR_STAT", "What has happened and is enabled"),
            ("IC_TXFLR", "Bytes and commands that wait to go"), ("IC_RXFLR", "Bytes that have arrived"), ("IC_TX_ABRT_SOURCE", "Why a transfer was given up"),
        ];

    private static readonly (string Register, string Meaning)[] PioRegisters =
        [
            ("CTRL", "The state machines that run, a bit each"), ("FSTAT", "FIFOs full and empty"), ("FDEBUG", "FIFOs that overflowed, ran dry, or stalled. A 1 written clears a bit"), ("FLEVEL", "How many words each FIFO holds"), ("IRQ", "The PIO's own flags"),
            .. Enumerable.Range(0, 4).SelectMany(n => new[]
            {
                ($"SM{n}_CLKDIV", $"State machine {n}: the clock's divider"), ($"SM{n}_EXECCTRL", $"State machine {n}: the wrap, side-set, and JMP's pin"), ($"SM{n}_SHIFTCTRL", $"State machine {n}: the shift registers"),
                ($"SM{n}_ADDR", $"State machine {n}: the address of its instruction"), ($"SM{n}_INSTR", $"State machine {n}: its instruction. A write runs one at once"), ($"SM{n}_PINCTRL", $"State machine {n}: its pins"),
            }),
            ("INTR", "What can raise an interrupt"), ("IRQ0_INTE", "What raises the PIO's first interrupt"), ("IRQ0_INTS", "Interrupts raised"),
        ];

    private static readonly Group[] Groups =
    [
        new("Pin functions (IO_BANK0)", "io_bank0", IoBank0, "IO_BANK0_", [.. Pins.Select(pin => ($"GPIO{pin}_CTRL", $"GPIO{pin}: FUNCSEL is what the pin is"))],
            "FUNCSEL 1 is SPI, 2 UART, 3 I2C, 4 PWM, 5 SIO, 6 PIO0, and 7 PIO1. It is 31, nothing, until the program sets it."),
        new("Pin interrupts (IO_BANK0)", "io_bank0", IoBank0, "IO_BANK0_",
        [
            .. Enumerable.Range(0, 4).Select(n => ($"PROC0_INTE{n}", $"The interrupts of GPIO{8 * n} to GPIO{Math.Min(8 * n + 7, PinCount - 1)} enabled for core 0")),
            .. Enumerable.Range(0, 4).Select(n => ($"INTR{n}", $"GPIO{8 * n} to GPIO{Math.Min(8 * n + 7, PinCount - 1)}: what has happened. A 1 written clears an edge")),
        ], "All the pins share interrupt 13 (IO_IRQ_BANK0)."),
        new("Pads (PADS_BANK0)", "pads_bank0", PadsBank0, "PADS_BANK0_", [.. Pins.Select(pin => ($"GPIO{pin}", $"GPIO{pin}: its pulls, input, and drive"))],
            "A pin starts with its input and its pull-down on; the pico-sdk turns GPIO26 to GPIO29's inputs off, for the ADC."),
        new("Resets", "resets", Resets, "RESETS_", [("RESET", "1 holds the peripheral in reset"), ("RESET_DONE", "1 when the peripheral is out of reset")],
            "The pico-sdk's start-up code releases every peripheral before main. A program without it clears a peripheral's bit in RESETS_RESET, and waits for its bit in RESETS_RESET_DONE."),
        new("Timer", "timer", 0x4005_4000, "TIMER_",
        [
            ("TIMERAWH", "The time's upper 32 bits"), ("TIMERAWL", "The time's lower 32 bits, in microseconds"),
            .. Enumerable.Range(0, 4).Select(n => ($"ALARM{n}", $"A write turns alarm {n} on, for this time (the lower 32 bits)")),
            ("ARMED", "The alarms that are on. A 1 written turns one off"), ("INTR", "The alarms that have gone off. A 1 written clears one"),
            ("INTE", "Interrupts enabled"), ("INTF", "A 1 raises an interrupt from the program"), ("INTS", "Interrupts raised"),
        ], "A 64-bit counter of microseconds, with four alarms: interrupts 0 to 3."),
        new("PWM", "pwm", Pwm, "PWM_",
        [
            .. Enumerable.Range(0, 8).SelectMany(n => new[]
            {
                ($"CH{n}_CSR", $"Slice {n} (GPIO{2 * n}, GPIO{2 * n + 1}{(PinCount > 2 * n + 16 ? $", GPIO{2 * n + 16}, GPIO{2 * n + 17}" : "")}): control"), ($"CH{n}_DIV", $"Slice {n}: the clock's divider, in 16ths"),
                ($"CH{n}_CTR", $"Slice {n}: the count"), ($"CH{n}_CC", $"Slice {n}: how many counts A (lower half) and B (upper half) are high"), ($"CH{n}_TOP", $"Slice {n}: the last count of a period"),
            }),
            ("EN", "The slices that count"), ("INTR", "The slices that have wrapped. A 1 written clears one"), ("INTE", "Interrupts enabled"), ("INTS", "Interrupts raised"),
        ], "Eight slices, each with a counter and two outputs: A drives the even pin, and B the odd one. Interrupt 4 comes at a slice's wrap."),
        new("Serial port (UART0)", "uart", Uart0, "UART_",
        UartRegisters, "TX can be GPIO0, GPIO12, GPIO16, or GPIO28, and RX GPIO1, GPIO13, GPIO17, or GPIO29, with FUNCSEL 2."),
        new("Serial port (UART1)", "uart", 0x4003_8000, "UART_", UartRegisters, "TX can be GPIO4, GPIO8, GPIO20, or GPIO24, and RX GPIO5, GPIO9, GPIO21, or GPIO25, with FUNCSEL 2. The Serial Port panel shows UART0 only."),
        new("SPI0", "spi", 0x4003_C000, "SPI_", SpiRegisters, "RX can be GPIO0, 4, 16, or 20, CSn GPIO1, 5, 17, or 21, SCK GPIO2, 6, 18, or 22, and TX GPIO3, 7, 19, or 23, with FUNCSEL 1."),
        new("SPI1", "spi", 0x4004_0000, "SPI_", SpiRegisters, "RX can be GPIO8, 12, 24, or 28, CSn GPIO9, 13, 25, or 29, SCK GPIO10, 14, or 26, and TX GPIO11, 15, or 27, with FUNCSEL 1."),
        new("I2C0", "i2c", 0x4004_4000, "I2C_", I2cRegisters, "SDA can be GPIO0 and every fourth pin after it, and SCL the pin after SDA, with FUNCSEL 3 and the pull-ups on."),
        new("I2C1", "i2c", 0x4004_8000, "I2C_", I2cRegisters, "SDA can be GPIO2 and every fourth pin after it, and SCL the pin after SDA, with FUNCSEL 3 and the pull-ups on."),
        new("DMA", "dma", 0x5000_0000, "DMA_",
        [
            .. Enumerable.Range(0, 4).SelectMany(n => new[]
            {
                ($"CH{n}_READ_ADDR", $"Channel {n}: the address it reads next"), ($"CH{n}_WRITE_ADDR", $"Channel {n}: the address it writes next"),
                ($"CH{n}_TRANS_COUNT", $"Channel {n}: the transfers left"), ($"CH{n}_CTRL_TRIG", $"Channel {n}: control. A write starts it"),
            }),
            ("INTR", "The channels that have finished. A 1 written clears one"), ("INTE0", "The channels that raise interrupt 11"), ("INTS0", "Interrupts raised"), ("MULTI_CHAN_TRIGGER", "A 1 written starts a channel"),
        ], "Twelve channels copy memory and registers without the CPU; the first four show here."),
        new("PIO0", "pio", 0x5020_0000, "PIO_", PioRegisters, "Four state machines share 32 instructions. A pin is PIO0's when its FUNCSEL is 6."),
        new("PIO1", "pio", 0x5030_0000, "PIO_", PioRegisters, "Four state machines share 32 instructions. A pin is PIO1's when its FUNCSEL is 7."),
        new("Clocks", "clocks", 0x4000_8000, "CLOCKS_",
        [
            ("CLK_REF_CTRL", "The reference clock's source"), ("CLK_REF_DIV", "Its divider"), ("CLK_SYS_CTRL", "The CPU's clock: its source"), ("CLK_SYS_DIV", "Its divider, in 256ths"), ("CLK_PERI_CTRL", "The clock of UART and SPI"),
        ]),
        new("SysTick", "m0plus", SystemControl, "M0PLUS_", [("SYST_CSR", "Control"), ("SYST_RVR", "The value it starts from, one less than the period"), ("SYST_CVR", "The count, down to 0. A write clears it")],
            "The core's own timer, which runs isr_systick."),
        new("Interrupt controller (NVIC)", "m0plus", SystemControl, "M0PLUS_",
        [
            ("NVIC_ISER", "The interrupts enabled. A 1 written enables one"), ("NVIC_ICER", "A 1 written disables an interrupt"), ("NVIC_ISPR", "The interrupts waiting. A 1 written makes one wait"),
            ("NVIC_ICPR", "A 1 written clears a waiting interrupt"), .. Enumerable.Range(0, 8).Select(n => ($"NVIC_IPR{n}", $"The priorities of interrupts {4 * n} to {4 * n + 3}, 0 (first) to 3 (last)")),
            ("ICSR", "The exception that runs, and those that wait"), ("VTOR", "The address of the vector table"), ("SHPR3", "The priorities of PendSV and SysTick"),
        ], "Interrupt n runs isr_irqn. 0 to 3 are the timer's alarms, 4 PWM, 13 the pins, 20 UART0, and 22 the ADC."),
        new(AnalogName, "adc", 0x4004_C000, "ADC_", [("CS", "Control: AINSEL is the input, 0 to 3 for GPIO26 to GPIO29, and 4 for the temperature sensor"), ("RESULT", "The last conversion, 0 to 4095"), ("FCS", "The FIFO of results"), ("DIV", "The time between conversions, in 48 MHz clocks (256ths)"), ("INTE", "The FIFO's interrupt enabled"), ("INTS", "Interrupt raised")]),
        new("Watchdog", "watchdog", Watchdog, "WATCHDOG_", [("CTRL", "Control, and the time left"), ("LOAD", "A write gives the time until the reset, in half microseconds"), ("REASON", "Why the chip last started: 1 the time ran out, 2 TRIGGER"), ("TICK", "The timer's and SysTick's tick: 12 cycles of the 12 MHz crystal")]),
    ];

    private static IEnumerable<int> Pins => Enumerable.Range(0, PinCount);

    private static readonly Lazy<(IReadOnlyList<Peripheral> List, Dictionary<uint, string> Names)> Built = new(Build);

    public static IReadOnlyList<Peripheral> List => Built.Value.List;

    /// <summary>The name of the register at an address, with what a write there does to it, or null.</summary>
    public static string? NameAt(uint address)
    {
        uint effect = HasAtomicAccess(address) ? address & AtomicBits : 0;
        return Built.Value.Names.GetValueOrDefault(address - effect & ~3u) is not { } name ? null
            : name + effect switch { 0 => "", 0x1000 => ", XOR", 0x2000 => ", set", _ => ", clear" };
    }

    private static (IReadOnlyList<Peripheral>, Dictionary<uint, string>) Build()
    {
        (string Header, uint Address)[] files =
        [
            ("sio", Sio), .. Groups.Select(group => (group.Header, group.Address)), ("uart", 0x4003_8000), ("clocks", 0x4000_8000), ("spi", 0x4003_C000), ("spi", 0x4004_0000),
            ("i2c", 0x4004_4000), ("i2c", 0x4004_8000), ("rtc", 0x4005_C000), ("dma", 0x5000_0000), ("pio", 0x5020_0000), ("pio", 0x5030_0000),
            ("pll", 0x4002_8000), ("pll", 0x4002_C000), ("xosc", 0x4002_4000), ("rosc", 0x4006_0000), ("syscfg", 0x4000_4000), ("sysinfo", 0x4000_0000), ("psm", 0x4001_0000),
        ];
        var headers = files.Distinct().ToDictionary(file => file, file => Rp2040Names.Registers($"hardware/regs/{file.Header}.h", file.Address));
        var names = new Dictionary<uint, string>();
        foreach (var register in headers.Values.SelectMany(registers => registers))
        {
            names.TryAdd(register.Address, register.Name);
        }
        PeripheralRegister Pin(string name, string meaning, string bit)
        {
            var register = headers[("sio", Sio)].First(register => name == register.Name);
            return new PeripheralRegister(name, (int)register.Address, 32, meaning, [.. Pins.Reverse().Select(pin => new PeripheralBit($"GPIO{pin}", pin, bit))]);
        }
        var list = new List<Peripheral>
        {
            new("Pins (SIO)", true,
            [
                Pin("SIO_GPIO_OE", "1 makes the pin an output", "1 is an output"), Pin("SIO_GPIO_OUT", "The level of each output", "The output's level"),
                Pin("SIO_GPIO_IN", "The pins' levels. Click a bit here to drive a pin from outside", "The pin's level"),
            ], "A program sets, clears, and inverts bits without changing the others through the registers that end in _SET, _CLR, and _XOR. A pin is SIO's when its FUNCSEL is 5."),
        };
        foreach (var group in Groups)
        {
            var registers = headers[(group.Header, group.Address)].ToDictionary(register => register.Name);
            list.Add(new Peripheral(group.Name, false, group.Registers.Select(entry => Register(registers[group.Prefix + entry.Register], entry.Meaning)).ToArray(), group.Note));
        }
        return (list, names);
    }

    private static PeripheralRegister Register(ChipRegister register, string meaning)
    {
        // A register of large fields holds a number; a small field's bits have buttons.
        var bits = register.Fields.Where(field => 6 > field.Size).SelectMany(field =>
        {
            // GPIO5_EDGE_LOW, without the pin.
            string kind = System.Text.RegularExpressions.Regex.Replace(field.Name, @"^GPIO\d+_", "");
            string does = "FUNCSEL" == field.Name ? "What the pin is" : FieldMeanings.GetValueOrDefault(kind, "");
            return Enumerable.Range(0, field.Size).Select(k => new PeripheralBit(1 == field.Size ? field.Name : $"{field.Name}{k}", field.Bit + k, does));
        }).OrderByDescending(bit => bit.Position).ToArray();
        return new PeripheralRegister(register.Name, (int)register.Address, 32, meaning, bits);
    }
}
