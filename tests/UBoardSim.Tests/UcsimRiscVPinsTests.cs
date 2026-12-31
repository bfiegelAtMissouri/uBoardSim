// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Mc68hc11;
using UBoardSim.Ucsim.Checking;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>The ESP32-C3's serial port in uCSim, and its pins over time for the Pin Scope.</summary>
public class UcsimRiscVPinsTests
{
    /// <summary>Sends "Hi", then returns each byte it receives plus 1, at 115,200 baud.</summary>
    private const string Echo = """
        #include "soc/uart_reg.h"
                .global main
        main:   li   s0, UART_FIFO_REG(0)
                li   s1, UART_STATUS_REG(0)
                li   a0, 'H'
                sw   a0, 0(s0)
                li   a0, 'i'
                sw   a0, 0(s0)
        loop:   lw   a1, 0(s1)
                andi a1, a1, 0xFF           # how many bytes wait to be read
                beqz a1, loop
                lw   a0, 0(s0)
                addi a0, a0, 1
                sw   a0, 0(s0)
                j    loop
        """;

    /// <summary>A quarter-duty wave on GPIO10 of 80 MHz / 16 / 1024, from the LED PWM controller alone.</summary>
    private const string Pwm = """
        #include "soc/gpio_reg.h"
        #include "soc/gpio_sig_map.h"
        #include "soc/ledc_reg.h"
        #include "soc/system_reg.h"
                .global main
        main:   li   a0, SYSTEM_PERIP_CLK_EN0_REG
                lw   a1, 0(a0)
                li   a2, SYSTEM_LEDC_CLK_EN
                or   a1, a1, a2
                sw   a1, 0(a0)
                li   a0, LEDC_CONF_REG
                li   a1, 1                  # the APB clock
                sw   a1, 0(a0)
                li   a0, LEDC_LSTIMER0_CONF_REG
                li   a1, (16 << (8 + LEDC_CLK_DIV_LSTIMER0_S)) | 10 | LEDC_LSTIMER0_PARA_UP
                sw   a1, 0(a0)
                li   a0, LEDC_LSCH0_HPOINT_REG
                sw   zero, 0(a0)
                li   a0, LEDC_LSCH0_DUTY_REG
                li   a1, 256 << 4
                sw   a1, 0(a0)
                li   a0, LEDC_LSCH0_CONF1_REG
                li   a1, LEDC_DUTY_START_LSCH0
                sw   a1, 0(a0)
                li   a0, LEDC_LSCH0_CONF0_REG
                li   a1, LEDC_SIG_OUT_EN_LSCH0 | LEDC_PARA_UP_LSCH0
                sw   a1, 0(a0)
                li   a0, GPIO_FUNC10_OUT_SEL_CFG_REG
                li   a1, LEDC_LS_SIG_OUT0_IDX
                sw   a1, 0(a0)
                ret
        """;

    private static IProcessor Loaded(string source)
    {
        var processor = ProcessorCatalog.Create("rv32imc")!;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        processor.Load(program);
        return processor;
    }

    private static string Sent(IProcessor processor) => Encoding.ASCII.GetString(processor.Serial!.Sent.ToArray());

    private static int Pin(IProcessor processor, string name) => processor.ScopePins.ToList().IndexOf(name);

