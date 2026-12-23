// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Mc68hc11;
using UBoardSim.Ucsim.Checking;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>The RP2040's serial port in uCSim, and its pins over time for the Pin Scope.</summary>
public class UcsimArmPinsTests
{
    private const string Headers = """
        #include "hardware/regs/addressmap.h"
        #include "hardware/regs/intctrl.h"
        #include "hardware/regs/io_bank0.h"
        #include "hardware/regs/m0plus.h"
        #include "hardware/regs/pads_bank0.h"
        #include "hardware/regs/pwm.h"
        #include "hardware/regs/sio.h"
        #include "hardware/regs/uart.h"
                .syntax unified
                .text
                .global main
                .thumb_func

        """;

    /// <summary>Sets up UART0 on GPIO0 and GPIO1, sends "Hi", then returns each byte it receives plus 1, at 115,200 baud.</summary>
    private const string Echo = Headers + """
        main:   ldr  r4, =IO_BANK0_BASE
                movs r1, #2             @ function 2: UART0
                str  r1, [r4, #IO_BANK0_GPIO0_CTRL_OFFSET]
                str  r1, [r4, #IO_BANK0_GPIO1_CTRL_OFFSET]
                ldr  r4, =UART0_BASE
                movs r1, #67            @ 125 MHz / (16 * 115,200) = 67 and 52/64
                str  r1, [r4, #UART_UARTIBRD_OFFSET]
                movs r1, #52
                str  r1, [r4, #UART_UARTFBRD_OFFSET]
                movs r1, #0x70          @ 8 bits, FIFOs on
                str  r1, [r4, #UART_UARTLCR_H_OFFSET]
                ldr  r1, =0x301         @ on: the port, its transmitter, and its receiver
                str  r1, [r4, #UART_UARTCR_OFFSET]
                movs r0, #'H'
                str  r0, [r4]
                movs r0, #'i'
                str  r0, [r4]
        loop:   ldr  r1, [r4, #UART_UARTFR_OFFSET]
                movs r2, #UART_UARTFR_RXFE_BITS
                tst  r1, r2
                bne  loop
                ldr  r0, [r4]
                adds r0, #1
                str  r0, [r4]
                b    loop
        """;

    /// <summary>A quarter-duty wave on GPIO15 of 125 MHz / 10 / 1000, from slice 7's B.</summary>
    private const string Pwm = Headers + """
        main:   ldr  r0, =IO_BANK0_BASE + IO_BANK0_GPIO15_CTRL_OFFSET
                movs r1, #4             @ function 4: PWM
                str  r1, [r0]
                ldr  r0, =PWM_BASE + PWM_CH7_CSR_OFFSET
                movs r1, #10 << 4
                str  r1, [r0, #PWM_CH0_DIV_OFFSET]
                ldr  r1, =999
                str  r1, [r0, #PWM_CH0_TOP_OFFSET]
                ldr  r1, =250 << 16
                str  r1, [r0, #PWM_CH0_CC_OFFSET]
                movs r1, #1
                str  r1, [r0]
                bx   lr
        """;

    private static IProcessor Loaded(string source)
    {
        var processor = ProcessorCatalog.Create("cortex-m0plus")!;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        processor.Load(program);
        return processor;
    }

    private static string Sent(IProcessor processor) => Encoding.ASCII.GetString(processor.Serial!.Sent.ToArray());

    private static int Pin(IProcessor processor, string name) => processor.ScopePins.ToList().IndexOf(name);

    private static long Register(IProcessor processor, string name) =>
        processor.ReadRegister(processor.Registers.ToList().FindIndex(register => name == register.Name));

    [Fact(DisplayName = "uCSim RP2040: the serial port shows its pins and settings and what the program sends, and what is typed arrives on GPIO1")]
    public void SerialPort()
    {
        var processor = Loaded(Echo);
        var serial = processor.Serial!;
        Assert.Equal("UART0: TX is no pin yet, and RX is no pin yet", serial.Name);
        Assert.Equal("The program has not turned the port on (UARTEN in UARTCR).", serial.Settings);
        Assert.Equal("The program has not set UART0's baud rate (UARTIBRD and UARTFBRD).", serial.Send("x"u8.ToArray()));
        Assert.Equal(RunOutcome.Running, processor.Run(15_000));
        Assert.Equal("UART0: TX is GPIO0, and RX is GPIO1", serial.Name);
        Assert.Matches("^115,[12]\\d\\d baud, 8N1$", serial.Settings);
        Assert.Equal("Hi", Sent(processor));
        Assert.Null(serial.Send("ABC"u8.ToArray()));
        Assert.Null(serial.Send("xyz"u8.ToArray()));
        Assert.Equal(RunOutcome.Running, processor.Run(60_000));
        Assert.Equal("HiBCDyz{", Sent(processor));
    }

