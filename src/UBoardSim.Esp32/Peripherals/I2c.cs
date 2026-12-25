// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/i2c.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using UBoardSim.Components;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// An I2C controller. As a master (I2c.Slave.cs has the slave), the program fills the transmit FIFO and the 8 command registers (RSTART, WRITE,
/// READ, STOP, END) and sets TRANS_START; the controller runs the commands one at a time, each taking the bus time its
/// SCL timing registers give, against the devices in <see cref="Devices"/>. A WRITE of the byte after RSTART addresses
/// a device; a byte no device acknowledges ends the transaction with NACK when the command checks the acknowledge.
/// The ESP32-S3's layout is the default; <see cref="ForEsp32S2"/> makes the ESP32-S2's, with 16 command registers,
/// the older opcodes (RSTART 0, WRITE 1, READ 2, STOP 3, END 4), and SCL periods counted in APB clock cycles (or in
/// 1 MHz REF_TICK cycles when CTR's REF_ALWAYS_ON is clear). <see cref="ForEsp32"/> makes the classic ESP32's, the
/// S2's layout with SCL periods always counted in APB clock cycles and no SCL_WAIT_HIGH_PERIOD.
/// <para>
/// With <see cref="OnLines"/> (the classic ESP32's, the ESP32-C3's, and the ESP32-S3's), the controller also drives its SCL and SDA lines (<see cref="SclOut"/>
/// and <see cref="SdaOut"/>, high meaning released, for open-drain pins) bit by bit (ESP32-C3 TRM chapter 28, "I2C
/// Timing"): each bit holds SCL low for SCL_LOW_PERIOD + 1 cycles, with SDA changing SDA_HOLD_TIME cycles after SCL
/// falls, then high for SCL_HIGH_PERIOD + SCL_WAIT_HIGH_PERIOD cycles, with SDA sampled SDA_SAMPLE_TIME cycles after
/// SCL rises. A byte written is 8 bits from the highest and a ninth with SDA released, whose sample is the
/// acknowledge; a byte read is 8 samples with SDA released and a ninth bit driving ACK_VALUE. The rest is as a Feather
/// ESP32-S3 TFT showed (tools/measurements/s3_i2c): once released, SCL has SCL_WAIT_HIGH_PERIOD cycles to rise, and the
/// high time of SCL_HIGH_PERIOD cycles begins when they are over and the line is high, so a device that holds SCL low makes
/// the controller wait. On an idle bus RSTART pulls SDA low at once, then SCL after SCL_START_HOLD_TIME; if SCL was low
/// already or either line did not fall, or after END, it releases SDA and SCL first and pulls SDA low SCL_RSTART_SETUP_TIME after SCL is high. STOP
/// raises SCL with SDA low, then SDA after SCL_WAIT_HIGH_PERIOD and SCL_STOP_SETUP_TIME, and is over when SDA is high.
/// A byte without the acknowledge that its command checks goes on with a STOP. A wait for a line that lasts
/// 2^SCL_ST_TO cycles raises SCL_ST_TO, and SCL without an edge for 2^(TIME_OUT_VALUE + 1) cycles of a transaction
/// raises TIME_OUT; the controller goes on waiting until the program resets it. The acknowledge and the bits read
/// are the line's (<see cref="SdaLine"/>) combined with the answers of <see cref="Devices"/>, so a device on either
/// answers. With ARBITRATION_EN, a 1 written that is low on the line releases both lines (ARBITRATION_LOST). A WRITE that finds
/// the transmit FIFO empty ends the transaction with a STOP (MST_TXFIFO_UDF), and a byte that finds the receive FIFO full is lost.
/// SCL_SP_CONF's SCL_RST_SLV_EN makes only a STOP, whatever SCL_RST_SLV_NUM is, and stays set, as the Feather showed. An ESP32-C3's and
/// C6's <see cref="Clearing"/> pulses SCL instead (tools/measurements/c3_c6_i2c_clear).
/// The classic ESP32 does the same by its own registers (its TRM's section 21.3.3): SCL is high for SCL_HIGH_PERIOD and 7 cycles or
/// more, by the filter; SCL_STOP_HOLD_TIME follows the STOP; TIME_OUT comes with SCL at one level for TIME_OUT_REG cycles; and it
/// arbitrates always, having no ARBITRATION_EN.
/// </para>
/// </summary>
public sealed partial class I2c : EspDevice
{
    public const uint EndDetect = 1u << 3, TransComplete = 1u << 7, Nack = 1u << 10;
    const uint TimeOut = 1u << 8, TransStarted = 1u << 9, ArbitrationLost = 1u << 5, ReceiveOverflow = 1u << 2, Stretched = 1u << 16, StateTimeOut = 1u << 13;
    // BYTE_TRANS_DONE, which the classic ESP32 calls MASTER_TRAN_COMP, and MST_TXFIFO_UDF and START_DETECT, which it lacks.
    readonly uint ByteDone = 1u << 4, TransmitEmpty = 1u << 6, StartDetected = 1u << 15;
    // The slave's BYTE_TRANS_DONE, which the classic ESP32 calls SLAVE_TRAN_COMP, and the classic ESP32's RX_REC_FULL and TX_SEND_EMPTY.
    const uint SlaveByteDone = 1u << 4, ManyReceived = 1u << 11, ManySent = 1u << 12;
    // The interrupts that the chip has.
    readonly uint interrupts = ~0u;
    // Command opcodes (bits 11 to 13), in the ESP32-S3's numbering.
    const uint OpRestart = 6, OpWrite = 1, OpRead = 3, OpStop = 2, OpEnd = 4;
    // The ESP32-S2's opcodes, in the S3's numbering.
    static readonly uint[] OlderOpcodes = [OpRestart, OpWrite, OpRead, OpStop, OpEnd, 5, 7, 0];

