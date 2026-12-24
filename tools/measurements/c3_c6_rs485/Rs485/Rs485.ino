// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// RS-485 and IrDA in an ESP32-C3's and an ESP32-C6's UART1: when DTR enables the driver around a frame, what the receiver hears of
// the transmitter, which errors a disturbed line raises, and the shape of IrDA's pulses. The program drives RXD itself from another
// pin, through the GPIO matrix, so nothing is wired. Times are in microseconds.

#include "driver/uart.h"
#include "driver/gpio.h"
#include "esp_rom_gpio.h"
#include "esp_task_wdt.h"
#include "soc/uart_reg.h"
#include "soc/gpio_reg.h"
#include "soc/gpio_sig_map.h"

#if CONFIG_IDF_TARGET_ESP32C6
static const int txPin = 18, dtrPin = 19, rtsPin = 20, rxPin = 21;
static const uint32_t CONF0 = UART_CONF0_SYNC_REG(1), RS485 = UART_RS485_CONF_SYNC_REG(1), UPDATE = UART_REG_UPDATE_REG(1),
                      DTR_AT = UART_CONF1_REG(1);
#else
static const int txPin = 4, dtrPin = 5, rtsPin = 6, rxPin = 7;
static const uint32_t CONF0 = UART_CONF0_REG(1), RS485 = UART_RS485_CONF_REG(1), UPDATE = UART_ID_REG(1), DTR_AT = UART_CONF0_REG(1);
#endif

static const uint32_t EN = 1, DL0 = 2, DL1 = 4, HEAR = 8, SEND_BUSY = 16, RXDLY = 32;
#define TXDLY(n) ((uint32_t)(n) << 6)

static uint32_t cyclesPerUs;

static void update(void)
{
#if CONFIG_IDF_TARGET_ESP32C6
    REG_WRITE(UPDATE, 1);
    while (REG_READ(UPDATE) & 1) { }
#else
    REG_WRITE(UPDATE, REG_READ(UPDATE) | 1u << 31);
    while (REG_READ(UPDATE) & 1u << 31) { }
#endif
}

static void set(uint32_t reg, uint32_t value)
{
    REG_WRITE(reg, value);
    update();
}

static void setBits(uint32_t reg, uint32_t bits) { set(reg, REG_READ(reg) | bits); }

static void begin(int baud, uart_parity_t parity, uart_stop_bits_t stop)
{
    uart_config_t settings = {};
    settings.baud_rate = baud;
    settings.data_bits = UART_DATA_8_BITS;
    settings.parity = parity;
    settings.stop_bits = stop;
    settings.flow_ctrl = UART_HW_FLOWCTRL_DISABLE;
    settings.source_clk = UART_SCLK_XTAL;
    uart_param_config(UART_NUM_1, &settings);
    set(RS485, 0);
    const uint32_t others = UART_SW_RTS | UART_IRDA_EN | UART_IRDA_TX_EN | UART_IRDA_WCTL | UART_IRDA_TX_INV | UART_IRDA_RX_INV | UART_IRDA_DPLX;
    set(CONF0, REG_READ(CONF0) & ~others);
    set(DTR_AT, REG_READ(DTR_AT) & ~(UART_SW_DTR | UART_DTR_INV));
}

// The lines idle, the FIFOs empty, and no interrupt raised.
static void settle(void)
{
    delay(3);
    set(CONF0, REG_READ(CONF0) | UART_RXFIFO_RST | UART_TXFIFO_RST);
    set(CONF0, REG_READ(CONF0) & ~(UART_RXFIFO_RST | UART_TXFIFO_RST));
    delay(1);
    REG_WRITE(UART_INT_CLR_REG(1), 0xFFFFF);
}

static void hearSelf(void) { esp_rom_gpio_connect_in_signal(txPin, U1RXD_IN_IDX, false); }
static void hearPin(void) { esp_rom_gpio_connect_in_signal(rxPin, U1RXD_IN_IDX, false); }

