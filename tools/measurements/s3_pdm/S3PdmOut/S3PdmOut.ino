// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's I2S0 as a PDM transmitter: the two slots on one line and on two, and the high-pass filter's answer to a step.
#include "driver/gpio.h"
#include "driver/i2s_pdm.h"
#include "driver/i2s_std.h"
#include "esp_private/periph_ctrl.h"
#include "esp_rom_gpio.h"
#include "soc/gpio_sig_map.h"
#include "soc/i2s_reg.h"
#include "soc/pcnt_reg.h"
#include "soc/rmt_reg.h"

static const gpio_num_t clockPin = GPIO_NUM_9, dataPin = GPIO_NUM_10, otherPin = GPIO_NUM_11, inPin = GPIO_NUM_12;
static i2s_chan_handle_t sender, receiver;
static int16_t samples[512];

static void listenTo(int pin, int signal)
{
    gpio_input_enable((gpio_num_t)pin);
    esp_rom_gpio_connect_in_signal(pin, signal, false);
}

// The rising edges of a pin in some microseconds, and those at which another pin is high.
static void count(int clock, int data, uint32_t us, int *clocks, int *ones)
{
    listenTo(clock, PCNT_SIG_CH0_IN0_IDX);
    listenTo(clock, PCNT_SIG_CH0_IN1_IDX);
    listenTo(data, PCNT_CTRL_CH0_IN1_IDX);
    REG_WRITE(PCNT_U0_CONF0_REG, 1u << 18);
    REG_WRITE(PCNT_U1_CONF0_REG, 1u << 18 | 2u << 22); // held while the data is low
    REG_WRITE(PCNT_CTRL_REG, 0x55);
    portDISABLE_INTERRUPTS();
    REG_WRITE(PCNT_CTRL_REG, 0x50);
    uint32_t from = esp_cpu_get_cycle_count();
    while (esp_cpu_get_cycle_count() - from < us * 240) { }
    REG_WRITE(PCNT_CTRL_REG, 0x5A); // paused
    portENABLE_INTERRUPTS();
    *clocks = REG_READ(PCNT_U0_CNT_REG) & 0xFFFF;
    *ones = REG_READ(PCNT_U1_CNT_REG) & 0xFFFF;
}

static void openSender(uint32_t rate, bool highPass, bool stereo)
{
    i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
    i2s_new_channel(&channel, &sender, NULL);
    i2s_pdm_tx_config_t config = { .clk_cfg = I2S_PDM_TX_CLK_DEFAULT_CONFIG(rate), .slot_cfg = I2S_PDM_TX_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, stereo ? I2S_SLOT_MODE_STEREO : I2S_SLOT_MODE_MONO),
        .gpio_cfg = { .clk = clockPin, .dout = dataPin, .dout2 = GPIO_NUM_NC } };
    config.slot_cfg.hp_en = highPass;
    esp_err_t error = i2s_channel_init_pdm_tx_mode(sender, &config);
    if (error) Serial.printf("  init_pdm_tx: %x\n", error);
    i2s_channel_enable(sender);
}

static void send(int blocks)
{
    size_t written;
    for (int n = 0; n < blocks; ++n) i2s_channel_write(sender, samples, sizeof samples, &written, 200);
}

static void level(int left, int right)
{
    for (int n = 0; n < 512; n += 2) samples[n] = left, samples[n + 1] = right;
}

static void closeSender(void)
{
    i2s_channel_disable(sender);
    i2s_del_channel(sender);
}


// Ones per 10000 clocks at the clock's rise and at its fall.
static void both(int data)
{
    int clocks, ones;
    count(clockPin, data, 2000, &clocks, &ones);
    int high = ones * 10000LL / max(1, clocks);
    listenTo(clockPin, PCNT_SIG_CH0_IN1_IDX);
    esp_rom_gpio_connect_in_signal(clockPin, PCNT_SIG_CH0_IN0_IDX, true);
    esp_rom_gpio_connect_in_signal(clockPin, PCNT_SIG_CH0_IN1_IDX, true);
    REG_WRITE(PCNT_CTRL_REG, 0x55);
    portDISABLE_INTERRUPTS();
    REG_WRITE(PCNT_CTRL_REG, 0x50);
    uint32_t from = esp_cpu_get_cycle_count();
    while (esp_cpu_get_cycle_count() - from < 2000 * 240) { }
    REG_WRITE(PCNT_CTRL_REG, 0x5A);
    portENABLE_INTERRUPTS();
    clocks = REG_READ(PCNT_U0_CNT_REG) & 0xFFFF;
    ones = REG_READ(PCNT_U1_CNT_REG) & 0xFFFF;
    Serial.printf(" %d at the rise, %d at the fall;", high, (int)(ones * 10000LL / max(1, clocks)));
}

