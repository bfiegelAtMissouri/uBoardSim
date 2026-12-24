// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The slave and receiver sides of a classic ESP32's serial peripherals with ESP-IDF's drivers, each beside its master on the same chip.
// Board: ESP32 Dev Module (esp32:esp32:esp32). Wires, for a DevKit: GPIO14 to GPIO18, 12 to 19, 13 to 23, and 15 to 5 for SPI, and 26 to
// 32, 25 to 33, 27 to 35, and 4 to 34 for I2S. The RMT uses the wire from 27 to 35, and I2C those from 14 to 18 and 13 to 23. The ADC's
// continuous mode reads GPIO36 and GPIO39, and then the DACs send a ramp on GPIO25 and GPIO26.
//
// Prints a line for each check, "name: result", and "Done." at the end.

#include <Arduino.h>
#include <driver/spi_master.h>
#include <driver/spi_slave.h>
#include <driver/i2s_std.h>
#include <driver/dac_continuous.h>
#include <Wire.h>

static void printBytes(const char *name, const uint8_t *bytes, size_t count) {
  Serial.printf("%s:", name);
  for (size_t i = 0; count > i; ++i) Serial.printf(" %02X", bytes[i]);
  Serial.println();
}

// SPI2 as the master and SPI3 as the slave.
static void checkSpi(int mode, bool dma, size_t length) {
  spi_bus_config_t masterBus = {};
  masterBus.sclk_io_num = 14;
  masterBus.miso_io_num = 12;
  masterBus.mosi_io_num = 13;
  masterBus.quadwp_io_num = masterBus.quadhd_io_num = -1;
  spi_bus_config_t slaveBus = masterBus;
  slaveBus.sclk_io_num = 18;
  slaveBus.miso_io_num = 19;
  slaveBus.mosi_io_num = 23;
  spi_slave_interface_config_t slave = {};
  slave.mode = mode;
  slave.spics_io_num = 5;
  slave.queue_size = 2;
  ESP_ERROR_CHECK(spi_slave_initialize(SPI3_HOST, &slaveBus, &slave, dma ? SPI_DMA_CH_AUTO : SPI_DMA_DISABLED));
  ESP_ERROR_CHECK(spi_bus_initialize(SPI2_HOST, &masterBus, dma ? SPI_DMA_CH_AUTO : SPI_DMA_DISABLED));
  spi_device_interface_config_t device = {};
  device.mode = mode;
  device.clock_speed_hz = 1000000;
  device.spics_io_num = 15;
  device.queue_size = 1;
  device.cs_ena_pretrans = 1;
  device.cs_ena_posttrans = 1;
  spi_device_handle_t handle;
  ESP_ERROR_CHECK(spi_bus_add_device(SPI2_HOST, &device, &handle));

  WORD_ALIGNED_ATTR DMA_ATTR static uint8_t toSlave[256], toMaster[256], atSlave[256], atMaster[256];
  for (int round = 0; 2 > round; ++round) {
    for (size_t i = 0; sizeof(toSlave) > i; ++i) {
      toSlave[i] = 0x11 * round + 3 * i + 1;
      toMaster[i] = 0xF0 - 5 * i - round;
      atSlave[i] = atMaster[i] = 0;
    }
    spi_slave_transaction_t answer = {};
    answer.length = 8 * length;
    answer.tx_buffer = toMaster;
    answer.rx_buffer = atSlave;
    ESP_ERROR_CHECK(spi_slave_queue_trans(SPI3_HOST, &answer, portMAX_DELAY));
    delay(1);
    spi_transaction_t question = {};
    question.length = 8 * length;
    question.tx_buffer = toSlave;
    question.rx_buffer = atMaster;
    ESP_ERROR_CHECK(spi_device_transmit(handle, &question));
    spi_slave_transaction_t *finished = nullptr;
    esp_err_t result = spi_slave_get_trans_result(SPI3_HOST, &finished, pdMS_TO_TICKS(100));
    Serial.printf("SPI mode %d %s, %u bytes: %s, %u bits, slave %s, master %s\n", mode, dma ? "DMA" : "buffer", (unsigned)length,
                  esp_err_to_name(result), (unsigned)answer.trans_len, memcmp(toSlave, atSlave, length) ? "WRONG" : "right",
                  memcmp(toMaster, atMaster, length) ? "WRONG" : "right");
    if (0 == round) printBytes("  at the slave", atSlave, 8);
    if (0 == round) printBytes("  at the master", atMaster, 8);
  }
  spi_bus_remove_device(handle);
  spi_bus_free(SPI2_HOST);
  spi_slave_free(SPI3_HOST);
}

