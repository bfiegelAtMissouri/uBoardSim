// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's I2S0 on its master clock pin and in the PDM modes, by ESP-IDF's drivers. The pins have nothing wired to them: the
// pulse counter counts the clocks and the ones among the data, the RMT's receive channels record the edges, and the receiver
// takes the transmitter's line or a constant level.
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

static void masterClock(void)
{
    Serial.println("Master clock: rising edges in 1000 us, of MCLK and of BCK");
    struct { uint32_t rate; i2s_mclk_multiple_t multiple; } cases[] = {
        { 48000, I2S_MCLK_MULTIPLE_256 }, { 44100, I2S_MCLK_MULTIPLE_256 }, { 16000, I2S_MCLK_MULTIPLE_384 }, { 8000, I2S_MCLK_MULTIPLE_128 },
    };
    for (auto &c : cases)
        for (int receive : { 0, 1 })
        {
            i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
            i2s_chan_handle_t handle;
            i2s_new_channel(&channel, receive ? NULL : &handle, receive ? &handle : NULL);
            i2s_std_config_t config = { .clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG(c.rate), .slot_cfg = I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO),
                .gpio_cfg = { .mclk = clockPin, .bclk = dataPin, .ws = otherPin, .dout = receive ? GPIO_NUM_NC : inPin, .din = receive ? inPin : GPIO_NUM_NC } };
            config.clk_cfg.mclk_multiple = c.multiple;
            i2s_channel_init_std_mode(handle, &config);
            i2s_channel_enable(handle);
            delay(2);
            int clocks, bits, unused;
            count(clockPin, otherPin, 1000, &clocks, &unused);
            count(dataPin, otherPin, 1000, &bits, &unused);
            Serial.printf("  %s, %u Hz, times %d: %d, %d, CLKM_CONF %x\n", receive ? "receiver" : "transmitter", (unsigned)c.rate, (int)c.multiple, clocks, bits,
                (unsigned)REG_READ(receive ? I2S_RX_CLKM_CONF_REG(0) : I2S_TX_CLKM_CONF_REG(0)));
            i2s_channel_disable(handle);
            i2s_del_channel(handle);
        }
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

static void density(void)
{
    Serial.println("PDM transmitter, a constant sample: clocks in 2000 us, and ones per 10000 clocks at the clock's rise");
    for (int highPass : { 0, 1 })
        for (int value : { 0, 4096, 16384, 32767, -4096, -16384, -32768 })
        {
            openSender(16000, highPass, false);
            level(value, value);
            send(4);
            int clocks, ones;
            count(clockPin, dataPin, 2000, &clocks, &ones);
            Serial.printf("  high-pass %d, %d: %d, %d\n", highPass, value, clocks, (int)(ones * 10000LL / max(1, clocks)));
            closeSender();
        }
    for (uint32_t rate : { 8000, 48000 })
    {
        openSender(rate, false, false);
        level(16384, 16384);
        send(4);
        int clocks, ones;
        count(clockPin, dataPin, 2000, &clocks, &ones);
        Serial.printf("  %u Hz, 16384: %d, %d; TX_CONF %x, CONF1 %x, PCM2PDM %x %x, CLKM %x %x\n", (unsigned)rate, clocks, (int)(ones * 10000LL / max(1, clocks)), (unsigned)REG_READ(I2S_TX_CONF_REG(0)),
            (unsigned)REG_READ(I2S_TX_CONF1_REG(0)), (unsigned)REG_READ(I2S_TX_PCM2PDM_CONF_REG(0)), (unsigned)REG_READ(I2S_TX_PCM2PDM_CONF1_REG(0)),
            (unsigned)REG_READ(I2S_TX_CLKM_CONF_REG(0)), (unsigned)REG_READ(I2S_TX_CLKM_DIV_CONF_REG(0)));
        closeSender();
    }
}

