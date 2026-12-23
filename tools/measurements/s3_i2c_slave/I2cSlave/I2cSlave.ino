// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3's I2C0 does as a slave. Nothing is wired: the program is the master on the slave's own two pads, GPIO5 (SCL) and
// GPIO6 (SDA), pulling a line down with the pad's pull-down and letting it go with its pull-up, which the slave's open-drain
// output overrides. A quarter of a bit is 5 us. After each step whose state differs from the last, a line tells the step, the
// raw interrupts, SR, and FIFO_ST.

#include "esp_rom_gpio.h"
#include "soc/i2c_reg.h"
#include "soc/system_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/gpio_reg.h"
#include "soc/io_mux_reg.h"

#define DR_REG_I2C_BASE DR_REG_I2C_EXT_BASE
#define REG(name) I2C_##name##_REG

static const int sclPin = 5, sdaPin = 6, address = 0x29;

struct Note { char what[14]; uint32_t interrupts, status, fifo; uint32_t took; };
static Note notes[160];
static int noted;
static uint32_t lastInterrupts, lastStatus, lastFifo;

static void note(const char *what, int number, uint32_t took = 0)
{
    uint32_t interrupts = REG_READ(REG(INT_RAW)), status = REG_READ(REG(SR)), fifo = REG_READ(REG(FIFO_ST));
    if (interrupts == lastInterrupts && status == lastStatus && fifo == lastFifo && 0 == took) return;
    lastInterrupts = interrupts; lastStatus = status; lastFifo = fifo;
    if (160 <= noted) return;
    snprintf(notes[noted].what, sizeof notes[noted].what, "%s%d", what, number);
    notes[noted].interrupts = interrupts; notes[noted].status = status; notes[noted].fifo = fifo; notes[noted++].took = took;
}

static void drive(int pin, bool high)
{
    uint32_t reg = IO_MUX_GPIO0_REG + 4 * pin;
    if (high) REG_WRITE(reg, (REG_READ(reg) & ~FUN_PD) | FUN_PU);
    else REG_WRITE(reg, (REG_READ(reg) & ~FUN_PU) | FUN_PD);
}

static bool level(int pin) { return REG_READ(GPIO_IN_REG) >> pin & 1; }
static void quarter() { delayMicroseconds(5); }

static int stretchLimit = 200;
static void (*onStretch)() = nullptr;

// Lets SCL go and waits while the slave holds it; the time it did, in us, or 0.
static uint32_t clockHigh()
{
    drive(sclPin, true);
    uint32_t began = esp_cpu_get_cycle_count(), now;
    bool helped = false;
    while (!level(sclPin) && (now = esp_cpu_get_cycle_count() - began) < stretchLimit * 240u)
        if (!helped && nullptr != onStretch && 100 * 240 < now) { note("held", 0, now / 240); onStretch(); helped = true; }
    uint32_t took = (esp_cpu_get_cycle_count() - began) / 240;
    return 3 < took ? took : 0;
}

static void start()
{
    drive(sdaPin, true); quarter(); clockHigh(); quarter();
    drive(sdaPin, false); quarter(); drive(sclPin, false); quarter();
    note("start", 0);
}

static void stop()
{
    drive(sdaPin, false); quarter(); clockHigh(); quarter(); drive(sdaPin, true); quarter(); quarter();
    note("stop", 0);
}

static int clockBit(int value, const char *what, int number)
{
    drive(sdaPin, value); quarter();
    uint32_t took = clockHigh(); quarter();
    int got = level(sdaPin);
    note(what, number, took);
    drive(sclPin, false); quarter();
    note("low", number);
    return got;
}

// Sends a byte; the slave's answer in the ninth bit, 0 for an acknowledgment.
static int send(int value)
{
    for (int n = 0; 8 > n; ++n) clockBit(value >> (7 - n) & 1, "w", n);
    return clockBit(1, "ack", 8);
}

static int receive(bool acknowledge)
{
    int value = 0;
    for (int n = 0; 8 > n; ++n) value = value << 1 | clockBit(1, "r", n);
    clockBit(!acknowledge, "ack", 8);
    return value;
}

static char results[400];
static void add(const char *format, int value) { size_t at = strlen(results); if (380 > at) snprintf(results + at, sizeof results - at, format, value); }

