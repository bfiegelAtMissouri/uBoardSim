// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// I2S0 of an ESP32-C3, C6, or S3 as a device (a slave) with ESP-IDF's driver and nothing wired: the program plays the controller, with
// the bit clock, word select, and data on the pins through the GPIO matrix. For each case the first lines give the data line's level in
// each clock, before its rising edge (a frame apart by a space; ' marks a clock whose level changed at the rising edge), and the last
// the words received.

#include "driver/gpio.h"
#include "driver/i2s_std.h"
#include "esp_rom_gpio.h"
#include "soc/gpio_sig_map.h"
#include "soc/i2s_reg.h"

#if CONFIG_IDF_TARGET_ESP32C6
static const gpio_num_t clockPin = GPIO_NUM_18, selectPin = GPIO_NUM_20, outPin = GPIO_NUM_19, inPin = GPIO_NUM_21;
#elif CONFIG_IDF_TARGET_ESP32S3
static const gpio_num_t clockPin = GPIO_NUM_5, selectPin = GPIO_NUM_9, outPin = GPIO_NUM_6, inPin = GPIO_NUM_10;
#else
static const gpio_num_t clockPin = GPIO_NUM_4, selectPin = GPIO_NUM_6, outPin = GPIO_NUM_5, inPin = GPIO_NUM_7;
#endif

enum Format { Philips, Msb, Pcm };
static const char *const formatNames[] = {"Philips", "MSB", "PCM"};

static i2s_chan_handle_t tx, rx;

static void put(gpio_num_t pin, int level) { gpio_set_level(pin, level); }

// The level that word select has in a clock of a frame.
static int selectAt(Format format, int clock, int slotClocks) { return Pcm == format ? 0 == clock : clock >= slotClocks; }

// The bit that the controller sends in a clock of a frame: the frame's two words, the most significant bit first, a clock late but in MSB.
static int dataAt(Format format, int frame, int clock, int slotClocks, int bits)
{
  int at = clock - (Msb == format ? 0 : 1);
  if (0 > at) return 0;
  uint32_t word = (uint32_t)(0x9A6D35B1u + 0x01020304u * (2 * frame + at / slotClocks));
  at %= slotClocks;
  return bits > at ? word >> (31 - at) & 1 : 0;
}

static String levels;

static void clockOnce(int select, int data)
{
  put(clockPin, 0);
  put(selectPin, select);
  put(inPin, data);
  delayMicroseconds(1);
  int before = gpio_get_level(outPin);
  put(clockPin, 1);
  delayMicroseconds(1);
  levels += before ? '1' : '0';
  if (gpio_get_level(outPin) != before) levels += '\'';
}

static void registers(void)
{
  Serial.printf("  rx %08lx %08lx %08lx tx %08lx %08lx %08lx\n", (unsigned long)REG_READ(I2S_RX_CONF_REG(0)), (unsigned long)REG_READ(I2S_RX_CONF1_REG(0)),
    (unsigned long)REG_READ(I2S_RX_TDM_CTRL_REG(0)), (unsigned long)REG_READ(I2S_TX_CONF_REG(0)), (unsigned long)REG_READ(I2S_TX_CONF1_REG(0)), (unsigned long)REG_READ(I2S_TX_TDM_CTRL_REG(0)));
}

