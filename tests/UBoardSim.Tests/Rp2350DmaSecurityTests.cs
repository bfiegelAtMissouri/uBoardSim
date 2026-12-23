// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 10.6.2.2 (PIO), 10.7 and 12.6.6 (DMA security), and 12.6.7.1 (bus errors).

using UBoardSim.Arm;
using UBoardSim.Rp2040.Peripherals;
using UBoardSim.Rp2350;

namespace UBoardSim.Tests;

/// <summary>The security levels of the RP2350's DMA channels, interrupt lines, timers, and MPU regions, and the separation of its
/// PIO blocks. The expected values are the data sheet's, not measured ones.</summary>
public class Rp2350DmaSecurityTests
{
    const uint AccessControl = 0x4006_0000, Password = 0xACCE_0000, Set = 0x2000;
    const uint Channel = 0x40, InterruptEnable0 = 0x404, InterruptStatus0 = 0x40C, InterruptBlock = 0x10, MultipleTrigger = 0x450,
        SniffControl = 0x454, SniffData = 0x458, ChannelSecurity = 0x480, InterruptSecurity = 0x4C0, MiscellaneousSecurity = 0x4D0, MpuControl = 0x500,
        MpuBase0 = 0x504, MpuLimit0 = 0x508, RawInterrupts = 0x400, Abort = 0x464, Timer0 = 0x440;
    const uint DmaBase = 0x5000_0000;
    const uint Enable = 1, WordSize = 2u << 2, IncrementWrite = 1u << 6, Permanent = 0x3Fu << 17, SniffEnable = 1u << 25,
        ReadError = 1u << 30, WriteError = 1u << 29;
    const uint Source = 0x2000_0000, Target = 0x2001_0000;
    const uint Privileged = 1, SecureLevel = 2, LockLevel = 4;

    readonly Rp2350Chip chip = new();
    readonly CoreBus secure, secureUser, nonSecure, unprivileged;

    Dma Dma => chip.Peripherals.Dma;

    public Rp2350DmaSecurityTests()
    {
        secure = View(false, true);
        secureUser = View(false, false);
        nonSecure = View(true, true);
        unprivileged = View(true, false);
        secure.Write32(0x4002_0000, 0);                     // RESETS: everything out of reset
        secure.Write32(AccessControl + 0x44, Password | 0xFF); // the DMA's registers for every state
    }

    CoreBus View(bool ofNonSecure, bool privileged)
    {
        var view = new CoreBus(chip.Bus, 0);
        view.SetSecurity(ofNonSecure, privileged);
        return view;
    }

    static void Refused(Action access) => Assert.Throws<ArmBusException>(access);

    static uint Chain(uint channel) => channel << 13;

    static uint Request(uint dreq) => dreq << 17;

    void SetLevel(uint channel, uint level) => secure.Write32(DmaBase + ChannelSecurity + 4 * channel, level);

    void Start(CoreBus bus, uint channel, uint read, uint write, uint count, uint control)
    {
        uint registers = DmaBase + Channel * channel;
        bus.Write32(registers, read);
        bus.Write32(registers + 4, write);
        bus.Write32(registers + 8, count);
        bus.Write32(registers + 0xC, control);
    }

    uint Control(uint channel) => secure.Read32(DmaBase + Channel * channel + 0xC);

