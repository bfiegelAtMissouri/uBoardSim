// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The ESP32-C6's 802.15.4 radio between boards, through Espressif's driver and without Zigbee or Thread, driven by lines on Serial.
//   address <hex>        the board's short address in PAN 0xCAFE; it listens from then on, on channel 15
//   send <hex> <text>    a data frame that asks for an acknowledgment, to a short address (ffff: to all, without one)
//   secure <hex> <text>  the same, encrypted by the radio; the receiver decrypts it with mbedTLS
//   at <hex> <text>      the same as send, 20 ms from now by the radio's timer, and the time it left at
//   channel <number>     another channel
//   sleep, listen        turns the receiver off and on
//   energy               the strongest signal on the channel, in dBm
#include <esp_ieee802154.h>
#include <esp_mac.h>
#include <esp_timer.h>
#include <mbedtls/ccm.h>

static const uint16_t Pan = 0xCAFE;
static uint8_t key[16] = {0xC0, 0xC1, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xCB, 0xCC, 0xCD, 0xCE, 0xCF};
static uint8_t extended[8], outgoing[128];
static uint16_t shortAddress;
static uint8_t sequence;
static uint32_t securityCounter = 7, askedAt;

struct Event { char kind; int8_t value; int64_t at; uint8_t frame[128]; };
static QueueHandle_t events;

static void IRAM_ATTR post(char kind, int value, const uint8_t *frame, int64_t at)
{
    static Event event;
    BaseType_t woken = pdFALSE;
    event.kind = kind;
    event.value = value;
    event.at = at;
    if (frame != nullptr) memcpy(event.frame, frame, frame[0] + 1);
    xQueueSendFromISR(events, &event, &woken);
    portYIELD_FROM_ISR(woken);
}

static int64_t leftAt;

extern "C" void IRAM_ATTR esp_ieee802154_receive_done(uint8_t *frame, esp_ieee802154_frame_info_t *info)
{
    post('r', info->rssi, frame, info->timestamp);
    esp_ieee802154_receive_handle_done(frame);
}

extern "C" void IRAM_ATTR esp_ieee802154_transmit_done(const uint8_t *, const uint8_t *ack, esp_ieee802154_frame_info_t *info)
{
    post('s', ack != nullptr ? info->rssi : 0, nullptr, leftAt);
    if (ack != nullptr) esp_ieee802154_receive_handle_done(ack);
}

extern "C" void IRAM_ATTR esp_ieee802154_transmit_sfd_done(uint8_t *) { leftAt = esp_timer_get_time(); }
extern "C" void IRAM_ATTR esp_ieee802154_transmit_failed(const uint8_t *, esp_ieee802154_tx_error_t error) { post('f', error, nullptr, 0); }
extern "C" void IRAM_ATTR esp_ieee802154_energy_detect_done(int8_t power) { post('e', power, nullptr, 0); }

static void send(uint16_t to, const String &text, bool secured, bool timed)
{
    uint8_t *at = outgoing + 1;
    *at++ = 0x41 | (secured ? 1 << 3 : 0) | (to != 0xFFFF ? 1 << 5 : 0);
    *at++ = secured ? 0xD8 : 0x98;  // a short destination; a short source, or an extended one, which the nonce needs; version 1
    *at++ = ++sequence;
    *at++ = Pan & 0xFF; *at++ = Pan >> 8;
    *at++ = to & 0xFF; *at++ = to >> 8;
    if (secured) { memcpy(at, extended, 8); at += 8; }
    else { *at++ = shortAddress & 0xFF; *at++ = shortAddress >> 8; }
    if (secured)
    {
        *at++ = 0x0D;  // encrypted, with a 4-byte integrity code; key index 1
        memcpy(at, &securityCounter, 4);
        at += 4;
        *at++ = 1;
        ++securityCounter;
    }
    memcpy(at, text.c_str(), text.length());
    at += text.length() + (secured ? 4 : 0) + 2;
    outgoing[0] = at - outgoing - 1;
    if (secured) esp_ieee802154_set_transmit_security(outgoing, key, extended);
    if (timed)
    {
        askedAt = esp_timer_get_time() + 20000;
        esp_ieee802154_transmit_at(outgoing, false, askedAt);
    }
    else esp_ieee802154_transmit(outgoing, true);
}

