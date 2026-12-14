// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP2350-9, RP2350-12, RP2350-13, RP2350-15, and RP2350-2: the always-on timer through pico-sdk's aon_timer and powman functions,
// the SHA-256 block through pico_sha256 with and without DMA (a whole-word message, an unaligned one written in bytes,
// and FIPS 180-2's one million 'a's), HSTX's FIFO and shift rate, the XIP streaming FIFO, and the unique board ID
// with the factory OTP rows. Nothing is wired. Drag rp2350_audit3.uf2 onto the
// RP2350 drive, open the board's serial port, and copy what it prints; it measures once and repeats the printout every
// 5 seconds. The simulator's tests run the same program.

#include <stdio.h>
#include <string.h>
#include <time.h>
#include "pico/stdlib.h"
#include "pico/aon_timer.h"
#include "pico/sha256.h"
#include "pico/unique_id.h"
#include "hardware/powman.h"
#include "hardware/structs/powman.h"
#include "hardware/structs/hstx_ctrl.h"
#include "hardware/structs/hstx_fifo.h"
#include "hardware/structs/xip.h"
#include "hardware/structs/xip_aux.h"
#include "hardware/structs/systick.h"
#include "hardware/clocks.h"
#include "hardware/resets.h"
#include "hardware/regs/addressmap.h"

static char report[4096];
static int length;

#define TIMEOUT_HSTX 0x00100000u
#define PRINT(...) (length += snprintf(report + length, sizeof report - length, __VA_ARGS__))

static volatile uint64_t alarm_fired_us;

static void on_alarm(void)
{
    alarm_fired_us = time_us_64();
}

static void aon(void)
{
    // RP2350-9: aon_timer_start uses the crystal; READ_TIME against the microsecond timer.
    struct timespec ts = {.tv_sec = 1000, .tv_nsec = 0};
    bool started = aon_timer_start(&ts);
    PRINT("RP2350-9 aon_timer_start %d running %d TIMER 0x%08lx\n", started, aon_timer_is_running(),
          powman_hw->timer);
    uint64_t start_us = time_us_64();
    uint64_t start_ms = powman_timer_get_ms();
    sleep_ms(2500);
    uint64_t elapsed_us = time_us_64() - start_us;
    uint64_t elapsed_ms = powman_timer_get_ms() - start_ms;
    aon_timer_get_time(&ts);
    PRINT("crystal: %llu ms of the AON timer in %llu us; aon_timer_get_time %lld.%03ld\n", elapsed_ms, elapsed_us,
          (long long)ts.tv_sec, ts.tv_nsec / 1000000);

    // The low-power oscillator at its default 32.768 kHz setting.
    powman_timer_set_1khz_tick_source_lposc_with_hz(32768);
    PRINT("LPOSC: TIMER 0x%08lx\n", powman_hw->timer);
    start_us = time_us_64();
    start_ms = powman_timer_get_ms();
    sleep_ms(5000);
    elapsed_us = time_us_64() - start_us;
    elapsed_ms = powman_timer_get_ms() - start_ms;
    PRINT("LPOSC: %llu ms of the AON timer in %llu us\n", elapsed_ms, elapsed_us);
    powman_timer_set_1khz_tick_source_xosc();
    PRINT("back to the crystal: TIMER 0x%08lx\n", powman_hw->timer);

    // The alarm, 1.5 s ahead.
    aon_timer_get_time(&ts);
    struct timespec alarm = ts;
    alarm.tv_nsec += 500000000;
    alarm.tv_sec += 1 + alarm.tv_nsec / 1000000000;
    alarm.tv_nsec %= 1000000000;
    alarm_fired_us = 0;
    uint64_t set_us = time_us_64();
    aon_timer_enable_alarm(&alarm, on_alarm, false);
    while (0 == alarm_fired_us && 3000000 > time_us_64() - set_us) tight_loop_contents();
    PRINT("alarm 1.5 s ahead fired after %llu us; TIMER 0x%08lx INTR 0x%08lx\n",
          alarm_fired_us ? alarm_fired_us - set_us : 0, powman_hw->timer, powman_hw->intr);
    aon_timer_disable_alarm();

    // CLEAR zeroes the time without stopping it.
    hw_set_bits(&powman_hw->timer, POWMAN_PASSWORD_BITS | POWMAN_TIMER_CLEAR_BITS);
    uint64_t after_clear = powman_timer_get_ms();
    PRINT("after CLEAR: %llu ms, TIMER 0x%08lx\n", after_clear, powman_hw->timer);
    // A write without the password.
    powman_hw->timer = POWMAN_TIMER_RUN_BITS;
    PRINT("write without the password: TIMER 0x%08lx BADPASSWD %lu\n", powman_hw->timer,
          powman_hw->badpasswd & 1);
    aon_timer_stop();
}