    readonly RegRam registers = new();
    readonly Queue<byte> transmit = new(), receive = new();
    readonly uint[] command;
    readonly int Commands;
    readonly bool olderLayout, apbOnly;
    uint transmitRead, receiveRead;
    uint interruptRaw, interruptEnable;
    // SCL_SP_CONF, whose bit 0 is SCL_RST_SLV_EN.
    const uint BusClear = 0x80;
    ulong? remaining;
    bool expectAddress, nacked;
    int commandIndex, byteIndex;
    readonly List<II2cDevice> addressed = [];

    /// <summary>The devices on the bus.</summary>
    public List<II2cDevice> Devices { get; } = [];

    /// <summary>Whether the controller drives its lines bit by bit (see the class summary).</summary>
    public bool OnLines { get; init; }

    /// <summary>The level of the SCL input signal, for <see cref="OnLines"/>; null reads what the controller drives.</summary>
    public Func<bool>? SclLine { get; set; }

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

    double Hz => ApbHz?.Invoke() ?? 80_000_000;

    /// <summary>What the lines' sequence waits for: a number of the controller's clock cycles, then a line's level.</summary>
    readonly record struct Pause(ulong Cycles, Until Until = Until.Over);

    enum Until { Over, SclHigh, SdaHigh }

    // The transaction on the lines, one pause at a time; null while there is none.
    IEnumerator<Pause>? sequence;
    // The pause it is in, when its cycles are over in APB ticks, and when it began.
    Pause pause;
    ulong pauseOver, pauseBegan;
    // Whether the wait for a line has raised SCL_ST_TO, and whether SCL's rest has raised TIME_OUT.
    bool stateTimedOut, timedOut;
    // Whether the bus is between a START and a STOP (SR's BUS_BUSY), and SCL's last edge by the controller or a device.
    bool busBusy, sclWasHigh = true;
    ulong sclEdge;
    // SR's SCL_MAIN_STATE_LAST and SCL_STATE_LAST.
    uint mainState, sclState;
    const uint StateStart = 1, StateLow = 3, StateRising = 4, StateHigh = 5, StateStop = 6;
    const uint MainRead = 3, MainWrite = 4, MainSendAck = 5, MainWaitAck = 6, MainEnd = 7;
    // APB ticks at the end of the last Tick.
    ulong now;
    byte lineByte;
    bool lineAck;

    public ulong Transactions { get; private set; }

    /// <summary>The clock configuration in I2C_CLK_CONF's layout (SCLK_DIV_NUM in bits 0 to 7, DIV_A 8 to 13, DIV_B 14
    /// to 19, SCLK_SEL bit 20) when the chip keeps it outside the controller, as the ESP32-C6 does in
    /// PCR_I2C_SCLK_CONF; null to read I2C_CLK_CONF.</summary>
    public Func<uint>? ClockConf { get; set; }

