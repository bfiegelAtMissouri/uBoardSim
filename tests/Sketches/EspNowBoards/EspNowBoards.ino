// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// ESP-NOW between ESP32 boards, driven by lines on Serial (tools/measurements/esp_now/run.py sends them). Boards are called by letters.
//   mac                      print the station's address        name <letter> <address>   give an address a letter (* is everyone)
//   wifi / off               start or stop Wi-Fi                channel <n>
//   now / end                start or end ESP-NOW               version
//   peer <letter> <channel> [key]   add a peer, with a key of 16 letters if it is given     drop <letter>
//   key <key>                set the primary master key
//   send <letter> <length> [count]  send; a letter of - sends to every peer (no address)
//   echo <0|1>               answer what comes with the same bytes       trip <letter> <length> <count>   time an echo
//   heard                    print what was received since the last time

#include <WiFi.h>
#include <esp_now.h>
#include <esp_wifi.h>

struct Address { char letter; uint8_t mac[6]; };
static Address names[8];
static int nameCount;
static const int Kept = 64;
struct Sent { char to; int status; uint32_t at; };
struct Heard { char from, to; int length, first, last, rssi, channel; };
static volatile int sentCount, heardCount;
static Sent sents[Kept];
static Heard heards[Kept];
static volatile bool echoes;
static uint8_t data[1500];

static char letterOf(const uint8_t *mac)
{
  if (NULL == mac) return '-';
  for (int n = 0; nameCount > n; ++n) if (0 == memcmp(mac, names[n].mac, 6)) return names[n].letter;
  return '?';
}

static const uint8_t *macOf(char letter)
{
  for (int n = 0; nameCount > n; ++n) if (letter == names[n].letter) return names[n].mac;
  return NULL;
}

static void onSent(const esp_now_send_info_t *info, esp_now_send_status_t status)
{
  if (Kept > sentCount) sents[sentCount] = {letterOf(info->des_addr), (int)status, (uint32_t)micros()};
  sentCount = sentCount + 1;
}

static void onHeard(const esp_now_recv_info_t *info, const uint8_t *bytes, int length)
{
  if (Kept > heardCount) heards[heardCount] = {letterOf(info->src_addr), letterOf(info->des_addr), length, bytes[0], bytes[length - 1], info->rx_ctrl->rssi, (int)info->rx_ctrl->channel};
  heardCount = heardCount + 1;
  if (echoes) esp_now_send(info->src_addr, bytes, length);
}

static void waitForSent(int count) { for (uint32_t from = millis(); count > sentCount && 1000 > millis() - from;) delayMicroseconds(5); }

static void doSend(const uint8_t *to, int length, int count)
{
  for (int n = 0; (int)sizeof data > n; ++n) data[n] = n;
  sentCount = 0;
  int given = 0, first = 0;
  uint32_t from = micros(), after = from;
  for (int n = 0; count > n; ++n) {
    data[0] = n + 1;
    int result = esp_now_send(to, data, length);
    if (0 == n) after = micros();
    if (ESP_OK == result) ++given;
    else if (0 == first) first = result;
  }
  uint32_t all = micros();
  waitForSent(given * (NULL == to ? 2 : 1));
  Serial.printf("gave %d of %d", given, count);
  if (0 != first) Serial.printf(", first refusal %s", esp_err_to_name(first));
  int good = 0;
  for (int n = 0; min((int)sentCount, Kept) > n; ++n) good += ESP_NOW_SEND_SUCCESS == sents[n].status;
  Serial.printf("; told %d, %d of them good, to", (int)sentCount, good);
  for (int n = 0; min((int)sentCount, 4) > n; ++n) Serial.printf(" %c", sents[n].to);
  Serial.printf("\n  # call %lu us, first told after %ld us, last after %ld us\n", (unsigned long)(after - from), 0 < sentCount ? (long)(sents[0].at - from) : -1L,
    0 < sentCount ? (long)(sents[min((int)sentCount, Kept) - 1].at - from) : -1L);
  (void)all;
}