static inline void drive(int level) { REG_WRITE(level ? GPIO_OUT_W1TS_REG : GPIO_OUT_W1TC_REG, 1u << rxPin); }

// What the receiver has: its bytes, and the error interrupts.
static void report(void)
{
    uint32_t raw = REG_READ(UART_INT_RAW_REG(1));
    int count = REG_READ(UART_STATUS_REG(1)) & 0x7F;
    Serial.printf("    received %d:", count);
    for (int n = 0; count > n; ++n)
    {
        Serial.printf(" %02x", (unsigned)REG_READ(UART_FIFO_REG(1)) & 0xFF);
        delayMicroseconds(2);
    }
    if (raw & 1 << 2) Serial.print(" PARITY_ERR");
    if (raw & 1 << 3) Serial.print(" FRM_ERR");
    if (raw & 1 << 7) Serial.print(" BRK_DET");
    if (raw & 1 << 14) Serial.print(" TX_DONE");
    if (raw & 1 << 15) Serial.print(" RS485_PARITY_ERR");
    if (raw & 1 << 16) Serial.print(" RS485_FRM_ERR");
    if (raw & 1 << 17) Serial.print(" RS485_CLASH");
    Serial.println();
}

// Levels for the program to put on RXD, each at its time after the bytes are written; at -1 there are no more.
struct Level { int atUs, level; };

// Sends the bytes and prints the edges of TX (T), DTR (D), and RTS (R), from TX's first fall on. A time in brackets is how long after
// the write the first fall came.
static void IRAM_ATTR watch(const char *what, const uint8_t *bytes, int count, int limitUs, const Level *levels = nullptr)
{
    static uint32_t at[80];
    static uint32_t state[80];
    int seen = 0;
    const uint32_t pins = 1u << txPin | 1u << dtrPin | 1u << rtsPin;
    settle();
    portDISABLE_INTERRUPTS();
    uint32_t first = REG_READ(GPIO_IN_REG) & pins, last = first;
    uint32_t start = esp_cpu_get_cycle_count();
    if (nullptr == levels) for (int n = 0; count > n; ++n) REG_WRITE(UART_FIFO_REG(1), bytes[n]);
    int next = 0, written = 0;
    while (esp_cpu_get_cycle_count() - start < limitUs * cyclesPerUs)
    {
        uint32_t now = REG_READ(GPIO_IN_REG) & pins;
        if (now != last)
        {
            last = now;
            if (80 > seen)
            {
                at[seen] = esp_cpu_get_cycle_count();
                state[seen++] = now;
            }
        }
        if (nullptr == levels) continue;
        uint32_t since = esp_cpu_get_cycle_count() - start;
        if (0 <= levels[next].atUs && since >= levels[next].atUs * cyclesPerUs) drive(levels[next++].level);
        // The bytes follow 20 us after the first level.
        if (count > written && since >= 20 * cyclesPerUs) REG_WRITE(UART_FIFO_REG(1), bytes[written++]);
    }
    portENABLE_INTERRUPTS();
    drive(1);
    uint32_t zero = start;
    uint32_t before = first;
    for (int n = 0; seen > n; ++n)
    {
        if ((before & ~state[n]) & 1u << txPin)
        {
            zero = at[n];
            break;
        }
        before = state[n];
    }
    Serial.printf("  %s: T%d D%d R%d [%.0f]", what, (int)(first >> txPin) & 1, (int)(first >> dtrPin) & 1, (int)(first >> rtsPin) & 1,
                  (double)(zero - start) / cyclesPerUs);
    before = first;
    for (int n = 0; seen > n; ++n)
    {
        uint32_t changed = before ^ state[n];
        double time = (double)(int32_t)(at[n] - zero) / cyclesPerUs;
        if (changed & 1u << txPin) Serial.printf(" T%c%.1f", state[n] >> txPin & 1 ? '+' : '-', time);
        if (changed & 1u << dtrPin) Serial.printf(" D%c%.1f", state[n] >> dtrPin & 1 ? '+' : '-', time);
        if (changed & 1u << rtsPin) Serial.printf(" R%c%.1f", state[n] >> rtsPin & 1 ? '+' : '-', time);
        before = state[n];
    }
    Serial.println();
    report();
}

