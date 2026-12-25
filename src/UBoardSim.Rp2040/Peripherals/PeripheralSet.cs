// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// What is connected to a chip's peripherals from outside: the devices on each SPI bus, each I2C bus, and the ADC's
/// input voltages and temperature. It outlives the peripherals, which a chip reset or a RESETS write rebuilds.
/// </summary>
public sealed class PeripheralConnections(int adcInputs)
{
    public List<ISpiDevice>[] Spi { get; } = [[], []];
    public I2cBus[] I2c { get; } = [new(), new()];
    public double?[] AdcVoltages { get; } = new double?[adcInputs];
    public double TemperatureCelsius { get; set; } = 27;

    /// <summary>The terminal at each UART's RX pin, whose characters come by <see cref="Uart.Receive"/>.</summary>
    public SerialTerminal[] SerialTerminals { get; } = new SerialTerminal[2];

    /// <summary>The computer at the other end of the USB cable.</summary>
    public UsbHost UsbHost { get; } = new();
}

/// <summary>Whether a terminal of the simulator stands at a UART's RX pin: none, one that holds the pin high while nothing in the
/// circuit drives it, or one that takes the pin's place whatever drives it.</summary>
public enum SerialTerminal { None, AtFreePin, InsteadOfPin }

/// <summary>A block that one chip has beyond the shared set, and that takes turns with it.</summary>
public interface IChipBlock
{
    /// <summary>Whether the block is doing something that the cores sleeping through would delay.</summary>
    bool Active { get; }

    /// <summary>The most cycles of clk_sys that the blocks may run at a time for this one, given whether a PIO block runs
    /// (and may read its pins) and whether a DMA channel is paced by a FIFO.</summary>
    ulong TurnCycles(bool pioRunning, bool dmaPaced);

    /// <summary>Runs the block for <paramref name="cycles"/> cycles of clk_sys from cycle <paramref name="firstCycle"/>.
    /// </summary>
    void Tick(ulong cycles, ulong firstCycle);
}

/// <summary>
/// The peripherals both chips share in design: PWM, ADC, two SPI and two I2C controllers, DMA, and the PIO blocks.
/// Each sits behind a fixed bus slot, so a block that is put into reset through RESETS is rebuilt in its reset state
/// without remapping. The set routes GPIO function outputs, DREQs, and time to them.
/// </summary>
public sealed class PeripheralSet
{
    /// <summary>The RESETS bits of the blocks: ADC, DMA, I2C0, I2C1, PIO0 to PIO2, PWM, SPI0, SPI1.</summary>
    public readonly record struct ResetBits(int Adc, int Dma, int I2c0, int I2c1, int Pio0, int Pwm, int Spi0, int Spi1,
        int Usb);

    public static readonly ResetBits Rp2040Resets = new(0, 2, 3, 4, 10, 14, 16, 17, 24);
    public static readonly ResetBits Rp2350Resets = new(0, 2, 4, 5, 11, 16, 18, 19, 28);

    readonly bool rp2350;
    readonly IPinBank pins;
    readonly IArmBus dmaBus;
    readonly BusArbiter arbiter;
    readonly ResetBits resetBits;
    readonly Uart[] uarts;
    readonly int adcBasePin;
    readonly byte[] usbRam;
    ulong peripheralRemainder, adcRemainder;

    /// <summary>The cycle of clk_sys (counted since power-on) up to which the blocks have run.</summary>
    ulong tickedCycle;

    /// <summary>The cycle of clk_sys the running core's present access is made in; null takes the cycle the blocks have run to.</summary>
    public Func<ulong>? CoreCycle { get; set; }

    ulong CoreTime() => CoreCycle?.Invoke() ?? tickedCycle;

    /// <summary>The cycle of clk_sys of the present register access, the DMA's or a core's.</summary>
    public ulong AccessCycle => Dma.AccessCycle ?? CoreTime();

    /// <summary>How many cycles the blocks run at a time while an SPI controller shifts and a PIO block runs, so the
    /// PIO block sees each SPI clock edge on a pin wired to it.</summary>
    const ulong PinTurnCycles = 1;

    /// <summary>How many cycles the blocks run at a time while a DMA channel moves data to or from a FIFO.</summary>
    const ulong FifoTurnCycles = 16;

