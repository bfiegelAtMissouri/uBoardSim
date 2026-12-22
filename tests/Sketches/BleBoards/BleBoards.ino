// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// Bluetooth LE between boards, driven by lines on Serial, for any ESP32 board built with the Arduino-ESP32 core. Every event
// prints with the milliseconds since the last command.
//   serve <name>     advertise a service with four characteristics: a counter (read, notify every 200 ms while subscribed),
//                    an echo (write; it notifies the text in upper case), a long value (300 bytes, read), and a secret (read
//                    and write, encrypted). The library encrypts each connection by itself, with Just Works pairing
//   quiet            stop advertising
//   find <seconds>   scan, and list the devices that offer the service
//   connect <name>   scan for a device by its name and connect; then list its services
//   read counter|echo|long|secret   write <text>   blast <count>   writes of 20 bytes without a response
//   notify on|off    subscribe to the counter and the echo
//   blasted          print how many of those arrived
//   leave            disconnect
//   info             print the address, the MTU, and the signal strength
#include <BLEDevice.h>
#include <BLESecurity.h>

#define UUID_OF(n) "5b1d000" n "-7a3e-4c55-9e0b-1f2a3b4c5d6e"
static const BLEUUID serviceUuid(UUID_OF("1")), counterUuid(UUID_OF("2")), echoUuid(UUID_OF("3")), longUuid(UUID_OF("4")), secretUuid(UUID_OF("5"));

static unsigned long commandAt;
static BLEServer *server;
static BLECharacteristic *counter, *echo;
static BLEClient *client;
static uint32_t count, blasted;
static volatile bool advertiseAgain;

static void Say(const String &text) { Serial.printf("%lu %s\n", millis() - commandAt, text.c_str()); }

class ServerEvents : public BLEServerCallbacks {
  void onConnect(BLEServer *) override { Say("server connected"); }
  void onDisconnect(BLEServer *) override {
    Say("server disconnected");
    advertiseAgain = true;
  }
};

class EchoEvents : public BLECharacteristicCallbacks {
  void onWrite(BLECharacteristic *characteristic) override {
    String text = characteristic->getValue();
    if (text.startsWith("#")) {
      ++blasted;
      return;
    }
    Say("server got " + text);
    text.toUpperCase();
    characteristic->setValue(text);
    characteristic->notify();
  }
};

class ClientEvents : public BLEClientCallbacks {
  void onConnect(BLEClient *) override { Say("client connected"); }
  void onDisconnect(BLEClient *) override { Say("client disconnected"); }
};

class SecurityEvents : public BLESecurityCallbacks {
  bool onSecurityRequest() override { return true; }
};

static void Notified(BLERemoteCharacteristic *from, uint8_t *data, size_t length, bool isNotify) {
  Say(String(from->getUUID().equals(echoUuid) ? "echo " : "counter ") + String((const char *)data, length));
}

static void Start(const String &name) {
  BLEDevice::init(name);
  BLEDevice::setSecurityCallbacks(new SecurityEvents());
  BLESecurity *security = new BLESecurity();
  security->setAuthenticationMode(true, false, true);
  security->setCapability(ESP_IO_CAP_NONE);
}

static void Serve(const String &name) {
  if (!server) {
    Start(name);
    BLEDevice::setMTU(247);
    server = BLEDevice::createServer();
    server->setCallbacks(new ServerEvents());
    BLEService *service = server->createService(serviceUuid, 20);
    counter = service->createCharacteristic(counterUuid, BLECharacteristic::PROPERTY_READ | BLECharacteristic::PROPERTY_NOTIFY);
    counter->setValue("0");
    echo = service->createCharacteristic(echoUuid, BLECharacteristic::PROPERTY_READ | BLECharacteristic::PROPERTY_WRITE | BLECharacteristic::PROPERTY_WRITE_NR | BLECharacteristic::PROPERTY_NOTIFY);
    echo->setCallbacks(new EchoEvents());
    BLECharacteristic *longValue = service->createCharacteristic(longUuid, BLECharacteristic::PROPERTY_READ);
    String text;
    for (int i = 0; 300 > i; ++i) text += (char)('a' + i % 26);
    longValue->setValue(text);
    BLECharacteristic *secret = service->createCharacteristic(secretUuid, BLECharacteristic::PROPERTY_READ | BLECharacteristic::PROPERTY_WRITE | BLECharacteristic::PROPERTY_READ_ENC | BLECharacteristic::PROPERTY_WRITE_ENC);
    secret->setValue("hidden");
    service->start();
    BLEDevice::getAdvertising()->addServiceUUID(serviceUuid);
    BLEDevice::getAdvertising()->setScanResponse(true);
  }
  BLEDevice::startAdvertising();
  Say("serving");
}

