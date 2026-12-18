// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "Memory Programming":
// "Serial Downloading", the serial programming algorithm, the serial programming instruction set, the minimum wait
// delays, chip erase and EESAVE, and the lock bit protection modes; the same sections of the ATtiny25/45/85 (Atmel
// document 2586Q), ATtiny24A/44A/84A (8183F), ATtiny2313A/4313 (8246B), and ATmega640/1280/1281/2560/2561 (2549Q)
// datasheets, for their pins, page sizes, and wait delays.

using UBoardSim.Core.Boards;
using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>A chip's serial programming interface: its pins, page sizes, and minimum wait delays.</summary>
public sealed record AvrSerialProgrammingConfig
{
    /// <summary>MOSI (PDI), the serial data in.</summary>
    public required AvrPortPin Mosi { get; init; }

    /// <summary>MISO (PDO), the serial data out.</summary>
    public required AvrPortPin Miso { get; init; }

    /// <summary>SCK, the serial clock.</summary>
    public required AvrPortPin Sck { get; init; }

    /// <summary>The flash page size in words.</summary>
    public required int FlashPageWords { get; init; }

    /// <summary>The EEPROM page size in bytes.</summary>
    public int EepromPageBytes { get; init; } = 4;

    /// <summary>tWD_FLASH: the wait after writing a flash page.</summary>
    public double FlashSeconds { get; init; } = 4.5e-3;

    /// <summary>tWD_EEPROM: the wait after writing an EEPROM location or page.</summary>
    public double EepromSeconds { get; init; } = 3.6e-3;

    /// <summary>tWD_ERASE: the wait after a chip erase.</summary>
    public double EraseSeconds { get; init; } = 9.0e-3;

    /// <summary>tWD_FUSE: the wait after writing a fuse byte or the lock bits. Where the datasheet gives none (the
    /// ATmega328P family and the ATmega2560), tWD_FLASH stands in.</summary>
    public double FuseSeconds { get; init; } = 4.5e-3;

    /// <summary>The position of EESAVE in the high fuse byte: bit 3, or bit 6 on the ATtiny2313A/4313.</summary>
    public int EesaveBit { get; init; } = 3;
}

/// <summary>
/// Serial programming (SPI programming, ISP): with RESET held low, a programmer clocks four-byte instructions into
/// MOSI on SCK's rising edges and reads MISO, which the chip changes on SCK's falling edges. Programming Enable (0xAC
/// 0x53) must come first; until it does, the chip ignores the other instructions. Each byte the chip shifts out is the
/// byte it received before, except the fourth byte of a read, which is the data, so the third byte of Programming Enable
/// echoes 0x53. Supported: chip erase (which keeps the EEPROM with EESAVE programmed, and clears the lock bits), polling
/// RDY/BSY, the extended address, loading and writing flash and EEPROM pages, reading flash and EEPROM, writing EEPROM
/// bytes (with the serial mode's automatic erase), and reading and writing the fuses and lock bits, and reading the
/// signature and calibration bytes. Each write keeps the chip busy for its minimum wait delay. Lock bit mode 2 or 3
/// (LB1 programmed) stops flash, EEPROM, and fuse writes, and mode 3 (LB2 programmed too) makes the flash and EEPROM
/// read as 0xFF. SCK's high and low periods must be longer than 2 CPU clocks
/// (3 at 12 MHz and above); an edge after a shorter period is lost.
/// </summary>
public sealed class AvrSerialProgramming
{
    private const byte ProgrammingEnable1 = 0xAC, ProgrammingEnable2 = 0x53;

    private readonly AvrCpu cpu;
    private readonly AvrSerialProgrammingConfig config;
    private readonly AvrIoPort mosiPort, misoPort, sckPort;
    private readonly IEepromBackend eeprom;
    private readonly int eepromSize;
    private readonly ushort[] flashPage;
    private readonly byte?[] eepromPage;
    private readonly byte[] frame = new byte[4];