    /// <summary>The source clock's frequency in Hz when no bit of I2C_CLK_CONF selects it, or null.</summary>
    public Func<ulong>? SourceHz { get; set; }

    /// <summary>Whether the controller has no slave mode.</summary>
    public bool MasterOnly { get; init; }

    /// <summary>What SCL_SP_CONF's SCL_RST_SLV_EN does.</summary>
    public enum BusClearing
    {
        /// <summary>A STOP, and the bit stays set (ESP32-S3).</summary>
        Stop,
        /// <summary>SCL_RST_SLV_NUM low pulses on SCL with SDA released, once CONF_UPGATE has passed both fields on; the last pulse's end
        /// clears the bit (ESP32-C3).</summary>
        PulsesAtUpdate,
        /// <summary>The same, but SCL_RST_SLV_EN acts at once, with the SCL_RST_SLV_NUM that CONF_UPGATE passed on last (ESP32-C6).</summary>
        PulsesAtOnce,
    }

    public BusClearing Clearing { get; init; }

    /// <summary>The bytes each FIFO holds.</summary>
    public int FifoBytes { get; init; } = RamBytes;

    bool Active => null != remaining;

    public override ulong InterruptSources => 0 != (Raw & interruptEnable) ? 1ul : 0ul;

    public override ClockDomain? Clock => ClockDomain.Apb;

    /// <summary>A controller in the ESP32-S3's layout.</summary>
    public I2c() : this(false) { }

    I2c(bool olderLayout, bool apbOnly = false)
    {
        this.olderLayout = olderLayout;
        this.apbOnly = apbOnly;
        if (apbOnly)
        {
            (ByteDone, TransmitEmpty, StartDetected, interrupts) = (1u << 6, 0, 0, 0x1FFF);
            // One memory holds what the classic ESP32 sends and what it receives (its TRM's section 21.3.2).
            receiveRam = transmitRam;
        }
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
        var i2c = new I2c(true, true)
        {
            OnLines = true,
            ResetValues = [(0x04, 3), (0x18, 0x0155_408B), (0x40, 8), (0x44, 8), (0x50, 8), (0x54, 8), (0xF8, 0x1604_2000)],
        };
        i2c.ModuleReset();
        return i2c;
    }

    protected override void Clear()
    {
        registers.ModuleReset();
        Array.Clear(command);
        transmit.Clear();
        receive.Clear();
        transmitRead = receiveRead = receivedCount = sentCount = 0;
        addressed.Clear();
        sequence = null;
        busBusy = stateTimedOut = timedOut = arbitrationLost = stopDue = false;
        stretchSettings = 0;
        stretchCause = CauseNone;
        ResetSlave();
        lowSpent = 0;
        clearPulses = clearCount = 0;
        clearing = clearStopped = false;
        mainState = sclState = 0;
        interruptRaw = interruptEnable = 0;
        remaining = null;
        expectAddress = nacked = lineAck = false;
        commandIndex = byteIndex = 0;
        SclOut = SdaOut = true;
        LinesChanged?.Invoke(0);
    }

    // RXFIFO_WM (bit 0) rises with as many bytes as FIFO_CONF's bits 0 to 4 say, and TXFIFO_WM (bit 1) with fewer than bits 5 to 9; both
    // stay until the program clears them with the FIFOs back within the thresholds. The classic ESP32's RXFIFO_FULL takes one byte more
    // (its TRM's register 21.7).
    void RefreshWatermarks()
    {
        if (olderLayout && !apbOnly) return;
        uint thresholds = registers.Read(0x18);
        if (0 < receive.Count && receive.Count >= (thresholds & 0x1F) + (apbOnly ? 1 : 0)) interruptRaw |= 1;
        if (transmit.Count < (thresholds >> 5 & 0x1F)) interruptRaw |= 2;
    }

    uint Raw
    {
        get
        {
            RefreshWatermarks();
            return interruptRaw & interrupts;
        }
    }

    uint LastCommand => 0x58 + 4 * (uint)(Commands - 1);

    // On its lines it looks at them all the time.
    public override bool KeepsDeadline => !OnLines;

    public override ulong? NextDeadline =>
        !OnLines ? remaining : null == sequence ? SlaveDeadline : pauseOver > now ? pauseOver - now : ClockTicks(LineLatency);