    [Fact(DisplayName = "RP2350 DMA security: a channel's registers answer its level and above, and its first register write locks SECCFG_CH")]
    public void ChannelRegisters()
    {
        Assert.Equal(SecureLevel | Privileged, secure.Read32(DmaBase + ChannelSecurity));
        Refused(() => nonSecure.Read32(DmaBase));
        Refused(() => secureUser.Write32(DmaBase, 0));
        SetLevel(1, SecureLevel);
        secureUser.Read32(DmaBase + Channel);
        Refused(() => nonSecure.Read32(DmaBase + Channel));
        SetLevel(2, Privileged);
        nonSecure.Read32(DmaBase + 2 * Channel);
        secure.Read32(DmaBase + 2 * Channel);
        Refused(() => unprivileged.Read32(DmaBase + 2 * Channel));

        // The Non-secure state passes its channel on to unprivileged code, and changes no Secure one.
        nonSecure.Write32(DmaBase + ChannelSecurity + 8, SecureLevel | LockLevel);
        nonSecure.Write32(DmaBase + ChannelSecurity, 0);
        Assert.Equal(0u, secure.Read32(DmaBase + ChannelSecurity + 8));
        Assert.Equal(3u, secure.Read32(DmaBase + ChannelSecurity));
        Refused(() => unprivileged.Write32(DmaBase + ChannelSecurity + 8, 0));
        unprivileged.Write32(DmaBase + 2 * Channel, Source);
        Assert.Equal(LockLevel, secure.Read32(DmaBase + ChannelSecurity + 8));
        SetLevel(2, 3);
        Assert.Equal(LockLevel, secure.Read32(DmaBase + ChannelSecurity + 8));
        secure.Write32(0x4002_0000, 1u << 2);               // the block's reset unlocks
        secure.Write32(0x4002_0000, 0);
        Assert.Equal(3u, secure.Read32(DmaBase + ChannelSecurity + 8));
    }

    [Fact(DisplayName = "RP2350 DMA security: a channel's transfers carry its level to ACCESSCTRL")]
    public void TransferLevels()
    {
        const uint sram8 = 0x2008_0000;
        secure.Write32(AccessControl + 0x3C, Password | 0xFC);
        secure.Write32(sram8, 1234);
        SetLevel(1, Privileged);
        const uint control = Enable | WordSize | Permanent;
        Start(secure, 0, sram8, Target, 1, control | Chain(0));
        Start(nonSecure, 1, sram8, Target + 4, 1, control | Chain(1));
        Dma.Tick(100);
        Assert.Equal(1234u, secure.Read32(Target));
        Assert.Equal(0u, Control(0) & (ReadError | WriteError));
        Assert.Equal(0u, secure.Read32(Target + 4));
        Assert.Equal(ReadError, Control(1) & (ReadError | WriteError));
    }

    [Fact(DisplayName = "RP2350 DMA: a channel with an error does not start again until the error is cleared")]
    public void ErrorHolds()
    {
        const uint control = Enable | WordSize | Permanent;
        secure.Write32(Source, 77);
        Start(secure, 0, 0x3000_0000, Target, 1, control);
        Dma.Tick(20);
        Assert.Equal(ReadError, Control(0) & (ReadError | WriteError));
        secure.Write32(DmaBase, Source);
        secure.Write32(DmaBase + MultipleTrigger, 1);
        Dma.Tick(20);
        Assert.Equal(0u, secure.Read32(Target));
        secure.Write32(DmaBase + 0xC, control | ReadError);
        Dma.Tick(20);
        Assert.Equal(77u, secure.Read32(Target));
    }

    [Fact(DisplayName = "RP2350 DMA security: channels chain only to channels of their level or below, and MULTI_CHAN_TRIGGER and CHAN_ABORT reach those of the access's")]
    public void ChainsAndTriggers()
    {
        const uint control = Enable | WordSize | Permanent;
        secure.Write32(Source, 5);
        SetLevel(1, Privileged);
        Start(secure, 2, Source, Target + 8, 1, control | Chain(2));
        Dma.Tick(20);
        secure.Write32(Target + 8, 0);
        // Channel 1, Non-secure, chains to the Secure channel 2, which does not start.
        Start(nonSecure, 1, Source, Target + 4, 1, control | Chain(2));
        Dma.Tick(20);
        Assert.Equal(5u, secure.Read32(Target + 4));
        Assert.Equal(0u, secure.Read32(Target + 8));
        // Channel 3, Secure, chains to channel 1.
        secure.Write32(Target + 4, 0);
        Start(secure, 3, Source, Target + 12, 1, control | Chain(1));
        Dma.Tick(20);
        Assert.Equal(5u, secure.Read32(Target + 12));
        Assert.Equal(5u, secure.Read32(Target + 4));

        secure.Write32(Target + 4, 0);
        secure.Write32(Target + 8, 0);
        nonSecure.Write32(DmaBase + MultipleTrigger, 6);
        Dma.Tick(20);
        Assert.Equal(5u, secure.Read32(Target + 4));
        Assert.Equal(0u, secure.Read32(Target + 8));

        Start(secure, 2, Source, Target, 5, WordSize | Enable | Chain(2) | Request(0));
        nonSecure.Write32(DmaBase + Abort, 6);
        Assert.True(Dma.Busy(2));
        secure.Write32(DmaBase + Abort, 6);
        Assert.False(Dma.Busy(2));
    }