    [Fact(DisplayName = "uCSim ESP32-C3: the serial port shows its settings and what the program sends, and what is typed arrives on GPIO20")]
    public void SerialPort()
    {
        var processor = Loaded(Echo);
        var serial = processor.Serial!;
        Assert.Matches("^115,[12]\\d\\d baud, 8N1$", serial.Settings);
        Assert.Equal(RunOutcome.Running, processor.Run(30_000));
        Assert.Equal("Hi", Sent(processor));
        Assert.Null(serial.Send("ABC"u8.ToArray()));
        Assert.Null(serial.Send("xyz"u8.ToArray()));
        Assert.Equal(RunOutcome.Running, processor.Run(100_000));
        Assert.Equal("HiBCDyz{", Sent(processor));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: the serial frames show on GPIO21 and GPIO20 in the Pin Scope with bits of 1389 cycles")]
    public void Frames()
    {
        const double Bit = 160e6 / 115_200;
        var processor = Loaded(Echo);
        processor.Run(30_000);
        processor.Serial!.Send("U"u8.ToArray()); // alternating bits
        long from = processor.Cycles;
        processor.Run(30_000);
        var received = processor.PinEdges(Pin(processor, "GPIO20"), from).Where(edge => edge.Cycle > from).ToArray();
        // From rest, the start bit, eight alternating bits, and the stop bit.
        Assert.Equal(10, received.Length);
        Assert.All(received.Zip(received.Skip(1)), pair => Assert.InRange(pair.Second.Cycle - pair.First.Cycle, Bit - 40, Bit + 40));
        var transmitted = processor.PinEdges(Pin(processor, "GPIO21"), 0).Where(edge => 0 < edge.Cycle && from > edge.Cycle).ToArray();
        Assert.True(4 < transmitted.Length);
        // UART0's divider gives bits to a 16th of a clock, and an edge falls on a clock.
        Assert.All(transmitted.Select(edge => (edge.Cycle - transmitted[0].Cycle) / Bit), bits => Assert.InRange(bits - Math.Round(bits), -0.02, 0.02));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: stepping back takes back what was sent and received, and the pins' changes")]
    public void StepsBack()
    {
        var processor = Loaded(Echo);
        processor.Run(30_000);
        processor.Serial!.Send("A"u8.ToArray());
        while ("HiB" != Sent(processor)) Assert.Equal(RunOutcome.Running, processor.Step());
        int pin = Pin(processor, "GPIO20");
        var edges = processor.PinEdges(pin, 0).ToArray();
        Assert.True(processor.StepBack());
        Assert.Equal("Hi", Sent(processor));
        processor.Step();
        Assert.Equal("HiB", Sent(processor));
        Assert.Equal(edges, processor.PinEdges(pin, 0));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: the LED PWM controller's wave goes on after main returns, measured by the Pin Scope, while the checker ends there")]
    public void PwmRunsOn()
    {
        var processor = Loaded(Pwm);
        while (400_000 > processor.Cycles) Assert.Equal(RunOutcome.Running, processor.Run(1000));
        var measured = PinScope.Measure(processor.PinEdges(Pin(processor, "GPIO10"), processor.Cycles - 1000), processor.ClockHz);
        Assert.NotNull(measured);
        Assert.InRange(measured.PeriodCycles, 32_768 - 8, 32_768 + 8);
        Assert.InRange(measured.HighCycles, 8192 - 8, 8192 + 8);

        var spec = ExerciseSpec.LoadFile("""
            { "id": "pwm", "processor": "rv32imc", "outputs": [ { "label": "@a1" } ], "cases": [ { "name": "timer", "expect": { "@a1": "45" } } ] }
            """).Find(null);
        var report = new ExerciseChecker(spec).Check(Pwm, "pwm.S");
        Assert.True(report.Cases.Single().Passed, report.Cases.Single().Detail);
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a program that ends after sending a byte ends once the byte is out")]
    public void EndsAfterSending()
    {
        var processor = Loaded(Echo.Replace("loop:   lw   a1, 0(s1)", "        ret\nloop:   lw   a1, 0(s1)"));
        Assert.Equal(RunOutcome.Stopped, processor.Run(1_000_000));
        Assert.Equal("Hi", Sent(processor));
        Assert.InRange(processor.Cycles, 20 * 1380, 21 * 1400);
        Assert.Contains("ended", processor.Serial!.Send("x"u8.ToArray()));
    }

    /// <summary>Turns UART1 on with TXD on GPIO5 and RXD on GPIO4, sends "Hi", and returns each byte it receives plus 1.</summary>
    private const string SecondPort = """
        #include "soc/uart_reg.h"
        #include "soc/system_reg.h"
        #include "soc/gpio_reg.h"
        #include "soc/gpio_sig_map.h"
        #include "soc/io_mux_reg.h"
                .global main
        main:   li   t0, SYSTEM_PERIP_CLK_EN0_REG
                lw   t1, 0(t0)
                ori  t1, t1, SYSTEM_UART1_CLK_EN
                sw   t1, 0(t0)
                li   t0, UART_CLK_CONF_REG(1)
                li   t1, UART_TX_SCLK_EN | UART_RX_SCLK_EN | UART_SCLK_EN | (3 << UART_SCLK_SEL_S)
                sw   t1, 0(t0)
                li   t0, UART_CLKDIV_REG(1)
                li   t1, (3 << UART_CLKDIV_FRAG_S) | 347 # 40 MHz / 115,200
                sw   t1, 0(t0)
                li   t0, GPIO_FUNC5_OUT_SEL_CFG_REG
                li   t1, U1TXD_OUT_IDX
                sw   t1, 0(t0)
                li   t0, GPIO_ENABLE_W1TS_REG
                li   t1, 1 << 5
                sw   t1, 0(t0)
                li   t0, IO_MUX_GPIO5_REG
                li   t1, 1 << MCU_SEL_S          # GPIO5 starts as a debugger's pin
                sw   t1, 0(t0)
                li   t0, IO_MUX_GPIO4_REG
                li   t1, (1 << MCU_SEL_S) | FUN_IE | FUN_PU
                sw   t1, 0(t0)
                li   t0, GPIO_FUNC9_IN_SEL_CFG_REG
                li   t1, GPIO_SIG9_IN_SEL | 4
                sw   t1, 0(t0)
                li   s0, UART_FIFO_REG(1)
                li   s1, UART_STATUS_REG(1)
                li   a0, 'H'
                sw   a0, 0(s0)
                li   a0, 'i'
                sw   a0, 0(s0)
        loop:   lw   a1, 0(s1)
                andi a1, a1, 0xFF
                beqz a1, loop
                lw   a0, 0(s0)
                addi a0, a0, 1
                sw   a0, 0(s0)
                j    loop
        """;

    private static string Text(ISerialPort port) => Encoding.ASCII.GetString(port.Sent.ToArray());

    [Fact(DisplayName = "uCSim ESP32-C3: UART1 sends and receives on the pins the program gives it, beside UART0, and steps back")]
    public void SecondSerialPort()
    {
        var processor = Loaded(SecondPort);
        var port = processor.SerialPorts[1];
        Assert.StartsWith("The program has not turned the port on", port.Settings);
        Assert.StartsWith("The program has not turned the port on", port.Send("x"u8.ToArray()));
        Assert.Equal("UART1: TXD is no pin yet, and RXD is no pin yet", port.Name);
        processor.Run(40_000);
        Assert.Equal("UART1: TXD is GPIO5, and RXD is GPIO4", port.Name);
        Assert.Matches("^115,[12]\\d\\d baud, 8N1$", port.Settings);
        Assert.Equal("Hi", Text(port));
        Assert.Null(port.Send("A"u8.ToArray()));
        Assert.Null(processor.Serial!.Send("Q"u8.ToArray()));
        while ("Hi" == Text(port)) Assert.Equal(RunOutcome.Running, processor.Step());
        Assert.Equal("HiB", Text(port));
        Assert.True(processor.StepBack());
        Assert.Equal("Hi", Text(port));
        Assert.Empty(processor.Serial.Sent);
    }

    [Theory(DisplayName = "uCSim ESP32-C3: UART1 says why it cannot receive")]
    [InlineData("GPIO_SIG9_IN_SEL | 4", "4", "The program has given UART1 no receive pin")]
    [InlineData("| FUN_IE", "", "GPIO4's input is off")]
    public void CannotReceive(string written, string instead, string message)
    {
        var processor = Loaded(SecondPort.Replace(written, instead));
        processor.Run(1000);
        Assert.StartsWith(message, processor.SerialPorts[1].Send("x"u8.ToArray()));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: the USB port sends a packet when the program asks, and receives what is typed")]
    public void UsbPort()
    {
        var processor = Loaded("""
            #include "soc/usb_serial_jtag_reg.h"
                    .global main
            main:   li   s0, USB_SERIAL_JTAG_EP1_REG
                    li   s1, USB_SERIAL_JTAG_EP1_CONF_REG
            wait:   lw   a1, 0(s1)
                    andi a1, a1, USB_SERIAL_JTAG_SERIAL_OUT_EP_DATA_AVAIL
                    beqz a1, wait
                    lw   a0, 0(s0)
                    addi a0, a0, 1
                    sw   a0, 0(s0)
                    li   a1, USB_SERIAL_JTAG_WR_DONE
                    sw   a1, 0(s1)
                    ret
            """);
        var port = processor.SerialPorts[2];
        Assert.False(port.HasBaudRate);
        processor.Run(1000);
        Assert.Null(port.Send("A"u8.ToArray()));
        Assert.Equal(RunOutcome.Stopped, processor.Run(1_000_000));
        Assert.Equal("B", Text(port));
        while (0 < port.Sent.Count) Assert.True(processor.StepBack());
    }
}
