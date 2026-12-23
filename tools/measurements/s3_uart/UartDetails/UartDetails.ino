// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Details of an ESP32-S3's UART1: how many XONs go out while nothing comes in, when RXFIFO_FULL's raw bit falls, at which
// point of a bit the receiver samples, and how short a low starts a frame. TXD is
// on GPIO5, and RXD on GPIO5 or GPIO6, so nothing is wired.

#include "driver/uart.h"
#include "esp_rom_gpio.h"
#include "soc/uart_reg.h"
#include "soc/uart_periph.h"
#include "soc/gpio_sig_map.h"

#define REG(name) UART_##name##_REG(1)

static const int linePin = 5, flowPin = 6;

static uint32_t takeRaised(void)
{
    uint32_t raised = REG_READ(REG(INT_RAW));
    REG_WRITE(REG(INT_CLR), 0xFFFFF);
    return raised;
}

static int received(void) { return REG_READ(REG(STATUS)) & 0x3FF; }

static void set(uint32_t reg, uint32_t value)
{
    REG_WRITE(reg, value);
    REG_SET_BIT(REG(ID), UART_REG_UPDATE);
    while (REG_READ(REG(ID)) & UART_REG_UPDATE) { }
}

static void setBits(uint32_t reg, uint32_t bits, bool on) { set(reg, on ? REG_READ(reg) | bits : REG_READ(reg) & ~bits); }

static void begin(int baud)
{
    uart_config_t settings = {};
    settings.baud_rate = baud;
    settings.data_bits = UART_DATA_8_BITS;
    settings.parity = UART_PARITY_DISABLE;
    settings.stop_bits = UART_STOP_BITS_1;
    settings.flow_ctrl = UART_HW_FLOWCTRL_DISABLE;
    settings.source_clk = UART_SCLK_APB;
    uart_param_config(UART_NUM_1, &settings);
    setBits(REG(CONF0), UART_RXFIFO_RST | UART_TXFIFO_RST, true);
    setBits(REG(CONF0), UART_RXFIFO_RST | UART_TXFIFO_RST, false);
    delay(2);
    takeRaised();
}

// The times of the line's edges, in microseconds after the first falls.
static void edges(const char *what, int limitUs)
{
    static uint32_t at[60];
    static uint8_t level[60];
    int count = 0;
    uint32_t start = esp_cpu_get_cycle_count(), limit = (uint32_t)limitUs * 240;
    int last = 1;
    portDISABLE_INTERRUPTS();
    while (esp_cpu_get_cycle_count() - start < limit)
    {
        int now = (REG_READ(GPIO_IN_REG) >> linePin) & 1;
        if (now == last) continue;
        last = now;
        if (60 > count)
        {
            at[count] = esp_cpu_get_cycle_count();
            level[count++] = now;
        }
    }
    portENABLE_INTERRUPTS();
    Serial.printf("  %s:", what);
    for (int i = 0; count > i; ++i) Serial.printf(" %s%.1f", level[i] ? "+" : "-", (at[i] - at[0]) / 240.0);
    Serial.println();
}

static void repeatedXon(void)
{
    Serial.println("XONs at 100000 baud, with RXD high");
    esp_rom_gpio_connect_in_signal(flowPin, U1RXD_IN_IDX, false);
    gpio_set_level((gpio_num_t)flowPin, 1);
    for (int threshold : { 0, 1, 2, 5 })
    {
        begin(100000);
        delay(15);
        set(REG(SWFC_CONF0), 0x13 << UART_XOFF_CHAR_S | 100);
        set(REG(SWFC_CONF1), 0x11 << UART_XON_CHAR_S | threshold);
        REG_WRITE(REG(FLOW_CONF), UART_SW_FLOW_CON_EN);
        REG_SET_BIT(REG(ID), UART_REG_UPDATE);
        char name[24];
        snprintf(name, sizeof name, "XON_THRESHOLD %d", threshold);
        edges(name, 1500);
        set(REG(FLOW_CONF), 0);
        delay(2);
    }
    esp_rom_gpio_connect_in_signal(linePin, U1RXD_IN_IDX, false);
    for (int threshold : { 1, 2, 5 })
    {
        begin(100000);
        delay(15);
        set(REG(SWFC_CONF0), 0x13 << UART_XOFF_CHAR_S | 100);
        set(REG(SWFC_CONF1), 0x11 << UART_XON_CHAR_S | threshold);
        set(REG(FLOW_CONF), UART_SW_FLOW_CON_EN);
        delay(3);
        Serial.printf("  looped back, XON_THRESHOLD %d: RXFIFO_CNT %d", threshold, received());
        set(REG(FLOW_CONF), UART_SW_FLOW_CON_EN | UART_FORCE_XON);
        delay(3);
        Serial.printf(", with FORCE_XON %d\n", received());
        set(REG(FLOW_CONF), 0);
        delay(2);
    }
}