    [Fact(DisplayName = "RP2350 DMA security: an interrupt line reports the channels of its level and below, and INTR those of each access's")]
    public void InterruptLevels()
    {
        const uint line1 = InterruptBlock;
        SetLevel(1, Privileged);
        secure.Write32(DmaBase + InterruptSecurity + 4, Privileged);
        Refused(() => nonSecure.Read32(DmaBase + InterruptEnable0));
        secure.Write32(DmaBase + InterruptEnable0, 3);
        nonSecure.Write32(DmaBase + InterruptEnable0 + line1, 3);
        Start(secure, 0, Source, Target, 1, Enable | WordSize | Permanent);
        Dma.Tick(20);
        Assert.True(Dma.Interrupt(0));
        Assert.False(Dma.Interrupt(1));
        Assert.Equal(0u, nonSecure.Read32(DmaBase + RawInterrupts));
        Start(nonSecure, 1, Source, Target, 1, Enable | WordSize | Permanent | Chain(1));
        Dma.Tick(20);
        Assert.True(Dma.Interrupt(1));
        Assert.Equal(2u, nonSecure.Read32(DmaBase + InterruptStatus0 + line1));
        Assert.Equal(3u, secure.Read32(DmaBase + InterruptStatus0));
        nonSecure.Write32(DmaBase + RawInterrupts, 3);
        Assert.Equal(1u, secure.Read32(DmaBase + RawInterrupts));
        secure.Write32(DmaBase + InterruptStatus0, 1);
        Assert.Equal(0u, secure.Read32(DmaBase + RawInterrupts));
    }

    [Fact(DisplayName = "RP2350 DMA security: the MPU refuses a channel below the level of the lowest region with its address")]
    public void MemoryProtection()
    {
        Refused(() => secureUser.Read32(DmaBase + MpuControl));
        Refused(() => unprivileged.Read32(DmaBase + MpuControl));
        secure.Write32(Source, 9);
        secure.Write32(DmaBase + MpuBase0, Target | 0x1F);
        secure.Write32(DmaBase + MpuLimit0, Target + 0x20 | 5);    // Secure, two granules
        secure.Write32(DmaBase + MpuBase0 + 8, Target);
        secure.Write32(DmaBase + MpuLimit0 + 8, Target + 0x40 | 1); // hidden below region 0 but for its last granule
        Assert.Equal(Target, secure.Read32(DmaBase + MpuBase0));
        Assert.Equal(0u, nonSecure.Read32(DmaBase + MpuBase0));
        Assert.Equal(5u, nonSecure.Read32(DmaBase + MpuLimit0));
        Assert.Equal(Target, nonSecure.Read32(DmaBase + MpuBase0 + 8));
        nonSecure.Write32(DmaBase + MpuLimit0, 0);
        nonSecure.Write32(DmaBase + MpuLimit0 + 8, 3);
        Assert.Equal(Target + 0x20 | 5, secure.Read32(DmaBase + MpuLimit0));
        Assert.Equal(Target + 0x40 | 3, secure.Read32(DmaBase + MpuLimit0 + 8));
        secure.Write32(DmaBase + MpuControl, 8);
        Assert.Equal(3u, nonSecure.Read32(DmaBase + MpuLimit0 + 8));

        const uint control = Enable | WordSize | Permanent | IncrementWrite;
        SetLevel(1, Privileged);
        Start(nonSecure, 1, Source, Target + 0x3C, 1, control | Chain(1));
        Dma.Tick(20);
        Assert.Equal(WriteError, Control(1) & (ReadError | WriteError));
        Start(nonSecure, 1, Source, Target + 0x40, 1, control | Chain(1) | WriteError);
        Dma.Tick(20);
        Assert.Equal(9u, secure.Read32(Target + 0x40));
        Start(secure, 0, Source, Target + 0x3C, 1, control);
        Dma.Tick(20);
        Assert.Equal(9u, secure.Read32(Target + 0x3C));
        secure.Write32(DmaBase + MpuControl, 4);            // outside the regions, Secure
        Start(nonSecure, 1, Source, Target + 0x40, 1, control | Chain(1));
        Dma.Tick(20);
        Assert.Equal(ReadError, Control(1) & (ReadError | WriteError));
    }

