// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/i2c.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using UBoardSim.Components;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// An I2C controller as a master: the program fills the transmit FIFO and the 8 command registers (RSTART, WRITE,
/// READ, STOP, END) and sets TRANS_START; the controller runs the commands one at a time, each taking the bus time its
/// SCL timing registers give, against the devices in <see cref="Devices"/>. A WRITE of the byte after RSTART addresses
/// a device; a byte no device acknowledges ends the transaction with NACK when the command checks the acknowledge.
/// The ESP32-S3's layout is the default; <see cref="ForEsp32S2"/> makes the ESP32-S2's, with 16 command registers,
/// the older opcodes (RSTART 0, WRITE 1, READ 2, STOP 3, END 4), and SCL periods counted in APB clock cycles (or in
/// 1 MHz REF_TICK cycles when CTR's REF_ALWAYS_ON is clear). <see cref="ForEsp32"/> makes the classic ESP32's, the
/// S2's layout with SCL periods always counted in APB clock cycles and no SCL_WAIT_HIGH_PERIOD.
/// <para>
/// With <see cref="OnLines"/> (the ESP32-C3's and the ESP32-S3's), the controller also drives its SCL and SDA lines (<see cref="SclOut"/>
/// and <see cref="SdaOut"/>, high meaning released, for open-drain pins) bit by bit (ESP32-C3 TRM chapter 28, "I2C
/// Timing"): each bit holds SCL low for SCL_LOW_PERIOD + 1 cycles, with SDA changing SDA_HOLD_TIME cycles after SCL
/// falls, then high for SCL_HIGH_PERIOD + SCL_WAIT_HIGH_PERIOD cycles, with SDA sampled SDA_SAMPLE_TIME cycles after
/// SCL rises. A byte written is 8 bits from the highest and a ninth with SDA released, whose sample is the
/// acknowledge; a byte read is 8 samples with SDA released and a ninth bit driving ACK_VALUE. RSTART releases SDA, raises
/// SCL, and after SCL_RSTART_SETUP_TIME pulls SDA low, then SCL after SCL_START_HOLD_TIME; STOP raises SCL with SDA
/// low, then SDA after SCL_STOP_SETUP_TIME, and holds the bus for SCL_STOP_HOLD_TIME. The acknowledge and the bits read
/// are the line's (<see cref="SdaLine"/>) combined with the answers of <see cref="Devices"/>, so a device on either
/// answers. Not modeled on the lines: clock stretching (SCL is not read back), arbitration, and the bus clear.
/// </para>
/// </summary>
public sealed class I2c : EspDevice
{
    public const uint EndDetect = 1u << 3, TransComplete = 1u << 7, Nack = 1u << 10;
    // Command opcodes (bits 11 to 13), in the ESP32-S3's numbering.
    const uint OpRestart = 6, OpWrite = 1, OpRead = 3, OpStop = 2, OpEnd = 4;
    // The ESP32-S2's opcodes, in the S3's numbering.
    static readonly uint[] OlderOpcodes = [OpRestart, OpWrite, OpRead, OpStop, OpEnd, 5, 7, 0];

    readonly RegRam registers = new();
    readonly Queue<byte> transmit = new(), receive = new();
    readonly uint[] command;
    readonly int Commands;
    readonly bool olderLayout, apbOnly;
    uint interruptRaw, interruptEnable;
    ulong? remaining;
    bool expectAddress, nacked;
    int commandIndex, byteIndex;
    readonly List<II2cDevice> addressed = [];

    /// <summary>The devices on the bus.</summary>
    public List<II2cDevice> Devices { get; } = [];

    /// <summary>Whether the controller drives its lines bit by bit (see the class summary).</summary>
    public bool OnLines { get; init; }

    /// <summary>The level of the SDA input signal, for <see cref="OnLines"/>; null reads a released (high) line.
    /// </summary>
    public Func<bool>? SdaLine { get; set; }

    /// <summary>The APB clock's frequency, which <see cref="Tick"/> counts; null for 80 MHz.</summary>
    public Func<double>? ApbHz { get; set; }

    /// <summary>The level the controller puts on SCL, for <see cref="OnLines"/>: true releases it.</summary>
    public bool SclOut { get; private set; } = true;

    /// <summary>The level the controller puts on SDA, for <see cref="OnLines"/>: true releases it.</summary>
    public bool SdaOut { get; private set; } = true;

    /// <summary>Called when SCL or SDA may have changed its level, with how long ago, in seconds.</summary>
    public Action<double>? LinesChanged { get; set; }

    // The steps of the command or byte on the lines, at APB ticks; the last one ends it.
    readonly Queue<(ulong At, Action Step)> lineSteps = new();
    // APB ticks at the end of the last Tick.
    ulong now;
    byte lineByte;
    bool lineAck;