static void doTrip(const uint8_t *to, int length, int count)
{
  int came = 0;
  uint32_t shortest = 0xFFFFFFFF, sum = 0;
  for (int n = 0; count > n; ++n) {
    int before = heardCount;
    uint32_t from = micros();
    esp_now_send(to, data, length);
    while (before == heardCount && 200000 > micros() - from) delayMicroseconds(5);
    if (before == heardCount) continue;
    uint32_t took = micros() - from;
    ++came, sum += took;
    shortest = min(shortest, took);
    delay(2);
  }
  Serial.printf("%d of %d echoes\n  # shortest %lu us, mean %lu us\n", came, count, (unsigned long)shortest, (unsigned long)(0 < came ? sum / came : 0));
}

static void run(String line)
{
  char word[5][24] = {};
  int words = sscanf(line.c_str(), "%23s %23s %23s %23s %23s", word[0], word[1], word[2], word[3], word[4]);
  if (0 >= words) return;
  auto is = [&](const char *verb) { return 0 == strcmp(verb, word[0]); };
  const char *result = "OK";
  auto tell = [&](int code) { Serial.println(ESP_OK == code ? "OK" : esp_err_to_name(code)); };
  if (is("mac")) Serial.println(WiFi.macAddress());
  else if (is("name")) {
    unsigned at[6];
    if ('*' == word[2][0]) memset(names[nameCount].mac, 0xFF, 6);
    else if (6 == sscanf(word[2], "%x:%x:%x:%x:%x:%x", at, at + 1, at + 2, at + 3, at + 4, at + 5)) for (int n = 0; 6 > n; ++n) names[nameCount].mac[n] = at[n];
    names[nameCount++].letter = word[1][0];
    Serial.println(result);
  }
  else if (is("wifi")) Serial.println(WiFi.mode(WIFI_STA) ? "OK" : "failed");
  else if (is("off")) Serial.println(WiFi.mode(WIFI_OFF) ? "OK" : "failed");
  else if (is("channel")) {
    int code = 1 < words ? esp_wifi_set_channel(atoi(word[1]), WIFI_SECOND_CHAN_NONE) : ESP_OK;
    uint8_t channel = 0;
    wifi_second_chan_t second;
    esp_wifi_get_channel(&channel, &second);
    Serial.printf("%s, on %d\n", ESP_OK == code ? "OK" : esp_err_to_name(code), channel);
  }
  else if (is("now")) {
    int code = esp_now_init();
    int sending = esp_now_register_send_cb(onSent), hearing = esp_now_register_recv_cb(onHeard);
    Serial.printf("%s, %s, %s\n", esp_err_to_name(code), esp_err_to_name(sending), esp_err_to_name(hearing));
  }
  else if (is("end")) tell(esp_now_deinit());
  else if (is("version")) {
    uint32_t version = 0;
    esp_now_get_version(&version);
    Serial.println(version);
  }
  else if (is("peer")) {
    esp_now_peer_info_t peer = {};
    memcpy(peer.peer_addr, macOf(word[1][0]), 6);
    peer.channel = atoi(word[2]);
    peer.ifidx = WIFI_IF_STA;
    peer.encrypt = 3 < words;
    memcpy(peer.lmk, word[3], 16);
    tell(esp_now_add_peer(&peer));
  }
  else if (is("drop")) tell(esp_now_del_peer(macOf(word[1][0])));
  else if (is("key")) tell(esp_now_set_pmk((const uint8_t *)word[1]));
  else if (is("echo")) echoes = '1' == word[1][0], Serial.println(result);
  else if (is("send")) doSend(macOf(word[1][0]), atoi(word[2]), 3 < words ? atoi(word[3]) : 1);
  else if (is("trip")) doTrip(macOf(word[1][0]), atoi(word[2]), atoi(word[3]));
  else if (is("heard")) {
    Serial.printf("%d", (int)heardCount);
    for (int n = 0; min((int)heardCount, 4) > n; ++n) Serial.printf("; %c to %c, %d bytes, %02x to %02x, channel %d", heards[n].from, heards[n].to, heards[n].length, heards[n].first, heards[n].last, heards[n].channel);
    Serial.printf("\n  # %d dBm\n", 0 < heardCount ? heards[0].rssi : 0);
    heardCount = 0;
  }
  else Serial.println("unknown");
}

void setup()
{
  Serial.begin(115200);
  Serial.setTimeout(50);
}

void loop()
{
  static String line;
  while (0 < Serial.available()) {
    char c = Serial.read();
    if ('\n' != c) line += c;
    else run(line), line = "", Serial.println(".");
  }
  delay(1);
}
