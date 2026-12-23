// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual, chapter 20 (SPI Controller): 20.3.1 and 20.3.2 (the slave's formats and commands), Table
// 20.4-2 and 20.4.2 (its clock phase and timing), and registers 20.8 and 20.15 to 20.21; register fields from ESP-IDF v4.4.7
// components/soc/esp32/include/soc/spi_reg.h. The driver's use of them, the output delay, and what becomes of short transfers are from
// ESP-IDF v5.1.4: components/hal/spi_slave_hal_iram.c, hal/esp32/include/hal/spi_ll.h, and the programming guide's spi_slave.rst.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The slave (SPI_SLAVE_REG's SLAVE_MODE, bit 30) on its lines: CLK, CS0, and D are inputs, and Q is driven while CS0 is low. Setting
/// USR arms one transaction, which begins as CS0 falls and ends as it rises, with TRANS_DONE.
///
/// Clock: CK_I_EDGE set, a clock edge that rises brings out the next bit of Q, else one that falls; the first bit is out from the
/// beginning. MISO_DELAY_MODE holds Q back by half cycles, so that a whole one makes the first clock edge bring out the first bit
/// (modes 1 and 3), and MISO_DELAY_NUM by APB cycles. D is taken at the falling edge with CK_IDLE_EDGE set and else at the rising
/// one, as it was MOSI_DELAY_MODE and MOSI_DELAY_NUM before. With these rules, each column of Table 20.4-2 gives its SPI mode. Q
/// changes 3.5 APB cycles after the clock's edge, and 5.5 if the clock comes through the GPIO matrix.
///
/// Full duplex (DOUTDIN): with USR_MISO, Q sends SPI_SLV_WRBUF_DLEN + 1 bits, and with USR_MOSI, SPI_SLV_RDBUF_DLEN + 1 bits of D are
/// kept (the driver sets both registers alike). SPI_SLV_RD_BIT is then the number of bits, or that length - 1 once all have come. The
/// data is in the buffer words or, with a link started, in memory. DMA stores whole words only, and a transfer that ends early leaves
/// its last descriptor with the DMA engine.
///
/// Half duplex: a command of USER2's COMMAND_BITLEN + 1 bits, from Table 20.3-1 or, with SLV_CMD_DEFINE, from SPI_SLAVE3_REG; an
/// address, which is passed over, in the buffer's operations; dummy cycles by SPI_SLAVE1_REG and SPI_SLAVE2_REG; and the data, of
/// the buffer or of the status register. Each operation has its own interrupt besides TRANS_DONE.
/// </summary>
public sealed partial class ClassicSpi
{
    const uint IsSlave = 1u << 30, SyncReset = 1u << 31, CommandsDefined = 1u << 27, BufferEnable = 1u << 29, StatusEnable = 1u << 28;
    const uint InputEdge = 1u << 6, UserMiso = 1u << 28, UserMosi = 1u << 27;
    const uint ReadStatus = 0x10, WriteStatus = 0x30, Slave1 = 0x3C, Slave2 = 0x40, Slave3 = 0x44, WriteLength = 0x48, ReadLength = 0x4C, BitsRead = 0x64;
    const double OutputDelay = 3.5, MatrixDelay = 2;

    /// <summary>What a half-duplex command asks for, by its number in Table 20.3-1; 6 writes the buffer and then reads it.</summary>
    enum Operation { None = 0, WriteStatus = 1, WriteBuffer = 2, ReadBuffer = 3, ReadStatus = 4, WriteThenRead = 6, FullDuplex = 8 }

    (SpiLine Line, Action<bool> Heard)[] slaveListeners = [];
    bool listening;

    // The transaction: armed by USR, and under way while CS0 is low.
    bool armed, engaged, selected, clockLevel;
    double slaveNow;
    Operation operation;
    // The clock's edges that brought out a bit, as they were after each of the last edges, and those that took one.
    int launches, launchesBefore, launchesBeforeThat, latches;
    int inStart, outStart, shown;
    readonly List<bool> received = [];
    bool[] outgoing = [];
    readonly Queue<(double At, int Bit)> launching = new();
    // The times of the clock's last two edges, and D's latest changes.
    double lastEdge, edgeBefore;
    readonly Queue<(double At, bool Level)> dataChanges = new();
    bool dataBefore = true;

    bool SlaveMode => listening;

    uint SlaveBits(uint register) => (ram.Read(register) & 0xFFFFFF) + 1;

    void WriteSlave(uint value)
    {
        ram.Set(layout.Slave, value & ~SlaveReadOnly | ram.Read(layout.Slave) & SlaveReadOnly);
        if (0 != (value & SyncReset)) EndSlave();
        FollowSlaveLines();
    }

    /// <summary>Listens to the lines while the controller is a slave.</summary>
    void FollowSlaveLines()
    {
        bool slave = layout.HasSlave && null != gpio && 0 != (ram.Read(layout.Slave) & IsSlave);
        if (slave == listening) return;
        listening = slave;
        armed = false;
        EndSlave();
        // An input that nothing is routed to is high, as an open pad is; ListenOn tells of one that is low.
        selected = false;
        clockLevel = dataBefore = true;
        dataChanges.Clear();
        foreach (var (line, heard) in slaveListeners)
            if (slave) gpio!.ListenOn(signals[(int)line], heard, unrouted: true);
            else gpio!.StopListening(heard);
        ReportLines(0);
    }