    /// <summary>The turn while a DMA channel moves data to or from a FIFO: a quarter of the last one after a turn of a transfer
    /// each 4 cycles or more, so that a FIFO of 4 entries does not run dry between turns, and longer again when fewer move.
    /// A channel starts with turns of one cycle.</summary>
    ulong fifoTurn = FifoTurnCycles;
    bool fifoPaced;
    ulong countedTransfers;

    ulong NextFifoTurn()
    {
        ulong moved = Dma.LevelTransfers - countedTransfers;
        countedTransfers = Dma.LevelTransfers;
        fifoTurn = 4 * moved >= fifoTurn ? Math.Max(1, fifoTurn / 4) : Math.Min(FifoTurnCycles, 2 * fifoTurn);
        return fifoTurn;
    }

    /// <summary>How often a UART's and another PWM slice's outputs change while a PWM slice takes its B pin as an input or
    /// the cores sleep.</summary>
    const ulong InputSampleCycles = 64;

    public PeripheralConnections Connections { get; }
    public Pwm Pwm { get; private set; } = null!;
    public Adc Adc { get; private set; } = null!;
    public Spi[] Spi { get; } = new Spi[2];
    public I2c[] I2c { get; } = new I2c[2];
    public Dma Dma { get; private set; } = null!;
    public Pio[] Pio { get; }
    public UsbController Usb { get; private set; } = null!;

    public PeripheralSet(bool rp2350, IPinBank pins, IArmBus dmaBus, Uart[] uarts, PeripheralConnections connections,
        byte[] usbRam, BusArbiter arbiter, int adcBasePin = 26)
    {
        this.arbiter = arbiter;
        this.usbRam = usbRam;
        this.rp2350 = rp2350;
        this.pins = pins;
        this.dmaBus = dmaBus;
        this.uarts = uarts;
        this.adcBasePin = adcBasePin;
        Connections = connections;
        resetBits = rp2350 ? Rp2350Resets : Rp2040Resets;
        Pio = new Pio[rp2350 ? 3 : 2];
        Rebuild(0xFFFF_FFFF);
    }

    /// <summary>Rebuilds the blocks whose RESETS bits are set in <paramref name="blocks"/>.</summary>
    public void Rebuild(uint blocks)
    {
        bool Has(int bit) => 0 != (blocks & (1u << bit));
        if (Has(resetBits.Dma)) Dma = new Dma(dmaBus, rp2350, arbiter) { DreqLevel = DreqLevel, DreqLevelNeeded = DreqLevelNeeded, CoreCycle = CoreTime, DreqCycle = dreq => ChipDreqCycle?.Invoke(dreq) ?? 0 };
        if (Has(resetBits.Pwm))
        {
            if (null != Pwm) pins.Watch(Pwm, 0, () => { });
            Pwm = new Pwm(pins, rp2350) { Dreq = Dma, Cycle = () => AccessCycle };
        }
        if (Has(resetBits.Adc))
            Adc = new Adc(pins, rp2350, adcBasePin, Connections.AdcVoltages.Length, Connections.AdcVoltages)
            {
                TemperatureCelsius = Connections.TemperatureCelsius,
            };
        for (int i = 0; 2 > i; ++i)
        {
            if (!Has(0 == i ? resetBits.Spi0 : resetBits.Spi1)) continue;
            if (null != Spi[i]) pins.Watch(Spi[i], 0, () => { });
            Spi[i] = new Spi(i, rp2350, Connections.Spi[i], pins);
        }
        for (int i = 0; 2 > i; ++i)
        {
            if (!Has(0 == i ? resetBits.I2c0 : resetBits.I2c1)) continue;
            if (null != I2c[i])
            {
                I2c[i].Bus = new I2cBus();
                pins.Watch(I2c[i], 0, () => { });
            }
            I2c[i] = new I2c(i, rp2350, pins) { Bus = Connections.I2c[i] };
        }
        bool pioRebuilt = false;
        for (int i = 0; Pio.Length > i; ++i)
        {
            if (!Has(resetBits.Pio0 + i)) continue;
            Pio[i] = new Pio(i, pins, rp2350);
            pioRebuilt = true;
        }
        if (pioRebuilt)
            for (int i = 0; Pio.Length > i; ++i)
            {
                Pio[i].Previous = Pio[(i + Pio.Length - 1) % Pio.Length];
                Pio[i].Next = Pio[(i + 1) % Pio.Length];
            }
        if (pioRebuilt) ApplyPioPermissions();
        if (Has(resetBits.Dma)) Pwm.Dreq = Dma;
        if (Has(resetBits.Usb))
        {
            Usb = new UsbController(usbRam, rp2350);
            Connections.UsbHost.Attach(Usb);
        }
        pins.Update();
    }

