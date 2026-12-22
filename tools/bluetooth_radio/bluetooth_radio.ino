// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Makes an ESP32-S3 or ESP32-C3 board a Bluetooth LE radio on USB: the packets of the Host Controller Interface pass between
// the computer and the board's controller. Each way, a packet is as the Bluetooth Core Specification's UART transport has
// it (volume 4, part A): a type (1 command, 2 ACL data, 4 event) and the packet, whose header gives its length.
// To the computer, each packet has a mark and a time before it: 0xA5, then micros() in 4 bytes, the lowest first. A packet
// from the computer is answered by the mark 0xA6 and the time it went to the controller. 'V' alone gives the mark 0xA7 and
// a line of text that names the board and the controller's library.
// Build for the board with "USB CDC On Boot" enabled, so that Serial is the USB port.

#include <esp32-hal-bt.h>
#include <esp_bt.h>
#include <esp_mac.h>
#include <freertos/FreeRTOS.h>
#include <freertos/stream_buffer.h>

bool btInUse() { return true; }   // keeps the controller's memory, which Arduino would give to the heap
bool bleInUse() { return true; }

static StreamBufferHandle_t toComputer;
static volatile uint32_t lost;

static void addMark(uint8_t *at, uint8_t mark) {
  uint32_t now = micros();
  at[0] = mark;
  memcpy(at + 1, &now, 4);
}

// Called on the controller's task.
static int received(uint8_t *data, uint16_t length) {
  static uint8_t packet[1100];
  if (sizeof packet < 5u + length || xStreamBufferSpacesAvailable(toComputer) < 5u + length) {
    ++lost;
    return 0;
  }
  addMark(packet, 0xA5);
  memcpy(packet + 5, data, length);
  xStreamBufferSend(toComputer, packet, 5 + length, 0);
  return 0;
}

static void sendAvailable() {}

static const esp_vhci_host_callback_t callbacks = {sendAvailable, received};

static bool started;

void setup() {
  Serial.setRxBufferSize(4096);
#if !ARDUINO_USB_CDC_ON_BOOT || ARDUINO_USB_MODE  // the S3's USB-OTG port has no such setting
  Serial.setTxBufferSize(4096);
#endif
  Serial.begin(921600);
  toComputer = xStreamBufferCreate(16384, 1);
  started = btStart();
  esp_vhci_host_register_callback(&callbacks);
}

static uint8_t command[1100];
static size_t have;

// The length of the packet begun in command, or 0 while its header is not all there.
static size_t packetLength() {
  switch (command[0]) {
    case 1: return 4 <= have ? 4 + command[3] : 0;
    case 2: return 5 <= have ? 5 + command[3] + (command[4] << 8) : 0;
    default: return 1;
  }
}

static void answer(uint8_t mark, const char *text) {
  uint8_t head[5];
  addMark(head, mark);
  Serial.write(head, 5);
  if (text) Serial.println(text);
  Serial.flush();
}

void loop() {
  uint8_t out[512];
  size_t count = xStreamBufferReceive(toComputer, out, sizeof out, 0);
  if (0 < count) {
    Serial.write(out, count);
    Serial.flush();
  }
  while (Serial.available()) {
    command[have++] = Serial.read();
    if ('V' == command[0]) {
      have = 0;
      uint8_t mac[6];
      esp_read_mac(mac, ESP_MAC_BT);
      char text[160];
      snprintf(text, sizeof text, "uBoardSim Bluetooth radio 1; %s rev %d; ESP-IDF %s; controller %s; lost %lu", ESP.getChipModel(),
               (int)ESP.getChipRevision(), esp_get_idf_version(), started ? "running" : "failed", (unsigned long)lost);
      answer(0xA7, text);
      continue;
    }
    if (1 != command[0] && 2 != command[0]) {
      have = 0;
      continue;
    }
    size_t length = packetLength();
    if (0 == length || have < length) {
      if (sizeof command == have) have = 0;
      continue;
    }
    while (!esp_vhci_host_check_send_available()) delay(1);
    answer(0xA6, nullptr);
    esp_vhci_host_send_packet(command, length);
    have = 0;
    break;  // what the controller answers goes out before the next packet is read
  }
  if (0 == count) delay(1);
}