static BLEScanResults *Scan(int seconds) {
  if (!BLEDevice::getInitialized()) Start("uB client");
  BLEScan *scan = BLEDevice::getScan();
  scan->clearResults();
  scan->setActiveScan(true);
  return scan->start(seconds, false);
}

static void Find(int seconds) {
  BLEScanResults *found = Scan(seconds);
  for (int i = 0; found->getCount() > i; ++i) {
    BLEAdvertisedDevice device = found->getDevice(i);
    if (device.isAdvertisingService(serviceUuid)) Say("found " + device.getName() + " " + device.getAddress().toString() + " rssi=" + String(device.getRSSI()));
  }
  Say("find end, of " + String(found->getCount()) + " devices");
}

static void Connect(const String &name) {
  BLEScanResults *found = Scan(2);
  for (int i = 0; found->getCount() > i; ++i) {
    BLEAdvertisedDevice device = found->getDevice(i);
    if (device.getName() != name) continue;
    if (!client) {
      client = BLEDevice::createClient();
      client->setClientCallbacks(new ClientEvents());
    }
    unsigned long start = micros();
    if (!client->connect(&device)) {
      Say("connect failed");
      return;
    }
    Say("connect took " + String(micros() - start) + "us");
    start = micros();
    auto *services = client->getServices();
    for (auto &entry : *services) Say("service " + entry.second->getUUID().toString());
    Say("services took " + String(micros() - start) + "us mtu=" + String(client->getMTU()));
    return;
  }
  Say("connect found no " + name);
}

static BLERemoteCharacteristic *Remote(const BLEUUID &uuid) {
  BLERemoteService *service = client && client->isConnected() ? client->getService(serviceUuid) : nullptr;
  return service ? service->getCharacteristic(uuid) : nullptr;
}

static void Read(const String &what) {
  BLERemoteCharacteristic *remote = Remote(what == "echo" ? echoUuid : what == "long" ? longUuid : what == "secret" ? secretUuid : counterUuid);
  if (!remote) {
    Say("read nothing");
    return;
  }
  unsigned long start = micros();
  String value = remote->readValue();
  Say("read " + value + " length=" + String(value.length()) + " in " + String(micros() - start) + "us");
}

void setup() { Serial.begin(115200); }

void loop() {
  static unsigned long countedAt;
  if (counter && 200 <= millis() - countedAt) {
    countedAt = millis();
    counter->setValue(String(++count));
    if (0 < server->getConnectedCount()) counter->notify();
  }
  if (advertiseAgain) {
    advertiseAgain = false;
    delay(100);
    BLEDevice::startAdvertising();
  }
  if (!Serial.available()) {
    delay(1);
    return;
  }
  String line = Serial.readStringUntil('\n');
  line.trim();
  commandAt = millis();
  int space = line.indexOf(' ');
  String command = 0 > space ? line : line.substring(0, space), rest = 0 > space ? "" : line.substring(space + 1);
  Serial.println("> " + line);
  if (command == "serve") {
    Serve(rest);
  } else if (command == "quiet") {
    BLEDevice::stopAdvertising();
  } else if (command == "find") {
    Find(rest.toInt());
  } else if (command == "connect") {
    Connect(rest);
  } else if (command == "read") {
    Read(rest);
  } else if (command == "write") {
    BLERemoteCharacteristic *remote = Remote(echoUuid);
    unsigned long start = micros();
    bool ok = remote && remote->writeValue(rest, true);
    Say(String(ok ? "wrote in " : "write failed in ") + String(micros() - start) + "us");
  } else if (command == "blast") {
    BLERemoteCharacteristic *remote = Remote(echoUuid);
    unsigned long start = micros();
    for (int i = 0; remote && client->isConnected() && rest.toInt() > i;) {
      if (remote->writeValue("#123456789abcdefghij", false)) ++i;
      else delay(1);  // the library has no buffer free
    }
    Say("blast sent in " + String(micros() - start) + "us");
  } else if (command == "blasted") {
    Say("blasted " + String(blasted));
  } else if (command == "notify") {
    for (const BLEUUID &uuid : {counterUuid, echoUuid}) {
      BLERemoteCharacteristic *remote = Remote(uuid);
      if (remote) remote->registerForNotify(rest == "on" ? Notified : nullptr);
    }
    Say("notify " + rest);
  } else if (command == "leave") {
    if (client) client->disconnect();
  } else if (command == "info") {
    Say("address " + BLEDevice::getAddress().toString() + (client && client->isConnected() ? " mtu=" + String(client->getMTU()) + " rssi=" + String(client->getRssi()) : ""));
  } else {
    Say("what?");
  }
  Say("done");
}