    [Fact(DisplayName = "RP2350 DMA security: a channel sees the requests of peripherals and timers of its level, and the sniffer channels of its own")]
    public void RequestsAndSniffer()
    {
        const uint uart0Transmit = 28, timer0 = 0x3B, uart0Access = AccessControl + 0xA0, sniffChannel1 = 1u << 1, sum = 0xFu << 5;
        const uint control = Enable | WordSize;
        secure.Write32(Source, 3);
        secure.Write32(0x4007_0030, 0x101);                 // UARTCR: enabled, with the transmitter
        secure.Write32(0x4007_0048, 2);                     // UARTDMACR: requests for the transmitter
        SetLevel(1, Privileged);
        Start(nonSecure, 1, Source, Target, 1, control | Chain(1) | Request(uart0Transmit));
        Dma.Tick(20);
        Assert.True(Dma.Busy(1));                           // UART0 is Secure
        secure.Write32(uart0Access + Set, Password | 2);
        Dma.Tick(20);
        Assert.False(Dma.Busy(1));

        Refused(() => nonSecure.Read32(DmaBase + Timer0));
        secure.Write32(DmaBase + Timer0, 0x0001_0001);
        Start(nonSecure, 1, Source, Target, 1, control | Chain(1) | Request(timer0));
        Dma.Tick(200);
        Assert.True(Dma.Busy(1));
        secure.Write32(DmaBase + MiscellaneousSecurity, 0x3FF & ~(2u << 2) & ~2u);
        nonSecure.Read32(DmaBase + Timer0);
        Dma.Tick(200);
        Assert.False(Dma.Busy(1));

        // The sniffer, now Non-secure, sees channel 1 and not the Secure channel 0.
        nonSecure.Write32(DmaBase + SniffControl, 1 | sum);
        nonSecure.Write32(DmaBase + SniffData, 0);
        Start(secure, 0, Source, Target, 1, control | Permanent | SniffEnable);
        Dma.Tick(20);
        Assert.Equal(0u, secure.Read32(DmaBase + SniffData));
        nonSecure.Write32(DmaBase + SniffControl, 1 | sniffChannel1 | sum);
        Start(nonSecure, 1, Source, Target, 1, control | Permanent | SniffEnable | Chain(1));
        Dma.Tick(20);
        Assert.Equal(3u, secure.Read32(DmaBase + SniffData));
    }

