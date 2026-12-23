// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3's UART1 does beyond sending and receiving bytes: its FIFOs' sizes, the gap between frames, a break, the baud
// rate detection's counts, hardware and software flow control, the AT command detection, and the glitch filter. TXD and RXD are
// both on GPIO5, and RTS and CTS on GPIO6, so nothing is wired.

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
static int waiting(void) { return (REG_READ(REG(STATUS)) >> 16) & 0x3FF; }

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

static void drain(const char *what)
{
    Serial.printf("  %s:", what);
    while (received()) Serial.printf(" %02x", (unsigned)(REG_READ(REG(FIFO)) & 0xFF));
    Serial.println();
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

static void fifos(void)
{
    Serial.println("FIFO sizes");
    uint32_t memory = REG_READ(REG(MEM_CONF));
    Serial.printf("  MEM_CONF %08x\n", (unsigned)memory);
    for (int size = 1; 3 >= size; ++size)
    {
        begin(1000000);
        set(REG(MEM_CONF), (memory & ~(7u << UART_TX_SIZE_S) & ~(7u << UART_RX_SIZE_S)) | size << UART_TX_SIZE_S | size << UART_RX_SIZE_S);
        // Held by a CTS that is not given, the transmitter keeps what is written.
        gpio_set_level((gpio_num_t)flowPin, 1);
        setBits(REG(CONF0), UART_TX_FLOW_EN, true);
        delayMicroseconds(100);
        int counts[4], wrote = 0, i = 0;
        for (int upTo : { 100, 128 * size, 128 * size + 1, 128 * size + 20 })
        {
            for (; upTo > wrote; ++wrote) REG_WRITE(REG(FIFO), wrote & 0xFF);
            delayMicroseconds(10);
            counts[i++] = waiting();
        }
        Serial.printf("  size %d: TXFIFO_CNT %d %d %d %d, MEM_TX_STATUS %08x\n", size, counts[0], counts[1], counts[2], counts[3], (unsigned)REG_READ(REG(MEM_TX_STATUS)));
        takeRaised();
        gpio_set_level((gpio_num_t)flowPin, 0);
        delay(10);
        Serial.printf("  sent: TXFIFO_CNT %d, RXFIFO_CNT %d, MEM_TX_STATUS %08x, MEM_RX_STATUS %08x, INT_RAW %05x\n", waiting(), received(),
            (unsigned)REG_READ(REG(MEM_TX_STATUS)), (unsigned)REG_READ(REG(MEM_RX_STATUS)), (unsigned)takeRaised());
        // More than the receive FIFO holds.
        for (int n = 0; 30 > n; ++n) REG_WRITE(REG(FIFO), 0xC0 + n);
        delay(2);
        int had = received(), first = REG_READ(REG(FIFO)) & 0xFF, last = first;
        while (received()) last = REG_READ(REG(FIFO)) & 0xFF;
        Serial.printf("  overflowed: RXFIFO_CNT %d, INT_RAW %05x, first %02x, last %02x\n", had, (unsigned)takeRaised(), first, last);
        setBits(REG(CONF0), UART_TX_FLOW_EN, false);
    }
    set(REG(MEM_CONF), memory);
}

static void gaps(void)
{
    Serial.println("Gap between frames at 100000 baud");
    uint32_t idle = REG_READ(REG(IDLE_CONF));
    Serial.printf("  IDLE_CONF %08x\n", (unsigned)idle);
    for (int bits : { 0, 1, 10, 256, 1000 })
    {
        begin(100000);
        set(REG(IDLE_CONF), (idle & 0x3FF) | bits << UART_TX_IDLE_NUM_S);
        delay(15);
        char name[24];
        snprintf(name, sizeof name, "TX_IDLE_NUM %d", bits);
        for (int n = 0; 3 > n; ++n) REG_WRITE(REG(FIFO), 0xFF);
        edges(name, 200 + 25 * bits);
    }
    set(REG(IDLE_CONF), idle);
}

// The bytes left in the FIFO while five go out, every 25 us.
static void sending(void)
{
    Serial.println("Sending five bytes at 100000 baud");
    begin(100000);
    delay(15);
    takeRaised();
    uint8_t counts[24];
    uint32_t raised[24], memory[24];
    portDISABLE_INTERRUPTS();
    uint32_t start = esp_cpu_get_cycle_count();
    for (int n = 0; 5 > n; ++n) REG_WRITE(REG(FIFO), 0x61 + n);
    for (int i = 0; 24 > i; ++i)
    {
        while (esp_cpu_get_cycle_count() - start < (uint32_t)(5 + 25 * i) * 240) { }
        counts[i] = waiting();
        raised[i] = REG_READ(REG(INT_RAW));
        memory[i] = REG_READ(REG(MEM_TX_STATUS));
    }
    portENABLE_INTERRUPTS();
    Serial.print("  TXFIFO_CNT:");
    for (int i = 0; 24 > i; ++i) Serial.printf(" %d", counts[i]);
    Serial.print("\n  TX_DONE:");
    for (int i = 0; 24 > i; ++i) Serial.printf(" %d", (int)(raised[i] >> 14) & 1);
    Serial.print("\n  read address:");
    for (int i = 0; 24 > i; ++i) Serial.printf(" %x", (unsigned)(memory[i] >> UART_TX_RADDR_S) & 0x3FF);
    Serial.printf("\n  MEM_TX_STATUS %08x, MEM_RX_STATUS %08x\n", (unsigned)REG_READ(REG(MEM_TX_STATUS)), (unsigned)REG_READ(REG(MEM_RX_STATUS)));
    (void)REG_READ(REG(FIFO));
    Serial.printf("  one read: MEM_RX_STATUS %08x\n", (unsigned)REG_READ(REG(MEM_RX_STATUS)));
}

static void breaks(void)
{
    Serial.println("Break at 100000 baud");
    Serial.printf("  TXBRK_CONF %08x\n", (unsigned)REG_READ(REG(TXBRK_CONF)));
    for (int bits : { 1, 10, 12, 50 })
    {
        begin(100000);
        delay(15);
        set(REG(TXBRK_CONF), bits);
        takeRaised();
        REG_WRITE(REG(FIFO), 0xFF);
        REG_WRITE(REG(FIFO), 0xFF);
        REG_SET_BIT(REG(CONF0), UART_TXD_BRK);
        REG_SET_BIT(REG(ID), UART_REG_UPDATE);
        char name[24];
        snprintf(name, sizeof name, "TX_BRK_NUM %d", bits);
        edges(name, 1500);
        Serial.printf("  INT_RAW %05x", (unsigned)REG_READ(REG(INT_RAW)));
        delay(5);
        Serial.printf(", later %05x, CONF0 %08x\n", (unsigned)takeRaised(), (unsigned)REG_READ(REG(CONF0)));
        setBits(REG(CONF0), UART_TXD_BRK, false);
        drain("received");
    }
}

static void breakAlone(void)
{
    Serial.println("Break without a byte to send, at 100000 baud");
    begin(100000);
    delay(15);
    set(REG(TXBRK_CONF), 12);
    takeRaised();
    REG_SET_BIT(REG(CONF0), UART_TXD_BRK);
    REG_SET_BIT(REG(ID), UART_REG_UPDATE);
    edges("line", 1500);
    Serial.printf("  INT_RAW %05x\n", (unsigned)takeRaised());
    REG_WRITE(REG(FIFO), 0xFF);
    edges("with a byte", 1500);
    REG_WRITE(REG(FIFO), 0xFF);
    edges("with another", 1500);
    setBits(REG(CONF0), UART_TXD_BRK, false);
    drain("received");
}

static void detection(void)
{
    Serial.println("Baud rate detection");
    for (int baud : { 9600, 115200, 1000000 })
        for (int value : { 0x55, 0xF0, 0x0F })
        {
            begin(baud);
            delay(3);
            setBits(REG(CONF0), UART_AUTOBAUD_EN, false);
            setBits(REG(CONF0), UART_AUTOBAUD_EN, true);
            uint32_t before = REG_READ(REG(LOWPULSE)), beforeCount = REG_READ(REG(RXD_CNT));
            REG_WRITE(REG(FIFO), value);
            REG_WRITE(REG(FIFO), value);
            delay(4);
            Serial.printf("  %d baud, %02x: LOWPULSE %u, HIGHPULSE %u, RXD_CNT %u, POSPULSE %u, NEGPULSE %u; before %u %u\n", baud, value,
                (unsigned)REG_READ(REG(LOWPULSE)), (unsigned)REG_READ(REG(HIGHPULSE)), (unsigned)REG_READ(REG(RXD_CNT)),
                (unsigned)REG_READ(REG(POSPULSE)), (unsigned)REG_READ(REG(NEGPULSE)), (unsigned)before, (unsigned)beforeCount);
            setBits(REG(CONF0), UART_AUTOBAUD_EN, false);
            Serial.printf("  off: LOWPULSE %u, RXD_CNT %u\n", (unsigned)REG_READ(REG(LOWPULSE)), (unsigned)REG_READ(REG(RXD_CNT)));
        }
}

static void hardwareFlow(void)
{
    Serial.println("Hardware flow control at 100000 baud");
    begin(100000);
    takeRaised();
    gpio_set_level((gpio_num_t)flowPin, 1);
    delayMicroseconds(20);
    Serial.printf("  CTS high: STATUS %08x, INT_RAW %05x\n", (unsigned)REG_READ(REG(STATUS)), (unsigned)takeRaised());
    setBits(REG(CONF0), UART_TX_FLOW_EN, true);
    for (int n = 0; 5 > n; ++n) REG_WRITE(REG(FIFO), 0x31 + n);
    delay(2);
    Serial.printf("  held: STATUS %08x, INT_RAW %05x\n", (unsigned)REG_READ(REG(STATUS)), (unsigned)takeRaised());
    gpio_set_level((gpio_num_t)flowPin, 0);
    delayMicroseconds(150);
    gpio_set_level((gpio_num_t)flowPin, 1);
    delay(2);
    Serial.printf("  CTS low for 150 us: STATUS %08x, INT_RAW %05x\n", (unsigned)REG_READ(REG(STATUS)), (unsigned)takeRaised());
    gpio_set_level((gpio_num_t)flowPin, 0);
    delay(2);
    Serial.printf("  CTS low: STATUS %08x, INT_RAW %05x\n", (unsigned)REG_READ(REG(STATUS)), (unsigned)takeRaised());
    drain("received");
    setBits(REG(CONF0), UART_TX_FLOW_EN, false);

    // RTS follows the receive FIFO.
    uint32_t memory = REG_READ(REG(MEM_CONF));
    set(REG(MEM_CONF), (memory & ~(0x3FFu << UART_RX_FLOW_THRHD_S)) | 6 << UART_RX_FLOW_THRHD_S);
    for (int timeout = 0; 2 > timeout; ++timeout)
    {
        setBits(REG(CONF1), UART_RX_FLOW_EN, true);
        setBits(REG(CONF1), UART_RX_TOUT_EN, 0 != timeout);
        Serial.printf("  RTSN by bytes in the FIFO, timeout %d:", timeout);
        for (int n = 0; 9 > n; ++n)
        {
            Serial.printf(" %d", (int)(REG_READ(REG(STATUS)) >> UART_RTSN_S) & 1);
            REG_WRITE(REG(FIFO), n);
            delay(2);
        }
        Serial.print("; taking them:");
        while (received())
        {
            (void)REG_READ(REG(FIFO));
            delayMicroseconds(20);
            Serial.printf(" %d", (int)(REG_READ(REG(STATUS)) >> UART_RTSN_S) & 1);
        }
        Serial.println();
    }
    setBits(REG(CONF1), UART_RX_FLOW_EN | UART_RX_TOUT_EN, false);
    for (int on = 0; 2 > on; ++on)
    {
        setBits(REG(CONF0), UART_SW_RTS, 0 != on);
        Serial.printf("  SW_RTS %d: RTSN %d\n", on, (int)(REG_READ(REG(STATUS)) >> UART_RTSN_S) & 1);
    }
    set(REG(MEM_CONF), memory);
}

static void softwareFlow(void)
{
    Serial.println("Software flow control at 100000 baud");
    uint32_t flow = REG_READ(REG(FLOW_CONF));
    Serial.printf("  FLOW_CONF %08x, SWFC_CONF0 %08x, SWFC_CONF1 %08x\n", (unsigned)flow, (unsigned)REG_READ(REG(SWFC_CONF0)), (unsigned)REG_READ(REG(SWFC_CONF1)));
    for (int remove = 0; 2 > remove; ++remove)
    {
        begin(100000);
        set(REG(SWFC_CONF0), 0x13 << UART_XOFF_CHAR_S | 100);
        set(REG(SWFC_CONF1), 0x11 << UART_XON_CHAR_S | 1);
        set(REG(FLOW_CONF), UART_SW_FLOW_CON_EN | (remove ? UART_XONOFF_DEL : 0));
        takeRaised();
        // Its own XOFF stops the transmitter, once it has received it.
        for (uint8_t value : { 0x41, 0x13, 0x42, 0x43, 0x44, 0x45 }) REG_WRITE(REG(FIFO), value);
        delay(3);
        Serial.printf("  XONOFF_DEL %d: STATUS %08x, INT_RAW %05x\n", remove, (unsigned)REG_READ(REG(STATUS)), (unsigned)takeRaised());
        set(REG(FLOW_CONF), REG_READ(REG(FLOW_CONF)) | UART_FORCE_XON);
        delay(3);
        Serial.printf("  FORCE_XON: STATUS %08x, INT_RAW %05x, FLOW_CONF %08x\n", (unsigned)REG_READ(REG(STATUS)), (unsigned)takeRaised(), (unsigned)REG_READ(REG(FLOW_CONF)));
        drain("received");
        set(REG(FLOW_CONF), flow);
    }
}

static void receiverFlow(void)
{
    Serial.println("Software flow control for the receiver, XOFF above 4 and XON below 2");
    begin(100000);
    set(REG(SWFC_CONF0), 0x13 << UART_XOFF_CHAR_S | 4);
    set(REG(SWFC_CONF1), 0x11 << UART_XON_CHAR_S | 2);
    set(REG(FLOW_CONF), UART_SW_FLOW_CON_EN | UART_FORCE_XON);
    delay(2);
    Serial.printf("  enabled: RXFIFO_CNT %d\n", received());
    for (int n = 0; 5 > n; ++n)
    {
        REG_WRITE(REG(FIFO), 0x41 + n);
        delay(1);
        Serial.printf("  %d sent: RXFIFO_CNT %d, INT_RAW %05x\n", n + 1, received(), (unsigned)takeRaised());
    }
    Serial.print("  taken:");
    while (received())
    {
        Serial.printf(" %02x", (unsigned)REG_READ(REG(FIFO)) & 0xFF);
        delay(1);
        Serial.printf(" (%d)", received());
        static int limit = 40;
        if (0 == --limit) break;
    }
    Serial.println();
    set(REG(FLOW_CONF), 0);
    delay(1);
}

static void commands(void)
{
    Serial.println("AT command detection at 100000 baud");
    Serial.printf("  AT_CMD_PRECNT %x, POSTCNT %x, GAPTOUT %x, CHAR %x\n", (unsigned)REG_READ(REG(AT_CMD_PRECNT)), (unsigned)REG_READ(REG(AT_CMD_POSTCNT)),
        (unsigned)REG_READ(REG(AT_CMD_GAPTOUT)), (unsigned)REG_READ(REG(AT_CMD_CHAR)));
    begin(100000);
    set(REG(AT_CMD_CHAR), 3 << UART_CHAR_NUM_S | '+');
    set(REG(AT_CMD_PRECNT), 100);
    set(REG(AT_CMD_POSTCNT), 100);
    set(REG(AT_CMD_GAPTOUT), 20);
    delay(5);
    for (const char *text : { "+++", "++", "++++", "a+++", "+++a", "x" })
    {
        takeRaised();
        for (const char *c = text; *c; ++c) REG_WRITE(REG(FIFO), *c);
        uint32_t start = micros(), found = 0;
        while (micros() - start < 4000)
            if (!found && (REG_READ(REG(INT_RAW)) & UART_AT_CMD_CHAR_DET_INT_RAW)) found = micros() - start;
        Serial.printf("  %s: %s", text, found ? "found" : "not found");
        if (found) Serial.printf(" after %u us", (unsigned)found);
        Serial.println();
    }
    begin(100000);
}

static void pulse(int bits)
{
    // RXD low for a few cycles of the UART's clock (80 MHz), by the pin itself.
    esp_rom_gpio_connect_out_signal(linePin, SIG_GPIO_OUT_IDX, false, false);
    gpio_set_level((gpio_num_t)linePin, 1);
    delayMicroseconds(200);
    takeRaised();
    portDISABLE_INTERRUPTS();
    uint32_t start = esp_cpu_get_cycle_count();
    REG_WRITE(GPIO_OUT_W1TC_REG, 1 << linePin);
    while (esp_cpu_get_cycle_count() - start < (uint32_t)bits * 3) { }
    REG_WRITE(GPIO_OUT_W1TS_REG, 1 << linePin);
    portENABLE_INTERRUPTS();
    delay(1);
}

static void glitches(void)
{
    Serial.println("Glitch filter, RXD low for some cycles of 80 MHz at 1000000 baud");
    Serial.printf("  RX_FILT %x\n", (unsigned)REG_READ(REG(RX_FILT)));
    for (int threshold : { 0, 100, 200 })
        for (int cycles : { 20, 60, 90, 120, 180, 220 })
        {
            begin(1000000);
            set(REG(RX_FILT), threshold ? UART_GLITCH_FILT_EN | threshold : 0);
            pulse(cycles);
            Serial.printf("  GLITCH_FILT %d, %d cycles: RXFIFO_CNT %d, INT_RAW %05x\n", threshold, cycles, received(), (unsigned)takeRaised());
            if (received()) drain("received");
        }
    set(REG(RX_FILT), 8);
    esp_rom_gpio_connect_out_signal(linePin, U1TXD_OUT_IDX, false, false);
}

void setup()
{
    Serial.begin(115200);
    delay(7000);
    Serial.println("UartFeatures");
    begin(100000);
    gpio_set_direction((gpio_num_t)linePin, GPIO_MODE_INPUT_OUTPUT);
    gpio_set_direction((gpio_num_t)flowPin, GPIO_MODE_INPUT_OUTPUT);
    gpio_set_level((gpio_num_t)flowPin, 0);
    esp_rom_gpio_connect_out_signal(linePin, U1TXD_OUT_IDX, false, false);
    esp_rom_gpio_connect_in_signal(linePin, U1RXD_IN_IDX, false);
    esp_rom_gpio_connect_in_signal(flowPin, U1CTS_IN_IDX, false);
    fifos();
    gaps();
    sending();
    breaks();
    breakAlone();
    detection();
    hardwareFlow();
    softwareFlow();
    receiverFlow();
    commands();
    glitches();
    Serial.println("end");
}

void loop() { delay(1000); }