    void EndSlave()
    {
        engaged = false;
        received.Clear();
        launching.Clear();
        launches = launchesBefore = launchesBeforeThat = latches = shown = 0;
        (operation, outgoing) = (Operation.None, []);
    }

    void Arm()
    {
        armed = true;
        if (selected && !engaged) Engage();
    }

    void Engage()
    {
        EndSlave();
        engaged = true;
        if (0 == (ram.Read(layout.User) & 1)) return;
        operation = Operation.FullDuplex;
        inStart = outStart = 0;
        if (0 != (ram.Read(layout.User) & UserMiso)) outgoing = SlaveData();
    }

    /// <summary>The data the slave sends, from the buffer or by DMA.</summary>
    bool[] SlaveData()
    {
        int count = (int)SlaveBits(WriteLength), length = (count + 7) / 8;
        return SlaveBitsOf(OutByDma ? ReadDescriptors(ram.Read(layout.OutLink), length) : ReadWords(length, MisoHighPart), count);
    }

    bool[] SlaveBitsOf(byte[] bytes, int count)
    {
        var bits = new List<bool>(count);
        AppendBits(bits, bytes, count, 0 != (ram.Read(ControlRegister) & LeastBitFirstOut));
        return [.. bits];
    }

    bool SlaveLevel => !engaged || outStart > shown || outgoing.Length <= shown - outStart || outgoing[shown - outStart];

    bool SlaveDrives => engaged;

    /// <summary>When the edge being heard happened, in APB cycles.</summary>
    double HeardAt => slaveNow - gpio!.EdgeAge * apbHz();

    void SelectHeard(bool level)
    {
        selected = !level;
        if (selected && armed && !engaged) Engage();
        else if (!selected && engaged) FinishSlave();
        ReportLines(gpio!.EdgeAge * apbHz());
    }

    void DataHeard(bool level)
    {
        dataChanges.Enqueue((HeardAt, level));
        while (64 < dataChanges.Count) dataBefore = dataChanges.Dequeue().Level;
    }

    /// <summary>D's level just before <paramref name="time"/>.</summary>
    bool DataAt(double time)
    {
        bool level = dataBefore;
        foreach (var (at, changed) in dataChanges)
        {
            if (time <= at) break;
            level = changed;
        }
        return level;
    }

    void ClockHeard(bool level)
    {
        if (level == clockLevel) return;
        clockLevel = level;
        double at = HeardAt;
        if (engaged)
        {
            uint control2 = ram.Read(Control2);
            bool edge = 0 != (ram.Read(layout.User) & InputEdge);
            if (level != (0 != (ram.Read(Pin) & ClockIdleHigh)))
            {
                double sampledAt = HalfCycles(control2 >> 21, edge) switch { 0 => at, 1 => lastEdge, _ => edgeBefore };
                Latch(DataAt(sampledAt - (control2 >> 23 & 7)));
            }
            (launchesBeforeThat, launchesBefore) = (launchesBefore, launches);
            if (level == edge) ++launches;
            int bit = HalfCycles(control2 >> 16, edge) switch { 0 => launches, 1 => launchesBefore, _ => launchesBeforeThat };
            launching.Enqueue((at + OutputDelay + (gpio!.FromMatrix(signals[(int)SpiLine.Clock]) ? MatrixDelay : 0) + (control2 >> 18 & 7), bit));
        }
        (edgeBefore, lastEdge) = (lastEdge, at);
        LaunchDue();
    }

    /// <summary>The slave takes a bit of D.</summary>
    void Latch(bool bit)
    {
        ++latches;
        if (Operation.FullDuplex != operation && CommandBits >= latches)
        {
            received.Add(bit);
            if (CommandBits == latches) Decode();
            return;
        }
        if (latches > inStart && received.Count < InLimit) received.Add(bit);
    }

    int CommandBits => (int)(ram.Read(layout.User + 8) >> 28) + 1;

    /// <summary>The bits an operation takes in.</summary>
    uint InLimit => operation switch
    {
        Operation.FullDuplex or Operation.WriteBuffer or Operation.WriteThenRead => SlaveBits(ReadLength),
        Operation.WriteStatus => StatusBits,
        _ => 0,
    };

    uint StatusBits => (ram.Read(Slave1) >> 27) + 1;