    /// <summary>Takes the I2C controllers' target ports off the shared buses, before a chip reset replaces the set.
    /// </summary>
    public void Detach()
    {
        foreach (var i2c in I2c) i2c.Bus = new I2cBus();
    }

    /// <summary>The device slots to map on the bus.</summary>
    public IRpDevice PwmSlot => new Slot(() => Pwm);
    public IRpDevice AdcSlot => new Slot(() => Adc);
    public IRpDevice DmaSlot => rp2350 ? new DmaPort(this) : new Slot(() => Dma);
    public IRpDevice SpiSlot(int index) => new Slot(() => Spi[index]);
    public IRpDevice I2cSlot(int index) => new Slot(() => I2c[index]);
    public IRpDevice PioSlot(int index) => new Slot(() => Pio[index]);
    public IRpDevice UsbSlot => new Slot(() => Usb);

    sealed class Slot(Func<IRpDevice> device) : IRpAtomicDevice, IRpReadEffects
    {
        public void WriteAtomic(uint offset, uint value, int alias)
        {
            var target = device();
            if (target is IRpAtomicDevice atomic)
            {
                atomic.WriteAtomic(offset, value, alias);
                return;
            }
            if (0 == alias)
            {
                target.Write(offset, value);
                return;
            }
            uint current = target.Read(offset);
            target.Write(offset, 1 == alias ? current ^ value : 2 == alias ? current | value : current & ~value);
        }

        public bool ReadHasEffects(uint offset) => device() is not IRpReadEffects effects || effects.ReadHasEffects(offset);
        public uint Read(uint offset) => device().Read(offset);
        public void Write(uint offset, uint value) => device().Write(offset, value);
    }

    /// <summary>The RP2350's DMA, which takes the security level of each access.</summary>
    sealed class DmaPort(PeripheralSet peripherals) : ISecurityLevelDevice, IRpReadEffects
    {
        public bool ReadHasEffects(uint offset) => peripherals.Dma.ReadHasEffects(offset);
        public uint Read(uint offset) => peripherals.Dma.Read(offset);
        public void Write(uint offset, uint value) => peripherals.Dma.Write(offset, value);
        public bool Refuses(uint offset, int level, bool write) => peripherals.Dma.Refuses(offset, level, write);
        public uint Read(uint offset, int level) => peripherals.Dma.Read(offset, level);
        public void WriteAtomic(uint offset, uint value, int alias, int level) => peripherals.Dma.WriteAtomic(offset, value, alias, level);
    }

    /// <summary>The RP2350's access permissions as the blocks take them: the least security level of a DMA channel that sees a
    /// DREQ, whether the Non-secure state may use a PIO block, and the pins it reaches.</summary>
    public readonly record struct Permissions(Func<int, int> DreqLevelNeeded, Func<int, bool> PioIsNonSecure, ulong NonSecurePins);

    Permissions? permissions;

    /// <summary>Takes the RP2350's access permissions, which the DMA's requests and the PIO blocks follow.</summary>
    public void ApplyPermissions(Permissions value)
    {
        permissions = value;
        Dma.PermissionsChanged();
        ApplyPioPermissions();
    }

    void ApplyPioPermissions()
    {
        if (permissions is not { } given) return;
        for (int i = 0; Pio.Length > i; ++i) Pio[i].SetSecurity(given.PioIsNonSecure(i), given.NonSecurePins);
    }

    int DreqLevelNeeded(int dreq) => permissions?.DreqLevelNeeded(dreq) ?? 0;

