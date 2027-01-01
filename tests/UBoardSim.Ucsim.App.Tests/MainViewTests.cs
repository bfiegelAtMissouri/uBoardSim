// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using Avalonia.VisualTree;
using UBoardSim.Ucsim.App.ViewModels;

namespace UBoardSim.Ucsim.App.Tests;

/// <summary>uCSim's main window: assembling, stepping, running to STOP, stepping back, help, the number converter,
/// and checking a program against an exercise file.</summary>
public class MainViewTests
{
    private static readonly string ProgramsDir = Path.Combine(AppContext.BaseDirectory, "Hc11Programs");

    /// <summary>Opens or folds panels; the app's settings, which the tests share, keep it.</summary>
    private static void Expand(Window window, bool expanded, params string[] panels)
    {
        foreach (var panel in window.GetVisualDescendants().OfType<Expander>().Where(panel => panel.Tag is string key && panels.Contains(key)).ToList())
        {
            panel.IsExpanded = expanded;
        }
        Gui.Settle();
    }

    private static string Program(string name) => File.ReadAllText(Path.Combine(ProgramsDir, name)).Replace("\r", "");

    [Fact(DisplayName = "uCSim: the window has the app's icon, starts in Rug Warrior Expanded, assembles largest.asm, steps it to STOP, shows BIGGEST, and steps back")]
    public void AssembleStepAndStepBack()
    {
        Gui.Run((window, vm) =>
        {
            Assert.Equal("Rug Warrior Expanded", vm.ProcessorModeName);
            Assert.NotNull(window.Icon);
            Assert.Equal((int)UBoardSim.Mc68hc11.ProcessorMode.RugWarriorExpanded, new AppSettings().ModeIndex);
            Assert.True(vm.StopEndsProgram);
            Assert.True(new AppSettings().StopEndsProgram);
            vm.SourceText = Program("largest.asm");
            vm.AssembleCommand.Execute(null);
            Gui.Settle();
            Assert.StartsWith("Assembled ", vm.StatusText);
            Assert.False(vm.StatusIsError);
            Assert.Contains(vm.Listing, row => row.ToString()!.Length > 0);

            for (int i = 0; 1000 > i && !vm.StatusText.StartsWith("STOP instruction reached"); ++i)
                vm.StepCommand.Execute(null);
            Gui.Settle();
            Assert.StartsWith("STOP instruction reached", vm.StatusText);
            Assert.Equal("$5B", vm.Variables.Single(v => "BIGGEST" == v.Name).ValueText);
            Gui.Screenshot(window, "ucsim-largest-stopped");

            vm.StepBackCommand.Execute(null);
            Gui.Settle();
            Assert.StartsWith("Stepped back", vm.StatusText);
        });
    }

    [Fact(DisplayName = "uCSim: the toolbar's processor selector shows the 68HC11, lists the ATmega328P, the ESP32-C3, and the RP2040, and names the processor in the title and About")]
    public void ProcessorSelector()
    {
        Gui.Run((window, vm) =>
        {
            var selector = window.GetVisualDescendants().OfType<Avalonia.Controls.ComboBox>().Single(c => "ProcessorSelector" == c.Name);
            Assert.True(selector.IsEffectivelyVisible);
            Assert.Equal(0, selector.SelectedIndex);
            Assert.Equal("68HC11", vm.ProcessorName);
            Assert.Equal(["68HC11", "ATmega328P (AVR)", "ESP32-C3 (RISC-V)", "RP2040 (Cortex-M0+)"],
                vm.ProcessorChoices.Select(c => c.Text));
            Assert.Contains("(68HC11)", vm.WindowTitle);
            Assert.Contains("(68HC11)", window.Title);
            Assert.Contains("Processor: 68HC11.", vm.AboutText);
            Assert.Equal("M68HC11 CPU", vm.CpuTitle);
            Assert.Equal("CCR", vm.FlagsName);
            Assert.EndsWith("At 2 MHz, one cycle is 0.5 µs.", vm.CyclesTip);
            Assert.True(vm.HasKeypadAndDisplay);
            Assert.Equal("hc11", new AppSettings().Processor);

            selector.IsDropDownOpen = true;
            Gui.Settle();
            var items = Enumerable.Range(0, vm.ProcessorChoices.Count).Select(k => selector.ContainerFromIndex(k)).ToList();
            Assert.All(items, item => Assert.True(item is { IsEnabled: true }));
            Gui.Screenshot(window, "ucsim-processor-selector");
            selector.IsDropDownOpen = false;
            Gui.Settle();

            // Choosing the processor already shown changes nothing.
            Assert.False(vm.SelectProcessor("hc11"));
            Assert.Equal("68HC11", vm.ProcessorName);
        });
    }

