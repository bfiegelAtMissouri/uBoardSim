// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 3.1.3 (GPIO_HI), 9 (GPIO), and 10.6.1 (GPIO access control).

using UBoardSim.Rp2350;
using UBoardSim.Rp2350.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The RP2350's QSPI and USB pins as GPIOs: SIO's GPIO_HI registers, IO_QSPI, and PADS_QSPI. The expected values are the
/// data sheet's, not measured ones.</summary>
public class Rp2350QspiPinTests
{
    const uint AccessControl = 0x4006_0000, Password = 0xACCE_0000, Set = 0x2000, Clear = 0x3000;
    const uint Sio = 0xD000_0000, InputHigh = Sio + 0x08, OutputHigh = Sio + 0x14, OutputHighSet = Sio + 0x1C, EnableHigh = Sio + 0x34,
        EnableHighSet = Sio + 0x3C;
    const uint IoQspi = 0x4003_0000, PadsQspi = 0x4004_0000, SioFunction = 5;
    const uint Raw = IoQspi + 0x218, Core0Enable = IoQspi + 0x21C, Core0Force = IoQspi + 0x220, Core0Status = IoQspi + 0x224, Summary = IoQspi + 0x200;
    const int Sclk = 2, ChipSelect = 3, Data0 = 4;

    readonly Rp2350Chip chip = new();
    readonly CoreBus secure, nonSecure;

    public Rp2350QspiPinTests()
    {
        secure = View(false);
        nonSecure = View(true);
    }

    CoreBus View(bool ofNonSecure)
    {
        var view = new CoreBus(chip.Bus, 0);
        view.SetSecurity(ofNonSecure, true);
        return view;
    }

    static uint Control(int pin) => IoQspi + 8 * (uint)pin + 4;

    static uint SioBit(int pin) => 1u << (24 + pin);

    [Fact(DisplayName = "RP2350 QSPI pins: CSn is high unless BOOTSEL is held, and SD0 to SD3 rest at their pads' pulls")]
    public void InputsAtReset()
    {
        Assert.Equal(SioBit(ChipSelect) | SioBit(Data0 + 2) | SioBit(Data0 + 3), secure.Read32(InputHigh));
        chip.QspiPins.BootselPressed = true;
        Assert.Equal(0u, secure.Read32(InputHigh) & SioBit(ChipSelect));
        secure.Write32(PadsQspi + 0x0C, 0x5A | 8);          // SD1 pulled up
        Assert.NotEqual(0u, secure.Read32(InputHigh) & SioBit(Data0 + 1));
        chip.Reset();
        secure.Write32(PadsQspi, 0);
        Assert.Equal(0u, chip.QspiBank.InputBits & SioBit(ChipSelect));
    }

    [Fact(DisplayName = "RP2350 QSPI pins: SIO's GPIO_HI registers hold bits 24 to 31 and drive the pins that select SIO, once their pads are out of isolation")]
    public void SioDrivesPins()
    {
        secure.Write32(OutputHighSet, uint.MaxValue);
        Assert.Equal(0xFF00_FFFFu, secure.Read32(OutputHigh));
        secure.Write32(EnableHighSet, SioBit(Data0));
        Assert.Equal(SioBit(Data0), secure.Read32(EnableHigh));
        secure.Write32(Control(Data0), SioFunction);
        Assert.Equal(0u, secure.Read32(InputHigh) & SioBit(Data0));
        secure.Write32(PadsQspi + 0x08, 0x56);              // SD0 without ISO
        Assert.NotEqual(0u, secure.Read32(InputHigh) & SioBit(Data0));
        secure.Write32(PadsQspi + 0x08, 0x156);             // isolated again: the pin keeps its output
        secure.Write32(OutputHigh, 0);
        Assert.NotEqual(0u, secure.Read32(InputHigh) & SioBit(Data0));
        secure.Write32(PadsQspi + 0x08, 0x56);
        Assert.Equal(0u, secure.Read32(InputHigh) & SioBit(Data0));

        secure.Write32(Control(Data0), SioFunction | 3u << 12); // OUTOVER high
        Assert.NotEqual(0u, secure.Read32(InputHigh) & SioBit(Data0));
        Assert.Equal(3u << 12 | SioFunction, secure.Read32(Control(Data0)));
        secure.Write32(PadsQspi + 0x08, 0x16);              // no input enable
        Assert.Equal(0u, secure.Read32(InputHigh) & SioBit(Data0));
    }