    /// <summary>The output of a pin whose function is one of these peripherals', or null.</summary>
    public (bool Output, bool Enable)? FunctionOutput(int pin, uint function)
    {
        switch (function)
        {
            case 2:
                var uart = uarts[((pin + 4) >> 3) & 1];
                return (pin & 3) switch { 0 => (uart.TxLine, true), 3 => (uart.RtsLine, true), _ => (false, false) };
            case 11 when rp2350:
                if (2 != (pin & 3)) return (false, false);
                return (uarts[((pin + 2) >> 3) & 1].TxLine, true);
            case Peripherals.Spi.Function: return Spi[(pin >> 3) & 1].Output(pin);
            case Peripherals.I2c.Function: return I2c[(pin >> 1) & 1].Output(pin);
            case Peripherals.Pwm.Function: return Pwm.Output(pin);
            case >= 6 and <= 8:
                int block = (int)function - 6;
                return Pio.Length > block ? Pio[block].Output(pin) : null;
            default: return null;
        }
    }

    /// <summary>The RP2350's HSTX; null for a chip without it.</summary>
    public IChipBlock? ChipBlock { get; set; }

    /// <summary>The level DREQs of blocks outside the set (the RP2350's SHA-256), by DREQ number.</summary>
    public Func<int, bool>? ChipDreqLevel { get; set; }

    /// <summary>The cycle of clk_sys in which one of those DREQs will be asserted, where that is known; else 0.</summary>
    public Func<int, ulong>? ChipDreqCycle { get; set; }

    /// <summary>Whether the level DREQ <paramref name="dreq"/> is asserted.</summary>
    public bool DreqLevel(int dreq)
    {
        int pioDreqs = 8 * Pio.Length;
        if (pioDreqs > dreq)
        {
            var pio = Pio[dreq / 8];
            int sm = dreq % 4;
            return 4 > dreq % 8 ? pio.TransmitDreqReady(sm) : pio.ReceiveDreqReady(sm);
        }
        int local = dreq - pioDreqs;
        switch (local)
        {
            case 0: return Spi[0].TransmitDreqReady;
            case 1: return Spi[0].ReceiveDreqReady;
            case 2: return Spi[1].TransmitDreqReady;
            case 3: return Spi[1].ReceiveDreqReady;
            case 4: return uarts[0].TransmitDreqReady;
            case 5: return uarts[0].ReceiveDreqReady;
            case 6: return uarts[1].TransmitDreqReady;
            case 7: return uarts[1].ReceiveDreqReady;
        }
        int afterPwm = local - 8 - Pwm.Slices;
        return afterPwm switch
        {
            0 => I2c[0].TransmitDreqReady,
            1 => I2c[0].ReceiveDreqReady,
            2 => I2c[1].TransmitDreqReady,
            3 => I2c[1].ReceiveDreqReady,
            4 => Adc.DreqReady,
            _ => ChipDreqLevel?.Invoke(dreq) ?? false,
        };
    }

    /// <summary>Whether a peripheral is doing something that the cores sleeping through would delay: a DMA channel
    /// running, a PIO state machine enabled, an SPI or I2C transfer, a UART shifting a character out or in or timing one that waits,
    /// or an ADC conversion.</summary>
    public bool Active
    {
        get
        {
            if (Dma.Active || (ChipBlock?.Active ?? false)) return true;
            foreach (var pio in Pio)
                if (pio.Active) return true;
            foreach (var spi in Spi)
                if (spi.Busy || spi.TimingReceive) return true;
            foreach (var i2c in I2c)
                if (i2c.Busy || i2c.BusyOnWires) return true;
            foreach (var uart in uarts)
                if (uart.Active) return true;
            return Adc.Busy || Pwm.Busy || Pwm.SamplesInput || Connections.UsbHost.Busy;
        }
    }

    /// <summary>Runs the blocks from cycle <paramref name="stepStart"/>, or from where they stopped if that is later,
    /// up to cycle <paramref name="cycle"/> (cycles counted since power-on), ahead of the step that will cover these
    /// cycles, as <see cref="Tick"/> does.</summary>
    public void RunTo(ulong stepStart, ulong cycle, ulong systemHz, ulong peripheralHz, ulong adcHz, uint inReset)
    {
        if (cycle > stepStart) Tick(cycle - stepStart, systemHz, peripheralHz, adcHz, inReset, stepStart);
    }