    private bool active, enabled;
    private int bitCount, byteIndex;
    private byte inByte, outByte;
    private int outBit;
    private long lastSckEdge;
    private int extendedAddress;
    private long busyUntil;

    /// <param name="cpu">The chip's CPU, for the flash and the cycle count.</param>
    /// <param name="config">The pins, page sizes, and wait delays.</param>
    /// <param name="ports">The chip's ports, by PORTx address.</param>
    /// <param name="eeprom">The EEPROM contents.</param>
    /// <param name="eepromSize">The EEPROM size in bytes.</param>
    /// <param name="fuses">The fuses and lock bits the chip starts with.</param>
    public AvrSerialProgramming(AvrCpu cpu, AvrSerialProgrammingConfig config,
        IReadOnlyDictionary<int, AvrIoPort> ports, IEepromBackend eeprom, int eepromSize, AvrFuses fuses)
    {
        this.cpu = cpu;
        this.config = config;
        mosiPort = ports[config.Mosi.Port];
        misoPort = ports[config.Miso.Port];
        sckPort = ports[config.Sck.Port];
        this.eeprom = eeprom;
        this.eepromSize = eepromSize;
        flashPage = new ushort[config.FlashPageWords];
        eepromPage = new byte?[config.EepromPageBytes];
        Fuses = fuses;
        sckPort.PinChanged += (bit, high) =>
        {
            if (config.Sck.Pin == bit)
            {
                SckChanged(high);
            }
        };
        ClearPages();
    }

    /// <summary>The CPU clock frequency now, in hertz, for the wait delays and SCK's minimum periods.</summary>
    public Func<double> ClockHz { get; init; } = () => 16e6;

    /// <summary>The fuse bytes and lock bits as programmed: the chip's own, then each write of this interface. The
    /// running chip keeps the fuses it started with.</summary>
    public AvrFuses Fuses { get; private set; }

    /// <summary>Raised when a write changes <see cref="Fuses"/> (a fuse byte or the lock bits).</summary>
    public event Action? FusesWritten;

    /// <summary>Raised when chip erase or a lock bit write changes the lock bits, with the new lock byte.</summary>
    public event Action<byte>? LockBitsWritten;

    /// <summary>True once a chip erase or a page write has changed the flash.</summary>
    public bool FlashWritten { get; private set; }

    /// <summary>True once a write has changed a fuse byte or the lock bits.</summary>
    public bool FusesChanged { get; private set; }

    /// <summary>True while RESET is held low, so the chip listens to the serial programming pins.</summary>
    public bool Active => active;

    /// <summary>True after Programming Enable, until RESET goes high.</summary>
    public bool Enabled => enabled;

    /// <summary>True while a write's minimum wait delay runs (RDY/BSY reads 1).</summary>
    public bool Busy => cpu.Cycles < busyUntil;

    /// <summary>
    /// Call when RESET goes low (true) or high (false) from outside. Low starts serial programming, out of step until
    /// Programming Enable, with MISO an output; high ends it and gives MISO back to its port.
    /// </summary>
    public void ResetPinChanged(bool low)
    {
        active = low;
        enabled = false;
        bitCount = 0;
        byteIndex = 0;
        outByte = 0;
        outBit = 7;
        extendedAddress = 0;
        lastSckEdge = cpu.Cycles;
        ClearPages();
        if (low)
        {
            misoPort.PeripheralOverridePin(config.Miso.Pin, true, false);
        }
        else
        {
            misoPort.PeripheralOverridePin(config.Miso.Pin, null, null);
        }
    }

    /// <summary>Gives MISO to serial programming again after a reset of the ports while RESET is low.</summary>
    public void ReapplyPins()
    {
        if (active)
        {
            misoPort.PeripheralOverridePin(config.Miso.Pin, true, 0 != (outByte & (1 << ((outBit + 1) & 7))));
        }
    }