    [Fact(DisplayName = "uCSim: a program from another assembler opens as source under a name of its own, and a damaged one leaves the editor as it was")]
    public void ObjectFile()
    {
        Gui.Run((window, vm) =>
        {
            Assert.True(vm.OpenText("S1068000862ACFFA\nS9030000FC\n", "other.s19"));
            Assert.Equal("other.asm", vm.FileName);
            Assert.Contains("The file does not say where it starts; uCSim starts it at $8000", vm.StatusText);
            Assert.False(vm.StatusIsError);
            string source = vm.SourceText;
            vm.AssembleCommand.Execute(null);
            vm.StepCommand.Execute(null);
            Gui.Settle();
            Assert.Equal(0x2A, vm.Processor.ReadRegister(0));
            Gui.Screenshot(window, "ucsim-opened-program");
            Assert.False(vm.OpenText("S1068000862ACF99\nS9030000FC\n", "damaged.s19"));
            Assert.Equal((source, "other.asm"), (vm.SourceText, vm.FileName));
            Assert.True(vm.StatusIsError);
            Assert.Contains("damaged.s19 was not opened. Line 1: the record's sum is 99", vm.StatusText);
        });
    }

    [Fact(DisplayName = "uCSim: an assembly error is reported in the status bar")]
    public void AssemblyError()
    {
        Gui.Run((window, vm) =>
        {
            vm.SourceText = "\tORG\t$C000\n\tLDAA\tNOWHERE\n\tSTOP\n";
            vm.AssembleCommand.Execute(null);
            Gui.Settle();
            Assert.True(vm.StatusIsError);
            Assert.StartsWith("DID NOT ASSEMBLE", vm.StatusText);
            Gui.Screenshot(window, "ucsim-assembly-error");
        });
    }

    [Fact(DisplayName = "uCSim: help shows the guide and an instruction; the number converter shows each form")]
    public void HelpAndConverter()
    {
        Gui.Run((window, vm) =>
        {
            Assert.StartsWith("Using uCSim: ", vm.Help.Title);
            vm.Help.Show("LDAA");
            Gui.Settle();
            Assert.StartsWith("LDAA", vm.Help.Title);
            vm.ConverterInput = "$C8";
            Gui.Settle();
            Assert.Contains(vm.ConverterForms, f => "Decimal (unsigned)" == f.Name && "200" == f.Text);
            Gui.Screenshot(window, "ucsim-help");
        });
    }

    [Fact(DisplayName = "uCSim: the Check Exercise tab passes largest.asm against the example exercise file")]
    public void ChecksExercise()
    {
        Gui.Run((window, vm) =>
        {
            Assert.Null(vm.ExerciseCheck.LoadFile(Program("examples.json"), "examples.json"));
            vm.SourceText = Program("largest.asm");
            vm.ExerciseCheck.CheckCommand.Execute(null);
            Gui.WaitUntil(() => !vm.ExerciseCheck.IsChecking && 0 < vm.ExerciseCheck.Rows.Count);
            Assert.DoesNotContain(vm.ExerciseCheck.Rows, r => r.IsFail);
            Assert.Contains(vm.ExerciseCheck.Rows, r => r.IsPass);
            Gui.Screenshot(window, "ucsim-check");
        });
    }

    [Fact(DisplayName = "uCSim: with the ATmega328P chosen, the converter takes 0x, New exercise gives its starter, and an exercise for the other processor is not checked")]
    public void ExerciseAndConverterFollowProcessor()
    {
        Gui.Run((window, vm) =>
        {
            vm.ConverterInput = "0x7F";
            Assert.NotEqual("", vm.ConverterError);
            vm.SelectProcessor("avr");
            Gui.Settle();
            Assert.Equal("", vm.ConverterError);
            Assert.Contains(vm.ConverterForms, f => "0b0111 1111" == f.Text);
            Assert.StartsWith("0x7F", vm.ConverterHint);

            vm.ExerciseCheck.NewExerciseFileCommand.Execute(null);
            vm.ExerciseCheck.ApplyExerciseFileCommand.Execute(null);
            Assert.Equal("avr", vm.ExerciseCheck.SelectedExercise?.Processor);
            vm.SourceText = "\t.global __do_copy_data\n\t.data\nfirst:\t.byte 1\nsecond:\t.byte 1\nsum:\t.byte 0\n\t.text\n\t.global main\n"
                + "main:\tlds r16, first\n\tlds r17, second\n\tadd r16, r17\n\tsts sum, r16\n\tret\n";
            vm.ExerciseCheck.CheckCommand.Execute(null);
            Gui.WaitUntil(() => !vm.ExerciseCheck.IsChecking && 0 < vm.ExerciseCheck.Rows.Count);
            Assert.DoesNotContain(vm.ExerciseCheck.Rows, r => r.IsFail);

            vm.SelectProcessor("hc11");
            Assert.Empty(vm.ExerciseCheck.Rows);
            vm.ExerciseCheck.CheckCommand.Execute(null);
            Gui.Settle();
            Assert.Contains("ATmega328P", vm.ExerciseCheck.Summary);
            Assert.Empty(vm.ExerciseCheck.Rows);
        });
    }

