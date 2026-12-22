// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// Wi-Fi between boards, driven by lines on Serial, for any ESP32 board built with the Arduino-ESP32 core. Every Wi-Fi
// event prints with the milliseconds since the last command. Each board answers TCP on port 7 with what it receives in
// upper case, and UDP on port 8 the same way.
//   ap <name> <password>   start an access point        stop          stop it
//   join <name> <password> join a network               leave         leave it
//   scan                   list the networks found      only <name>   as scan, but only that name and "uB" names
//   tcp <address> <text>   send text to port 7 and print the answer
//   udp <address> <text>   the same over UDP to port 8 (an address ending in 255 is a broadcast)
//   ip                     print the addresses and the MAC addresses
#include <WiFi.h>

static NetworkServer tcpServer(7);
static NetworkUDP udp;
static unsigned long commandAt;
static bool serving = false;

static void Say(const String &text) { Serial.printf("%lu %s\n", millis() - commandAt, text.c_str()); }

static void OnEvent(arduino_event_id_t event, arduino_event_info_t info) {
  switch (event) {
    case ARDUINO_EVENT_WIFI_STA_START: Say("sta start"); break;
    case ARDUINO_EVENT_WIFI_STA_CONNECTED:
      Say("sta connected channel=" + String(info.wifi_sta_connected.channel) + " auth=" + String(info.wifi_sta_connected.authmode));
      break;
    case ARDUINO_EVENT_WIFI_STA_DISCONNECTED: Say("sta disconnected reason=" + String(info.wifi_sta_disconnected.reason)); break;
    case ARDUINO_EVENT_WIFI_STA_GOT_IP: Say("sta ip " + WiFi.localIP().toString()); break;
    case ARDUINO_EVENT_WIFI_STA_LOST_IP: Say("sta lost ip"); break;
    case ARDUINO_EVENT_WIFI_SCAN_DONE: Say("scan done"); break;
    case ARDUINO_EVENT_WIFI_AP_START: Say("ap start"); break;
    case ARDUINO_EVENT_WIFI_AP_STOP: Say("ap stop"); break;
    case ARDUINO_EVENT_WIFI_AP_STACONNECTED: Say("ap station joined aid=" + String(info.wifi_ap_staconnected.aid)); break;
    case ARDUINO_EVENT_WIFI_AP_STADISCONNECTED: Say("ap station left aid=" + String(info.wifi_ap_stadisconnected.aid)); break;
    case ARDUINO_EVENT_WIFI_AP_STAIPASSIGNED: Say("ap leased " + IPAddress(info.wifi_ap_staipassigned.ip.addr).toString()); break;
    default: break;
  }
}

void setup() {
  Serial.begin(115200);
  WiFi.persistent(false);
  WiFi.onEvent(OnEvent);
}

// The datagram that parsePacket() found (readString() would wait for more).
static String Datagram() {
  String text;
  while (udp.available()) text += (char)udp.read();
  return text;
}

static void Serve() {
  if (serving) return;
  serving = true;
  tcpServer.begin();
  udp.begin(8);
}

static void Scan(const String &only) {
  int count = WiFi.scanNetworks();
  for (int i = 0; count > i; ++i) {
    if (only.length() && WiFi.SSID(i) != only && !WiFi.SSID(i).startsWith("uB")) continue;
    Say("found " + WiFi.SSID(i) + " channel=" + String(WiFi.channel(i)) + " auth=" + String(WiFi.encryptionType(i)));
  }
  Say("scan end");
  WiFi.scanDelete();
}

static void Tcp(const String &address, const String &text) {
  NetworkClient client;
  unsigned long start = micros();
  if (!client.connect(address.c_str(), 7, 5000)) {
    Say("tcp no connection");
    return;
  }
  unsigned long connected = micros() - start;
  client.setNoDelay(true);
  client.print(text + "\n");
  String answer = client.readStringUntil('\n');
  Say("tcp " + answer + " connect=" + String(connected) + "us total=" + String(micros() - start) + "us");
  client.stop();
}

static void Udp(const String &address, const String &text) {
  IPAddress to;
  to.fromString(address);
  unsigned long start = micros();
  udp.beginPacket(to, 8);
  udp.print("?" + text);
  udp.endPacket();
  while (micros() - start < 1000000UL) {
    if (udp.parsePacket()) {
      String answer = Datagram();
      if (answer.startsWith("!")) Say("udp " + answer.substring(1) + " from " + udp.remoteIP().toString() + " in " + String(micros() - start) + "us");
    }
    delay(1);
  }
  Say("udp end");
}

void loop() {
  if (serving) {
    NetworkClient client = tcpServer.accept();
    if (client) {
      String text = client.readStringUntil('\n');
      text.toUpperCase();
      client.print(text + "\n");
      client.stop();
    }
    if (udp.parsePacket()) {
      String text = Datagram();
      if (text.startsWith("?")) {
        text.toUpperCase();
        udp.beginPacket(udp.remoteIP(), udp.remotePort());
        udp.print("!" + text.substring(1));
        udp.endPacket();
      }
    }
  }
  if (!Serial.available()) {
    delay(1);
    return;
  }
  String line = Serial.readStringUntil('\n');
  line.trim();
  commandAt = millis();
  int first = line.indexOf(' '), second = 0 > first ? -1 : line.indexOf(' ', first + 1);
  String command = 0 > first ? line : line.substring(0, first);
  String one = 0 > first ? "" : line.substring(first + 1, 0 > second ? line.length() : second);
  String two = 0 > second ? "" : line.substring(second + 1);
  Serial.println("> " + line);
  if (command.equals("ap")) {
    WiFi.softAP(one, two);
    Serve();
  } else if (command.equals("stop")) {
    WiFi.softAPdisconnect(true);
  } else if (command.equals("join")) {
    WiFi.begin(one.c_str(), two.c_str());
    Serve();
  } else if (command.equals("leave")) {
    WiFi.disconnect();
  } else if (command.equals("scan")) {
    Scan("");
  } else if (command.equals("only")) {
    Scan(one);
  } else if (command.equals("tcp")) {
    Tcp(one, two);
  } else if (command.equals("udp")) {
    Udp(one, two);
  } else if (command.equals("ip")) {
    Say("sta " + WiFi.localIP().toString() + " " + WiFi.macAddress() + ", ap " + WiFi.softAPIP().toString() + " " + WiFi.softAPmacAddress());
  }
}
