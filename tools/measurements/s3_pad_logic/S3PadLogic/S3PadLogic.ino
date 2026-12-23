// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's dedicated GPIO (the CPU's GPIO_OUT and GPIO_IN ports and the EE.*_GPIO instructions), and the GPIO matrix's and IO
// MUX's fields, on a board with nothing on GPIO5, 6, 9 to 13, 17, 18, and 36: each pin reads back what it drives. Registers: ESP32-S3
// Technical Reference Manual, chapters 1 and 6.

#include "driver/dedic_gpio.h"
#include "driver/gpio.h"

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static volatile uint32_t& Gpio(uint32_t offset) { return Reg(0x60004000 + offset); }
static volatile uint32_t& Mux(int pin) { return Reg(0x60009004 + 4 * pin); }
static volatile uint32_t& OutSelect(int pin) { return Gpio(0x554 + 4 * pin); }
static volatile uint32_t& InSelect(int signal) { return Gpio(0x154 + 4 * signal); }
static volatile uint32_t& Pin(int pin) { return Gpio(0x74 + 4 * pin); }
constexpr uint32_t ClockEnable = 0x600C0008, ClockReset = 0x600C000C, Dedicated = 1 << 7;  // SYSTEM_CPU_PERI_CLK_EN_REG and _RST_EN_REG

static uint32_t cpuOut() { uint32_t v; asm volatile("rur.gpio_out %0" : "=a"(v)); return v; }
static void setCpuOut(uint32_t v) { asm volatile("wur.gpio_out %0\n rsync" : : "a"(v)); }
static uint32_t cpuIn() { uint32_t v; asm volatile("memw\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n ee.get_gpio_in %0" : "=a"(v)); return v; }

static const int pins[] = { 5, 6, 9, 10, 11, 12, 13, 18 };
static const int signals[2][8] = { { 221, 222, 223, 224, 225, 226, 227, 228 }, { 129, 130, 131, 252, 253, 254, 255, 54 } };

static uint32_t pinLevels()
{
    delayMicroseconds(2);
    uint32_t in = Gpio(0x3C), levels = 0;
    for (int k = 0; 8 > k; ++k) levels |= (in >> pins[k] & 1) << k;
    return levels;
}

template <int Nops> static uint32_t IRAM_ATTR readAfter(uint32_t value)
{
    uint32_t v;
    asm volatile("wur.gpio_out %1\n .rept %2\n nop\n .endr\n ee.get_gpio_in %0" : "=&a"(v) : "a"(value), "i"(Nops));
    return v;
}

template <int Nops> static void latency(char* text)
{
    uint32_t up = 0, down = 0;
    portDISABLE_INTERRUPTS();
    for (int k = 0; 4 > k; ++k)
    {
        setCpuOut(0); delayMicroseconds(1);
        up += 0xFF == readAfter<Nops>(0xFF);
        delayMicroseconds(1);
        down += 0 == readAfter<Nops>(0);
    }
    portENABLE_INTERRUPTS();
    sprintf(text + strlen(text), " %d:%lu%lu", Nops, up, down);
}

static void restorePins()
{
    for (int pin : pins) { gpio_reset_pin((gpio_num_t)pin); Pin(pin) = 0; }
}