static const uint8_t two[] = { 0x0F, 0xA5 };

static void driver(void)
{
    static const struct { const char *name; uint32_t value; } settings[] =
    {
        { "RS485 off", 0 },
        { "EN", EN },
        { "EN DL0", EN | DL0 },
        { "EN DL1", EN | DL1 },
        { "EN DL0 DL1", EN | DL0 | DL1 },
        { "EN TX_DLY 1", EN | TXDLY(1) },
        { "EN TX_DLY 5", EN | TXDLY(5) },
        { "EN DL0 DL1 TX_DLY 5", EN | DL0 | DL1 | TXDLY(5) },
        { "EN RX_DLY", EN | RXDLY },
        { "EN HEAR", EN | HEAR },
        { "EN HEAR RX_DLY", EN | HEAR | RXDLY },
        { "EN HEAR DL0 DL1", EN | HEAR | DL0 | DL1 },
        { "EN BUSY", EN | SEND_BUSY },
        { "HEAR without EN", HEAR },
        { "DL0 DL1 without EN", DL0 | DL1 },
    };
    Serial.println("two bytes at 100000 baud, RXD hearing TXD");
    hearSelf();
    for (auto &setting : settings)
    {
        begin(100000, UART_PARITY_DISABLE, UART_STOP_BITS_1);
        set(RS485, setting.value);
        watch(setting.name, two, 2, 400);
    }
    begin(100000, UART_PARITY_DISABLE, UART_STOP_BITS_1);
    setBits(DTR_AT, UART_SW_DTR);
    watch("SW_DTR without EN", two, 2, 400);
    setBits(DTR_AT, UART_DTR_INV);
    watch("SW_DTR DTR_INV without EN", two, 2, 400);
    begin(100000, UART_PARITY_DISABLE, UART_STOP_BITS_1);
    set(RS485, EN);
    setBits(DTR_AT, UART_SW_DTR);
    watch("EN SW_DTR", two, 2, 400);
    setBits(DTR_AT, UART_DTR_INV);
    watch("EN SW_DTR DTR_INV", two, 2, 400);
    begin(100000, UART_PARITY_DISABLE, UART_STOP_BITS_1);
    set(RS485, EN);
    setBits(CONF0, UART_SW_RTS);
    watch("EN SW_RTS", two, 2, 400);
    begin(100000, UART_PARITY_EVEN, UART_STOP_BITS_2);
    set(RS485, EN | HEAR);
    watch("EN HEAR, parity and 2 stop bits", two, 2, 400);
    begin(100000, UART_PARITY_DISABLE, UART_STOP_BITS_2);
    set(RS485, EN | DL1);
    watch("EN DL1, 2 stop bits", two, 2, 400);
}

static const uint8_t one[] = { 0xA5 };

static void busyLine(void)
{
    // A frame of the byte 0xE0 comes in; the program writes its own byte 20 us after its start.
    static const Level frame[] = { { 0, 0 }, { 60, 1 }, { -1, 0 } };
    Serial.println("a byte written while another comes in");
    hearPin();
    for (uint32_t value : { (uint32_t)0, EN, EN | SEND_BUSY, EN | HEAR, EN | HEAR | SEND_BUSY })
    {
        begin(100000, UART_PARITY_DISABLE, UART_STOP_BITS_1);
        set(RS485, value);
        char name[24];
        snprintf(name, sizeof name, "RS485_CONF %02x", (unsigned)value);
        watch(name, one, 1, 500, frame);
    }
}