// Counts where samples (the high half of a 32-bit one) do not go up by one; the last of a ring is followed by the first.
static int breaks(const uint16_t *samples, size_t count, size_t step, uint16_t ring) {
  int found = 0;
  for (size_t i = step; count > i; i += step) {
    uint16_t expected = samples[i - step] + 1;
    if (ring < expected) expected = 1;
    if (samples[i] != expected) ++found;
  }
  return found;
}

// I2S0 as the master and I2S1 as the slave, both sending and receiving. Each sends 1, 2, 3 ... from its DMA buffers, round and round.
static void checkI2s(const char *name, i2s_std_slot_config_t slots, bool apll) {
  const size_t Buffers = 3, Frames = 40;
  i2s_chan_handle_t send[2], receive[2];
  size_t bytes = I2S_DATA_BIT_WIDTH_32BIT == slots.data_bit_width ? 4 : 2, channels = I2S_SLOT_MODE_STEREO == slots.slot_mode ? 2 : 1;
  uint16_t ring = Buffers * Frames * channels;
  static uint16_t sent[Buffers * Frames * 4], got[2][Frames * 4];
  size_t length = ring * bytes;
  for (size_t i = 0; ring > i; ++i) {
    if (4 == bytes) {
      sent[2 * i] = 0;
      sent[2 * i + 1] = i + 1;
    } else {
      sent[i] = i + 1;
    }
  }
  for (int n = 0; 2 > n; ++n) {
    i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(0 == n ? I2S_NUM_0 : I2S_NUM_1, 0 == n ? I2S_ROLE_MASTER : I2S_ROLE_SLAVE);
    channel.dma_desc_num = Buffers;
    channel.dma_frame_num = Frames;
    ESP_ERROR_CHECK(i2s_new_channel(&channel, &send[n], &receive[n]));
    i2s_std_config_t config = {};
    config.clk_cfg = (i2s_std_clk_config_t)I2S_STD_CLK_DEFAULT_CONFIG(16000);
    if (apll) config.clk_cfg.clk_src = I2S_CLK_SRC_APLL;
    config.slot_cfg = slots;
    config.gpio_cfg.mclk = I2S_GPIO_UNUSED;
    config.gpio_cfg.bclk = 0 == n ? GPIO_NUM_26 : GPIO_NUM_32;
    config.gpio_cfg.ws = 0 == n ? GPIO_NUM_25 : GPIO_NUM_33;
    config.gpio_cfg.dout = 0 == n ? GPIO_NUM_27 : GPIO_NUM_4;
    config.gpio_cfg.din = 0 == n ? GPIO_NUM_34 : GPIO_NUM_35;
    ESP_ERROR_CHECK(i2s_channel_init_std_mode(send[n], &config));
    ESP_ERROR_CHECK(i2s_channel_init_std_mode(receive[n], &config));
    size_t loaded = 0;
    ESP_ERROR_CHECK(i2s_channel_preload_data(send[n], sent, length, &loaded));
    if (length != loaded) Serial.printf("  %u bytes loaded\n", (unsigned)loaded);
  }
  for (int n = 1; 0 <= n; --n) {
    ESP_ERROR_CHECK(i2s_channel_enable(receive[n]));
    ESP_ERROR_CHECK(i2s_channel_enable(send[n]));
  }
  size_t read = 0;
  uint32_t began = 0, took = 0;
  // The first buffers hold the start; the later ones come at the sample rate.
  for (int buffer = 0; 24 > buffer; ++buffer) {
    if (4 == buffer) began = micros();
    for (int n = 0; 2 > n; ++n) ESP_ERROR_CHECK(i2s_channel_read(receive[n], got[n], Frames * bytes * channels, &read, 1000));
    if (23 == buffer) took = micros() - began;
    if (0 == buffer || 23 == buffer) {
      for (int n = 0; 2 > n; ++n) {
        Serial.printf("I2S %s, %s, buffer %d:", name, 0 == n ? "at the master" : "at the slave", buffer);
        for (int i = 0; 8 > i; ++i) Serial.printf(" %u", got[n][4 == bytes ? 2 * i + 1 : i]);
        Serial.printf(", %d breaks\n", breaks(got[n] + (4 == bytes), read / 2 - (4 == bytes), 4 == bytes ? 2 : 1, ring));
      }
    }
  }
  Serial.printf("I2S %s, time of 20 buffers: %u us\n", name, (unsigned)took);
  for (int n = 0; 2 > n; ++n) {
    i2s_channel_disable(send[n]);
    i2s_channel_disable(receive[n]);
    i2s_del_channel(send[n]);
    i2s_del_channel(receive[n]);
  }
}

