// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The checksum of the RTC fast memory that SYSTEM's RTC_FASTMEM_CONFIG and RTC_FASTMEM_CRC (the next register) give on the ESP32-C3 and ESP32-S3: ESP-IDF
/// has it computed before an ESP32-C3's deep sleep. As a XIAO ESP32C3 showed (tools/measurements/esp_rtc_crc), it is the usual CRC-32 of RTC_MEM_CRC_LEN + 1 words from word
/// RTC_MEM_CRC_ADDR on, inverted, and RTC_MEM_CRC_FINISH stays set until the next start. There it took a clock cycle for a word; here it is done at once.
/// </summary>
static class RtcMemoryCrc
{
    const uint Start = 1u << 8, Finish = 1u << 31;

    /// <summary>What a write to RTC_FASTMEM_CONFIG leaves in it, and the new checksum if it starts one.</summary>
    public static (uint Config, uint? Crc) Write(uint value, uint before, ReadOnlySpan<byte> memory)
    {
        if (0 == (value & Start) || 0 != (before & Start)) return (value & ~Finish | before & Finish, null);
        int first = 4 * (int)(value >> 9 & 0x7FF), length = 4 * (int)((value >> 20 & 0x7FF) + 1);
        uint crc = uint.MaxValue;
        for (int at = 0; length > at; ++at)
        {
            crc ^= memory[(first + at) % memory.Length];
            for (int bit = 0; 8 > bit; ++bit) crc = 0 != (crc & 1) ? crc >> 1 ^ 0xEDB8_8320 : crc >> 1;
        }
        // The usual CRC-32 is inverted at its end; this one is inverted once more.
        return (value | Finish, crc);
    }
}