static void clash(void)
{
    static const Level high[] = { { 0, 1 }, { -1, 0 } };
    static const Level lowLater[] = { { 0, 1 }, { 95, 0 }, { 105, 1 }, { -1, 0 } };
    Serial.println("the byte 0xA5 sent while RXD stays high, and while it is low for 10 us");
    hearPin();
    for (uint32_t value : { (uint32_t)0, EN, EN | HEAR, EN | SEND_BUSY, EN | HEAR | SEND_BUSY })
    {
        char name[24];
        begin(100000, UART_PARITY_DISABLE, UART_STOP_BITS_1);
        set(RS485, value);
        snprintf(name, sizeof name, "high, %02x", (unsigned)value);
        watch(name, one, 1, 400, high);
        snprintf(name, sizeof name, "pulse, %02x", (unsigned)value);
        watch(name, one, 1, 400, lowLater);
    }
}

// RXD disturbed while 0xA5 goes out, which starts 20 us after the first level: its bits begin at 20 (start), 30 (1), 40 (0), 50 (1),
// 60 (0), 70 (0), 80 (1), 90 (0), 100 (1), 110 (parity or stop).
static void disturbed(void)
{
    static const Level onOne[] = { { 0, 1 }, { 82, 0 }, { 88, 1 }, { -1, 0 } };
    static const Level onZero[] = { { 0, 1 }, { 62, 0 }, { 68, 1 }, { -1, 0 } };
    static const Level frameLater[] = { { 0, 1 }, { 77, 0 }, { 87, 1 }, { 97, 0 }, { 167, 1 }, { -1, 0 } };
    static const Level longLow[] = { { 0, 1 }, { 77, 0 }, { 187, 1 }, { -1, 0 } };
    static const struct { const char *name; const Level *levels; } lines[] =
        { { "low on a one", onOne }, { "low on a zero", onZero }, { "a frame", frameLater }, { "a frame without its stop bit", longLow } };
    Serial.println("RXD disturbed while the byte 0xA5 goes out");
    hearPin();
    for (uart_parity_t parity : { UART_PARITY_DISABLE, UART_PARITY_EVEN })
    {
        for (uint32_t value : { EN, EN | HEAR, EN | HEAR | SEND_BUSY })
        {
            for (auto &line : lines)
            {
                char name[64];
                begin(100000, parity, UART_STOP_BITS_1);
                set(RS485, value);
                snprintf(name, sizeof name, "%s, %s, %02x", line.name, UART_PARITY_EVEN == parity ? "even parity" : "no parity",
                         (unsigned)value);
                watch(name, one, 1, 400, line.levels);
            }
        }
    }
}

static void errors(void)
{
    // 0x07 with even parity needs a 1 where this frame has a 0; and a frame whose stop bit is low.
    static const Level badParity[] = { { 0, 0 }, { 10, 1 }, { 40, 0 }, { 100, 1 }, { -1, 0 } };
    static const Level badStop[] = { { 0, 0 }, { 10, 1 }, { 40, 0 }, { 90, 1 }, { 100, 0 }, { 112, 1 }, { -1, 0 } };
    Serial.println("a frame with an error comes in, with even parity");
    hearPin();
    for (uint32_t value : { (uint32_t)0, EN, EN | HEAR })
    {
        char name[24];
        begin(100000, UART_PARITY_EVEN, UART_STOP_BITS_1);
        set(RS485, value);
        snprintf(name, sizeof name, "parity, %02x", (unsigned)value);
        watch(name, one, 0, 400, badParity);
        snprintf(name, sizeof name, "stop bit, %02x", (unsigned)value);
        watch(name, one, 0, 400, badStop);
    }
}