    [Fact(DisplayName = "uCSim: the ATmega328P's Serial Port shows what the program sends and sends what is typed, and its Pin Scope draws the frames")]
    public void SerialAndScope()
    {
        Gui.Run((window, vm) =>
        {
            Assert.Equal(("PC0", "PC1"), (vm.ScopePinNames[vm.ScopeChannels[0].PinIndex], vm.ScopePinNames[vm.ScopeChannels[1].PinIndex]));
            vm.SelectProcessor("avr");
            Assert.True(vm.ShowsSerial);
            vm.SourceText = """
                #include <avr/io.h>
                        .text
                        .global main
                main:   ldi  r16, _BV(RXEN0) | _BV(TXEN0)
                        sts  UCSR0B, r16
                loop:   lds  r17, UCSR0A
                        sbrs r17, RXC0
                        rjmp loop
                        lds  r24, UDR0
                        sts  UDR0, r24
                        rjmp loop

                """;
            vm.AssembleCommand.Execute(null);
            vm.SerialExpanded = true;
            vm.ScopeExpanded = true;
            vm.SerialInput = "Hello";
            vm.SendSerialCommand.Execute(null);
            Assert.True(vm.StatusIsError); // the receiver is still off
            Assert.Equal("Hello", vm.SerialInput);
            for (int step = 0; 3 > step; ++step) vm.StepCommand.Execute(null);
            vm.SendSerialCommand.Execute(null);
            Assert.False(vm.StatusIsError, vm.StatusText);
            vm.ScopeChannels[0].PinIndex = vm.ScopePinNames.IndexOf("PD0");
            vm.ScopeChannels[1].PinIndex = vm.ScopePinNames.IndexOf("PD1");
            vm.ScopeSpanIndex = 1;
            for (int step = 0; 1000 > step; ++step) vm.StepCommand.Execute(null);
            Assert.Equal("Hello\n", vm.SerialText);
            Assert.Contains("1,000,000 baud, 8N1", vm.SerialSettings);
            Assert.True(10 < vm.ScopeChannels[1].Trace.Count);
            vm.SerialHex = true;
            Assert.Equal("48 65 6C 6C 6F 0A", vm.SerialText);
            vm.SerialHex = false;
            Expand(window, false, "Peripherals", "Memory");
            Gui.Screenshot(window, "ucsim-avr-serial");
            Expand(window, true, "Peripherals", "Memory");
        });
    }