// Two of the RMT's receivers record the clock's and the data's edges from the same moment on.
static void edges(void)
{
    Serial.println("PDM transmitter, 0: the first levels of the clock and of the data, in ticks of 80 MHz");
    openSender(16000, false, false);
    level(0, 0);
    send(4);
    listenTo(clockPin, RMT_SIG_IN0_IDX);
    listenTo(dataPin, RMT_SIG_IN0_IDX + 1);
    REG_WRITE(RMT_SYS_CONF_REG, 1u << 26 | 1u << 24 | 1);
    for (uint32_t offset : { 0, 8 })
    {
        REG_WRITE(RMT_CH4CONF0_REG + offset, 1u << 24 | 30000u << 8 | 1);
        REG_WRITE(RMT_CH4CONF1_REG + offset, 1u << 3 | 1u << 1 | 1u << 2 | 1u << 14);
        REG_WRITE(RMT_CH4CONF1_REG + offset, 1u << 3 | 1u << 15);
    }
    REG_WRITE(RMT_CH4CONF1_REG, 1u << 3 | 1u << 15 | 1);
    REG_WRITE(RMT_CH4CONF1_REG + 8, 1u << 3 | 1u << 15 | 1);
    delay(1);
    REG_WRITE(RMT_CH4CONF1_REG, 1u << 15);
    REG_WRITE(RMT_CH4CONF1_REG + 8, 1u << 15);
    for (int channel : { 0, 1 })
    {
        volatile uint32_t *ram = (volatile uint32_t *)(DR_REG_RMT_BASE + 0x800 + (4 + channel) * 48 * 4);
        Serial.print(channel ? "  data:" : "  clock:");
        for (int n = 0; n < 24; ++n)
        {
            uint32_t half = ram[n / 2] >> (n & 1 ? 16 : 0) & 0xFFFF;
            Serial.printf(" %s%u", half & 0x8000 ? "+" : "-", (unsigned)(half & 0x7FFF));
        }
        Serial.println();
    }
    closeSender();
}

static void openReceiver(uint32_t rate, bool stereo, i2s_pdm_dsr_t down)
{
    i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
    i2s_new_channel(&channel, NULL, &receiver);
    i2s_pdm_rx_config_t config = { .clk_cfg = I2S_PDM_RX_CLK_DEFAULT_CONFIG(rate), .slot_cfg = I2S_PDM_RX_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, stereo ? I2S_SLOT_MODE_STEREO : I2S_SLOT_MODE_MONO),
        .gpio_cfg = { .clk = otherPin, .din = inPin } };
    config.clk_cfg.dn_sample_mode = down;
    esp_err_t error = i2s_channel_init_pdm_rx_mode(receiver, &config);
    if (error) Serial.printf("  init_pdm_rx: %x\n", error);
}

static void take(int print)
{
    size_t got;
    i2s_channel_read(receiver, samples, sizeof samples, &got, 200);
    for (int n = 0; n < print; ++n) Serial.printf(" %d", samples[n]);
    int low = 32767, high = -32768;
    for (int n = 256; n < 512; ++n) low = min<int>(low, samples[n]), high = max<int>(high, samples[n]);
    Serial.printf("; then %d to %d\n", low, high);
}

static void received(void)
{
    Serial.println("PDM receiver, a constant line: the first samples, and a later range");
    for (int down : { 0, 1 })
        for (int high : { 0, 1 })
            for (int stereo : { 0, 1 })
            {
                openReceiver(16000, stereo, down ? I2S_PDM_DSR_16S : I2S_PDM_DSR_8S);
                esp_rom_gpio_connect_in_signal(high ? 0x38 : 0x3C, I2S0I_SD_IN_IDX, false);
                i2s_channel_enable(receiver);
                Serial.printf("  %s, line %s, %s:", down ? "16S" : "8S", high ? "high" : "low", stereo ? "stereo" : "mono");
                take(12);
                int clocks, ones;
                count(otherPin, inPin, 2000, &clocks, &ones);
                Serial.printf("    clocks in 2000 us %d; RX_CONF %x, CONF1 %x, TDM %x\n", clocks, (unsigned)REG_READ(I2S_RX_CONF_REG(0)), (unsigned)REG_READ(I2S_RX_CONF1_REG(0)), (unsigned)REG_READ(I2S_RX_TDM_CTRL_REG(0)));
                i2s_channel_disable(receiver);
                i2s_del_channel(receiver);
            }
}

// The line follows the receiver's own clock, so its two edges, for the two slots, see different levels.
static void slots(void)
{
    Serial.println("PDM receiver, its data the clock itself, and inverted: samples in stereo");
    for (int inverted : { 0, 1 })
    {
        openReceiver(16000, true, I2S_PDM_DSR_8S);
        gpio_input_enable(otherPin);
        esp_rom_gpio_connect_in_signal(otherPin, I2S0I_SD_IN_IDX, inverted);
        i2s_channel_enable(receiver);
        Serial.printf("  %s:", inverted ? "inverted" : "clock");
        take(12);
        i2s_channel_disable(receiver);
        i2s_del_channel(receiver);
    }
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3Pdm");
    periph_module_enable(PERIPH_RMT_MODULE);
    periph_module_enable(PERIPH_PCNT_MODULE);
    masterClock();
    density();
    edges();
    received();
    slots();
    Serial.println("end");
}

void loop() { delay(1000); }