    private void SckChanged(bool high)
    {
        if (!active)
        {
            return;
        }
        long minimum = 12e6 <= ClockHz() ? 4 : 3; // longer than 2 (or 3) CPU clocks, in whole cycles
        bool tooShort = cpu.Cycles - lastSckEdge < minimum;
        lastSckEdge = cpu.Cycles;
        if (tooShort)
        {
            return; // the high or low period was too short: the chip misses the edge that ends it
        }
        if (high)
        {
            inByte = (byte)((inByte << 1) | (mosiPort.PinLevel(config.Mosi.Pin) ? 1 : 0));
            if (8 == ++bitCount)
            {
                bitCount = 0;
                ByteReceived(inByte);
            }
            return;
        }
        misoPort.PeripheralOverridePin(config.Miso.Pin, true, 0 != (outByte & (1 << outBit)));
        outBit = (outBit + 7) & 7;
    }

    /// <summary>Handles a received byte and sets the byte to shift out next: the received byte, or a read's data.</summary>
    private void ByteReceived(byte value)
    {
        frame[byteIndex] = value;
        outByte = value;
        outBit = 7;
        if (2 == byteIndex)
        {
            if (!enabled && ProgrammingEnable1 == frame[0] && ProgrammingEnable2 == frame[1])
            {
                enabled = true;
            }
            if (enabled && ReadData() is { } data)
            {
                outByte = data;
            }
        }
        if (3 == ++byteIndex)
        {
            return;
        }
        if (4 == byteIndex)
        {
            byteIndex = 0;
            if (enabled)
            {
                Execute();
            }
        }
    }

    private int WordAddress => (extendedAddress << 16) | (frame[1] << 8) | frame[2];

    /// <summary>The data a read instruction shifts out in its fourth byte, known after its third; null for an
    /// instruction that reads nothing.</summary>
    private byte? ReadData()
    {
        switch (frame[0])
        {
            case 0xF0: // Poll RDY/BSY
                return (byte)(Busy ? 0x01 : 0x00);
            case 0x20: // Read program memory, low byte
            case 0x28: // high byte
            {
                if (ReadsLocked)
                {
                    return 0xFF;
                }
                int word = WordAddress % cpu.ProgramMemory.Length;
                ushort value = cpu.ProgramMemory[word];
                return 0x20 == frame[0] ? (byte)value : (byte)(value >> 8);
            }
            case 0xA0: // Read EEPROM
                return ReadsLocked ? (byte)0xFF : eeprom.ReadMemory(((frame[1] << 8) | frame[2]) % eepromSize);
            case 0x58 when 0x00 == frame[1]: // Read lock bits
                return Fuses.Lock;
            case 0x58 when 0x08 == frame[1]: // Read high fuse
                return Fuses.High;
            case 0x50 when 0x00 == frame[1]: // Read low fuse
                return Fuses.Low;
            case 0x50 when 0x08 == frame[1]: // Read extended fuse
                return Fuses.Extended;
            case 0x30: // Read signature byte
                return (frame[2] & 0x03) < Fuses.Signature.Count ? Fuses.Signature[frame[2] & 0x03] : (byte)0xFF;
            case 0x38: // Read calibration byte
                return Fuses.Calibration;
            default:
                return null;
        }
    }

    /// <summary>True when lock bit mode 2 or 3 (LB1 programmed) stops writes to the flash, EEPROM, and fuses.</summary>
    private bool WritesLocked => 0 == (Fuses.Lock & 0x01);

    /// <summary>True when lock bit mode 3 (LB2 programmed as well) makes the flash and EEPROM read as 0xFF, as an
    /// ATmega328P with lock bits 0xFC read back every byte (tools/measurements/g6_osccal).</summary>
    private bool ReadsLocked => 0 == (Fuses.Lock & 0x02);