static void dedicated(void* done)
{
    int core = xPortGetCoreID();
    Serial.printf("core %d clock %d reset %d out %lx in %lx\n", core, 0 != (Reg(ClockEnable) & Dedicated), 0 != (Reg(ClockReset) & Dedicated), cpuOut(), cpuIn());
    auto show = [&](const char* what) { Serial.printf(" %s: out %02lx pins %02lx in %02lx\n", what, cpuOut(), pinLevels(), cpuIn()); };
    for (int k = 0; 8 > k; ++k)
    {
        gpio_reset_pin((gpio_num_t)pins[k]);
        gpio_set_direction((gpio_num_t)pins[k], GPIO_MODE_INPUT_OUTPUT);
        OutSelect(pins[k]) = signals[core][k] | 1 << 10;
        InSelect(signals[core][k]) = pins[k] | 1 << 7;
    }
    setCpuOut(0x00); show("off, 00");
    setCpuOut(0xA5); show("off, a5");
    Reg(ClockEnable) |= Dedicated; show("clock on, in reset");
    setCpuOut(0x3C); show("in reset, 3c");
    Reg(ClockReset) &= ~Dedicated; show("out of reset");
    setCpuOut(0x81); show("81");
    setCpuOut(0x1F2); show("1f2");
    asm volatile("ee.set_bit_gpio_out 0x0D"); show("set 0d");
    asm volatile("ee.clr_bit_gpio_out 0x82"); show("clear 82");
    { uint32_t value = 0x155, mask = 0x1F0; asm volatile("ee.wr_mask_gpio_out %0, %1" : : "a"(value), "a"(mask)); } show("mask f0 to 55");
    OutSelect(pins[0]) = signals[core][0] | 1 << 10 | 1 << 9; show("pin 0's output inverted");
    OutSelect(pins[0]) = signals[core][0] | 1 << 10;
    InSelect(signals[core][0]) = pins[0] | 1 << 7 | 1 << 6; show("bit 0's input inverted");
    InSelect(signals[core][0]) = pins[0]; show("bit 0's input not through the matrix");
    setCpuOut(0x5C); show("the same, 5c"); setCpuOut(0x5D);
    InSelect(signals[core][0]) = 0x38 | 1 << 7; show("bit 0's input constant 38");
    InSelect(signals[core][0]) = 0x3C | 1 << 7; show("bit 0's input constant 3c");
    InSelect(signals[core][0]) = pins[0] | 1 << 7;
    OutSelect(pins[1]) = signals[core][1]; Gpio(0x28) = 1 << pins[1]; setCpuOut(0xFF); show("pin 1 enabled by the CPU alone, ff");
    setCpuOut(0x00); gpio_pullup_en((gpio_num_t)pins[1]); show("pin 1 pulled up, 00");
    OutSelect(pins[1]) = signals[core][1] | 1 << 11; show("its enable inverted");
    gpio_pullup_dis((gpio_num_t)pins[1]); Gpio(0x24) = 1 << pins[1]; OutSelect(pins[1]) = signals[core][1] | 1 << 10;
    char text[200] = " in follows out after nops";
    latency<0>(text); latency<1>(text); latency<2>(text); latency<3>(text); latency<4>(text); latency<5>(text); latency<6>(text); latency<8>(text); latency<10>(text); latency<12>(text);
    Serial.println(text);
    setCpuOut(0x5A); show("5a");
    Reg(ClockEnable) &= ~Dedicated; show("clock off");
    setCpuOut(0xC3); show("clock off, c3");
    Reg(ClockEnable) |= Dedicated; show("clock on");
    Reg(ClockReset) |= Dedicated; show("reset");
    Reg(ClockReset) &= ~Dedicated; show("released");
    Reg(ClockEnable) &= ~Dedicated; Reg(ClockReset) |= Dedicated;
    Serial.printf(" clock off, reset: %d %d\n", 0 != (Reg(ClockEnable) & Dedicated), 0 != (Reg(ClockReset) & Dedicated));
    setCpuOut(0);
    restorePins();

    int gpios[4] = { 5, 6, 9, 10 };
    dedic_gpio_bundle_config_t config = {};
    config.gpio_array = gpios;
    config.array_size = 4;
    config.flags.in_en = config.flags.out_en = 1;
    dedic_gpio_bundle_handle_t bundle = nullptr;
    int error = dedic_gpio_new_bundle(&config, &bundle);
    uint32_t inMask = 0, outMask = 0;
    dedic_gpio_get_in_mask(bundle, &inMask); dedic_gpio_get_out_mask(bundle, &outMask);
    Serial.printf(" bundle %d masks %lx %lx", error, inMask, outMask);
    for (uint32_t value : { 0x5u, 0xAu, 0xFu }) { dedic_gpio_bundle_write(bundle, 0xF, value); delayMicroseconds(1); Serial.printf(" %lx %lx", dedic_gpio_bundle_read_out(bundle), dedic_gpio_bundle_read_in(bundle)); }
    Serial.printf(" clock %d reset %d", 0 != (Reg(ClockEnable) & Dedicated), 0 != (Reg(ClockReset) & Dedicated));
    dedic_gpio_del_bundle(bundle);
    Serial.printf(" deleted: clock %d reset %d", 0 != (Reg(ClockEnable) & Dedicated), 0 != (Reg(ClockReset) & Dedicated));
    Serial.println();
    restorePins();
    xSemaphoreGive((SemaphoreHandle_t)done);
    vTaskDelete(nullptr);
}