static void irda(void)
{
    static const struct { const char *name; uint32_t bits; } settings[] =
    {
        { "IRDA_EN", UART_IRDA_EN },
        { "IRDA_EN TX_EN", UART_IRDA_EN | UART_IRDA_TX_EN },
        { "IRDA_EN TX_EN WCTL", UART_IRDA_EN | UART_IRDA_TX_EN | UART_IRDA_WCTL },
        { "IRDA_EN TX_EN TX_INV", UART_IRDA_EN | UART_IRDA_TX_EN | UART_IRDA_TX_INV },
        { "IRDA_EN TX_EN DPLX", UART_IRDA_EN | UART_IRDA_TX_EN | UART_IRDA_DPLX },
        { "IRDA_EN TX_EN DPLX RX_INV", UART_IRDA_EN | UART_IRDA_TX_EN | UART_IRDA_DPLX | UART_IRDA_RX_INV },
        { "TX_EN without EN", UART_IRDA_TX_EN },
    };
    Serial.println("IrDA: 0xA5 at 9600 baud, RXD hearing TXD");
    hearSelf();
    for (auto &setting : settings)
    {
        begin(9600, UART_PARITY_DISABLE, UART_STOP_BITS_1);
        setBits(CONF0, setting.bits);
        watch(setting.name, one, 1, 1500);
    }
    // 0x55's zeros as pulses of 20 us, one at the start of each second bit of 104 us.
    static const Level pulses[] = { { 0, 1 }, { 20, 0 }, { 208, 1 }, { 228, 0 }, { 417, 1 }, { 437, 0 }, { 625, 1 }, { 645, 0 },
                                    { 833, 1 }, { 853, 0 }, { -1, 0 } };
    static const Level lows[] = { { 0, 0 }, { 20, 1 }, { 208, 0 }, { 228, 1 }, { 417, 0 }, { 437, 1 }, { 625, 0 }, { 645, 1 },
                                  { 833, 0 }, { 853, 1 }, { -1, 0 } };
    Serial.println("IrDA: pulses for 0x55 on RXD");
    hearPin();
    for (uint32_t bits : { (uint32_t)UART_IRDA_EN, (uint32_t)(UART_IRDA_EN | UART_IRDA_RX_INV), (uint32_t)(UART_IRDA_EN | UART_IRDA_TX_EN) })
    {
        const char *inverted = bits & UART_IRDA_TX_EN ? "TX_EN" : bits & UART_IRDA_RX_INV ? "RX_INV" : "not inverted";
        char name[40];
        begin(9600, UART_PARITY_DISABLE, UART_STOP_BITS_1);
        drive(0);
        setBits(CONF0, bits);
        snprintf(name, sizeof name, "high pulses, %s", inverted);
        watch(name, one, 0, 1500, pulses);
        begin(9600, UART_PARITY_DISABLE, UART_STOP_BITS_1);
        drive(1);
        setBits(CONF0, bits);
        snprintf(name, sizeof name, "low pulses, %s", inverted);
        watch(name, one, 0, 1500, lows);
    }
}

void setup(void)
{
    Serial.begin(115200);
    delay(2500);
    esp_task_wdt_config_t watchdog = { .timeout_ms = 20000, .idle_core_mask = 0, .trigger_panic = true };
    esp_task_wdt_reconfigure(&watchdog);
    esp_task_wdt_add(nullptr);
    cyclesPerUs = getCpuFrequencyMhz();
    Serial.println("Rs485");
    uart_driver_install(UART_NUM_1, 256, 0, 0, nullptr, 0);
    uart_disable_rx_intr(UART_NUM_1);
    uart_disable_tx_intr(UART_NUM_1);
    for (int pin : { txPin, dtrPin, rtsPin, rxPin }) gpio_reset_pin((gpio_num_t)pin);
    for (int pin : { txPin, dtrPin, rtsPin, rxPin }) gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT);
    drive(1);
    esp_rom_gpio_connect_out_signal(txPin, U1TXD_OUT_IDX, false, false);
    esp_rom_gpio_connect_out_signal(dtrPin, U1DTR_OUT_IDX, false, false);
    esp_rom_gpio_connect_out_signal(rtsPin, U1RTS_OUT_IDX, false, false);
    REG_WRITE(UART_INT_ENA_REG(1), 0);
    driver();
    esp_task_wdt_reset();
    busyLine();
    clash();
    disturbed();
    esp_task_wdt_reset();
    errors();
    irda();
    Serial.println("end");
}

void loop(void)
{
    esp_task_wdt_reset();
    delay(1000);
}