    public ulong Transactions { get; private set; }

    /// <summary>The clock configuration in I2C_CLK_CONF's layout (SCLK_DIV_NUM in bits 0 to 7, DIV_A 8 to 13, DIV_B 14
    /// to 19, SCLK_SEL bit 20) when the chip keeps it outside the controller, as the ESP32-C6 does in
    /// PCR_I2C_SCLK_CONF; null to read I2C_CLK_CONF.</summary>
    public Func<uint>? ClockConf { get; set; }

    bool Active => null != remaining;

    public override ulong InterruptSources => 0 != (Raw & interruptEnable) ? 1ul : 0ul;

    public override ClockDomain? Clock => ClockDomain.Apb;

    /// <summary>A controller in the ESP32-S3's layout.</summary>
    public I2c() : this(false) { }

    I2c(bool olderLayout, bool apbOnly = false)
    {
        this.olderLayout = olderLayout;
        this.apbOnly = apbOnly;
        Commands = olderLayout ? 16 : 8;
        command = new uint[Commands];
    }

    /// <summary>A controller in the ESP32-S2's layout, with the header's reset values (ESP-IDF
    /// soc/esp32s2/register/soc/i2c_reg.h).</summary>
    public static I2c ForEsp32S2()
    {
        var i2c = new I2c(true);
        foreach (var (offset, value) in new (uint, uint)[]
            { (0x04, 0xA0B), (0x18, 0x0555_408B), (0x40, 8), (0x44, 8), (0x50, 0x10), (0x54, 0x10), (0x98, 0x100),
              (0x9C, 0x100), (0xF8, 0x1905_2000) })
            i2c.registers.Write(offset, value);
        return i2c;
    }

    /// <summary>A controller in the classic ESP32's layout, with the header's reset values (ESP-IDF
    /// soc/esp32/register/soc/i2c_reg.h).</summary>
    public static I2c ForEsp32()
    {
        var i2c = new I2c(true, true);
        foreach (var (offset, value) in new (uint, uint)[]
            { (0x04, 3), (0x18, 0x0155_408B), (0x40, 8), (0x44, 8), (0x50, 8), (0x54, 8), (0xF8, 0x1604_2000) })
            i2c.registers.Write(offset, value);
        return i2c;
    }

    protected override void Clear()
    {
        registers.ModuleReset();
        Array.Clear(command);
        transmit.Clear();
        receive.Clear();
        addressed.Clear();
        lineSteps.Clear();
        interruptRaw = interruptEnable = 0;
        remaining = null;
        expectAddress = nacked = lineAck = false;
        commandIndex = byteIndex = 0;
        SclOut = SdaOut = true;
        LinesChanged?.Invoke(0);
    }

    // RXFIFO_WM (bit 0) and TXFIFO_WM (bit 1) hold while the FIFOs pass FIFO_CONF's thresholds (bits 0 to 4 and 5 to 9).
    uint Raw => olderLayout ? interruptRaw : interruptRaw | (receive.Count > (registers.Read(0x18) & 0x1F) ? 1u : 0)
        | (transmit.Count < (registers.Read(0x18) >> 5 & 0x1F) ? 2u : 0);

    uint LastCommand => 0x58 + 4 * (uint)(Commands - 1);

    public override ulong? NextDeadline =>
        !OnLines ? remaining : 0 < lineSteps.Count ? Math.Max(1, lineSteps.Peek().At - now) : null;