static int level(int pin) { delayMicroseconds(5); return (32 > pin ? Gpio(0x3C) >> pin : Gpio(0x40) >> (pin - 32)) & 1; }

static void ioMux()
{
    for (int pin : { 5, 6, 8, 12, 13, 17, 36 })
    {
        gpio_reset_pin((gpio_num_t)pin);
        gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT);
        gpio_pulldown_en((gpio_num_t)pin); gpio_pullup_dis((gpio_num_t)pin);
        uint32_t mux = Mux(pin) & ~(7u << 12);
        Serial.printf("GPIO%d by MCU_SEL (out 0, out 1, out 1 pulled up):", pin);
        for (int function = 0; 8 > function; ++function)
        {
            Mux(pin) = mux | function << 12;
            gpio_set_level((gpio_num_t)pin, 0); int low = level(pin);
            gpio_set_level((gpio_num_t)pin, 1); int high = level(pin);
            gpio_set_level((gpio_num_t)pin, 0);
            Mux(pin) = (mux & ~(1u << 7)) | 1 << 8 | function << 12; int up = level(pin);
            Serial.printf(" %d%d%d", low, high, up);
        }
        Serial.println();
        gpio_reset_pin((gpio_num_t)pin);
    }
    int pin = 5;
    gpio_set_direction(GPIO_NUM_5, GPIO_MODE_INPUT_OUTPUT);
    InSelect(221) = pin | 1 << 7;
    Reg(ClockEnable) |= Dedicated; Reg(ClockReset) &= ~Dedicated;
    for (int k = 0; 4 > k; ++k)
    {
        gpio_set_level(GPIO_NUM_5, k & 1);
        Mux(pin) = (Mux(pin) & ~(1u << 9)) | (k >> 1) << 9;
        Serial.printf("FUN_IE %d out %d: GPIO_IN %d\n", k >> 1, k & 1, level(pin));
    }
    gpio_set_level(GPIO_NUM_5, 0);
    Serial.print("GPIO_OUT through the matrix, out 0 then 1, by OUT_INV, OEN_SEL, OEN_INV, pulled down then up:");
    for (int k = 0; 16 > k; ++k)
    {
        OutSelect(pin) = 0x100 | (k & 7) << 9;
        gpio_set_pull_mode(GPIO_NUM_5, 8 > k ? GPIO_PULLDOWN_ONLY : GPIO_PULLUP_ONLY);
        for (int out : { 0, 1 }) { gpio_set_level(GPIO_NUM_5, out); Serial.printf("%s%d", out ? "" : " ", level(pin)); }
    }
    Serial.println();
    Serial.print("the same with GPIO_ENABLE clear:");
    Gpio(0x28) = 1 << pin;
    for (int k = 0; 16 > k; ++k)
    {
        OutSelect(pin) = 0x100 | (k & 7) << 9;
        gpio_set_pull_mode(GPIO_NUM_5, 8 > k ? GPIO_PULLDOWN_ONLY : GPIO_PULLUP_ONLY);
        for (int out : { 0, 1 }) { gpio_set_level(GPIO_NUM_5, out); Serial.printf("%s%d", out ? "" : " ", level(pin)); }
    }
    Serial.println();
    Serial.print("signals with no source (index:level, pulled up then down):");
    Gpio(0x24) = 1 << pin;
    for (int signal : { 6, 53, 58, 100, 101, 128, 208, 212, 251, 257, 300, 511 })
    {
        OutSelect(pin) = signal | 1 << 10;
        gpio_set_pull_mode(GPIO_NUM_5, GPIO_PULLUP_ONLY); int up = level(pin);
        gpio_set_pull_mode(GPIO_NUM_5, GPIO_PULLDOWN_ONLY);
        Serial.printf(" %d:%d%d", signal, up, level(pin));
    }
    Serial.println();
    gpio_reset_pin(GPIO_NUM_5);
}