    [Fact(DisplayName = "RP2350 PIO: a block of the Non-secure state reads its own pins only, and works only with others of that state")]
    public void PioSeparation()
    {
        const uint pio0 = 0x5020_0000, pio1 = 0x5030_0000, pio0Access = AccessControl + 0x4C, instruction = 0xD8, interrupts = 0x30, receive = 0x20;
        const uint inPins = 0x4000, push = 0x8020, interruptNext3 = 0xC01B, inputEnable = 0x40;
        for (uint pin = 2; 4 > pin; ++pin) secure.Write32(0x4003_8004 + 4 * pin, inputEnable);
        chip.Gpio.Drive(2, true);
        chip.Gpio.Drive(3, true);
        secure.Write32(AccessControl + 0xC, 1u << 3);
        uint Pins()
        {
            chip.Peripherals.Pio[0].Tick(10);
            secure.Write32(pio0 + instruction, inPins);
            secure.Write32(pio0 + instruction, push);
            return secure.Read32(pio0 + receive) & 0xC;
        }
        Assert.Equal(0xCu, Pins());
        secure.Write32(pio0 + instruction, interruptNext3);
        Assert.Equal(8u, secure.Read32(pio1 + interrupts));
        secure.Write32(pio1 + interrupts, 8);

        secure.Write32(pio0Access + Set, Password | 2);
        Assert.Equal(8u, Pins());
        secure.Write32(pio0 + instruction, interruptNext3);
        Assert.Equal(0u, secure.Read32(pio1 + interrupts));
        const uint enableNext = 1u << 24 | 1u << 20;   // NEXTPREV_SM_ENABLE and NEXT_PIO_MASK's machine 0
        secure.Write32(pio0, enableNext);
        Assert.Equal(0u, secure.Read32(pio1) & 1);
        secure.Write32(pio0Access + 4 + Set, Password | 2);
        secure.Write32(pio0, enableNext);
        Assert.Equal(1u, secure.Read32(pio1) & 1);
        secure.Write32(pio0 + instruction, interruptNext3);
        Assert.Equal(8u, secure.Read32(pio1 + interrupts));
    }

    [Fact(DisplayName = "RP2350 DMA errata E5 and E8: an aborted channel, and one started with no transfers, chains only if it was the last to write")]
    public void ChainWithoutWrite()
    {
        const uint control = Enable | WordSize | Permanent;
        secure.Write32(Source, 5);

        // No channel has written: a start with a count of 0 completes, with its interrupt, and does not chain.
        secure.Write32(DmaBase + 2 * Channel, Source);
        secure.Write32(DmaBase + 2 * Channel + 4, Target + 8);
        secure.Write32(DmaBase + 2 * Channel + 8, 1);
        secure.Write32(DmaBase + 2 * Channel + 0x10, control | Chain(2));        // AL1_CTRL, which starts nothing
        Start(secure, 1, Source, Target + 4, 0, control | Chain(2));
        Dma.Tick(20);
        Assert.Equal(2u, secure.Read32(DmaBase + RawInterrupts));
        Assert.Equal(0u, secure.Read32(Target + 8));

        // Channel 1 writes, which chains; channel 2 is then the last writer, so channel 1's empty start does not chain.
        Start(secure, 1, Source, Target + 4, 1, control | Chain(2));
        Dma.Tick(20);
        Assert.Equal(5u, secure.Read32(Target + 8));
        secure.Write32(Target + 8, 0);
        Start(secure, 1, Source, Target + 4, 0, control | Chain(2));
        Dma.Tick(20);
        Assert.Equal(0u, secure.Read32(Target + 8));

        // Channel 1 is the last writer: its empty start chains.
        Start(secure, 1, Source, Target + 4, 1, control | Chain(1));
        Dma.Tick(20);
        Start(secure, 1, Source, Target + 4, 0, control | Chain(2));
        Dma.Tick(20);
        Assert.Equal(5u, secure.Read32(Target + 8));

        // An abort of a channel that waits for its request: chained only when it wrote last. Channel 2 wrote last now.
        secure.Write32(Target + 8, 0);
        Start(secure, 1, Source, Target + 4, 5, Enable | WordSize | Chain(2) | Request(0));
        secure.Write32(DmaBase + Abort, 2);
        Dma.Tick(20);
        Assert.Equal(0u, secure.Read32(Target + 8));
        Start(secure, 1, Source, Target + 4, 1, control | Chain(1));
        Dma.Tick(20);
        Start(secure, 1, Source, Target + 4, 5, Enable | WordSize | Chain(2) | Request(0));
        secure.Write32(DmaBase + Abort, 2);
        Dma.Tick(20);
        Assert.Equal(5u, secure.Read32(Target + 8));
    }
}
