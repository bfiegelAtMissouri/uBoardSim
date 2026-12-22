// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 33 (Remote Control Peripheral); ESP32-C6
// Technical Reference Manual, version 1.2, chapter 37. Register offsets and fields from ESP-IDF
// components/soc/esp32c3/register/soc/rmt_reg.h and components/soc/esp32c6/register/soc/rmt_reg.h.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The remote control peripheral of the ESP32-C3 and ESP32-C6: two transmit channels (0 and 1) and two receive
/// channels (2 and 3), each with a 48-word block of the channel RAM at 0x400. Its registers are the ESP32-S3's with
/// fewer channels, so this block maps each of them onto the S3's model (<see cref="Rmt"/>): transmit channels 0 and 1
/// are the S3's channels 0 and 1, receive channels 2 and 3 its CH4 and CH5, and RAM blocks 2 and 3 its blocks 4 and 5.
/// The receive channels' MEM_SIZE (bits 23 to 25 here, 24 to 27 on the S3), the status registers, and the interrupt
/// bits (TX_END 0 and 1, RX_END 2 and 3, ERR 4 to 7, TX_THR_EVENT 8 and 9, RX_THR_EVENT 10 and 11, TX_LOOP 12 and 13)
/// are rearranged on the way. The ESP32-C6 sets the group clock in the PCR (PCR_RMT_SCLK_CONF), which is not read: its
/// receive channels count as if the group clock were 80 MHz. A transmit channel's timing does not depend on it.
/// </summary>
public sealed class CompactRmt : EspDevice
{
    const uint RamBase = 0x400;
    const int BlockBytes = Rmt.MemoryWords * 4;

    /// <param name="rxSignal">The GPIO matrix input signal of receive channel 2 (RMT_SIG_IN0_IDX).</param>
    public CompactRmt(int rxSignal) => Model = new Rmt { RxSignal = rxSignal, EndsFramesAfterEdges = true };

    /// <summary>The ESP32-S3 model that holds the state.</summary>
    public Rmt Model { get; }

    // (compact bit, S3 bit) pairs of the interrupt registers.
    static readonly (int Compact, int S3)[] InterruptBits =
    [
        (0, 0), (1, 1), (2, 16), (3, 17), (4, 4), (5, 5), (6, 20), (7, 21), (8, 8), (9, 9), (10, 24), (11, 25),
        (12, 12), (13, 13),
    ];

    static uint ToS3Interrupts(uint value)
    {
        uint result = 0;
        foreach (var (compact, s3) in InterruptBits)
            if (0 != (value & (1u << compact))) result |= 1u << s3;
        return result;
    }

    static uint FromS3Interrupts(uint value)
    {
        uint result = 0;
        foreach (var (compact, s3) in InterruptBits)
            if (0 != (value & (1u << s3))) result |= 1u << compact;
        return result;
    }

    /// <summary>The S3 offset of a register other than the interrupt and status registers, or null.</summary>
    static uint? S3Offset(uint offset) => offset switch
    {
        0x00 or 0x04 => offset,
        0x08 or 0x0C => offset + 0x08,
        0x10 or 0x14 => offset + 0x10,
        >= 0x18 and <= 0x24 => offset + 0x18,
        0x48 or 0x4C => offset + 0x38,
        0x50 or 0x54 => offset + 0x40,
        0x58 or 0x5C => offset + 0x48,
        0x60 or 0x64 => offset + 0x50,
        0x68 or 0x6C or 0x70 => offset + 0x58,
        >= RamBase and < RamBase + 2 * BlockBytes => offset - RamBase + 0x800,
        >= RamBase + 2 * BlockBytes and < RamBase + 4 * BlockBytes => offset - RamBase + 2 * BlockBytes + 0x800,
        _ => null,
    };

    /// <summary>A receive channel's CHmCONF0: MEM_SIZE moves between bits 23 to 25 and the S3's bits 24 to 27.
    /// </summary>
    static bool IsReceiveConf0(uint offset) => 0x18 == offset || 0x20 == offset;

    readonly RegRam other = new();

    public override ulong InterruptSources => Model.InterruptSources;

    public override ClockDomain? Clock => Model.Clock;

    public override void Tick(ulong ticks) => Model.Tick(ticks);

    public override ulong? NextDeadline => Model.NextDeadline;

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x28 or 0x2C:
            {
                // CHnSTATUS: MEM_RADDR_EX (bits 0 to 8), STATE (9 to 11), APB_MEM_WADDR (12 to 20), MEM_EMPTY (22).
                uint status = Model.Read(0x50 + (offset - 0x28));
                return ((status >> 11) & 0x1FF) << 12 | ((status >> 22) & 7) << 9 | ((status >> 25) & 1) << 22;
            }
            case 0x30 or 0x34:
            {
                // CHmSTATUS: MEM_WADDR_EX (bits 0 to 8) counts from block 2 here and from block 4 on the S3; STATE
                // (bits 22 to 24) is where it is.
                int n = (int)(offset - 0x30) / 4;
                uint status = Model.Read(0x60 + (uint)n * 4);
                uint written = (status & 0x3FF) - (uint)((n + 4) * Rmt.MemoryWords);
                return ((uint)((n + 2) * Rmt.MemoryWords) + written) & 0x1FF | status & (7u << 22);
            }
            case 0x38: return FromS3Interrupts(Model.Read(0x70));
            case 0x3C: return FromS3Interrupts(Model.Read(0x74));
            case 0x40: return FromS3Interrupts(Model.Read(0x78));
            case 0x44: return 0;
            case 0xCC: return other.Read(offset);
        }
        if (S3Offset(offset) is not uint s3) return other.Read(offset);
        uint value = Model.Read(s3);
        if (IsReceiveConf0(offset)) value = (value & ~(0xFu << 24)) | ((value >> 24) & 7) << 23;
        return value;
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x40: return Model.Write(0x78, ToS3Interrupts(value));
            case 0x44: return Model.Write(0x7C, ToS3Interrupts(value));
            case 0x28 or 0x2C or 0x30 or 0x34 or 0x38 or 0x3C: return WriteEffect.None;
        }
        if (S3Offset(offset) is not uint s3)
        {
            other.Write(offset, value);
            return WriteEffect.None;
        }
        if (IsReceiveConf0(offset)) value = (value & ~(0xFu << 23)) | ((value >> 23) & 7) << 24;
        return Model.Write(s3, value);
    }
}