static void inputSelects(void* done)
{
    Reg(ClockEnable) |= Dedicated; Reg(ClockReset) &= ~Dedicated;
    Serial.print("input selections 49 to 63:");
    for (int field = 49; 64 > field; ++field) { InSelect(221) = field | 1 << 7; delayMicroseconds(1); Serial.printf(" %x", (int)(cpuIn() & 1)); }
    Serial.println();
    InSelect(221) = 0x3C | 1 << 7;
    Reg(ClockEnable) &= ~Dedicated; Reg(ClockReset) |= Dedicated;
    xSemaphoreGive((SemaphoreHandle_t)done);
    vTaskDelete(nullptr);
}

static void pinInterrupts()
{
    gpio_reset_pin(GPIO_NUM_5); gpio_reset_pin(GPIO_NUM_36);
    for (int pin : { 5, 36 })
    {
        gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT);
        gpio_pullup_dis((gpio_num_t)pin);
        uint32_t next = 32 > pin ? 0 : 4, step = 32 > pin ? 0 : 0xC, shift = pin & 31;
        auto show = [&](const char* what) {
            Serial.printf(" %s %lu%lu%lu%lu%lu", what, Gpio(0x44 + step) >> shift & 1, Gpio(0x5C + step) >> shift & 1, Gpio(0x60 + step) >> shift & 1, Gpio(0x64 + step) >> shift & 1, Gpio(0x14C + next) >> shift & 1);
        };
        for (int enable = 0; 6 > enable; ++enable)
        {
            Serial.printf("GPIO%d INT_ENA %02x (STATUS, PCPU_INT, NMI_INT, CPUSDIO_INT, STATUS_NEXT):", pin, enable ? 1 << (enable - 1) : 0);
            for (int type = 0; 8 > type; ++type)
            {
                gpio_set_level((gpio_num_t)pin, 0); delayMicroseconds(1);
                Pin(pin) = 0; Gpio(0x4C + step) = 1u << shift;
                Pin(pin) = type << 7 | (enable ? 1 << (12 + enable) : 0);
                Serial.printf(" [%d", type);
                delayMicroseconds(1); show("low");
                gpio_set_level((gpio_num_t)pin, 1); delayMicroseconds(1); show("rise");
                Gpio(0x4C + step) = 1u << shift; delayMicroseconds(1); show("clear");
                gpio_set_level((gpio_num_t)pin, 0); delayMicroseconds(1); show("fall");
                Gpio(0x4C + step) = 1u << shift; delayMicroseconds(1); show("clear");
                Gpio(0x48 + step) = 1u << shift; delayMicroseconds(1); show("set");
                Serial.print("]");
                Pin(pin) = 0; Gpio(0x4C + step) = 1u << shift;
            }
            Serial.println();
        }
        gpio_reset_pin((gpio_num_t)pin);
    }
}

