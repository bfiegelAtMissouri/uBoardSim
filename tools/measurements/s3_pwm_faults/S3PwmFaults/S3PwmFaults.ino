// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The carrier and the fault handler of an ESP32-S3's MCPWM0. Operator 0 drives two pins that nothing is wired to; the RMT's receive
// channel 0 records output A's levels, and the fault input comes from the GPIO matrix's constant levels.
#include "driver/gpio.h"
#include "esp_private/periph_ctrl.h"
#include "esp_rom_gpio.h"
#include "soc/gpio_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/mcpwm_reg.h"
#include "soc/rmt_reg.h"

static const int pinA = 9, pinB = 10;
static const uint32_t constantHigh = 0x38, constantLow = 0x3C;
static volatile uint32_t *const receiveRam = (volatile uint32_t *)(DR_REG_RMT_BASE + 0x800 + 4 * 48 * 4);

static void faultInput(bool high) { esp_rom_gpio_connect_in_signal(high ? constantHigh : constantLow, PWM0_F0_IN_IDX, false); }

// Timer 0 at 10 MHz, period 1000: A is high from zero for 500, and B is high from the compare on.
static void pwm(bool upAndDown)
{
    periph_module_reset(PERIPH_PWM0_MODULE);
    faultInput(false);
    REG_WRITE(MCPWM_FAULT_DETECT_REG(0), 1u << 3); // F0_POLE: a high is the fault
    REG_WRITE(MCPWM_CLK_CFG_REG(0), 15);
    REG_WRITE(MCPWM_TIMER0_CFG0_REG(0), 999u << 8);
    REG_WRITE(MCPWM_GEN0_TSTMP_A_REG(0), 500);
    REG_WRITE(MCPWM_GEN0_A_REG(0), 2u << 0 | 1u << 4 | 2u << 16);
    REG_WRITE(MCPWM_GEN0_B_REG(0), 1u << 0 | 2u << 4 | 1u << 16);
    REG_WRITE(MCPWM_TIMER0_CFG1_REG(0), (upAndDown ? 3u : 1u) << 3 | 2);
    delay(1);
}

static void record(void)
{
    for (int n = 0; n < 192; ++n) receiveRam[n] = 0;
    REG_WRITE(RMT_INT_CLR_REG, 0xFFFFFFFF);
    REG_WRITE(RMT_CH4CONF0_REG, 4u << 24 | 30000u << 8 | 1);
    REG_WRITE(RMT_CH4CONF1_REG, 1u << 3 | 1u << 1 | 1u << 2 | 1u << 14);
    REG_WRITE(RMT_CH4CONF1_REG, 1u << 3 | 1u << 15);
    REG_WRITE(RMT_CH4CONF1_REG, 1u << 3 | 1u << 15 | 1);
    delay(2);
    REG_WRITE(RMT_CH4CONF1_REG, 1u << 15);
}

static uint32_t half(int n) { return receiveRam[n / 2] >> (n & 1 ? 16 : 0) & 0xFFFF; }

// The levels from the end of a long gap to the end of the next: the first ones and the last.
static void printed(void)
{
    static const uint32_t gap = 3000;
    int from = 1, to;
    while (380 > from && (half(from) & 0x7FFF) < gap) ++from;
    for (to = from + 1; 380 > to && (half(to) & 0x7FFF) < gap; ) ++to;
    Serial.printf(" %d levels:", to - from);
    for (int n = from + 1; n <= to; ++n)
    {
        if (n > from + 6 && n < to - 2) continue;
        Serial.printf(" %s%u", half(n) & 0x8000 ? "+" : "-", (unsigned)(half(n) & 0x7FFF));
    }
    Serial.println();
}