static void stereo(void)
{
    Serial.println("Stereo, the first sample 16384 and the second -8192, high-pass off: ones per 10000 clocks");
    Serial.print("  one line:");
    openSender(16000, false, true);
    level(16384, -8192);
    send(8);
    both(dataPin);
    Serial.printf(" TX_CONF %x, TDM %x, PCM2PDM %x\n", (unsigned)REG_READ(I2S_TX_CONF_REG(0)), (unsigned)REG_READ(I2S_TX_TDM_CTRL_REG(0)), (unsigned)REG_READ(I2S_TX_PCM2PDM_CONF_REG(0)));
    closeSender();
    for (int two : { 0, 1 })
    {
        i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
        i2s_new_channel(&channel, &sender, NULL);
        i2s_pdm_tx_config_t config = { .clk_cfg = I2S_PDM_TX_CLK_DAC_DEFAULT_CONFIG(16000), .slot_cfg = I2S_PDM_TX_SLOT_DAC_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, two ? I2S_SLOT_MODE_STEREO : I2S_SLOT_MODE_MONO),
            .gpio_cfg = { .clk = clockPin, .dout = dataPin, .dout2 = otherPin } };
        config.slot_cfg.hp_en = false;
        esp_err_t error = i2s_channel_init_pdm_tx_mode(sender, &config);
        i2s_channel_enable(sender);
        send(8);
        Serial.printf("  converter mode, %s, %x: line 1", two ? "two lines" : "one line", error);
        both(dataPin);
        Serial.print(" line 2");
        both(otherPin);
        int clocks, unused;
        count(clockPin, dataPin, 2000, &clocks, &unused);
        Serial.printf(" clocks in 2000 us %d; TX_CONF %x, TDM %x, PCM2PDM %x %x, CONF1 %x\n", clocks, (unsigned)REG_READ(I2S_TX_CONF_REG(0)), (unsigned)REG_READ(I2S_TX_TDM_CTRL_REG(0)),
            (unsigned)REG_READ(I2S_TX_PCM2PDM_CONF_REG(0)), (unsigned)REG_READ(I2S_TX_PCM2PDM_CONF1_REG(0)), (unsigned)REG_READ(I2S_TX_CONF1_REG(0)));
        closeSender();
    }
}

// The square wave's period is 1024 samples, 64 ms.
static void step(float cutOff)
{
    i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
    i2s_new_channel(&channel, &sender, NULL);
    i2s_pdm_tx_config_t config = { .clk_cfg = I2S_PDM_TX_CLK_DEFAULT_CONFIG(16000), .slot_cfg = I2S_PDM_TX_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_MONO),
        .gpio_cfg = { .clk = clockPin, .dout = dataPin, .dout2 = GPIO_NUM_NC } };
    config.slot_cfg.hp_en = true;
    config.slot_cfg.hp_cut_off_freq_hz = cutOff;
    i2s_channel_init_pdm_tx_mode(sender, &config);
    i2s_channel_enable(sender);
    static int permille[80];
    for (int half = 0; half < 7; ++half)
    {
        level(half & 1 ? -16384 : 16384, half & 1 ? -16384 : 16384);
        send(1);
    }
    for (int &entry : permille)
    {
        int clocks, ones;
        count(clockPin, dataPin, 950, &clocks, &ones);
        entry = ones * 10000LL / max(1, clocks);
    }
    Serial.printf("  cut-off %.1f Hz, PCM2PDM_CONF1 %x:", cutOff, (unsigned)REG_READ(I2S_TX_PCM2PDM_CONF1_REG(0)));
    for (int entry : permille) Serial.printf(" %d", entry);
    Serial.println();
    closeSender();
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3PdmOut");
    periph_module_enable(PERIPH_PCNT_MODULE);
    stereo();
    Serial.println("High-pass on, a square wave of 16384 and -16384, 32 ms each: ones per 10000 clocks in windows of about 1 ms");
    for (float cutOff : { 35.5f, 185.0f }) step(cutOff);
    Serial.println("end");
}

void loop() { delay(1000); }