    public override uint Read(uint offset) => offset switch
    {
        // SR: RESP_REC (bit 0, clear for an acknowledge), BUS_BUSY (bit 4), RXFIFO_CNT (bits 8 to 13), TXFIFO_CNT (bits
        // 18 to 23). STRETCH_CAUSE (bits 14 and 15) is 3 without a stretch.
        0x08 => (nacked ? 1u : 0u) | (olderLayout ? 0 : 3u << 14) | (Active ? 1u << 4 : 0) | ((uint)receive.Count & 0x3F) << 8 | ((uint)transmit.Count & 0x3F) << 18,
        0x14 => ((uint)receive.Count & 0x1F) << 5 | ((uint)transmit.Count & 0x1F) << 15,
        0x1C => 0 < receive.Count ? receive.Dequeue() : 0u,
        0x20 => Raw,
        0x28 => interruptEnable,
        0x2C => Raw & interruptEnable,
        >= 0x58 when LastCommand >= offset => command[(offset - 0x58) / 4],
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x04:
            {
                // CTR: FSM_RST (bit 10) and TRANS_START (bit 5) are commands.
                registers.Write(offset, value & ~(1u << 5 | 1u << 10));
                if (0 != (value & (1u << 10)))
                {
                    remaining = null;
                    addressed.Clear();
                    expectAddress = false;
                    nacked = false;
                    lineSteps.Clear();
                    SclOut = SdaOut = true;
                    LinesChanged?.Invoke(0);
                }
                if (0 != (value & (1u << 5))) Start();
                break;
            }
            case 0x18:
                // FIFO_CONF: TX_FIFO_RST (bit 13) and RX_FIFO_RST (bit 12).
                if (0 != (value & (1u << 13))) transmit.Clear();
                if (0 != (value & (1u << 12))) receive.Clear();
                registers.Write(offset, value & ~(3u << 12));
                break;
            case 0x1C:
                if (32 > transmit.Count) transmit.Enqueue((byte)value);
                break;
            case 0x24: interruptRaw &= ~value; break;
            case 0x28: interruptEnable = value; break;
            case >= 0x58 when LastCommand >= offset: command[(offset - 0x58) / 4] = value & ~(1u << 31); break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    uint Op => olderLayout ? OlderOpcodes[(command[commandIndex] >> 11) & 7] : (command[commandIndex] >> 11) & 7;

    /// <summary>APB ticks for <paramref name="cycles"/> cycles of the controller's source clock (CLK_CONF: XTAL 40 MHz
    /// or RC fast 17.5 MHz, divided by SCLK_DIV_NUM + 1 and the fraction A/B).</summary>
    ulong ClockTicks(ulong cycles)
    {
        if (apbOnly) return Math.Max(1, cycles);
        if (olderLayout) return Math.Max(1, 0 != (registers.Read(0x04) & (1u << 11)) ? cycles : 80 * cycles);
        uint c = ClockConf?.Invoke() ?? registers.Read(0x54);
        ulong a = (c >> 8) & 63, b = (c >> 14) & 63;
        ulong denominator = Math.Max(1, a);
        ulong divisor = ((c & 255) + 1) * denominator + (0 < a ? b : 0);
        ulong hz = 0 != (c & (1u << 20)) ? 17_500_000u : 40_000_000u;
        ulong apb = (ulong)(ApbHz?.Invoke() ?? 80_000_000);
        return Math.Max(1, (cycles * divisor * apb + hz * denominator - 1) / (hz * denominator));
    }

    void Schedule()
    {
        if (Commands <= commandIndex) { remaining = null; return; }
        if (OnLines)
        {
            ScheduleLines();
            return;
        }
        // The S3's period fields are 9 bits, with SCL_WAIT_HIGH_PERIOD in bits 9 to 15 of SCL_HIGH_PERIOD; the S2's are
        // 14 bits (10 for the start and setup times), with SCL_WAIT_HIGH_PERIOD in bits 14 to 27; the classic ESP32's
        // are the S2's without SCL_WAIT_HIGH_PERIOD.
        uint mask = olderLayout ? 0x3FFFu : 0x1FFu;
        ulong cycles = 0;
        uint op = Op;
        if ((OpWrite == op || OpRead == op) && 0 != (command[commandIndex] & 255))
        {
            uint high = registers.Read(0x38);
            uint wait = apbOnly ? 0 : olderLayout ? (high >> 14) & 0x3FFF : (high >> 9) & 127;
            cycles = ((registers.Read(0) & mask) + 1 + (high & mask) + wait) * 9u;
        }
        else if (OpRestart == op || OpStop == op)
        {
            uint at = OpRestart == op ? 0x40u : 0x48u;
            cycles = (registers.Read(at) & mask) + (registers.Read(at + 4) & mask) + 2;
        }
        remaining = ClockTicks(cycles);
    }

    void Start()
    {
        if (Active) return;
        nacked = false;
        ++Transactions;
        commandIndex = 0;
        byteIndex = 0;
        Schedule();
    }

    /// <summary>The steps of the current command (or of its next byte) on the lines, from now.</summary>
    void ScheduleLines()
    {
        remaining = 0;
        uint mask = olderLayout ? 0x3FFFu : 0x1FFu;
        ulong low = (registers.Read(0x00) & mask) + 1;
        uint highRegister = registers.Read(0x38);
        ulong high = (highRegister & mask) + (olderLayout ? (highRegister >> 14) & 0x3FFF : (highRegister >> 9) & 127);
        ulong hold = Math.Min(registers.Read(0x30) & mask, low - 1), sample = Math.Min(registers.Read(0x34) & mask, high);
        ulong start = now;
        void At(ulong cycles, Action step) => lineSteps.Enqueue((start + ClockTicks(cycles), step));
        void Bit(ulong at, bool level, Action<bool>? sampled)
        {
            At(at + hold, () => SdaOut = level);
            At(at + low, () => SclOut = true);
            At(at + low + sample, () => sampled?.Invoke(SdaLine?.Invoke() ?? SdaOut));
            At(at + low + high, () => SclOut = false);
        }
        uint c = command[commandIndex];
        ulong end = 0;
        switch (Op)
        {
            case OpWrite when byteIndex < (c & 255):
            {
                lineByte = 0 < transmit.Count ? transmit.Dequeue() : (byte)0;
                byte value = lineByte;
                for (int bit = 0; 8 > bit; ++bit) Bit((ulong)bit * (low + high), 0 != (value & (0x80 >> bit)), null);
                Bit(8 * (low + high), true, level => lineAck = !level);
                end = 9 * (low + high);
                break;
            }
            case OpRead when byteIndex < (c & 255):
            {
                lineByte = 0;
                for (int bit = 0; 8 > bit; ++bit)
                {
                    int shift = 7 - bit;
                    Bit((ulong)bit * (low + high), true, level => { if (level) lineByte |= (byte)(1 << shift); });
                }
                // ACK_VALUE (bit 10): 0 acknowledges.
                Bit(8 * (low + high), 0 != (c & (1u << 10)), null);
                end = 9 * (low + high);
                break;
            }
            case OpRestart:
            {
                ulong setup = registers.Read(0x44) & mask, startHold = registers.Read(0x40) & mask;
                ulong at = 0;
                if (!SclOut)
                {
                    At(hold, () => SdaOut = true);
                    At(low, () => SclOut = true);
                    at = low;
                }
                At(at + setup, () => SdaOut = false);
                end = at + setup + startHold;
                At(end, () => SclOut = false);
                break;
            }
            case OpStop:
            {
                ulong setup = registers.Read(0x4C) & mask, stopHold = registers.Read(0x48) & mask;
                At(hold, () => SdaOut = false);
                At(low, () => SclOut = true);
                At(low + setup, () => SdaOut = true);
                end = low + setup + stopHold;
                break;
            }
        }
        At(end, () =>
        {
            Step();
            if (Active) Schedule();
        });
    }

    public override void Tick(ulong ticks)
    {
        if (OnLines)
        {
            ulong end = now + ticks;
            while (0 < lineSteps.Count && lineSteps.Peek().At <= end)
            {
                var (at, step) = lineSteps.Dequeue();
                now = Math.Max(now, at);
                var before = (SclOut, SdaOut);
                step();
                if (before != (SclOut, SdaOut)) LinesChanged?.Invoke((end - now) / (ApbHz?.Invoke() ?? 80_000_000));
            }
            now = end;
            return;
        }
        while (remaining is ulong left)
        {
            if (ticks < left)
            {
                remaining = left - ticks;
                return;
            }
            ticks -= left;
            Step();
            if (Active) Schedule();
        }
    }

    void Step()
    {
        uint c = command[commandIndex];
        int count = (int)(c & 255);
        switch (Op)
        {
            case OpRestart:
                expectAddress = true;
                break;
            case OpWrite when byteIndex < count:
            {
                byte b = OnLines ? lineByte : 0 < transmit.Count ? transmit.Dequeue() : (byte)0;
                bool ack = OnLines && lineAck;
                if (expectAddress)
                {
                    expectAddress = false;
                    byte address = (byte)(b >> 1);
                    bool read = 0 != (b & 1);
                    addressed.Clear();
                    foreach (var device in Devices)
                        if (address == device.Address && device.Connect(read)) addressed.Add(device);
                    ack |= 0 < addressed.Count;
                }
                else
                    foreach (var device in addressed) ack |= device.Write(b);
                // ACK_CHECK_EN (bit 8): a missing acknowledge ends the transaction.
                if (!ack && 0 != (c & (1u << 8)))
                {
                    nacked = true;
                    interruptRaw |= Nack;
                    command[commandIndex] |= 1u << 31;
                    addressed.Clear();
                    remaining = null;
                    return;
                }
                if (++byteIndex < count) return;
                break;
            }
            case OpRead when byteIndex < count:
            {
                // ACK_VALUE (bit 10): 0 acknowledges, asking for another byte.
                bool more = 0 == (c & (1u << 10));
                byte b = OnLines ? lineByte : (byte)0xFF;
                foreach (var device in addressed) b &= device.Read(more);
                if (32 > receive.Count) receive.Enqueue(b);
                if (++byteIndex < count) return;
                break;
            }
            case OpWrite:
            case OpRead:
                break;
            case OpStop:
                foreach (var device in addressed) device.Stop();
                addressed.Clear();
                interruptRaw |= TransComplete;
                remaining = null;
                break;
            case OpEnd:
                interruptRaw |= EndDetect;
                remaining = null;
                break;
            default:
                remaining = null;
                break;
        }
        // CMD_DONE (bit 31).
        command[commandIndex] |= 1u << 31;
        ++commandIndex;
        byteIndex = 0;
    }
}