// The parts of a case: which halves are open, the driver's settings, the clocks the controller gives a slot, and those before the
// first frame begins, with word select as in the end of a frame.
static void test(bool sends, bool takes, Format format, int bits, int slotBits, bool stereo, int slotClocks, int early)
{
  Serial.printf("%s%s, %s, %d bits in %d, %s, %d clocks a slot, %d before\n", sends ? "sends" : "", takes ? (sends ? " and takes" : "takes") : "", formatNames[format], bits, slotBits, stereo ? "stereo" : "mono", slotClocks, early);
  put(clockPin, 1);
  put(selectPin, Pcm != format);
  i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_SLAVE);
  channel.dma_desc_num = 4;
  channel.dma_frame_num = 16;
  ESP_ERROR_CHECK(i2s_new_channel(&channel, sends ? &tx : NULL, takes ? &rx : NULL));
  i2s_std_config_t settings = {};
  settings.clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG(16000);
  i2s_data_bit_width_t width = (i2s_data_bit_width_t)bits;
  i2s_slot_mode_t mode = stereo ? I2S_SLOT_MODE_STEREO : I2S_SLOT_MODE_MONO;
  if (Philips == format) settings.slot_cfg = I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(width, mode);
  if (Msb == format) settings.slot_cfg = I2S_STD_MSB_SLOT_DEFAULT_CONFIG(width, mode);
  if (Pcm == format) settings.slot_cfg = I2S_STD_PCM_SLOT_DEFAULT_CONFIG(width, mode);
  settings.slot_cfg.slot_bit_width = (i2s_slot_bit_width_t)slotBits;
  if (Pcm != format) settings.slot_cfg.ws_width = slotBits;
  settings.gpio_cfg = {.mclk = I2S_GPIO_UNUSED, .bclk = clockPin, .ws = selectPin, .dout = sends ? outPin : I2S_GPIO_UNUSED, .din = takes ? inPin : I2S_GPIO_UNUSED, .invert_flags = {}};
  static uint8_t out[256], in[256];
  for (int n = 0; 256 > n; ++n) out[n] = 0xC3 + 29 * n, in[n] = 0;
  if (sends) {
    ESP_ERROR_CHECK(i2s_channel_init_std_mode(tx, &settings));
    size_t loaded = 0;
    i2s_channel_preload_data(tx, out, sizeof out, &loaded);
  }
  if (takes) ESP_ERROR_CHECK(i2s_channel_init_std_mode(rx, &settings));
  const gpio_num_t played[] = {clockPin, selectPin, inPin};
  for (gpio_num_t pin : played) {
    gpio_set_direction(pin, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_out_signal(pin, SIG_GPIO_OUT_IDX, false, false);
  }
  gpio_input_enable(outPin);
  if (sends) ESP_ERROR_CHECK(i2s_channel_enable(tx));
  if (takes) ESP_ERROR_CHECK(i2s_channel_enable(rx));
  registers();
  delay(1);
  levels = "";
  int frameClocks = 2 * slotClocks;
  for (int n = frameClocks - early; frameClocks > n; ++n) clockOnce(selectAt(format, n, slotClocks), n & 1);
  levels += ' ';
  for (int frame = 0; 34 > frame; ++frame) {
    for (int clock = 0; frameClocks > clock; ++clock) clockOnce(selectAt(format, clock, slotClocks), dataAt(format, frame, clock, slotClocks, bits));
    if (4 > frame) levels += ' ';
    if (3 == frame && sends) Serial.printf("  %s\n", levels.c_str());
    if (3 <= frame) levels = "";
  }
  if (takes) {
    size_t got = 0;
    esp_err_t result = i2s_channel_read(rx, in, sizeof in, &got, 20);
    Serial.printf("  %s, %d bytes:", esp_err_to_name(result), (int)got);
    for (int n = 0; 32 > n; ++n) Serial.printf("%s%02x", 0 == n % (16 < bits ? 4 : bits / 8) ? " " : "", in[n]);
    Serial.println();
  }
  if (sends) i2s_channel_disable(tx), i2s_del_channel(tx);
  if (takes) i2s_channel_disable(rx), i2s_del_channel(rx);
  tx = rx = NULL;
}

void setup() { Serial.begin(115200); }

void loop()
{
  delay(1500);
  Serial.println("I2sDevice");
  const gpio_num_t pins[] = {clockPin, selectPin, inPin};
  for (gpio_num_t pin : pins) gpio_set_direction(pin, GPIO_MODE_INPUT_OUTPUT);
  static const Format formats[] = {Philips, Msb, Pcm};
  for (Format format : formats) {
    test(true, false, format, 16, 16, true, 16, 3);
    test(false, true, format, 16, 16, true, 16, 3);
  }
  test(true, true, Philips, 16, 16, true, 16, 3);
  test(true, false, Philips, 16, 16, true, 16, 0);
  test(false, true, Philips, 16, 16, true, 16, 0);
  test(true, false, Philips, 16, 16, true, 16, 20);
  test(false, true, Philips, 16, 16, true, 16, 20);
  static const int widths[][2] = {{16, 32}, {24, 32}, {32, 32}, {8, 16}};
  for (auto &width : widths) {
    test(true, false, Philips, width[0], width[1], true, width[1], 3);
    test(false, true, Philips, width[0], width[1], true, width[1], 3);
  }
  // A controller whose slots are longer or shorter than the device's.
  static const int given[] = {32, 20, 12};
  for (int clocks : given) {
    test(true, false, Philips, 16, 16, true, clocks, 3);
    test(false, true, Philips, 16, 16, true, clocks, 3);
  }
  test(true, false, Philips, 16, 32, true, 24, 3);
  test(false, true, Philips, 16, 32, true, 24, 3);
  test(true, false, Philips, 16, 16, false, 16, 3);
  test(false, true, Philips, 16, 16, false, 16, 3);
  Serial.println("end");
}
