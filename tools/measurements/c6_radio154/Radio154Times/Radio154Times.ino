// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The times of the ESP32-C6's 802.15.4 radio with no other radio to answer it: a frame sent, the wait for an acknowledgment that
// does not come, a clear channel's assessment, an energy scan, its two timers, and what its status registers hold. Espressif's
// driver turns the radio on; then the program gives the commands itself, with interrupts off, and reads the CPU's cycle counter
// as each event comes. It writes only the registers that driver writes. The printout repeats every few seconds.

#include "esp_ieee802154.h"
#include "esp_cpu.h"
#include "hal/ieee802154_ll.h"

const uint32_t Base = 0x600A3000, AllEvents = 0x1FFF;
// The radio's own event task matrix, as Espressif's driver uses it: enable, its set and clear registers, and channel 0's event and task.
const uint32_t MatrixEnableSet = 0x600A8804, MatrixEnableClear = 0x600A8808, MatrixEvent0 = 0x600A8818, MatrixTask0 = 0x600A881C;
const int CyclesPerMicrosecond = 160;
volatile uint32_t *const Radio = (volatile uint32_t *)Base;
static uint8_t frame[130], received[130];

// The text waits here until a round is over: the USB port loses bytes while interrupts are off.
static String text, atStart;

static void say(const char *format, ...)
{
    char line[400];
    va_list arguments;
    va_start(arguments, format);
    vsnprintf(line, sizeof line, format, arguments);
    va_end(arguments);
    text += line;
}

static void print()
{
    for (unsigned at = 0; at < text.length(); at += 64)
    {
        Serial.print(text.substring(at, at + 64));
        Serial.flush();
        delay(2);
    }
    text = "";
}

static uint32_t reg(uint32_t offset) { return Radio[offset / 4]; }

struct Seen { uint32_t event, at, rx, tx; };
static Seen seen[16];
static int seenCount;

// Watches the events for some microseconds after the command, and clears each as it comes.
static void watch(uint32_t start, uint32_t microseconds)
{
    seenCount = 0;
    for (;;)
    {
        uint32_t events = reg(0x64), now = esp_cpu_get_cycle_count() - start;
        if (events != 0 && seenCount < 16)
        {
            seen[seenCount++] = {events, now, reg(0x80), reg(0x84)};
            Radio[0x64 / 4] = events;
        }
        if (now > microseconds * CyclesPerMicrosecond) break;
    }
}

static void show(const char *what)
{
    say("%s:", what);
    for (int i = 0; i < seenCount; ++i)
        say(" [%04lx at %.2f us, rx %08lx, tx %08lx]", seen[i].event, seen[i].at / (double)CyclesPerMicrosecond, seen[i].rx, seen[i].tx);
    say("\n");
}

static void run(const char *what, int command, uint32_t microseconds, int stopAfter = 0)
{
    portDISABLE_INTERRUPTS();
    Radio[0x64 / 4] = AllEvents;
    uint32_t start = esp_cpu_get_cycle_count();
    Radio[0] = command;
    if (stopAfter != 0)
    {
        while (esp_cpu_get_cycle_count() - start < (uint32_t)stopAfter * CyclesPerMicrosecond) { }
        Radio[0] = IEEE802154_CMD_STOP;
    }
    watch(start, microseconds);
    Radio[0] = IEEE802154_CMD_STOP;
    esp_rom_delay_us(300);
    Radio[0x64 / 4] = AllEvents;
    portENABLE_INTERRUPTS();
    show(what);
}

// A data frame from 0x1234 to 0x5678 in PAN 0xABCD; length counts the two bytes of its check sequence.
static void makeFrame(int length, bool acknowledge)
{
    const uint8_t header[] = {(uint8_t)length, (uint8_t)(acknowledge ? 0x61 : 0x41), 0x88, 0x5A, 0xCD, 0xAB, 0x78, 0x56, 0x34, 0x12};
    memcpy(frame, header, sizeof header);
    for (int i = sizeof header; i <= length - 2; ++i) frame[i] = i;
}

