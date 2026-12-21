// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// A check of Wi-Fi with a circuit on the Adafruit Feather ESP32-S3 TFT, built with the Arduino-ESP32 core: it joins
// the network "ClassroomNet" and prints its address; then each line "<host> <port>" from Serial makes it connect to that
// TCP server, send "button=<D6's level>" (INPUT_PULLUP, with a pushbutton to GND), and set D5 (an LED) high if the
// server answers "on" and low otherwise, printing the answer.
#include <WiFi.h>

static const int LedPin = 5, ButtonPin = 6;

void setup() {
  Serial.begin(115200);
  pinMode(LedPin, OUTPUT);
  pinMode(ButtonPin, INPUT_PULLUP);
  WiFi.begin("ClassroomNet", "secret123");
  while (WL_CONNECTED != WiFi.status()) {
    delay(50);
  }
  Serial.print("address ");
  Serial.println(WiFi.localIP());
}

void loop() {
  if (!Serial.available()) {
    delay(10);
    return;
  }
  String host = Serial.readStringUntil(' ');
  int port = Serial.readStringUntil('\n').toInt();
  WiFiClient client;
  if (!client.connect(host.c_str(), port)) {
    Serial.println("no connection");
    return;
  }
  client.printf("button=%d\n", digitalRead(ButtonPin));
  String answer = client.readStringUntil('\n');
  client.stop();
  digitalWrite(LedPin, answer.equals("on") ? HIGH : LOW);
  Serial.println("answer " + answer);
}