    private void Execute()
    {
        byte data = frame[3];
        switch (frame[0])
        {
            case 0xAC when 0x80 == (frame[1] & 0xE0): // Chip erase
                Array.Fill(cpu.ProgramMemory, (ushort)0xFFFF);
                if (0 != (Fuses.High & (1 << config.EesaveBit))) // EESAVE unprogrammed: erase the EEPROM too
                {
                    for (int address = 0; eepromSize > address; ++address)
                    {
                        eeprom.EraseMemory(address);
                    }
                }
                FlashWritten = true;
                Fuses = Fuses with { Lock = 0xFF };
                FusesChanged = true;
                LockBitsWritten?.Invoke(0xFF);
                FusesWritten?.Invoke();
                StartWrite(config.EraseSeconds);
                break;
            case 0xAC when 0xE0 == frame[1]: // Write lock bits: bits can only be programmed
                Fuses = Fuses with { Lock = (byte)(Fuses.Lock & (data | 0xC0)) };
                FusesChanged = true;
                LockBitsWritten?.Invoke(Fuses.Lock);
                FusesWritten?.Invoke();
                StartWrite(config.FuseSeconds);
                break;
            case 0xAC when 0xA0 == frame[1] || 0xA8 == frame[1] || 0xA4 == frame[1]: // Write a fuse byte
                if (!WritesLocked)
                {
                    Fuses = frame[1] switch
                    {
                        0xA0 => Fuses with { Low = data },
                        0xA8 => Fuses with { High = data },
                        _ => Fuses with { Extended = data },
                    };
                    FusesChanged = true;
                    FusesWritten?.Invoke();
                }
                StartWrite(config.FuseSeconds);
                break;
            case 0x4D: // Load extended address
                extendedAddress = frame[2];
                break;
            case 0x40: // Load program memory page, low byte
                flashPage[frame[2] & (config.FlashPageWords - 1)] =
                    (ushort)((flashPage[frame[2] & (config.FlashPageWords - 1)] & 0xFF00) | data);
                break;
            case 0x48: // high byte
                flashPage[frame[2] & (config.FlashPageWords - 1)] =
                    (ushort)((flashPage[frame[2] & (config.FlashPageWords - 1)] & 0x00FF) | (data << 8));
                break;
            case 0x4C: // Write program memory page: programming can only clear bits
            {
                if (!WritesLocked)
                {
                    int start = (WordAddress & ~(config.FlashPageWords - 1)) % cpu.ProgramMemory.Length;
                    for (int word = 0; config.FlashPageWords > word; ++word)
                    {
                        cpu.ProgramMemory[start + word] &= flashPage[word];
                    }
                    FlashWritten = true;
                }
                Array.Fill(flashPage, (ushort)0xFFFF);
                StartWrite(config.FlashSeconds);
                break;
            }
            case 0xC0: // Write EEPROM byte, with the serial mode's automatic erase
                if (!WritesLocked)
                {
                    int address = ((frame[1] << 8) | frame[2]) % eepromSize;
                    eeprom.EraseMemory(address);
                    eeprom.WriteMemory(address, data);
                }
                StartWrite(config.EepromSeconds);
                break;
            case 0xC1: // Load EEPROM page
                eepromPage[frame[2] & (config.EepromPageBytes - 1)] = data;
                break;
            case 0xC2: // Write EEPROM page: the loaded bytes, each erased first
            {
                if (!WritesLocked)
                {
                    int start = ((frame[1] << 8) | frame[2]) & ~(config.EepromPageBytes - 1);
                    for (int offset = 0; config.EepromPageBytes > offset; ++offset)
                    {
                        if (eepromPage[offset] is { } value)
                        {
                            int address = (start + offset) % eepromSize;
                            eeprom.EraseMemory(address);
                            eeprom.WriteMemory(address, value);
                        }
                    }
                }
                Array.Fill(eepromPage, null);
                StartWrite(config.EepromSeconds);
                break;
            }
        }
    }

    private void StartWrite(double seconds) =>
        busyUntil = cpu.Cycles + (long)Math.Ceiling(seconds * ClockHz());

    private void ClearPages()
    {
        Array.Fill(flashPage, (ushort)0xFFFF);
        Array.Fill(eepromPage, null);
    }
}