    [Fact(DisplayName = "uCSim: the ESP32-C3's List View shows a macro's instructions, its Cache panel the lines, and its Serial Port the port chosen")]
    public void MacrosCacheAndPorts()
    {
        Gui.Run((window, vm) =>
        {
            Assert.False(vm.ShowsCache);
            Assert.False(vm.HasSerialChoice);
            vm.SelectProcessor("rv32imc");
            Assert.True(vm.ShowsCache);
            Assert.Equal(["UART0", "UART1", "USB Serial/JTAG"], vm.SerialPortNames);
            string folder = Directory.CreateTempSubdirectory("ucsim").FullName;
            try
            {
                File.WriteAllText(Path.Combine(folder, "send.inc"), "        .macro send c\n        li   a0, \\c\n        sw   a0, 0(s0)\n        .endm\n");
                const string Source = """
                    #include "soc/usb_serial_jtag_reg.h"
                            .include "send.inc"
                            .section .rodata
                    limit:  .word 3
                            .text
                            .global main
                    main:   li   s0, USB_SERIAL_JTAG_EP1_REG
                            la   t0, limit
                            lw   s1, 0(t0)
                    again:  send 'H'
                            send 'i'
                            addi s1, s1, -1
                            bnez s1, again
                            li   a1, USB_SERIAL_JTAG_WR_DONE
                            sw   a1, 4(s0)
                    done:   j    done

                    """;
                vm.SourceText = Source;
                vm.AssembleCommand.Execute(null);
                Assert.True(vm.StatusIsError);
                vm.SourceFolder = folder;
                vm.AssembleCommand.Execute(null);
                Assert.False(vm.StatusIsError, vm.StatusText);
                Assert.Equal(4, vm.Listing.Count(row => row.Text.Contains(" + ")));
                vm.CacheExpanded = vm.SerialExpanded = true;
                Assert.StartsWith("Nothing read yet", vm.CacheCounts);
                for (int step = 0; 6 > step; ++step) vm.StepCommand.Execute(null);
                Assert.Contains("2 misses", vm.CacheCounts);
                Assert.Equal(2, vm.CacheRows.Count);
                Assert.StartsWith("Last (line 10, sw a0, 0(s0))", vm.LastInstructionText);
                vm.SerialPortIndex = 2;
                for (int step = 0; 2000 > step; ++step) vm.StepCommand.Execute(null);
                Assert.Equal("HiHiHi", vm.SerialText);
                Assert.StartsWith("USB", vm.SerialName);
                vm.SelectedTab = 1;
                Expand(window, false, "Peripherals", "Memory");
                Gui.Screenshot(window, "ucsim-c3-cache");
                Expand(window, true, "Peripherals", "Memory");
                vm.SelectProcessor("hc11");
                Gui.Settle();
                Assert.Equal(0, vm.SerialPortIndex);
                Assert.StartsWith("SCI", vm.SerialName);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        });
    }

    [Fact(DisplayName = "uCSim: the 68HC11's Serial Port echoes what is typed")]
    public void Hc11Serial()
    {
        Gui.Run((_, vm) =>
        {
            Assert.True(vm.ShowsSerial);
            vm.SourceText = "\tORG $C000\n\tLDAA #$0C\n\tSTAA $102D\nLOOP\tLDAA $102E\n\tANDA #$20\n\tBEQ LOOP\n\tLDAA $102F\n\tSTAA $102F\n\tBRA LOOP\n";
            vm.AssembleCommand.Execute(null);
            vm.SerialExpanded = true;
            for (int step = 0; 2 > step; ++step) vm.StepCommand.Execute(null);
            vm.SerialInput = "Hello";
            vm.SendSerialCommand.Execute(null);
            Assert.False(vm.StatusIsError, vm.StatusText);
            for (int step = 0; 1000 > step; ++step) vm.StepCommand.Execute(null);
            Assert.Equal("Hello\n", vm.SerialText);
        });
    }

    [Fact(DisplayName = "uCSim: the 68HC11's ports, control registers, keypad, and display are in the I/O Registers panel")]
    public void Hc11Registers()
    {
        Gui.Run((window, vm) =>
        {
            Assert.True(vm.HasKeypadAndDisplay);
            Assert.Equal(["Port A", "Port B", "Port C", "Port D", "Port E"], vm.Peripherals.Where(peripheral => peripheral.IsOpen).Select(peripheral => peripheral.Name));
            vm.ModeIndex = 1; // Briefcase
            vm.SourceText = "\tORG $C000\n\tCLR $1002\n\tLDAA #3\n\tSTAA $1007\n\tSTAA $1003\n\tLDAA #'H\n\tSTAA $1004\n\tSTOP\n";
            vm.AssembleCommand.Execute(null);
            for (int step = 0; 6 > step; ++step) vm.StepCommand.Execute(null);
            var portC = vm.Peripherals.Single(peripheral => "Port C" == peripheral.Name);
            PeripheralRegisterViewModel Register(string name) => vm.Peripherals.SelectMany(peripheral => peripheral.Registers).Single(register => name == register.Name);
            Assert.Equal("$03", Register("DDRC").Text);
            Assert.Equal("H", vm.DisplayChars[0]);
            // The last step was the write to PORTB: STRB, active low, is low until the next instruction.
            var portB = vm.Peripherals.Single(peripheral => "Port B" == peripheral.Name).Port!;
            Assert.True(portB.ShowsStrb);
            Assert.False(portB.IsStrbLit);
            Assert.False(portC.Port!.ShowsStrb);
            // An input from its LED and from its bit in the register; an output only in the register.
            portC.Port!.TogglePin(7);
            Assert.Equal("$83", Register("PORTC").Text);
            Register("PORTC").Bits.Single(bit => "PC6" == bit.Name).InvertCommand.Execute(null);
            Assert.True(portC.Port.Pins.Single(pin => 6 == pin.Bit).IsLit);
            Register("PORTC").Bits.Single(bit => "PC0" == bit.Name).InvertCommand.Execute(null);
            Assert.Equal("$C2", Register("PORTC").Text);
            portC.Port.StrobeCommand.Execute(null);
            Assert.True(Register("PIOC").Bits.Single(bit => "STAF" == bit.Name).IsSet);
            Assert.Equal("$C2", Register("PORTCL").Text);
            vm.Peripherals.Single(peripheral => "Main timer" == peripheral.Name).IsOpen = true;
            Assert.Equal("$FFFF", Register("TOC1").Text);
            Expand(window, true, "Peripherals");
            Gui.Screenshot(window, "ucsim-hc11-registers");
        });
    }

    [Fact(DisplayName = "uCSim: a crash report shows in a panel over the window that offers to send it")]
    public void CrashPanel()
    {
        Gui.Run((window, vm) =>
        {
            var report = new UBoardSim.Reporting.CrashReport("~/Library/Application Support/uCSim/logs/crash-20261220-130000-000.txt",
                "uCSim crash report, 2026-12-20 13:00:00.000\nBuild: 2026-12-20 13:00\nPlatform: test\nThrown on: the test\n\n" +
                "System.InvalidOperationException: the test's failure\n   at UBoardSim.Example.Method() in Example.cs:line 12\n");
            var panel = UBoardSim.Reporting.CrashReportPanel.Show(window, report, previousRun: false);
            Assert.NotNull(panel);
            Gui.Settle();
            Assert.True(panel!.IsEffectivelyVisible);
            Assert.Contains(panel.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => "Report on GitHub" == b.Content as string);
            Gui.Screenshot(window, "ucsim-crash-panel");
            var close = panel.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Single(b => "Close" == b.Content as string);
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Gui.Settle();
            Assert.Null(panel.Parent);
        });
    }

    private sealed class MemoryWorkStore : UBoardSim.Reporting.IWorkStore
    {
        public (string Text, string FileName)? Kept { get; set; }
        public (string Text, string FileName)? Load() => Kept;
        public bool Save(string text, string fileName)
        {
            Kept = (text, fileName);
            return true;
        }
        public void KeepPendingCrash(string report) { }
        public string? TakePendingCrash() => null;
    }

    [Fact(DisplayName = "uCSim: with a work store, as in the browser, the program kept from the last visit opens again, and an edit is kept")]
    public void KeepsWork()
    {
        var store = new MemoryWorkStore { Kept = ("\tORG $C000\n\tSTOP\n", "lab1.asm") };
        Gui.Run((window, vm) =>
        {
            var keeper = new SourceKeeper(vm, store);
            keeper.Start();
            Assert.Equal("lab1.asm", vm.FileName);
            Assert.Equal("\tORG $C000\n\tSTOP\n", vm.SourceText);
            Assert.StartsWith("Your program from your last visit (lab1.asm)", vm.StatusText);
            vm.SourceText = "\tORG $C000\n\tNOP\n\tSTOP\n";
            keeper.Keep();
            Assert.Equal(("\tORG $C000\n\tNOP\n\tSTOP\n", "lab1.asm"), store.Kept);
        });
    }

    [Fact(DisplayName = "uCSim: the ATmega328P is chosen in the selector; its sample assembles, runs, and steps back, with numbers written 0x, its registers, INT0 and INT1, and its three memories")]
    public void Atmega328P()
    {
        Gui.Run((window, vm) =>
        {
            Assert.True(vm.SelectProcessor("avr"));
            Assert.Contains("#include <avr/io.h>", vm.SourceText);
            Assert.Contains("uCSim (ATmega328P (AVR))", vm.WindowTitle);
            Assert.False(vm.HasKeypadAndDisplay || vm.HasStrictSyntaxOption);
            vm.AssembleCommand.Execute(null);
            Assert.StartsWith("Assembled ", vm.StatusText);
            Assert.Contains("Program starts at 0x", vm.StatusText);
            Assert.Equal(37, vm.Registers.Count);
            Assert.Equal(["I", "T", "H", "S", "V", "N", "Z", "C"], vm.Flags.Select(flag => flag.Name));
            Assert.Equal(["INT0", "INT1"], vm.InterruptLines.Select(line => line.Name));
            Assert.Equal("0x08FD", vm.Registers[35].Text);
            Assert.Equal((32, 5), (vm.ByteRegisters.Count, vm.OtherRegisters.Count));
            Assert.DoesNotContain(vm.Help.Results, result => result.Contains("Wookie") || result.Contains("LDAA"));
            Assert.EndsWith("Cycles: 0", vm.CountersText);
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-avr-assembled");
            for (int step = 0; 8 > step; ++step) vm.StepCommand.Execute(null);
            Assert.Contains("BRNE", vm.LastInstructionText + vm.NextInstructionText);
            string sum = vm.Registers[17].Text;
            vm.StepBackCommand.Execute(null);
            vm.StepCommand.Execute(null);
            Assert.Equal(sum, vm.Registers[17].Text);
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-avr-stepping");
            while (vm.StepCommand.CanExecute(null) && !vm.StatusText.StartsWith("The program ended", StringComparison.Ordinal))
                vm.StepCommand.Execute(null);
            Assert.Equal("0x43", vm.Variables.Single(variable => "sum" == variable.Name).ValueText);
            Assert.Equal(["Data (registers and SRAM)", "Program (flash)", "EEPROM"], vm.MemorySpaceNames);
            vm.MemorySpaceIndex = 1;
            Assert.Equal("0C", vm.MemoryRows[0].Cells[0].Text); // the reset vector's JMP
            vm.MemorySpaceIndex = 2;
            vm.MemoryPageUpCommand.Execute(null);
            Assert.Equal("FF", vm.MemoryRows[0].Cells[0].Text);
            // The I/O Registers panel: the ports open, a bit's button, and a timer opened, which the settings keep.
            Assert.Equal(["Port B", "Port C", "Port D"], vm.Peripherals.Where(peripheral => peripheral.IsOpen).Select(peripheral => peripheral.Name));
            var port = vm.Peripherals[0].Registers.Single(register => "PORTB" == register.Name);
            Assert.Equal("0x43", port.Text);
            port.Bits.Single(bit => "PORTB7" == bit.Name).InvertCommand.Execute(null);
            Assert.Equal("0xC3", port.Text);
            port.Text = "0x05";
            Assert.True(port.Bits.Single(bit => "PORTB2" == bit.Name).IsSet);
            vm.Peripherals[3].IsOpen = true;
            Assert.Contains("Timer 0 (8-bit)", vm.OpenPeripherals["avr"]);
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-avr-registers");
            // A voltage on an analog pin, typed and by the slider.
            var converter = vm.Peripherals.Single(peripheral => "A/D converter" == peripheral.Name);
            foreach (var other in vm.Peripherals) other.IsOpen = ReferenceEquals(other, converter);
            converter.AnalogInputs[1].Text = "2.5 V";
            Assert.Equal(2.5, converter.AnalogInputs[1].Volts);
            converter.AnalogInputs[1].Volts = 1.254;
            Assert.Equal("1.25", converter.AnalogInputs[1].Text);
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-avr-analog");
            Assert.True(vm.SelectProcessor("hc11"));
            Assert.Equal("Port A", vm.Peripherals[0].Name);
            Assert.Contains("ORG\t$B000", vm.SourceText);
            Assert.Equal(["IRQ", "XIRQ"], vm.InterruptLines.Select(line => line.Name));
            Assert.StartsWith("$", vm.Registers[0].Text);
        });
    }

    [Fact(DisplayName = "uCSim: the ESP32-C3 is chosen in the selector; its sample assembles, runs, and steps back, with 32-bit registers, watches, and stack, its five memories, and its registers' bits")]
    public void Esp32C3()
    {
        Gui.Run((window, vm) =>
        {
            Assert.True(vm.SelectProcessor("rv32imc"));
            Assert.Contains("soc/gpio_reg.h", vm.SourceText);
            Assert.Contains("uCSim (ESP32-C3 (RISC-V))", vm.WindowTitle);
            Assert.False(vm.HasKeypadAndDisplay || vm.HasStrictSyntaxOption);
            Assert.Equal(("", 0), (vm.FlagsName, vm.Flags.Count));
            Assert.Equal(33, vm.OtherRegisters.Count);
            Assert.Equal(["GPIO9"], vm.InterruptLines.Select(line => line.Name));
            Assert.Equal("3FC80000", vm.MemoryAddressText);
            Assert.Equal(("GPIO10", "GPIO9"), (vm.ScopePinNames[vm.ScopeChannels[0].PinIndex], vm.ScopePinNames[vm.ScopeChannels[1].PinIndex]));
            vm.AssembleCommand.Execute(null);
            Assert.StartsWith("Assembled ", vm.StatusText);
            Assert.Contains("Program starts at 0x42", vm.StatusText);
            Assert.Equal("0x3FCE0000", vm.Registers.Single(register => "sp" == register.Name).Text);
            Assert.DoesNotContain(vm.Help.Results, result => result.Contains("Wookie") || result.Contains("LDAA"));
            Assert.Equal(["table", "table+1", "table+2", "table+3", "table+4", "sum"], vm.Variables.Select(variable => variable.Name));
            vm.ShowCycles = true;
            Assert.Contains(vm.Listing, row => row.Text.Contains("main:") && row.Display.Contains('~'));
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-c3-assembled");
            for (int step = 0; 12 > step; ++step) vm.StepCommand.Execute(null);
            string[] Values() => vm.Registers.Select(register => register.Text).ToArray();
            var after = Values();
            vm.StepBackCommand.Execute(null);
            vm.StepCommand.Execute(null);
            Assert.Equal(after, Values());
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-c3-stepping");
            for (int step = 0; 1000 > step && vm.StepCommand.CanExecute(null) && !vm.StatusText.StartsWith("The program ended", StringComparison.Ordinal); ++step)
                vm.StepCommand.Execute(null);
            Assert.StartsWith("The program ended", vm.StatusText);

            // A value of 32 bits in each base, and an entry that does not fit.
            var a7 = vm.Registers.Single(register => "a7" == register.Name);
            a7.Text = "FEDCBA98";
            Assert.Equal("0xFEDCBA98", a7.Text);
            a7.Text = "123456789";
            Assert.True(vm.StatusIsError);
            Assert.Equal("0xFEDCBA98", a7.Text);
            vm.RegisterBase = NumberBase.Decimal;
            Assert.Equal("4275878552", a7.Text);
            a7.Text = "-2";
            Assert.Equal("4294967294", a7.Text);
            vm.RegisterBase = NumberBase.Hex;
            Assert.Equal("0xFFFFFFFE", a7.Text);
            Assert.DoesNotContain("a7", vm.LastInstructionText);

            // The memories are parts of one address space: Go shows the one an address is in.
            Assert.Equal(["Data (SRAM)", "Program (flash)", "Constants (flash)", "RTC memory", "Code (SRAM)"], vm.MemorySpaceNames);
            vm.MemoryAddressText = "0x42000020";
            vm.GoToMemoryCommand.Execute(null);
            Assert.Equal((1, "42000020"), (vm.MemorySpaceIndex, vm.MemoryRows[0].AddressText));
            vm.PokeAddressText = "3FC80104";
            vm.PokeValueText = "5A";
            vm.PokeCommand.Execute(null);
            Assert.Equal((0, "Memory 0x3FC80104 = 0x5A."), (vm.MemorySpaceIndex, vm.StatusText));
            vm.MemoryPageUpCommand.Execute(null);
            Assert.Equal("3FCDFF00", vm.MemoryRows[0].AddressText);
            vm.NewWatchAddress = "3FC80104";
            vm.NewWatchIsWord = true;
            vm.AddWatchCommand.Execute(null);
            Assert.Equal("0x0000005A", vm.Variables[^1].ValueText);
            vm.ConverterInput = "0x12345678";
            Assert.Contains(vm.ConverterForms, form => "Signed, 32 bits" == form.Name && "305,419,896" == form.Text);

            // The I/O Registers panel: the pins open, a bit's button, and only the rows of 8 bits that a register has.
            Assert.Equal(["Pins (GPIO)"], vm.Peripherals.Where(peripheral => peripheral.IsOpen).Select(peripheral => peripheral.Name));
            var enable = vm.Peripherals[0].Registers.Single(register => "GPIO_ENABLE" == register.Name);
            Assert.Equal(24, enable.Bits.Count);
            bool was = enable.Bits.Single(bit => "GPIO3" == bit.Name).IsSet;
            enable.Bits.Single(bit => "GPIO3" == bit.Name).InvertCommand.Execute(null);
            Assert.Equal(!was, enable.Bits.Single(bit => "GPIO3" == bit.Name).IsSet);
            vm.Peripherals.Single(peripheral => peripheral.Name.StartsWith("LED PWM", StringComparison.Ordinal)).IsOpen = true;
            vm.Help.Show("add");
            Assert.False(vm.Help.HasFlags);
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-c3-registers");
            vm.SelectedTab = 2;
            Expand(window, false, "Cpu", "Peripherals");
            Expand(window, true, "Memory", "Stack", "Scope", "Serial");
            Gui.Screenshot(window, "ucsim-c3-memory");
            Expand(window, true, "Cpu", "Peripherals");
            Expand(window, false, "Memory", "Stack", "Scope", "Serial");
            Assert.True(vm.SelectProcessor("hc11"));
            Assert.Equal(("CCR", "C000", 40.0), (vm.FlagsName, vm.MemoryAddressText, vm.MemoryAddressWidth));
        });
    }

    [Fact(DisplayName = "uCSim: the RP2040 is chosen in the selector; its sample assembles, runs, and steps back, with xPSR's flags, its memories, its registers' bits, and the setting that holds the peripherals in reset")]
    public void Rp2040()
    {
        Gui.Run((window, vm) =>
        {
            Assert.False(vm.HasResetsOption);
            Assert.True(vm.SelectProcessor("cortex-m0plus"));
            Assert.Contains("hardware/regs/sio.h", vm.SourceText);
            Assert.Contains("uCSim (RP2040 (Cortex-M0+))", vm.WindowTitle);
            Assert.False(vm.HasKeypadAndDisplay || vm.HasStrictSyntaxOption);
            Assert.True(vm.HasResetsOption);
            Assert.Equal("xPSR", vm.FlagsName);
            Assert.EndsWith("At 125 MHz, one cycle is 8 ns.", vm.CyclesTip);
            Assert.Equal(["N", "Z", "C", "V"], vm.Flags.Select(flag => flag.Name));
            Assert.Equal(["GPIO15"], vm.InterruptLines.Select(line => line.Name));
            Assert.Equal("20000000", vm.MemoryAddressText);
            Assert.Equal(("GPIO15", "GPIO0"), (vm.ScopePinNames[vm.ScopeChannels[0].PinIndex], vm.ScopePinNames[vm.ScopeChannels[1].PinIndex]));
            vm.AssembleCommand.Execute(null);
            Assert.StartsWith("Assembled ", vm.StatusText);
            Assert.Contains("Program starts at 0x10000200", vm.StatusText);
            Assert.Equal("0x20042000", vm.Registers.Single(register => "sp" == register.Name).Text);
            Assert.DoesNotContain(vm.Help.Results, result => result.Contains("Wookie") || result.Contains("LDAA"));
            vm.ShowCycles = true;
            Assert.Contains(vm.Listing, row => row.Text.Contains("main:") && row.Display.Contains('~'));
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-rp2040-assembled");
            for (int step = 0; 12 > step; ++step) vm.StepCommand.Execute(null);
            string[] Values() => vm.Registers.Select(register => register.Text).ToArray();
            var after = Values();
            vm.StepBackCommand.Execute(null);
            vm.StepCommand.Execute(null);
            Assert.Equal(after, Values());
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-rp2040-stepping");

            // A flag's button changes xPSR.
            var negative = vm.Flags.Single(flag => "N" == flag.Name);
            bool wasNegative = negative.IsSet;
            negative.IsSet = !wasNegative;
            Assert.Equal(!wasNegative, negative.IsSet);
            for (int step = 0; 2000 > step && !vm.StatusText.StartsWith("The program ended", StringComparison.Ordinal); ++step)
                vm.StepCommand.Execute(null);
            Assert.StartsWith("The program ended", vm.StatusText);

            // The memories are parts of one address space: Go shows the one an address is in.
            Assert.Equal(3, vm.MemorySpaceNames.Count());
            vm.MemoryAddressText = "0x10000200";
            vm.GoToMemoryCommand.Execute(null);
            Assert.Equal((1, "10000200"), (vm.MemorySpaceIndex, vm.MemoryRows[0].AddressText));
            vm.PokeAddressText = "20000104";
            vm.PokeValueText = "5A";
            vm.PokeCommand.Execute(null);
            Assert.Equal((0, "Memory 0x20000104 = 0x5A."), (vm.MemorySpaceIndex, vm.StatusText));
            vm.NewWatchAddress = "20000104";
            vm.NewWatchIsWord = true;
            vm.AddWatchCommand.Execute(null);
            Assert.Equal("0x0000005A", vm.Variables[^1].ValueText);

            // SIO's registers lie above 0x80000000.
            Assert.Contains(vm.Peripherals, peripheral => peripheral.IsOpen);
            var enable = vm.Peripherals.SelectMany(peripheral => peripheral.Registers).Single(register => "SIO_GPIO_OE" == register.Name);
            Assert.Contains("D0000020", enable.AddressText);
            Assert.Equal(32, enable.Bits.Count); // 30 pins, and 2 places without a bit
            var bit = enable.Bits.Single(candidate => "GPIO3" == candidate.Name);
            bool was = bit.IsSet;
            bit.InvertCommand.Execute(null);
            Assert.Equal(!was, enable.Bits.Single(candidate => "GPIO3" == candidate.Name).IsSet);
            vm.Peripherals.Single(peripheral => peripheral.Name.StartsWith("PWM", StringComparison.Ordinal)).IsOpen = true;
            vm.Help.Show("adds");
            Gui.Settle();
            Gui.Screenshot(window, "ucsim-rp2040-registers");
            vm.SelectedTab = 2;
            Expand(window, false, "Cpu", "Peripherals");
            Expand(window, true, "Memory", "Stack", "Scope", "Serial");
            Gui.Screenshot(window, "ucsim-rp2040-memory");
            Expand(window, true, "Cpu", "Peripherals");
            Expand(window, false, "Memory", "Stack", "Scope", "Serial");

            // With the peripherals held in reset, the sample stops at the first one it uses.
            vm.PeripheralsInReset = true;
            vm.AssembleCommand.Execute(null);
            for (int step = 0; 100 > step && !vm.StatusText.Contains("reset"); ++step) vm.StepCommand.Execute(null);
            Assert.Contains("reset", vm.StatusText);
            vm.PeripheralsInReset = false;
            Assert.True(vm.SelectProcessor("hc11"));
            Assert.Equal(("CCR", false), (vm.FlagsName, vm.HasResetsOption));
        });
    }
}