static void carriers(void)
{
    Serial.println("Carrier: output A's levels between two gaps, in APB cycles");
    struct { int prescale, duty, first; bool outInvert, inInvert; } cases[] = {
        { 3, 4, 0 }, { 3, 1, 0 }, { 3, 7, 0 }, { 3, 0, 0 }, { 3, 4, 1 }, { 3, 4, 3 }, { 3, 2, 15 }, { 1, 4, 0 }, { 0, 4, 2 }, { 15, 4, 0 }, { 15, 3, 1 },
        { 3, 4, 0, true, false }, { 3, 4, 0, false, true }, { 3, 2, 2, true, true },
    };
    for (auto &c : cases)
    {
        pwm(false);
        REG_WRITE(MCPWM_CARRIER0_CFG_REG(0), 1 | c.prescale << 1 | c.duty << 5 | c.first << 8 | (c.outInvert ? 1u << 12 : 0) | (c.inInvert ? 1u << 13 : 0));
        delay(1);
        record();
        Serial.printf("  PRESCALE %d, DUTY %d, OSHTWTH %d%s%s:", c.prescale, c.duty, c.first, c.outInvert ? ", OUT_INVERT" : "", c.inInvert ? ", IN_INVERT" : "");
        printed();
    }
}

static const char *seen(int pin)
{
    int high = 0, low = 0;
    uint32_t from = micros();
    while (1000 > micros() - from) ++((REG_READ(GPIO_IN_REG) & 1u << pin) ? high : low);
    return 0 == low ? "high" : 0 == high ? "low" : "runs";
}

static void state(const char *when)
{
    const char *a = seen(pinA), *b = seen(pinB);
    uint32_t raised = REG_READ(MCPWM_INT_RAW_REG(0));
    Serial.printf("  %s: A %s, B %s, FH0_STATUS %x, FAULT_DETECT %x, INT_RAW %x\n", when, a, b, (unsigned)REG_READ(MCPWM_FH0_STATUS_REG(0)),
        (unsigned)REG_READ(MCPWM_FAULT_DETECT_REG(0)), (unsigned)(raised & 0x7FE00 & ~(7u << 15 | 7u << 18) | (raised & (0x3Fu << 21))));
    REG_WRITE(MCPWM_INT_CLR_REG(0), 0xFFFFFFFF);
}

static const uint32_t cbcByFault = 1u << 3, oneShotByFault = 1u << 7, cbcBySoftware = 1u, oneShotBySoftware = 1u << 4;

// An action for both directions of the count.
static uint32_t cbc(int a, int b) { return (a << 8 | a << 10) | (b << 16 | b << 18); }
static uint32_t oneShot(int a, int b) { return (a << 12 | a << 14) | (b << 20 | b << 22); }