    [Theory(DisplayName = "uCSim RP2040: what is typed is refused with the reason while the program has no receiver")]
    [InlineData("ldr  r1, =0x301 ", "ldr  r1, =0x101 ", "The program has not turned the receiver on")]
    [InlineData("IO_BANK0_GPIO1_CTRL_OFFSET", "IO_BANK0_GPIO2_CTRL_OFFSET", "The program has given UART0 no receive pin: set FUNCSEL to 2 for GPIO1, GPIO13, GPIO17, or GPIO29.")]
    public void NoReceiver(string correct, string wrong, string message)
    {
        var processor = Loaded(Echo.Replace(correct, wrong));
        processor.Run(15_000);
        Assert.StartsWith(message, processor.Serial!.Send("x"u8.ToArray()));
    }

    [Fact(DisplayName = "uCSim RP2040: the serial frames show on GPIO0 and GPIO1 in the Pin Scope with bits of 1085 cycles")]
    public void Frames()
    {
        const double Bit = 125e6 / 115_200;
        var processor = Loaded(Echo);
        processor.Run(15_000);
        processor.Serial!.Send("U"u8.ToArray()); // alternating bits
        long from = processor.Cycles;
        processor.Run(15_000);
        var received = processor.PinEdges(Pin(processor, "GPIO1"), from).Where(edge => edge.Cycle > from).ToArray();
        // From rest, the start bit, eight alternating bits, and the stop bit.
        Assert.Equal(10, received.Length);
        Assert.All(received.Zip(received.Skip(1)), pair => Assert.InRange(pair.Second.Cycle - pair.First.Cycle, Bit - 20, Bit + 20));
        var transmitted = processor.PinEdges(Pin(processor, "GPIO0"), 0).Where(edge => 0 < edge.Cycle && from > edge.Cycle).SkipWhile(edge => edge.Level).ToArray();
        Assert.True(4 < transmitted.Length);
        Assert.All(transmitted.Select(edge => (edge.Cycle - transmitted[0].Cycle) / Bit), bits => Assert.InRange(bits - Math.Round(bits), -0.03, 0.03));
    }

    [Fact(DisplayName = "uCSim RP2040: stepping back takes back what was sent and received, and the pins' changes")]
    public void StepsBack()
    {
        var processor = Loaded(Echo);
        processor.Run(15_000);
        processor.Serial!.Send("A"u8.ToArray());
        while ("HiB" != Sent(processor)) Assert.Equal(RunOutcome.Running, processor.Step());
        int pin = Pin(processor, "GPIO1");
        var edges = processor.PinEdges(pin, 0).ToArray();
        Assert.True(processor.StepBack());
        Assert.Equal("Hi", Sent(processor));
        processor.Step();
        Assert.Equal("HiB", Sent(processor));
        Assert.Equal(edges, processor.PinEdges(pin, 0));
    }

    [Theory(DisplayName = "uCSim RP2040: PWM's wave goes on after main returns, measured to the cycle by the Pin Scope, while the checker ends there")]
    [InlineData("movs r1, #1\n", 10_000, 2500)]
    [InlineData("movs r1, #3\n", 20_000, 5000)] // phase-correct: up and down
    [InlineData("movs r1, #9\n", 10_000, 7500)] // B inverted
    public void PwmRunsOn(string control, int period, int high)
    {
        string source = Pwm.Replace("movs r1, #1\n", control);
        var processor = Loaded(source);
        while (100_000 > processor.Cycles) Assert.Equal(RunOutcome.Running, processor.Run(1000));
        var measured = PinScope.Measure(processor.PinEdges(Pin(processor, "GPIO15"), processor.Cycles - 1000), processor.ClockHz);
        Assert.NotNull(measured);
        Assert.InRange(measured.PeriodCycles, period - 1, period + 1);
        Assert.InRange(measured.HighCycles, high - 1, high + 1);

        var spec = ExerciseSpec.LoadFile("""
            { "id": "pwm", "processor": "cortex-m0plus", "outputs": [ { "label": "@r2" } ], "cases": [ { "name": "pwm", "expect": { "@r2": "0" } } ] }
            """).Find(null);
        var report = new ExerciseChecker(spec).Check(source, "pwm.S");
        Assert.True(report.Cases.Single().Passed, report.Cases.Single().Detail);
    }