static void pulls()
{
    for (int pin : { 5, 13, 36 })
    {
        gpio_reset_pin((gpio_num_t)pin);
        gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT);
        Serial.printf("GPIO%d pulled up", pin);
        gpio_set_pull_mode((gpio_num_t)pin, GPIO_PULLUP_ONLY); delay(1); Serial.printf(" %d, both ways", level(pin));
        gpio_set_pull_mode((gpio_num_t)pin, GPIO_PULLUP_PULLDOWN); delay(1); Serial.printf(" %d, down", level(pin));
        gpio_set_pull_mode((gpio_num_t)pin, GPIO_PULLDOWN_ONLY); delay(1); Serial.printf(" %d, both ways", level(pin));
        gpio_set_pull_mode((gpio_num_t)pin, GPIO_PULLUP_PULLDOWN); delay(1); Serial.printf(" %d\n", level(pin));
        gpio_reset_pin((gpio_num_t)pin);
    }
}

static void holds()
{
    for (int pin : { 5, 18, 36 })
    {
        auto number = (gpio_num_t)pin;
        gpio_reset_pin(number);
        gpio_set_direction(number, GPIO_MODE_INPUT_OUTPUT);
        gpio_set_level(number, 1);
        Serial.printf("GPIO%d hold: %d", pin, level(pin));
        gpio_hold_en(number); gpio_set_level(number, 0); Serial.printf(" out 0 %d", level(pin));
        gpio_set_direction(number, GPIO_MODE_INPUT); gpio_pulldown_en(number); Serial.printf(" input pulled down %d", level(pin));
        gpio_hold_dis(number); Serial.printf(" released %d", level(pin));
        gpio_pulldown_dis(number); gpio_pullup_en(number); Serial.printf(" pulled up %d", level(pin));
        gpio_hold_en(number); gpio_pullup_dis(number); gpio_pulldown_en(number); Serial.printf(" held, pulled down %d", level(pin));
        gpio_hold_dis(number); Serial.printf(" released %d\n", level(pin));
        gpio_reset_pin(number);
    }
}

static void IRAM_ATTR sigmaDelta(int duty)
{
    static uint8_t bits[1024];
    Gpio(0xF20) = 1u << 31; Gpio(0xF24) = 1u << 30;
    Gpio(0xF00) = 255 << 8 | (duty & 0xFF);
    OutSelect(5) = 93 | 1 << 10;
    delay(3);
    portDISABLE_INTERRUPTS();
    uint32_t start = ESP.getCycleCount();
    for (int k = 0; 1024 > k; ++k)
    {
        while (768u * k > ESP.getCycleCount() - start) { }
        bits[k] = Gpio(0x3C) >> 5 & 1;
    }
    portENABLE_INTERRUPTS();
    int high = 0, longestHigh = 0, longestLow = 0, run = 0, edges = 0;
    for (int k = 0; 1024 > k; ++k)
    {
        high += bits[k];
        if (k && bits[k] == bits[k - 1]) ++run; else { run = 1; edges += 0 < k; }
        if (bits[k] && longestHigh < run) longestHigh = run;
        if (!bits[k] && longestLow < run) longestLow = run;
    }
    Serial.printf("sigma-delta duty %d: %d of 1024 high, runs up to %d high and %d low, %d edges\n", duty, high, longestHigh, longestLow, edges);
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3PadLogic");
    SemaphoreHandle_t done = xSemaphoreCreateBinary();
    for (int core : { 0, 1 }) { xTaskCreatePinnedToCore(dedicated, "dedicated", 6000, done, 5, nullptr, core); xSemaphoreTake(done, portMAX_DELAY); }
    xTaskCreatePinnedToCore(inputSelects, "selects", 6000, done, 5, nullptr, 0); xSemaphoreTake(done, portMAX_DELAY);
    ioMux();
    pinInterrupts();
    pulls();
    holds();
    gpio_reset_pin(GPIO_NUM_5);
    gpio_set_direction(GPIO_NUM_5, GPIO_MODE_INPUT_OUTPUT);
    for (int duty : { -128, -127, -100, -64, -1, 0, 1, 37, 90, 126, 127 }) sigmaDelta(duty);
    gpio_reset_pin(GPIO_NUM_5);
    Serial.println("end");
}
void loop() { delay(1000); }