// The ADC by I2S0's DMA.
static void checkAdc() {
  uint8_t pins[] = {36, 39};
  analogContinuous(pins, 2, 200, 20000, nullptr);
  analogContinuousStart();
  adc_continuous_result_t *results = nullptr;
  for (int n = 0; 3 > n; ++n) {
    if (!analogContinuousRead(&results, 200)) {
      Serial.println("ADC: no result");
      continue;
    }
    Serial.printf("ADC: GPIO%d %d mV, GPIO%d %d mV\n", results[0].pin, results[0].avg_read_mvolts, results[1].pin, results[1].avg_read_mvolts);
  }
  analogContinuousStop();
  analogContinuousDeinit();
}

// The DACs by I2S0's DMA, each code on one DAC and then the next on the other.
static void checkDac() {
  static uint8_t ramp[1024];
  for (size_t i = 0; sizeof(ramp) > i; ++i) ramp[i] = i / 4;
  dac_continuous_config_t config = {};
  config.chan_mask = DAC_CHANNEL_MASK_ALL;
  config.desc_num = 4;
  config.buf_size = 1024;
  config.freq_hz = 40000;
  config.clk_src = DAC_DIGI_CLK_SRC_DEFAULT;
  config.chan_mode = DAC_CHANNEL_MODE_ALTER;
  dac_continuous_handle_t handle;
  ESP_ERROR_CHECK(dac_continuous_new_channels(&config, &handle));
  ESP_ERROR_CHECK(dac_continuous_enable(handle));
  size_t loaded = 0;
  esp_err_t result = dac_continuous_write(handle, ramp, sizeof(ramp), &loaded, 200);
  Serial.printf("DAC: %s, %u bytes\n", esp_err_to_name(result), (unsigned)loaded);
  delay(50);
  ESP_ERROR_CHECK(dac_continuous_disable(handle));
  ESP_ERROR_CHECK(dac_continuous_del_channels(handle));
}