static void setUp(uint32_t control, uint32_t slave = address, uint32_t stretch = 0, uint32_t fifo = 0)
{
    REG_SET_BIT(SYSTEM_PERIP_RST_EN0_REG, SYSTEM_I2C_EXT0_RST);
    REG_CLR_BIT(SYSTEM_PERIP_RST_EN0_REG, SYSTEM_I2C_EXT0_RST);
    REG_WRITE(REG(CLK_CONF), I2C_SCLK_ACTIVE);
    REG_WRITE(REG(CTR), I2C_SDA_FORCE_OUT | I2C_SCL_FORCE_OUT | I2C_CLK_EN | control);
    REG_WRITE(REG(SLAVE_ADDR), slave);
    REG_WRITE(REG(SDA_HOLD), 40);
    REG_WRITE(REG(SDA_SAMPLE), 40);
    REG_WRITE(REG(SCL_STRETCH_CONF), stretch);
    REG_WRITE(REG(FIFO_CONF), 11 | 4 << I2C_TXFIFO_WM_THRHD_S | I2C_FIFO_PRT_EN | fifo | I2C_TX_FIFO_RST | I2C_RX_FIFO_RST);
    REG_CLR_BIT(REG(FIFO_CONF), I2C_TX_FIFO_RST | I2C_RX_FIFO_RST);
    REG_WRITE(REG(INT_CLR), 0x3FFFF);
    REG_SET_BIT(REG(CTR), I2C_CONF_UPGATE);
    delayMicroseconds(50);
    onStretch = nullptr;
    noted = 0;
    results[0] = 0;
    lastInterrupts = lastStatus = lastFifo = 0xFFFFFFFF;
    note("set up", 0);
}

static void fill(int first, int count) { for (int n = 0; count > n; ++n) REG_WRITE(REG(DATA), first + n); }

static void finish(const char *name, int reads = 0)
{
    Serial.printf("%s:%s\n", name, results);
    for (int n = 0; noted > n; ++n)
    {
        Serial.printf("  %s %05x %08x %08x", notes[n].what, (unsigned)notes[n].interrupts, (unsigned)notes[n].status, (unsigned)notes[n].fifo);
        if (0 < notes[n].took) Serial.printf(" after %u us", (unsigned)notes[n].took);
        Serial.println();
    }
    if (0 < reads)
    {
        Serial.print("  received");
        for (int n = 0; reads > n; ++n) Serial.printf(" %02x", (unsigned)(REG_READ(REG(DATA)) & 0xFF));
        Serial.printf(", CTR %08x\n", (unsigned)REG_READ(REG(CTR)));
    }
    Serial.flush();
}

static void writeSome(int to, int count, int first = 0x51)
{
    start();
    add(" address %d", send(to << 1));
    for (int n = 0; count > n; ++n) add(" %d", send(first + n));
}

static void readSome(int from, int count)
{
    start();
    add(" address %d", send(from << 1 | 1));
    for (int n = 0; count > n; ++n) add(" %02x", receive(count - 1 > n));
}

static void refill() { fill(0xC1, 2); REG_SET_BIT(REG(SCL_STRETCH_CONF), I2C_SLAVE_SCL_STRETCH_CLR); }
static void letGo() { REG_SET_BIT(REG(SCL_STRETCH_CONF), I2C_SLAVE_SCL_STRETCH_CLR); }
static void drain() { for (int n = 0; 40 > n && REG_READ(REG(SR)) & I2C_RXFIFO_CNT_M; ++n) REG_READ(REG(DATA)); letGo(); }
static void acknowledge() { REG_CLR_BIT(REG(SCL_STRETCH_CONF), I2C_SLAVE_BYTE_ACK_LVL); REG_SET_BIT(REG(CTR), I2C_CONF_UPGATE); letGo(); }
static int holds;
static void refillLater() { if (0 < holds++) fill(0xC1, 1); letGo(); }