static void print_digest(const char *label, const sha256_result_t *result, uint64_t us)
{
    PRINT("%s:", label);
    for (int i = 0; SHA256_RESULT_BYTES > i; ++i) PRINT("%02x", result->bytes[i]);
    PRINT(" (%llu us)\n", us);
}

static void digest(const char *label, const uint8_t *data, size_t size, bool use_dma, int repeat)
{
    pico_sha256_state_t state;
    uint64_t start = time_us_64();
    if (PICO_OK != pico_sha256_start_blocking(&state, SHA256_BIG_ENDIAN, use_dma)) {
        PRINT("%s: start failed\n", label);
        return;
    }
    for (int i = 0; repeat > i; ++i) pico_sha256_update_blocking(&state, data, size);
    sha256_result_t result;
    pico_sha256_finish(&state, &result);
    print_digest(label, &result, time_us_64() - start);
}

static uint8_t buffer[10001];

static void sha(void)
{
    PRINT("RP2350-12 SHA-256\n");
    // "abc" (FIPS 180-2 example 1): ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad.
    digest("abc", (const uint8_t *)"abc", 3, false, 1);
    digest("abc with DMA", (const uint8_t *)"abc", 3, true, 1);
    // 56 bytes, FIPS 180-2 example 2: 248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1.
    const char *two = "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq";
    digest("two blocks", (const uint8_t *)two, strlen(two), false, 1);
    // From an odd address, so pico_sha256 writes bytes until the data is aligned: the same digest as two blocks.
    memcpy(buffer + 1, two, strlen(two));
    digest("two blocks, unaligned", buffer + 1, strlen(two), false, 1);
    // One million 'a's (FIPS 180-2 example 3): cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0.
    memset(buffer, 'a', 10000);
    digest("1M a", buffer, 10000, false, 100);
    digest("1M a with DMA", buffer, 10000, true, 100);
}

// RP2350-13: HSTX's FIFO and shift rate, with no pin given to HSTX.
static void hstx(void)
{
    reset_unreset_block_num_wait_blocking(RESET_HSTX);
    systick_hw->csr = 0;
    systick_hw->rvr = 0x00FFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
    PRINT("RP2350-13 HSTX, clk_sys %lu Hz, clk_hstx %lu Hz; reset CSR 0x%08lx EXPAND_SHIFT 0x%08lx STAT 0x%08lx\n",
          clock_get_hz(clk_sys), clock_get_hz(clk_hstx), hstx_ctrl_hw->csr, hstx_ctrl_hw->expand_shift,
          hstx_fifo_hw->stat);
    for (uint32_t i = 0; 9 > i; ++i) hstx_fifo_hw->fifo = i;
    uint32_t full = hstx_fifo_hw->stat;
    hstx_fifo_hw->stat = HSTX_FIFO_STAT_WOF_BITS;
    PRINT("9 words written with EN clear: STAT 0x%08lx, after clearing WOF 0x%08lx\n", full, hstx_fifo_hw->stat);
    // N_SHIFTS 4 and 32 (0): cycles of clk_sys from EN until EMPTY, polling STAT.
    for (int pass = 0; 2 > pass; ++pass) {
        uint32_t shifts = 0 == pass ? 4 : 0;
        hstx_ctrl_hw->csr = 0;
        while (8 > (hstx_fifo_hw->stat & 0xFF)) hstx_fifo_hw->fifo = 0x12345678;
        uint32_t csr = shifts << HSTX_CTRL_CSR_N_SHIFTS_LSB | 8u << HSTX_CTRL_CSR_SHIFT_LSB | 1u << HSTX_CTRL_CSR_CLKDIV_LSB;
        uint32_t start = systick_hw->cvr;
        hstx_ctrl_hw->csr = csr | HSTX_CTRL_CSR_EN_BITS;
        uint32_t level[8], at[8];
        int n = 0;
        while (8 > n) {
            uint32_t stat = hstx_fifo_hw->stat;
            at[n] = (start - systick_hw->cvr) & 0x00FFFFFF;
            level[n++] = stat & 0x3FF;
            if (stat & HSTX_FIFO_STAT_EMPTY_BITS) break;
        }
        uint32_t empty = TIMEOUT_HSTX;
        while (!(hstx_fifo_hw->stat & HSTX_FIFO_STAT_EMPTY_BITS) && TIMEOUT_HSTX > ((start - systick_hw->cvr) & 0x00FFFFFF))
            tight_loop_contents();
        empty = (start - systick_hw->cvr) & 0x00FFFFFF;
        PRINT("N_SHIFTS %lu: EMPTY after %lu cycles; STAT samples", 0 == shifts ? 32 : shifts, empty);
        for (int i = 0; n > i; ++i) PRINT(" %lu@%lu", level[i], at[i]);
        PRINT("\n");
    }
    hstx_ctrl_hw->csr = 0;
}