    public override uint Read(uint offset) => offset switch
    {
        // SR: RESP_REC (bit 0, clear for an acknowledge), BUS_BUSY (bit 4), RXFIFO_CNT (bits 8 to 13), TXFIFO_CNT (bits
        // 18 to 23). STRETCH_CAUSE (bits 14 and 15) is 3 until there is one. SLAVE_RW (bit 1) and SLAVE_ADDRESSED (bit 5).
        0x08 => (nacked ? 1u : 0u) | (olderLayout || MasterOnly ? 0 : stretchCause << 14) | (slaveReads ? 2u : 0) | (slaveAddressed ? 1u << 5 : 0) | (arbitrationLost ? 1u << 3 : 0) | ((OnLines ? busBusy && (olderLayout || !startAfterStop) : Active) ? 1u << 4 : 0) | mainState << 24 | sclState << 28 | ((uint)receive.Count & 0x3F) << 8 | ((uint)transmit.Count & 0x3F) << 18,
        // FIFO_ST: the places in the FIFOs where the next byte is read from and written to.
        0x14 => receiveRead & 0x1F | (receiveRead + (uint)receive.Count & 0x1F) << 5 | (transmitRead & 0x1F) << 10 | (transmitRead + (uint)transmit.Count & 0x1F) << 15,
        0x1C => 0 < receive.Count ? TakeReceived() : 0u,
        0x20 => Raw,
        0x28 => interruptEnable,
        0x2C => Raw & interruptEnable,
        >= 0x58 when LastCommand >= offset => command[(offset - 0x58) / 4],
        >= TransmitRam and < TransmitRam + 4 * RamBytes when !olderLayout => transmitRam[(offset - TransmitRam) / 4],
        >= ReceiveRam and < ReceiveRam + 4 * RamBytes when !olderLayout => receiveRam[(offset - ReceiveRam) / 4],
        >= TransmitRam and < TransmitRam + 4 * RamBytes when apbOnly => transmitRam[(offset - TransmitRam) / 4],
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x04:
            {
                // CTR: FSM_RST (bit 10), TRANS_START (bit 5), and the S3 layout's CONF_UPGATE (bit 11) are commands.
                registers.Write(offset, value & ~(1u << 5 | 1u << 10 | (MasterOnly ? 1u << 4 : 0) | (olderLayout ? 0 : 1u << 11)));
                if (0 != (value & (1u << 10)))
                {
                    remaining = null;
                    addressed.Clear();
                    expectAddress = false;
                    if (!OnLines) nacked = false;
                    sequence = null;
                    busBusy = stopDue = clearing = clearStopped = false;
                    clearCount = 0;
                    ResetSlave();
                    lowSpent = 0;
                    SclOut = SdaOut = true;
                    LinesChanged?.Invoke(0);
                }
                if (!olderLayout && 0 != (value & (1u << 11))) UpdateSettings();
                if (0 == (value & (1u << 5))) break;
                if (IsSlave) interruptRaw |= TransStarted;
                else Start();
                break;
            }
            case 0x18:
                // FIFO_CONF: TX_FIFO_RST (bit 13) and RX_FIFO_RST (bit 12).
                if (0 != (value & (1u << 13)))
                {
                    transmit.Clear();
                    transmitRead = 0;
                    sentCount = 0;
                }
                if (0 != (value & (1u << 12)))
                {
                    receive.Clear();
                    receiveRead = 0;
                    receivedCount = 0;
                }
                registers.Write(offset, value & ~(3u << 12));
                break;
            case 0x1C:
                if (FifoBytes <= transmit.Count) break;
                transmitRam[(transmitRead + transmit.Count) % FifoBytes] = (byte)value;
                transmit.Enqueue((byte)value);
                break;
            case StretchRegister when !olderLayout:
                registers.Write(offset, value & ~(1u << 11));
                if (0 != (value & (1u << 11))) LetGo();
                break;
            case >= TransmitRam and < TransmitRam + 4 * RamBytes when !olderLayout || apbOnly: transmitRam[(offset - TransmitRam) / 4] = (byte)value; break;
            case 0x24: interruptRaw &= ~value; break;
            case BusClear when OnLines && !olderLayout && BusClearing.Stop != Clearing:
                registers.Write(offset, value);
                if (BusClearing.PulsesAtOnce == Clearing) EnableClearing(0 != (value & 1));
                break;
            case BusClear when OnLines && !olderLayout:
                if (0 != (value & 1) && 0 == (registers.Read(offset) & 1) && null == sequence)
                {
                    interruptRaw |= TransmitEmpty;
                    sequence = StopOnLines().GetEnumerator();
                    Advance();
                }
                registers.Write(offset, value);
                break;
            case 0x28: interruptEnable = value; break;
            case >= 0x58 when LastCommand >= offset: command[(offset - 0x58) / 4] = value & ~(1u << 31); break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    // SCL_RST_SLV_NUM as CONF_UPGATE passed it on, and the pulses made. Pulses that the program stops are counted by the next clearing.
    uint clearPulses, clearCount;
    // Whether the pulses are going on, and whether the program stopped them, which leaves SCL as it was.
    bool clearing, clearStopped;

    void UpdateSettings()
    {
        stretchSettings = registers.Read(StretchRegister);
        if (BusClearing.Stop == Clearing) return;
        uint settings = registers.Read(BusClear);
        clearPulses = settings >> 1 & 31;
        EnableClearing(0 != (settings & 1));
        if (!clearing || 0 == clearPulses || clearCount < clearPulses) return;
        // The pulses made before are enough.
        sequence = null;
        EndClearing();
        LinesChanged?.Invoke(0);
    }

    void EnableClearing(bool enable)
    {
        if (enable == clearing) return;
        if (!enable)
        {
            clearing = false;
            clearStopped = true;
            sequence = null;
            return;
        }
        // While a transaction goes on, or holds SCL low after its END, there are no pulses and the bit stays set.
        if (null != sequence || !SclOut && !clearStopped) return;
        clearing = true;
        clearStopped = false;
        sequence = PulsesOnLines().GetEnumerator();
        Advance();
        LinesChanged?.Invoke(0);
    }

    /// <summary>SCL_RST_SLV_NUM low pulses on SCL; 0 of them never end.</summary>
    IEnumerable<Pause> PulsesOnLines()
    {
        while (0 == clearPulses || clearCount < clearPulses)
        {
            SclOut = false;
            sclState = StateLow;
            yield return new(LowCycles);
            SclOut = true;
            sclState = StateRising;
            ++clearCount;
            if (0 != clearPulses && clearCount >= clearPulses) break;
            yield return new(RiseCycles + HighCycles);
        }
        EndClearing();
    }

    void EndClearing()
    {
        SclOut = true;
        clearCount = 0;
        clearing = false;
        registers.Write(BusClear, registers.Read(BusClear) & ~1u);
    }

    // The bytes received and sent since the last RX_REC_FULL and TX_SEND_EMPTY.
    uint receivedCount, sentCount;

    /// <summary>Counts a byte toward an interrupt that the classic ESP32 raises each time FIFO_CONF's NONFIFO_RX_THRES (bits 14 to 19) or
    /// NONFIFO_TX_THRES (bits 20 to 25) of them have passed.</summary>
    void CountByte(ref uint count, int thresholdBit, uint interrupt)
    {
        if (!apbOnly || ++count < (registers.Read(0x18) >> thresholdBit & 0x3F)) return;
        count = 0;
        interruptRaw |= interrupt;
    }

    void Receive(byte value)
    {
        receiveRam[(receiveRead + receive.Count) % FifoBytes] = value;
        receive.Enqueue(value);
        CountByte(ref receivedCount, 14, ManyReceived);
    }

    uint TakeReceived()
    {
        ++receiveRead;
        return receive.Dequeue();
    }

    byte TakeTransmit()
    {
        if (0 == transmit.Count) return 0;
        ++transmitRead;
        byte value = transmit.Dequeue();
        CountByte(ref sentCount, 20, ManySent);
        RefreshWatermarks();
        return value;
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
        ulong hz = SourceHz?.Invoke() ?? (0 != (c & (1u << 20)) ? 17_500_000u : 40_000_000u);
        ulong apb = (ulong)Hz;
        return Math.Max(1, (cycles * divisor * apb + hz * denominator - 1) / (hz * denominator));
    }

    void Schedule()
    {
        if (Commands <= commandIndex) { remaining = null; return; }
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
        if (!OnLines) nacked = false;
        ++Transactions;
        commandIndex = 0;
        byteIndex = 0;
        if (!OnLines)
        {
            Schedule();
            return;
        }
        remaining = 0;
        arbitrationLost = false;
        interruptRaw |= TransStarted;
        sclEdge = now;
        sclWasHigh = SclHigh;
        sequence = Transaction().GetEnumerator();
        Advance();
        // The START's fall of SDA comes at once.
        if (apbOnly) LinesChanged?.Invoke(0);
    }

    bool SclHigh => SclLine?.Invoke() ?? SclOut;
    bool SdaHigh => SdaLine?.Invoke() ?? SdaOut;

    // Cycles for a line's level to reach the controller: on the ESP32-S3 through its filter of 7 cycles (measured: about 10), and on
    // the classic ESP32 those by which SCL's high time exceeds SCL_HIGH_PERIOD.
    ulong LineLatency => apbOnly ? RiseCycles : 10;

    uint PeriodMask => olderLayout ? 0x3FFFu : 0x1FFu;
    ulong Period(uint offset) => registers.Read(offset) & PeriodMask;
    ulong LowCycles => Period(0x00) + 1;
    ulong HoldCycles => Math.Min(Period(0x30), LowCycles - 1);
    ulong HighCycles => Period(0x38);
    ulong RiseCycles => apbOnly ? ClassicRiseCycles : olderLayout ? (registers.Read(0x38) >> 14) & 0x3FFF : (registers.Read(0x38) >> 9) & 127;

    /// <summary>What the classic ESP32 adds to SCL_HIGH_PERIOD (TRM Table 21.3-1), by SCL_FILTER_CFG's SCL_FILTER_EN (bit 3) and
    /// SCL_FILTER_THRES (bits 0 to 2).</summary>
    ulong ClassicRiseCycles => registers.Read(0x50) is var filter && 0 == (filter & 1u << 3) ? 7 : 6 + Math.Max(2, filter & 7);

    /// <summary>The commands from the first to one that ends the transaction, on the lines.</summary>
    IEnumerable<Pause> Transaction()
    {
        while (Active && Commands > commandIndex)
        {
            uint current = command[commandIndex];
            int count = (int)(current & 255);
            uint operation = Op;
            switch (operation)
            {
                case OpRestart:
                    foreach (Pause step in StartOnLines()) yield return step;
                    break;
                case OpWrite when 0 < count && 0 == transmit.Count:
                    interruptRaw |= TransmitEmpty;
                    foreach (Pause step in StopOnLines()) yield return step;
                    interruptRaw |= TransComplete;
                    remaining = null;
                    yield break;
                case OpWrite when 0 < count:
                    foreach (Pause step in WriteOnLines()) yield return step;
                    break;
                case OpRead when byteIndex < count:
                    foreach (Pause step in ReadOnLines(0 != (current & (1u << 10)))) yield return step;
                    break;
                case OpStop:
                    // A STOP on an idle bus never comes to its end.
                    while (SclOut) yield return new(1ul << 40);
                    foreach (Pause step in StopOnLines()) yield return step;
                    break;
                case OpEnd:
                    busBusy = false;
                    mainState = MainEnd;
                    break;
            }
            if (arbitrationLost)
            {
                SclOut = SdaOut = true;
                // The other controller's STOP ends the transaction.
                yield return new(LineLatency, Until.SdaHigh);
                busBusy = false;
                interruptRaw |= TransComplete;
                remaining = null;
                yield break;
            }
            // A byte written has been taken at the acknowledge's sample.
            if (OpWrite != operation || 0 == count) Step();
            if (!stopDue) continue;
            // The byte was not acknowledged.
            stopDue = false;
            foreach (Pause step in StopOnLines()) yield return step;
            if (stopDone && Commands > commandIndex && OpStop == Op) command[commandIndex] |= 1u << 31;
            interruptRaw |= TransComplete;
            remaining = null;
        }
        remaining = null;
    }

    // SR's ARB_LOST: another controller holds SDA low under a 1.
    bool arbitrationLost;

    // Set when the acknowledge that a WRITE checks was missing, and whether the STOP then counts as the next command's.
    bool stopDue, stopDone;

    // The cycles of the low time that are over already, after a START.
    ulong lowSpent;

    /// <summary>SCL low for its period, with SDA changing after its hold time, then released.</summary>
    IEnumerable<Pause> LowTime(bool data)
    {
        SclOut = false;
        sclState = StateLow;
        ulong hold = HoldCycles - Math.Min(HoldCycles, lowSpent), rest = LowCycles - Math.Max(HoldCycles, lowSpent);
        lowSpent = 0;
        yield return new(hold);
        SdaOut = data;
        yield return new(rest);
        SclOut = true;
        sclState = StateRising;
    }

    /// <summary>A bit from SCL's fall to the end of its high time; <paramref name="sampled"/> takes SDA's level.</summary>
    IEnumerable<Pause> Bit(bool data, Action<bool>? sampled = null, bool last = false, bool arbitrates = false)
    {
        foreach (Pause step in LowTime(data)) yield return step;
        if (last) interruptRaw |= ByteDone;
        ulong rise = RiseCycles, high = HighCycles, sample = Math.Min(Period(0x34), rise + high);
        if (arbitrates && data)
        {
            yield return new(LineLatency, Until.SclHigh);
            if (!SdaHigh)
            {
                arbitrationLost = true;
                interruptRaw |= ArbitrationLost;
                yield break;
            }
            (rise, sample) = (rise - Math.Min(rise, LineLatency), sample - Math.Min(sample, LineLatency));
        }
        if (sample <= rise)
        {
            // SDA is sampled a time after SCL has risen, which is mostly within the wait.
            yield return new(sample, Until.SclHigh);
            sampled?.Invoke(SdaHigh);
            yield return new(rise - sample, Until.SclHigh);
            sclState = StateHigh;
            yield return new(high);
        }
        else
        {
            yield return new(rise, Until.SclHigh);
            sclState = StateHigh;
            yield return new(sample - rise);
            sampled?.Invoke(SdaHigh);
            yield return new(rise + high - sample);
        }
        SclOut = false;
        sclState = StateLow;
    }

    IEnumerable<Pause> StartOnLines()
    {
        bool first = SclOut;
        while (true)
        {
            if (!first)
            {
                foreach (Pause step in LowTime(true)) yield return step;
                yield return new(RiseCycles, Until.SclHigh);
                yield return new(Period(0x44));
            }
            first = false;
            sclState = StateStart;
            SdaOut = false;
            yield return new(Period(0x40));
            bool wasHigh = SclHigh;
            SclOut = false;
            yield return new(LineLatency);
            lowSpent = LineLatency;
            // Without a fall of SCL while SDA is low there was no START: the controller makes it again as a repeated one.
            if (!wasHigh || SclHigh || SdaHigh) continue;
            sclState = StateLow;
            busBusy = true;
            interruptRaw |= StartDetected;
            yield break;
        }
    }

    IEnumerable<Pause> StopOnLines()
    {
        foreach (Pause step in LowTime(false)) yield return step;
        yield return new(RiseCycles, Until.SclHigh);
        sclState = StateStop;
        yield return new(Period(0x4C));
        SdaOut = true;
        yield return new(0, Until.SdaHigh);
        // The classic ESP32's SCL_STOP_HOLD_TIME is a delay after the STOP.
        if (apbOnly) yield return new(Period(0x48));
        busBusy = false;
    }

    IEnumerable<Pause> WriteOnLines()
    {
        lineByte = TakeTransmit();
        mainState = MainWrite;
        bool lowestFirst = 0 != (registers.Read(0x04) & (1u << 6)), arbitrates = apbOnly || 0 != (registers.Read(0x04) & (1u << 9));
        for (int bit = 0; 8 > bit; ++bit)
        {
            bool one = 0 != (lineByte & (lowestFirst ? 1 << bit : 0x80 >> bit));
            foreach (Pause step in Bit(one, arbitrates: arbitrates)) yield return step;
            if (arbitrationLost) yield break;
        }
        mainState = MainWaitAck;
        foreach (Pause step in Bit(true, level =>
        {
            lineAck = !level;
            Step();
        }, true)) yield return step;
    }

    IEnumerable<Pause> ReadOnLines(bool acknowledge)
    {
        lineByte = 0;
        mainState = MainRead;
        bool lowestFirst = 0 != (registers.Read(0x04) & (1u << 7));
        for (int bit = 0; 8 > bit; ++bit)
        {
            int weight = lowestFirst ? 1 << bit : 0x80 >> bit;
            foreach (Pause step in Bit(true, level => { if (level) lineByte |= (byte)weight; })) yield return step;
        }
        mainState = MainSendAck;
        // ACK_VALUE (bit 10): 0 acknowledges.
        foreach (Pause step in Bit(acknowledge, null, true)) yield return step;
    }

    /// <summary>Goes on to the sequence's next pause.</summary>
    void Advance()
    {
        if (!sequence!.MoveNext())
        {
            sequence = null;
            return;
        }
        pause = sequence.Current;
        pauseBegan = now;
        pauseOver = now + (0 < pause.Cycles ? ClockTicks(pause.Cycles) : 0);
        stateTimedOut = false;
    }

    /// <summary>Whether the line has the level that the sequence waits for; if it did not at once, after the time a change takes to
    /// reach the controller.</summary>
    bool Reached()
    {
        bool reached = pause.Until switch
        {
            Until.SclHigh => SclHigh,
            Until.SdaHigh => SdaHigh,
            _ => true,
        };
        if (!reached) pauseOver = now + ClockTicks(LineLatency);
        return reached;
    }

    void WatchScl()
    {
        if (SclHigh == sclWasHigh) return;
        sclWasHigh = !sclWasHigh;
        sclEdge = now;
        timedOut = false;
    }

    // SCL_ST_TIME_OUT (0x78, bits 0 to 4), and TO's TIME_OUT_VALUE (bits 0 to 4) and TIME_OUT_EN (bit 5). The classic ESP32 has only
    // TIME_OUT_REG, 20 bits of APB cycles that SCL may keep one level; 0 is taken as no limit.
    void WatchTime()
    {
        if (olderLayout)
        {
            uint longest = registers.Read(0x0C) & 0xF_FFFF;
            if (timedOut || 0 == longest || now < sclEdge + longest) return;
            timedOut = true;
            interruptRaw |= TimeOut;
            return;
        }
        if (!stateTimedOut && Until.Over != pause.Until && now >= pauseBegan + ClockTicks(1ul << (int)Math.Min(23, registers.Read(0x78) & 31)))
        {
            stateTimedOut = true;
            interruptRaw |= StateTimeOut;
        }
        uint limit = registers.Read(0x0C);
        if (!timedOut && busBusy && 0 != (limit & (1u << 5)) && now >= sclEdge + ClockTicks(2ul << (int)(limit & 31)))
        {
            timedOut = true;
            interruptRaw |= TimeOut;
        }
    }

    public override void Tick(ulong ticks)
    {
        if (OnLines)
        {
            ulong end = now + ticks;
            if (null == sequence)
            {
                // The classic ESP32's GPIO matrix tells of each edge.
                if (!olderLayout) FollowLines();
                SlaveUntil(end);
                now = end;
                return;
            }
            WatchScl();
            while (null != sequence && pauseOver <= end)
            {
                now = Math.Max(now, pauseOver);
                if (!Reached()) continue;
                var before = (SclOut, SdaOut);
                Advance();
                if (before == (SclOut, SdaOut)) continue;
                LinesChanged?.Invoke((end - now) / Hz);
                WatchScl();
            }
            now = end;
            if (null != sequence) WatchTime();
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
                byte b = OnLines ? lineByte : TakeTransmit();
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
                    interruptRaw |= Nack;
                    // Before the command's last byte, its COMMAND_DONE stays clear, and so does that of the STOP that follows (measured on an
                    // ESP32-C6's low-power controller).
                    bool done = byteIndex + 1 >= count;
                    if (done) command[commandIndex] |= 1u << 31;
                    addressed.Clear();
                    if (OnLines)
                    {
                        ++commandIndex;
                        stopDue = true;
                        stopDone = done;
                        return;
                    }
                    nacked = true;
                    remaining = null;
                    return;
                }
                // RESP_REC gives the level of the acknowledges that no command checks, as measured.
                if (OnLines && 0 == (c & (1u << 8))) nacked = !ack;
                if (++byteIndex < count) return;
                break;
            }
            case OpRead when byteIndex < count:
            {
                // ACK_VALUE (bit 10): 0 acknowledges, asking for another byte.
                bool more = 0 == (c & (1u << 10));
                byte b = OnLines ? lineByte : (byte)0xFF;
                foreach (var device in addressed) b &= device.Read(more);
                if (32 > receive.Count) Receive(b);
                else if (OnLines)
                {
                    interruptRaw |= ReceiveOverflow | Stretched;
                    stretchCause = CauseReceiveFull;
                }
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