// How long after a fall of SCL the slave changes SDA: to acknowledge, and from the first data bit (0) to the second (1).
static void holdTimes()
{
    for (int hold : { 0, 10, 40, 400 })
    {
        setUp(I2C_SLV_TX_AUTO_START_EN);
        REG_WRITE(REG(SDA_HOLD), hold);
        REG_SET_BIT(REG(CTR), I2C_CONF_UPGATE);
        fill(0x40, 1);
        start();
        int value = address << 1 | 1;
        double times[2] = { -1, -1 };
        for (int n = 0; 11 > n; ++n)
        {
            drive(sdaPin, 8 > n ? value >> (7 - n) & 1 : 1); quarter(); clockHigh(); quarter();
            if (7 > n) { drive(sclPin, false); quarter(); continue; }
            // The falls after the address's last bit, after the acknowledgment, and after the first data bit.
            bool before = level(sdaPin);
            uint32_t fell = 0, changed = 0, now, began;
            portDISABLE_INTERRUPTS();
            began = esp_cpu_get_cycle_count();
            drive(sclPin, false);
            while ((now = esp_cpu_get_cycle_count() - began) < 7200)
            {
                uint32_t in = REG_READ(GPIO_IN_REG);
                if (0 == fell && !(in >> sclPin & 1)) fell = now;
                if (0 == changed && before != (in >> sdaPin & 1)) changed = now;
            }
            portENABLE_INTERRUPTS();
            if (0 != changed && 7 == n) times[0] = (int)(changed - fell) / 240.0;
            if (0 != changed && 9 == n) times[1] = (int)(changed - fell) / 240.0;
        }
        stop();
        Serial.printf("SDA_HOLD %d: acknowledged %.2f us after SCL fell, a data bit rose %.2f us after\n", hold, times[0], times[1]);
    }
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("I2cSlave");
    REG_SET_BIT(SYSTEM_PERIP_CLK_EN0_REG, SYSTEM_I2C_EXT0_CLK_EN);
    const uint32_t automatic = I2C_SLV_TX_AUTO_START_EN;
    for (int pin : { sclPin, sdaPin })
    {
        gpio_reset_pin((gpio_num_t)pin);
        gpio_set_level((gpio_num_t)pin, 1);
        gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT_OD);
        gpio_set_pull_mode((gpio_num_t)pin, GPIO_PULLUP_ONLY);
        esp_rom_gpio_connect_out_signal(pin, sclPin == pin ? I2CEXT0_SCL_OUT_IDX : I2CEXT0_SDA_OUT_IDX, false, false);
        esp_rom_gpio_connect_in_signal(pin, sclPin == pin ? I2CEXT0_SCL_IN_IDX : I2CEXT0_SDA_IN_IDX, false);
    }
    holdTimes();
    setUp(automatic); writeSome(address, 3); stop(); finish("write 3", 3);
    setUp(automatic); writeSome(0x2A, 1); stop(); finish("write to another address");
    setUp(automatic); fill(0xA1, 3); readSome(address, 3); stop(); finish("read 3");
    setUp(0); fill(0xA1, 2); readSome(address, 2); stop(); finish("read 2 without an automatic start");
    setUp(0); fill(0xA1, 2); REG_SET_BIT(REG(CTR), I2C_TRANS_START); readSome(address, 2); stop(); finish("read 2 with TRANS_START");
    setUp(automatic); readSome(address, 2); stop(); finish("read 2 from an empty FIFO");
    setUp(automatic); fill(0xA1, 1); readSome(address, 3); stop(); finish("read 3 of 1");
    setUp(automatic); fill(0xA1, 4); readSome(address, 2); stop(); readSome(address, 1); stop(); finish("read 2 of 4, then 1");
    setUp(automatic); fill(0xA1, 2); writeSome(address, 1); readSome(address, 2); stop(); finish("write 1, a repeated start, read 2", 1);
    setUp(automatic); writeSome(address, 2); readSome(0x2A, 1); stop(); finish("write 2, a repeated start to another", 2);
    setUp(automatic | I2C_TX_LSB_FIRST | I2C_RX_LSB_FIRST); fill(0xA1, 1); writeSome(address, 1); readSome(address, 1); stop(); finish("least significant first", 1);
    setUp(automatic); writeSome(0, 1); stop(); finish("general call");
    setUp(automatic | I2C_ADDR_BROADCASTING_EN); writeSome(0, 1); stop(); finish("general call, enabled", 1);
    setUp(automatic); writeSome(address, 34); stop(); finish("write 34", 32);
    setUp(automatic, address, 100 | I2C_SLAVE_SCL_STRETCH_EN); fill(0xA1, 1); onStretch = refill; readSome(address, 3); stop(); finish("stretch: read 3 of 1, 2 more");
    setUp(automatic, address, 100 | I2C_SLAVE_SCL_STRETCH_EN); fill(0xA1, 2); onStretch = letGo; readSome(address, 2); stop(); finish("stretch: read 2 of 2");
    setUp(automatic, address, 100 | I2C_SLAVE_SCL_STRETCH_EN); onStretch = drain; writeSome(address, 34); stop(); finish("stretch: write 34", 2);
    setUp(automatic, address, 100 | I2C_SLAVE_SCL_STRETCH_EN | I2C_SLAVE_BYTE_ACK_CTL_EN | I2C_SLAVE_BYTE_ACK_LVL); onStretch = letGo; writeSome(address, 2); stop(); finish("stretch: the program refuses", 2);
    setUp(automatic, address, 100 | I2C_SLAVE_SCL_STRETCH_EN | I2C_SLAVE_BYTE_ACK_CTL_EN | I2C_SLAVE_BYTE_ACK_LVL); onStretch = acknowledge; writeSome(address, 2); stop(); finish("stretch: the program acknowledges", 2);
    // Ten-bit address 0x1A5: SLAVE_ADDR holds the second byte in bits 14 to 7 and the first, 11110 and two bits, in 6 to 0.
    setUp(automatic, I2C_ADDR_10BIT_EN | 0xA5 << 7 | 0x79); start(); add(" %d", send(0xF2)); add(" %d", send(0xA5)); add(" %d", send(0x51)); stop(); finish("ten bits: write", 1);
    setUp(automatic, I2C_ADDR_10BIT_EN | 0xA5 << 7 | 0x79); fill(0xA1, 2); start(); add(" %d", send(0xF2)); add(" %d", send(0xA5)); start(); add(" %d", send(0xF3)); add(" %02x", receive(true)); add(" %02x", receive(false)); stop(); finish("ten bits: read");
    setUp(automatic, I2C_ADDR_10BIT_EN | 0xA5 << 7 | 0x79); start(); add(" %d", send(0xF2)); add(" %d", send(0xA6)); add(" %d", send(0x51)); stop(); finish("ten bits: another address");
    setUp(automatic, address, 100 | I2C_SLAVE_SCL_STRETCH_EN); holds = 0; fill(0xA1, 1); onStretch = refillLater; readSome(address, 3); stop(); finish("stretch: read 3, 1 more each time it runs out");
    setUp(automatic, address, 1000 | I2C_SLAVE_SCL_STRETCH_EN); fill(0xA1, 2); onStretch = letGo; readSome(address, 2); stop(); finish("stretch: read 2 of 2, protected for 1000");
    setUp(automatic, address, 0 | I2C_SLAVE_SCL_STRETCH_EN); fill(0xA1, 2); onStretch = letGo; readSome(address, 2); stop(); finish("stretch: read 2 of 2, protected for 0");
    setUp(automatic, address, 100 | I2C_SLAVE_SCL_STRETCH_EN | I2C_SLAVE_BYTE_ACK_CTL_EN); onStretch = letGo; writeSome(address, 2); stop(); finish("stretch: the level acknowledges", 2);
    setUp(automatic, address, 0, I2C_NONFIFO_EN | I2C_FIFO_ADDR_CFG_EN); start(); add(" %d", send(address << 1)); add(" %d", send(3)); add(" %d", send(0x77)); add(" %d", send(0x78)); stop();
    REG_WRITE(REG(TXFIFO_START_ADDR) + 12, 0xB3); REG_WRITE(REG(TXFIFO_START_ADDR) + 16, 0xB4);
    start(); add(" %d", send(address << 1)); add(" %d", send(3)); start(); add(" %d", send(address << 1 | 1)); add(" %02x", receive(true)); add(" %02x", receive(false)); stop(); finish("RAM by address: write 2 at 3, read 2 at 3");
    Serial.printf("  RXFIFO");
    for (int n = 0; 6 > n; ++n) Serial.printf(" %02x", (unsigned)REG_READ(REG(RXFIFO_START_ADDR) + 4 * n));
    Serial.println();
    // Without the FIFO, a write's first byte is the place in the slave's RAM.
    setUp(automatic, address, 0, I2C_NONFIFO_EN); start(); add(" %d", send(address << 1)); add(" %d", send(3)); add(" %d", send(0x77)); add(" %d", send(0x78)); stop();
    start(); add(" %d", send(address << 1)); add(" %d", send(3)); start(); add(" %d", send(address << 1 | 1)); add(" %02x", receive(true)); add(" %02x", receive(false)); stop(); finish("RAM: write 2 at 3, read 2 back");
    Serial.printf("  TXFIFO %08x %08x RXFIFO %08x %08x\n", (unsigned)REG_READ(REG(TXFIFO_START_ADDR)), (unsigned)REG_READ(REG(TXFIFO_START_ADDR) + 4), (unsigned)REG_READ(REG(RXFIFO_START_ADDR)), (unsigned)REG_READ(REG(RXFIFO_START_ADDR) + 4));
    Serial.println("end");
}

void loop() { }