static void full(void)
{
    Serial.println("RXFIFO_FULL at a threshold of 3");
    begin(1000000);
    set(REG(CONF1), (REG_READ(REG(CONF1)) & ~0x3FFu) | 3);
    takeRaised();
    for (int n = 0; 5 > n; ++n)
    {
        REG_WRITE(REG(FIFO), n);
        delay(1);
        Serial.printf("  %d received: raw %d", n + 1, (int)REG_READ(REG(INT_RAW)) & 1);
        REG_WRITE(REG(INT_CLR), 1);
        Serial.printf(", cleared %d\n", (int)REG_READ(REG(INT_RAW)) & 1);
    }
    while (received())
    {
        (void)REG_READ(REG(FIFO));
        delayMicroseconds(5);
        Serial.printf("  %d left: raw %d", received(), (int)REG_READ(REG(INT_RAW)) & 1);
        REG_WRITE(REG(INT_CLR), 1);
        delayMicroseconds(5);
        Serial.printf(", cleared %d\n", (int)REG_READ(REG(INT_RAW)) & 1);
    }
}

// Whether a line low for some CPU cycles from the start bit's edge on is read as a low first data bit.
static int firstBit(uint32_t cycles, uint32_t *lasted)
{
    portDISABLE_INTERRUPTS();
    REG_WRITE(GPIO_OUT_W1TC_REG, 1 << linePin);
    uint32_t start = esp_cpu_get_cycle_count();
    while (esp_cpu_get_cycle_count() - start < cycles) { }
    REG_WRITE(GPIO_OUT_W1TS_REG, 1 << linePin);
    *lasted = esp_cpu_get_cycle_count() - start;
    portENABLE_INTERRUPTS();
    delayMicroseconds(500);
    int value = received() ? (int)(REG_READ(REG(FIFO)) & 1) : -1;
    while (received()) (void)REG_READ(REG(FIFO));
    return value;
}

static void samples(void)
{
    Serial.println("Shortest low that makes the first data bit low, in CPU cycles");
    esp_rom_gpio_connect_out_signal(linePin, SIG_GPIO_OUT_IDX, false, false);
    gpio_set_level((gpio_num_t)linePin, 1);
    for (int baud : { 57600, 100000, 115200, 250000, 1000000, 2000000 })
    {
        begin(baud);
        set(REG(RX_FILT), 0);
        uint32_t bit = 240000000 / baud, lasted = 0, longestHigh = 0, shortestLow = 0xFFFFFFFF;
        for (uint32_t cycles = bit; 2 * bit > cycles; cycles += bit / 100 + 1)
        {
            int value = firstBit(cycles, &lasted);
            if (1 == value && lasted > longestHigh) longestHigh = lasted;
            if (0 == value && lasted < shortestLow) shortestLow = lasted;
        }
        Serial.printf("  %d baud, bit %u, CLKDIV %08x: high up to %u, low from %u\n", baud, (unsigned)bit, (unsigned)REG_READ(REG(CLKDIV)), (unsigned)longestHigh, (unsigned)shortestLow);
    }
    esp_rom_gpio_connect_out_signal(linePin, U1TXD_OUT_IDX, false, false);
}

static void starts(void)
{
    Serial.println("Lows that start a frame, in CPU cycles");
    esp_rom_gpio_connect_out_signal(linePin, SIG_GPIO_OUT_IDX, false, false);
    gpio_set_level((gpio_num_t)linePin, 1);
    for (int baud : { 9600, 57600, 115200, 1000000 })
    {
        begin(baud);
        set(REG(RX_FILT), 0);
        uint32_t bit = 240000000 / baud;
        Serial.printf("  %d baud, bit %u:", baud, (unsigned)bit);
        int last = -2;
        for (uint32_t cycles = 0; bit > cycles; cycles += cycles < 200 ? 10 : bit / 40 + 1)
        {
            uint32_t lasted;
            portDISABLE_INTERRUPTS();
            REG_WRITE(GPIO_OUT_W1TC_REG, 1 << linePin);
            uint32_t start = esp_cpu_get_cycle_count();
            while (esp_cpu_get_cycle_count() - start < cycles) { }
            REG_WRITE(GPIO_OUT_W1TS_REG, 1 << linePin);
            lasted = esp_cpu_get_cycle_count() - start;
            portENABLE_INTERRUPTS();
            delay(3);
            int got = received() ? (int)(REG_READ(REG(FIFO)) & 0xFF) : -1;
            while (received()) (void)REG_READ(REG(FIFO));
            if (got != last) Serial.printf(" %u %02x", (unsigned)lasted, (unsigned)got & 0xFFF);
            last = got;
        }
        Serial.println();
    }
    esp_rom_gpio_connect_out_signal(linePin, U1TXD_OUT_IDX, false, false);
}

void setup()
{
    Serial.begin(115200);
    delay(7000);
    Serial.println("UartDetails");
    begin(100000);
    gpio_set_direction((gpio_num_t)linePin, GPIO_MODE_INPUT_OUTPUT);
    gpio_set_direction((gpio_num_t)flowPin, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_out_signal(linePin, U1TXD_OUT_IDX, false, false);
    esp_rom_gpio_connect_in_signal(linePin, U1RXD_IN_IDX, false);
    repeatedXon();
    full();
    samples();
    starts();
    Serial.println("end");
}

void loop() { delay(1000); }