static void dump(const char *what)
{
    say("%s:\n", what);
    for (uint32_t offset = 0; offset <= 0x184; offset += 4)
    {
        if (offset % 32 == 0) say("%s%03lx:", offset == 0 ? "" : "\n", offset);
        say(" %08lx", reg(offset));
    }
    say("\n");
}

static void measure()
{
    Radio[0x60 / 4] = AllEvents;
    Radio[0x68 / 4] = IEEE802154_RX_ABORT_ALL;
    Radio[0x78 / 4] = IEEE802154_TX_ABORT_ALL;
    ieee802154_ll_set_freq((25 - 11) * 5 + 3);
    ieee802154_ll_set_tx_addr(frame);
    ieee802154_ll_set_rx_addr(received);
    ieee802154_ll_set_rx_auto_ack(true);

    makeFrame(12, false);
    run("send 12 bytes", IEEE802154_CMD_TX_START, 2000);
    makeFrame(127, false);
    run("send 127 bytes", IEEE802154_CMD_TX_START, 6000);
    run("send 127 bytes, stopped after 1000 us", IEEE802154_CMD_TX_START, 6000, 1000);
    run("send 127 bytes, stopped after 50 us", IEEE802154_CMD_TX_START, 6000, 50);

    makeFrame(12, true);
    uint32_t usual = ieee802154_ll_get_ack_timeout();
    say("ack timeout register at the start: %lu\n", usual);
    run("send, no acknowledgment", IEEE802154_CMD_TX_START, 8000);
    ieee802154_ll_set_ack_timeout(1000);
    run("send, no acknowledgment, timeout 1000", IEEE802154_CMD_TX_START, 8000);
    ieee802154_ll_set_ack_timeout(200);
    run("send, no acknowledgment, timeout 200", IEEE802154_CMD_TX_START, 8000);
    ieee802154_ll_set_ack_timeout(usual);
    run("send, stopped while it waits for the acknowledgment", IEEE802154_CMD_TX_START, 8000, 900);

    makeFrame(12, false);
    ieee802154_ll_set_ed_duration(8);
    ieee802154_ll_set_cca_mode(IEEE802154_CCA_MODE_ED);
    ieee802154_ll_set_cca_threshold(-10);
    run("assess the channel, then send", IEEE802154_CMD_CCA_TX_START, 2500);
    say("  ed_cfg %08lx\n", reg(0x54));
    ieee802154_ll_set_cca_threshold(-128);
    run("assess a busy channel", IEEE802154_CMD_CCA_TX_START, 2500);
    say("  ed_cfg %08lx\n", reg(0x54));
    ieee802154_ll_set_cca_threshold(-75);
    for (int duration : {1, 8, 100})
    {
        ieee802154_ll_set_ed_duration(duration);
        char name[40];
        sprintf(name, "energy scan of %d", duration);
        run(name, IEEE802154_CMD_ED_START, 4000);
        say("  ed_cfg %08lx\n", reg(0x54));
    }
    ieee802154_ll_set_ed_duration(100);
    run("energy scan of 100, stopped after 300 us", IEEE802154_CMD_ED_START, 4000, 300);

    run("listen, stopped after 1000 us", IEEE802154_CMD_RX_START, 2000, 1000);
    portDISABLE_INTERRUPTS();
    Radio[0] = IEEE802154_CMD_RX_START;
    esp_rom_delay_us(1000);
    uint32_t rx = reg(0x80), tx = reg(0x84), both = reg(0x88);
    Radio[0] = IEEE802154_CMD_STOP;
    esp_rom_delay_us(300);
    uint32_t rxAfter = reg(0x80), txAfter = reg(0x84), bothAfter = reg(0x88);
    Radio[0x64 / 4] = AllEvents;
    portENABLE_INTERRUPTS();
    say("while listening: rx %08lx tx %08lx both %08lx; stopped: rx %08lx tx %08lx both %08lx\n", rx, tx, both, rxAfter, txAfter, bothAfter);

    for (int threshold : {0, 100, 1000})
    {
        char name[40];
        ieee802154_ll_timer0_set_threshold(threshold);
        sprintf(name, "timer 0 to %d", threshold);
        run(name, IEEE802154_CMD_TIMER0_START, 2500);
        say("  value %lu\n", ieee802154_ll_timer0_get_value());
    }
    ieee802154_ll_timer1_set_threshold(1000);
    portDISABLE_INTERRUPTS();
    Radio[0] = IEEE802154_CMD_TIMER1_START;
    esp_rom_delay_us(500);
    uint32_t half = ieee802154_ll_timer1_get_value();
    Radio[0] = IEEE802154_CMD_TIMER1_STOP;
    uint32_t stopped = ieee802154_ll_timer1_get_value();
    esp_rom_delay_us(500);
    uint32_t later = ieee802154_ll_timer1_get_value();
    portENABLE_INTERRUPTS();
    say("timer 1 after 500 us %lu, stopped %lu, 500 us later %lu\n", half, stopped, later);

    // An event that is not enabled.
    ieee802154_ll_disable_events(IEEE802154_EVENT_TIMER1_OVERFLOW);
    ieee802154_ll_timer1_set_threshold(100);
    run("timer 1 to 100, its event not enabled", IEEE802154_CMD_TIMER1_START, 400);
    portDISABLE_INTERRUPTS();
    Radio[0] = IEEE802154_CMD_TIMER1_START;
    esp_rom_delay_us(300);
    uint32_t before = reg(0x64);
    ieee802154_ll_enable_events(IEEE802154_EVENT_TIMER1_OVERFLOW);
    uint32_t after = reg(0x64);
    Radio[0x64 / 4] = AllEvents;
    portENABLE_INTERRUPTS();
    say("  status %04lx, then enabled %04lx\n", before, after);

    // Abort reasons that are not enabled.
    Radio[0x78 / 4] = 0;
    makeFrame(12, true);
    run("send, no acknowledgment, aborts not enabled", IEEE802154_CMD_TX_START, 8000);
    Radio[0x78 / 4] = IEEE802154_TX_ABORT_ALL;

    // Timer 0 starts a frame through the radio's event task matrix, as the driver's timed sends do.
    makeFrame(12, false);
    REG_WRITE(MatrixEvent0, 59);
    REG_WRITE(MatrixTask0, 68);
    REG_WRITE(MatrixEnableSet, 1);
    ieee802154_ll_timer0_set_threshold(500);
    run("timer 0 to 500, then send", IEEE802154_CMD_TIMER0_START, 2500);
    say("  matrix: enabled %08lx, set reads %08lx", REG_READ(0x600A8800), REG_READ(MatrixEnableSet));
    REG_WRITE(MatrixEnableClear, 1);
    say(", cleared %08lx\n", REG_READ(0x600A8800));

    ieee802154_ll_set_transmit_security(false);
    ieee802154_ll_disable_events(AllEvents);
}

void setup()
{
    Serial.begin(115200);
    delay(1500);
    esp_ieee802154_enable();
    dump("registers once the driver has started");
    esp_ieee802154_set_rx_when_idle(true);
    esp_ieee802154_set_channel(25);
    esp_ieee802154_set_txpower(0);  // full power (20 dBm) draws more than some USB ports give, and the chip browns out
    esp_ieee802154_receive();
    dump("registers while the driver listens");
    delay(20);
    atStart = text;
}

void loop()
{
    text = atStart;
    portDISABLE_INTERRUPTS();
    Radio[0] = IEEE802154_CMD_STOP;
    esp_rom_delay_us(300);
    Radio[0x64 / 4] = AllEvents;
    portENABLE_INTERRUPTS();
    say("== start\n");
    measure();
    say("== end\n");
    print();
    delay(3000);
}