    /// <summary>Advances the peripherals by <paramref name="systemCycles"/> cycles of clk_sys. clk_peri and clk_adc
    /// advance in proportion to their frequencies. While a DMA channel paced by a peripheral's FIFO runs, the blocks take
    /// turns 16 cycles at a time, so the channel keeps up with the block on the other side; while a PWM slice takes its B
    /// pin as an input, they take turns 64 cycles at a time, for the blocks whose outputs change only as a turn ends. Cycles that <see cref="RunTo"/> has already run are not run
    /// again.</summary>
    public void Tick(ulong systemCycles, ulong systemHz, ulong peripheralHz, ulong adcHz, uint inReset, ulong firstCycle)
    {
        ulong end = firstCycle + systemCycles;
        if (tickedCycle >= end) return;
        if (tickedCycle > firstCycle)
        {
            firstCycle = tickedCycle;
            systemCycles = end - firstCycle;
        }
        tickedCycle = end;
        if (0 == systemCycles || 0 == systemHz) return;
        if (0 == (inReset & (1u << resetBits.Usb))) Connections.UsbHost.Tick(systemCycles * 1e6 / systemHz);
        bool pioRunning = false;
        foreach (var pio in Pio)
            if (pio.Active) pioRunning = true;
        bool spiShifting = Spi[0].Busy || Spi[1].Busy;
        bool paced = Dma.PacedByFifo;
        if (paced && !fifoPaced) fifoTurn = 1;
        fifoPaced = paced;
        bool pinTurns = spiShifting && pioRunning;
        ulong freeTurn = Pwm.SamplesInput || uarts[0].Active || uarts[1].Active || I2c[0].BusyOnWires || I2c[1].BusyOnWires ? InputSampleCycles : systemCycles;
        ulong chunk = pinTurns ? PinTurnCycles : paced ? fifoTurn : freeTurn;
        ulong cycles;
        for (ulong done = 0; systemCycles > done; done += cycles)
        {
            cycles = Math.Min(chunk, systemCycles - done);
            if (ChipBlock is { } block) cycles = Math.Min(cycles, block.TurnCycles(pioRunning, Dma.PacedByFifo));
            pins.CycleCount = firstCycle + done;
            for (int i = 0; Pio.Length > i; ++i)
                if (0 == (inReset & (1u << (resetBits.Pio0 + i)))) Pio[i].Tick(cycles, firstCycle + done);
            ChipBlock?.Tick(cycles, firstCycle + done);
            pins.CycleCount = firstCycle + done + cycles;
            if (0 == (inReset & (1u << resetBits.Dma))) Dma.RunTo(firstCycle + done + cycles);
            UInt128 peripheralTotal = (UInt128)cycles * peripheralHz + peripheralRemainder;
            ulong peripheralCycles = (ulong)(peripheralTotal / systemHz);
            peripheralRemainder = (ulong)(peripheralTotal % systemHz);
            bool uartEdges = false;
            double ratio = 0 == peripheralHz ? 1 : (double)systemHz / peripheralHz;
            foreach (var uart in uarts)
                if (uart.Tick(peripheralCycles, ratio)) uartEdges = true;
            if (uartEdges) pins.Update();
            if (0 == (inReset & (1u << resetBits.Spi0))) Spi[0].Tick(peripheralCycles, firstCycle + done, ratio);
            if (0 == (inReset & (1u << resetBits.Spi1))) Spi[1].Tick(peripheralCycles, firstCycle + done, ratio);
            I2c[0].SystemHz = I2c[1].SystemHz = systemHz;
            if (0 == (inReset & (1u << resetBits.I2c0))) I2c[0].Tick(cycles, firstCycle + done);
            if (0 == (inReset & (1u << resetBits.I2c1))) I2c[1].Tick(cycles, firstCycle + done);
            if (0 == (inReset & (1u << resetBits.Pwm))) Pwm.Tick(cycles, firstCycle + done);
            UInt128 adcTotal = (UInt128)cycles * adcHz + adcRemainder;
            ulong adcCycles = (ulong)(adcTotal / systemHz);
            adcRemainder = (ulong)(adcTotal % systemHz);
            if (0 == (inReset & (1u << resetBits.Adc))) Adc.Tick(adcCycles);
            if (!pinTurns) chunk = Dma.PacedByFifo ? NextFifoTurn() : freeTurn;
        }
    }
}