    [Fact(DisplayName = "RP2350 QSPI pins: edges and levels raise IO_IRQ_QSPI, and those of the Non-secure state's pins IO_IRQ_QSPI_NS")]
    public void Interrupts()
    {
        const uint fallingEdge = 4u << (4 * ChipSelect), low = 1u << (4 * ChipSelect);
        secure.Write32(Core0Enable, fallingEdge);
        Assert.False(chip.QspiBank.Interrupt(0, false));
        chip.QspiPins.BootselPressed = true;
        Assert.True(chip.QspiBank.Interrupt(0, false));
        Assert.False(chip.QspiBank.Interrupt(1, false));
        Assert.Equal(fallingEdge | low, secure.Read32(Raw) & 0xF000);
        Assert.Equal(1u << ChipSelect, secure.Read32(Summary));
        Assert.Equal(0u, secure.Read32(Summary + 4));

        secure.Write32(AccessControl + 0x10, SioBit(ChipSelect));
        secure.Write32(AccessControl + 0x6C + Set, Password | 2);
        Assert.False(chip.QspiBank.Interrupt(0, false));
        Assert.True(chip.QspiBank.Interrupt(0, true));
        Assert.Equal(0u, nonSecure.Read32(Summary));
        Assert.Equal(1u << ChipSelect, nonSecure.Read32(Summary + 4));
        nonSecure.Write32(Raw, uint.MaxValue);
        Assert.False(chip.QspiBank.Interrupt(0, true));
        secure.Write32(Core0Force, 1);                      // the USB DP pin's, a Secure one
        Assert.True(chip.QspiBank.Interrupt(0, false));
        Assert.Equal(0u, nonSecure.Read32(Core0Status));
        nonSecure.Write32(Core0Force, 0);
        Assert.Equal(1u, secure.Read32(Core0Status));
    }

    [Fact(DisplayName = "RP2350 QSPI pins: GPIO_NSMASK1's bits 24 to 31 limit the Non-secure state's IO_QSPI, PADS_QSPI, and SIO registers")]
    public void NonSecureMasks()
    {
        const uint uart = 2, uart0Access = AccessControl + 0xA0;
        secure.Write32(AccessControl + 0x10, SioBit(Data0));
        secure.Write32(AccessControl + 0x6C + Set, Password | 2);
        secure.Write32(AccessControl + 0x74 + Set, Password | 2);
        nonSecure.Write32(Control(Data0), SioFunction);
        nonSecure.Write32(Control(Sclk), SioFunction);
        Assert.Equal(SioFunction, secure.Read32(Control(Data0)));
        Assert.Equal(0x1Fu, secure.Read32(Control(Sclk)));
        Assert.Equal(0u, nonSecure.Read32(Control(Sclk)));
        nonSecure.Write32(PadsQspi + 0x04, 0);
        nonSecure.Write32(PadsQspi + 0x08, 0x40);
        nonSecure.Write32(PadsQspi, 1);
        Assert.Equal(0x156u, secure.Read32(PadsQspi + 0x04));
        Assert.Equal(0x40u, secure.Read32(PadsQspi + 0x08));
        Assert.Equal(0u, secure.Read32(PadsQspi));
        nonSecure.Write32(OutputHighSet, uint.MaxValue);
        Assert.Equal(SioBit(Data0), secure.Read32(OutputHigh));

        nonSecure.Write32(Control(Data0), uart);            // UART0 is Secure
        Assert.Equal(0x1Fu, secure.Read32(Control(Data0)));
        secure.Write32(uart0Access + Set, Password | 2);
        nonSecure.Write32(Control(Data0), uart);
        Assert.Equal(uart, secure.Read32(Control(Data0)));
        secure.Write32(uart0Access + Clear, Password | 2);
        Assert.Equal(0x1Fu, secure.Read32(Control(Data0)));
    }

    [Fact(DisplayName = "RP2350 QSPI pins: the GPIO coprocessor reaches bits 56 to 63 of SIO's registers")]
    public void Coprocessor()
    {
        var unit = new GpioCoprocessor(chip.Gpio, chip.QspiBank);
        unit.Write(5, 0, 0, 0, 56 + Data0);                 // toggle of GPIO_OUT's bit 60
        Assert.Equal(SioBit(Data0), secure.Read32(OutputHigh));
        unit.Write64(0, 0, uint.MaxValue, uint.MaxValue);
        Assert.Equal(0xFF00_FFFFu, secure.Read32(OutputHigh));
        Assert.Equal(secure.Read32(InputHigh), unit.Read64(0, 8, false).High);
    }
}