    /// <summary>A half-duplex command has come: lays out the operation it asks for.</summary>
    void Decode()
    {
        uint slave = ram.Read(layout.Slave);
        byte[] bytes = ToBytes(received, 0, received.Count, 0 != (ram.Read(ControlRegister) & LeastBitFirstIn));
        uint command = 8 > received.Count ? (uint)bytes[0] >> (8 - received.Count) : bytes[0];
        received.Clear();
        ram.Set(layout.Slave, slave & ~(7u << 17) | (command & 7) << 17);
        if (0 != (slave & CommandsDefined))
        {
            uint defined = ram.Read(Slave3);
            command = command == defined >> 24 ? 1 : command == (defined >> 8 & 0xFF) ? 2 : command == (defined & 0xFF) ? 3u : command == (defined >> 16 & 0xFF) ? 4u : 0;
        }
        var asked = (Operation)command;
        bool onStatus = asked is Operation.WriteStatus or Operation.ReadStatus,
            onBuffer = asked is Operation.WriteBuffer or Operation.ReadBuffer or Operation.WriteThenRead;
        operation = (onStatus && 0 != (slave & StatusEnable)) || (onBuffer && 0 != (slave & BufferEnable)) ? asked : Operation.None;
        if (Operation.None == operation) return;
        uint lengths = ram.Read(Slave1), cycles = ram.Read(Slave2);
        // SPI_SLAVE1_REG's dummy enables, bits 0 to 3, and SPI_SLAVE2_REG's cycles: read-buffer, write-buffer, read-status, write-status.
        var (enable, shift) = operation switch
        {
            Operation.ReadBuffer => (0, 16), Operation.ReadStatus => (2, 0), Operation.WriteStatus => (3, 8), _ => (1, 24),
        };
        int address = onStatus ? 0 : (int)(lengths >> (Operation.ReadBuffer == operation ? 10 : 4) & 0x3F) + 1;
        inStart = outStart = latches + address + (0 != (lengths & 1u << enable) ? (int)(cycles >> shift & 0xFF) + 1 : 0);
        if (Operation.WriteThenRead == operation) outStart += (int)SlaveBits(ReadLength);
        else if (Operation.ReadBuffer == operation) outgoing = SlaveData();
        else if (Operation.ReadStatus == operation)
        {
            uint status = ram.Read(0 != (lengths & 1u << 25) ? WriteStatus : ReadStatus);
            outgoing = SlaveBitsOf(BitConverter.GetBytes(status), (int)StatusBits);
        }
    }

    /// <summary>Command 6 sends the buffer the master has just written.</summary>
    void StoreBeforeReading()
    {
        if (Operation.WriteThenRead != operation || 0 < outgoing.Length || received.Count < InLimit) return;
        StoreReceived();
        outgoing = SlaveData();
    }

    void StoreReceived()
    {
        byte[] bytes = ToBytes(received, 0, received.Count, 0 != (ram.Read(ControlRegister) & LeastBitFirstIn));
        if (InByDma) WriteDescriptors(ram.Read(layout.InLink), bytes[..(bytes.Length & ~3)], received.Count == InLimit);
        else WriteWords(bytes, MosiHighPart);
    }

    /// <summary>CS0 has risen: the transaction ends.</summary>
    void FinishSlave()
    {
        bool takesData = operation switch
        {
            Operation.FullDuplex => 0 != (ram.Read(layout.User) & UserMosi),
            Operation.WriteBuffer => true,
            Operation.WriteThenRead => 0 == outgoing.Length,
            _ => false,
        };
        bool sends = Operation.FullDuplex == operation && 0 != (ram.Read(layout.User) & UserMiso) || operation is Operation.ReadBuffer or Operation.WriteThenRead;
        bool outDone = sends && OutByDma, inDone = takesData && InByDma && received.Count == InLimit;
        if (takesData) StoreReceived();
        if (Operation.WriteStatus == operation)
        {
            byte[] status = new byte[4];
            ToBytes(received, 0, received.Count, 0 != (ram.Read(ControlRegister) & LeastBitFirstIn)).CopyTo(status, 0);
            uint mask = (uint)((1ul << 8 * ((received.Count + 7) / 8)) - 1);
            ram.Set(WriteStatus, ram.Read(WriteStatus) & ~mask | BitConverter.ToUInt32(status));
        }
        uint length = Operation.ReadStatus == operation ? StatusBits : SlaveBits(Operation.ReadBuffer == operation ? WriteLength : ReadLength);
        uint count = (uint)Math.Max(0, latches - inStart);
        ram.Set(BitsRead, length <= count ? length - 1 : count);
        uint interrupts = TransDone | operation switch
        {
            Operation.ReadBuffer => 1u, Operation.WriteBuffer => 2u, Operation.WriteThenRead => 3u, Operation.ReadStatus => 4u, Operation.WriteStatus => 8u, _ => 0,
        };
        armed = false;
        EndSlave();
        RaiseDone(outDone, inDone, interrupts);
    }

    ulong? SlaveDeadline => 0 < launching.Count ? (ulong)Math.Max(1, Math.Ceiling(launching.Peek().At - slaveNow)) : null;

    void SlaveTick(ulong ticks)
    {
        slaveNow += ticks;
        LaunchDue();
    }

    /// <summary>Q changes to the bits whose time has come.</summary>
    void LaunchDue()
    {
        while (0 < launching.Count && launching.Peek().At <= slaveNow)
        {
            var (at, bit) = launching.Dequeue();
            if (bit == shown) continue;
            StoreBeforeReading();
            shown = bit;
            ReportLines(slaveNow - at);
        }
    }
}