// The RMT: a frame of an infrared remote's pulses from GPIO27 to GPIO35, without and with a carrier, and one of NeoPixel bits.
static void checkRmt() {
  static rmt_data_t sent[34], got[64];
  sent[0] = {{9000, 1, 4500, 0}};
  uint32_t code = 0x20DF10EF;
  for (int i = 0; 32 > i; ++i) sent[1 + i] = {{560, 1, (uint32_t)(code >> (31 - i) & 1 ? 1690 : 560), 0}};
  sent[33] = {{560, 1, 0, 0}};
  if (!rmtInit(27, RMT_TX_MODE, RMT_MEM_NUM_BLOCKS_1, 1000000) || !rmtInit(35, RMT_RX_MODE, RMT_MEM_NUM_BLOCKS_1, 1000000)) {
    Serial.println("RMT: no channel");
    return;
  }
  rmtSetRxMinThreshold(35, 3);
  rmtSetRxMaxThreshold(35, 12000);
  size_t count = 64;
  rmtReadAsync(35, got, &count);
  uint32_t began = micros();
  rmtWrite(27, sent, 34, RMT_WAIT_FOR_EVER);
  uint32_t took = micros() - began;
  for (int waited = 0; 100 > waited && !rmtReceiveCompleted(35); ++waited) delay(1);
  uint32_t received = 0;
  int wrong = 0;
  for (int i = 0; 34 > i; ++i) {
    if (got[i].duration0 != sent[i].duration0 || got[i].duration1 != sent[i].duration1 || !got[i].level0) ++wrong;
    if (0 < i && 33 > i) received = received << 1 | (1000 < got[i].duration1);
  }
  Serial.printf("RMT: %u symbols, %d wrong, code %08X, sent in %u us\n", (unsigned)count, wrong, (unsigned)received, (unsigned)took);
  // With a carrier of 38 kHz at a third of its time, each pulse of 560 us comes as pulses of about 9 us.
  rmtSetCarrier(27, true, false, 38000, 0.33);
  rmtSetRxMaxThreshold(35, 200);
  rmt_data_t burst = {{560, 1, 0, 0}};
  count = 64;
  rmtReadAsync(35, got, &count);
  rmtWrite(27, &burst, 1, RMT_WAIT_FOR_EVER);
  delay(5);
  Serial.printf("RMT carrier: %u pulses, the second %u us high and %u us low\n", (unsigned)count, got[1].duration0, got[1].duration1);
  rmtDeinit(27);
  rmtDeinit(35);
}

// I2C: Wire as a slave at address 0x42 and Wire1 as the master. On this chip the slave's answer has to wait in its buffer before the
// master asks (Arduino's WireSlave example).
static char heard[128];
static size_t heardLength;
static int requests;

static void onReceive(int count) {
  heardLength = 0;
  while (Wire.available() && sizeof(heard) - 1 > heardLength) heard[heardLength++] = Wire.read();
  heard[heardLength] = 0;
}

static void onRequest() { ++requests; }

static void checkI2c() {
  Wire.onReceive(onReceive);
  Wire.onRequest(onRequest);
  bool isSlave = Wire.begin((uint8_t)0x42, 23, 18, 100000);
  bool isMaster = Wire1.begin(13, 14, 100000);
  Serial.printf("I2C: slave %d, master %d\n", isSlave, isMaster);
  for (uint8_t address = 0x41; 0x43 >= address; ++address) {
    Wire1.beginTransmission(address);
    Serial.printf("I2C address %02X: %u\n", address, Wire1.endTransmission());
  }
  for (const char *text : {"Hello.", "This sentence is longer than the I2C controller's FIFO of 32 bytes."}) {
    Wire1.beginTransmission(0x42);
    Wire1.write((const uint8_t *)text, strlen(text));
    uint8_t result = Wire1.endTransmission();
    delay(5);
    Serial.printf("I2C write: %u, %u bytes, \"%s\"\n", result, (unsigned)heardLength, heard);
  }
  for (const char *text : {"Hi.", "An answer that is longer than the FIFO of 32 bytes, too."}) {
    Wire.slaveWrite((const uint8_t *)text, strlen(text));
    size_t count = Wire1.requestFrom(0x42, (int)strlen(text));
    char answer[80] = {};
    for (size_t i = 0; count > i; ++i) answer[i] = Wire1.read();
    delay(5);
    Serial.printf("I2C read: %u bytes, \"%s\", requests %d\n", (unsigned)count, answer, requests);
  }
  Wire1.end();
  Wire.end();
}

void setup() {
  Serial.begin(115200);
  delay(100);
  for (int mode = 0; 4 > mode; ++mode) {
    checkSpi(mode, false, 16);
    checkSpi(mode, true, 200);
  }
  checkI2s("Philips 16-bit stereo", I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO), false);
  checkI2s("MSB 32-bit stereo", I2S_STD_MSB_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_32BIT, I2S_SLOT_MODE_STEREO), false);
  checkI2s("PCM 16-bit stereo", I2S_STD_PCM_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO), false);
  checkI2s("Philips 16-bit mono", I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_MONO), false);
  checkI2s("APLL 16-bit stereo", I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO), true);
  checkRmt();
  checkI2c();
  checkAdc();
  checkDac();
  Serial.println("Done.");
}

void loop() { delay(1000); }