    [Fact(DisplayName = "uCSim RP2040: a loop that toggles GPIO15 through SIO makes a wave of the loop's own cycles")]
    public void Toggles()
    {
        var processor = Loaded(Headers + """
            main:   ldr  r0, =IO_BANK0_BASE + IO_BANK0_GPIO15_CTRL_OFFSET
                    movs r1, #5
                    str  r1, [r0]
                    ldr  r0, =SIO_BASE
                    ldr  r1, =1 << 15
                    str  r1, [r0, #SIO_GPIO_OE_SET_OFFSET]
            loop:   str  r1, [r0, #SIO_GPIO_OUT_SET_OFFSET]     @ 1 cycle, and high for 3
                    nop
                    nop
                    str  r1, [r0, #SIO_GPIO_OUT_CLR_OFFSET]     @ 1 cycle, and low for 3
                    b    loop                                   @ 2 cycles
            """);
        processor.Run(5000);
        var measured = PinScope.Measure(processor.PinEdges(Pin(processor, "GPIO15"), processor.Cycles - 100), processor.ClockHz);
        Assert.Equal((6L, 3L), ((long)measured!.PeriodCycles, (long)measured.HighCycles));
    }

    [Fact(DisplayName = "uCSim RP2040: the button on GPIO15 raises the pins' interrupt, which wakes WFI and runs isr_io_bank0")]
    public void ButtonInterrupts()
    {
        var processor = Loaded(Headers + """
            main:   ldr  r0, =IO_BANK0_BASE + IO_BANK0_GPIO15_CTRL_OFFSET
                    movs r1, #5
                    str  r1, [r0]
                    ldr  r0, =PADS_BANK0_BASE + PADS_BANK0_GPIO15_OFFSET
                    movs r1, #PADS_BANK0_GPIO0_IE_BITS | PADS_BANK0_GPIO0_PUE_BITS
                    str  r1, [r0]
                    ldr  r0, =IO_BANK0_BASE + IO_BANK0_INTR1_OFFSET
                    ldr  r1, =IO_BANK0_PROC0_INTE1_GPIO15_EDGE_LOW_BITS
                    str  r1, [r0]                           @ forget earlier edges
                    ldr  r0, =IO_BANK0_BASE + IO_BANK0_PROC0_INTE1_OFFSET
                    str  r1, [r0]
                    ldr  r0, =PPB_BASE + M0PLUS_NVIC_ISER_OFFSET
                    ldr  r1, =1 << 13
                    str  r1, [r0]
                    movs r7, #0
            loop:   wfi
                    b    loop
                    .global isr_io_bank0
                    .thumb_func
            isr_io_bank0:
                    ldr  r0, =IO_BANK0_BASE + IO_BANK0_INTR1_OFFSET
                    ldr  r1, =IO_BANK0_PROC0_INTE1_GPIO15_EDGE_LOW_BITS
                    str  r1, [r0]
                    adds r7, #1
                    bx   lr
            """);
        processor.Run(200);
        Assert.Equal(0, Register(processor, "r7"));
        for (int press = 1; 3 >= press; ++press)
        {
            processor.SetInterruptLine("GPIO15", true);
            processor.Run(50);
            Assert.Equal(press, Register(processor, "r7"));
            processor.SetInterruptLine("GPIO15", false);
            processor.Run(50);
            Assert.Equal(press, Register(processor, "r7"));
        }
    }

    [Fact(DisplayName = "uCSim RP2040: a program that ends after sending a byte ends once the byte is out")]
    public void EndsAfterSending()
    {
        var processor = Loaded(Echo.Replace("loop:   ldr  r1, [r4", "        bx   lr\nloop:   ldr  r1, [r4"));
        Assert.Equal(RunOutcome.Stopped, processor.Run(1_000_000));
        Assert.Equal("Hi", Sent(processor));
        Assert.InRange(processor.Cycles, 20 * 1080, 22 * 1100);
        Assert.Contains("ended", processor.Serial!.Send("x"u8.ToArray()));
    }
}