static void received(const Event &event)
{
    const uint8_t *frame = event.frame;
    int length = frame[0] - 2;
    bool secured = frame[1] & 1 << 3;
    if (!secured)
    {
        Serial.printf("received \"%.*s\" from %04x at %d dBm\n", length - 9, frame + 10, frame[8] | frame[9] << 8, event.value);
        return;
    }
    uint8_t nonce[13], plain[128];
    const int header = 21;
    for (int i = 0; i < 8; ++i) nonce[i] = frame[15 - i];
    for (int i = 0; i < 4; ++i) nonce[8 + i] = frame[20 - i];
    nonce[12] = frame[16] & 7;
    mbedtls_ccm_context ccm;
    mbedtls_ccm_init(&ccm);
    mbedtls_ccm_setkey(&ccm, MBEDTLS_CIPHER_ID_AES, key, 128);
    int size = length - header - 4;
    int wrong = mbedtls_ccm_auth_decrypt(&ccm, size, nonce, sizeof nonce, frame + 1, header, frame + 1 + header, plain, frame + 1 + header + size, 4);
    mbedtls_ccm_free(&ccm);
    if (wrong != 0) Serial.printf("received a frame that does not decrypt: %d\n", wrong);
    else Serial.printf("decrypted \"%.*s\", which was sent as %02x %02x %02x\n", size, plain, frame[1 + header], frame[2 + header], frame[3 + header]);
}

static void run(const String &line)
{
    int space = line.indexOf(' ');
    String command = space < 0 ? line : line.substring(0, space), rest = space < 0 ? "" : line.substring(space + 1);
    int next = rest.indexOf(' ');
    uint16_t number = strtoul(rest.c_str(), nullptr, 16);
    String text = next < 0 ? "" : rest.substring(next + 1);
    if (command == "address")
    {
        shortAddress = number;
        esp_ieee802154_set_short_address(number);
        esp_ieee802154_receive();
        Serial.printf("address %04x\n", number);
    }
    else if (command == "send") send(number, text, false, false);
    else if (command == "secure") send(number, text, true, false);
    else if (command == "at") send(number, text, false, true);
    else if (command == "channel") { esp_ieee802154_set_channel(rest.toInt()); esp_ieee802154_receive(); Serial.println("channel " + rest); }
    else if (command == "sleep") { esp_ieee802154_set_rx_when_idle(false); esp_ieee802154_sleep(); Serial.println("asleep"); }
    else if (command == "listen") { esp_ieee802154_set_rx_when_idle(true); esp_ieee802154_receive(); Serial.println("listening"); }
    else if (command == "energy") esp_ieee802154_energy_detect(1000);
}

void setup()
{
    Serial.begin(115200);
    events = xQueueCreate(16, sizeof(Event));
    esp_ieee802154_enable();
    uint8_t mac[8];
    esp_read_mac(mac, ESP_MAC_IEEE802154);
    for (int i = 0; i < 8; ++i) extended[7 - i] = mac[i];
    esp_ieee802154_set_extended_address(extended);
    esp_ieee802154_set_panid(Pan);
    esp_ieee802154_set_promiscuous(false);
    esp_ieee802154_set_rx_when_idle(true);
    esp_ieee802154_set_channel(15);
    esp_ieee802154_set_txpower(0);
    Serial.println("ready");
}

void loop()
{
    static Event event;
    static String line;
    static const char *const Errors[] = {"none", "channel busy", "aborted", "no acknowledgment", "invalid acknowledgment", "coexistence", "security"};
    while (xQueueReceive(events, &event, 0))
    {
        if (event.kind == 'r') received(event);
        else if (event.kind == 's')
        {
            if (askedAt != 0) Serial.printf("left %ld us after the time asked\n", (long)((uint32_t)event.at - askedAt));
            askedAt = 0;
            if (event.value != 0) Serial.printf("acknowledged at %d dBm\n", event.value);
            else Serial.println("sent");
        }
        else if (event.kind == 'f') Serial.printf("failed: %s\n", Errors[event.value]);
        else Serial.printf("energy %d dBm\n", event.value);
    }
    while (Serial.available())
    {
        char c = Serial.read();
        if (c != '\n') { line += c; continue; }
        run(line);
        line = "";
    }
    delay(1);
}