// RP2350-15: the XIP streaming FIFO, read through XIP_CTRL and XIP_AUX, against the same words read through the window.
static void xip_stream(void)
{
    const volatile uint32_t *flash = (const volatile uint32_t *)XIP_NOCACHE_NOALLOC_BASE;
    PRINT("RP2350-15 XIP stream: STAT 0x%08lx CTRL 0x%08lx\n", xip_ctrl_hw->stat, xip_ctrl_hw->ctrl);
    xip_ctrl_hw->stream_ctr = 0;
    while (!(xip_ctrl_hw->stat & XIP_STAT_FIFO_EMPTY_BITS)) (void)xip_ctrl_hw->stream_fifo;
    xip_ctrl_hw->stream_addr = XIP_BASE + 0x100;
    xip_ctrl_hw->stream_ctr = 4;
    busy_wait_us(10);
    uint32_t stat = xip_ctrl_hw->stat, ctr = xip_ctrl_hw->stream_ctr, addr = xip_ctrl_hw->stream_addr;
    uint32_t got[4];
    got[0] = xip_ctrl_hw->stream_fifo;
    got[1] = xip_aux_hw->stream;
    busy_wait_us(10);
    got[2] = xip_ctrl_hw->stream_fifo;
    got[3] = xip_aux_hw->stream;
    PRINT("after 10 us: STAT 0x%08lx STREAM_CTR %lu STREAM_ADDR 0x%08lx; words", stat, ctr, addr);
    for (int i = 0; 4 > i; ++i) PRINT(" %08lx/%08lx", got[i], flash[0x40 + i]);
    PRINT("; then STAT 0x%08lx STREAM_CTR %lu STREAM_ADDR 0x%08lx\n", xip_ctrl_hw->stat, xip_ctrl_hw->stream_ctr,
          xip_ctrl_hw->stream_addr);
}

static void board_id(void)
{
    char id[2 * PICO_UNIQUE_BOARD_ID_SIZE_BYTES + 1];
    pico_get_unique_board_id_string(id, sizeof id);
    PRINT("RP2350-2 unique board ID %s\nOTP rows 0x000 to 0x03f, raw:", id);
    // The factory information rows: CHIPID, RANDID, the oscillator calibrations, NUM_GPIOS, and INFO_CRC.
    for (int row = 0; 0x40 > row; ++row) {
        if (0 == row % 8) PRINT("\n%03x:", row);
        PRINT(" %06lx", ((volatile uint32_t *)OTP_DATA_RAW_BASE)[row] & 0xFFFFFF);
    }
    PRINT("\n");
}

int main(void)
{
    stdio_init_all();
    sleep_ms(3000);
    PRINT("RP2350 audit 3\n");
    board_id();
    sha();
    hstx();
    xip_stream();
    aon();
    PRINT("done\n");
    while (true) {
        printf("%s", report);
        sleep_ms(5000);
    }
}