static void faults(void)
{
    Serial.println("One-shot, F0: A low, B high");
    pwm(false);
    REG_WRITE(MCPWM_FH0_CFG0_REG(0), oneShotByFault | oneShot(1, 2));
    REG_SET_BIT(MCPWM_FAULT_DETECT_REG(0), 1);
    REG_WRITE(MCPWM_INT_CLR_REG(0), 0xFFFFFFFF);
    state("before");
    faultInput(true);
    state("fault");
    REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1);
    state("CLR_OST with the fault");
    faultInput(false);
    state("fault gone, CLR_OST still 1");
    REG_WRITE(MCPWM_FH0_CFG1_REG(0), 0);
    state("CLR_OST 0");
    REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1);
    state("CLR_OST 1");

    for (int refresh : { 0, 1, 2, 3 })
    {
        Serial.printf("Cycle by cycle, F0: A low, B high, CBCPULSE %d\n", refresh);
        pwm(false);
        REG_WRITE(MCPWM_FH0_CFG0_REG(0), cbcByFault | cbc(1, 2));
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), refresh << 1);
        REG_SET_BIT(MCPWM_FAULT_DETECT_REG(0), 1);
        REG_WRITE(MCPWM_INT_CLR_REG(0), 0xFFFFFFFF);
        faultInput(true);
        state("fault");
        faultInput(false);
        state("fault gone");
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1 << 1);
        state("then CBCPULSE 1");
    }

    Serial.println("Software: FORCE_OST and FORCE_CBC");
    for (int enabled : { 0, 1 })
    {
        pwm(false);
        REG_WRITE(MCPWM_FH0_CFG0_REG(0), (enabled ? cbcBySoftware | oneShotBySoftware : 0) | oneShot(1, 2) | cbc(2, 1));
        REG_WRITE(MCPWM_INT_CLR_REG(0), 0xFFFFFFFF);
        Serial.printf(" SW_CBC and SW_OST %d\n", enabled);
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1u << 3);
        state("FORCE_CBC 1");
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), 0);
        state("FORCE_CBC 0");
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1u << 4);
        state("FORCE_OST 1, over cycle by cycle");
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1u << 4 | 1);
        state("CLR_OST");
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1u << 4 | 1u << 1);
        state("CBCPULSE 1");
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1u << 1);
        state("FORCE_OST 0");
    }

    Serial.println("Actions of a one-shot by software: A and B");
    for (int action : { 0, 1, 2, 3 })
    {
        pwm(false);
        REG_WRITE(MCPWM_FH0_CFG0_REG(0), oneShotBySoftware | oneShot(action, action));
        for (int half : { 0, 1 })
        {
            portDISABLE_INTERRUPTS();
            uint32_t value;
            do value = REG_READ(MCPWM_TIMER0_STATUS_REG(0)) & 0xFFFF;
            while ((half ? 700 : 200) > value || (half ? 800 : 300) < value);
            REG_WRITE(MCPWM_FH0_CFG1_REG(0), REG_READ(MCPWM_FH0_CFG1_REG(0)) ^ 1u << 4);
            portENABLE_INTERRUPTS();
            Serial.printf("  action %d, A was %s: ", action, half ? "low" : "high");
            state("");
            REG_WRITE(MCPWM_FH0_CFG1_REG(0), REG_READ(MCPWM_FH0_CFG1_REG(0)) | 1);
            REG_WRITE(MCPWM_FH0_CFG1_REG(0), REG_READ(MCPWM_FH0_CFG1_REG(0)) & ~1u);
        }
    }

    Serial.println("Counting up and down: one-shot action low for up, high for down");
    for (int down : { 0, 1 })
    {
        pwm(true);
        REG_WRITE(MCPWM_FH0_CFG0_REG(0), oneShotBySoftware | 2u << 12 | 1u << 14 | 2u << 20 | 1u << 22);
        portDISABLE_INTERRUPTS();
        uint32_t value;
        do value = REG_READ(MCPWM_TIMER0_STATUS_REG(0));
        while ((unsigned)down != value >> 16 || 300 > (value & 0xFFFF) || 600 < (value & 0xFFFF));
        REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1u << 4);
        portENABLE_INTERRUPTS();
        state(down ? "tripped counting down" : "tripped counting up");
    }

    Serial.println("The carrier and a one-shot that forces A and B high");
    pwm(false);
    REG_WRITE(MCPWM_CARRIER0_CFG_REG(0), 1 | 3 << 1 | 4 << 5);
    REG_WRITE(MCPWM_FH0_CFG0_REG(0), oneShotBySoftware | oneShot(2, 2));
    REG_WRITE(MCPWM_FH0_CFG1_REG(0), 1u << 4);
    state("tripped");
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3PwmFaults");
    periph_module_enable(PERIPH_RMT_MODULE);
    periph_module_enable(PERIPH_PWM0_MODULE);
    REG_WRITE(RMT_SYS_CONF_REG, 1u << 26 | 1u << 24 | 1);
    for (int pin : { pinA, pinB })
    {
        gpio_reset_pin((gpio_num_t)pin);
        gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT);
    }
    esp_rom_gpio_connect_out_signal(pinA, PWM0_OUT0A_IDX, false, false);
    esp_rom_gpio_connect_out_signal(pinB, PWM0_OUT0B_IDX, false, false);
    esp_rom_gpio_connect_in_signal(pinA, RMT_SIG_IN0_IDX, false);
    carriers();
    faults();
    Serial.println("end");
}

void loop() { delay(1000); }
