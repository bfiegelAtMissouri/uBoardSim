// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's USB Serial/JTAG controller: when a packet leaves, what its status says, and what happens while no program on the
// computer has the port open (the first part, before a reader opens it 3 s after the start) and as packets come in (the computer
// sends 200 bytes after "send"). Times are in us. Registers: ESP32-S3 Technical Reference Manual, chapter 33.

static volatile uint32_t& Usb(uint32_t offset) { return *(volatile uint32_t*)(0x60038000 + offset); }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }
static char text[12000]; static int used;
#define SAY(...) used += snprintf(text + used, sizeof text - used, __VA_ARGS__)

struct Change { uint32_t at, conf, raw, state; };
static Change changes[40]; static int changed;

// Follows EP1_CONF, the interrupts (but the host's frames and its empty-handed polls), and the IN endpoint's state.
static void IRAM_ATTR watch(uint32_t us, uint32_t from)
{
    while (us * 240 > cycles() - from && 40 > changed)
    {
        Change now = { 0, Usb(4) & 6, Usb(8) & ~(1u << 1 | 1u << 8), Usb(0x2C) & 3 };
        if (0 == changed || now.conf != changes[changed - 1].conf || now.raw != changes[changed - 1].raw || now.state != changes[changed - 1].state)
        {
            now.at = (cycles() - from) / 240;
            changes[changed++] = now;
        }
    }
}

static void send(const char* name, int bytes, bool done, uint32_t us)
{
    portENTER_CRITICAL(&lock);
    Usb(0x14) = ~0u;
    changed = 0;
    uint32_t before = Usb(4) & 6, state = Usb(0x2C);
    uint32_t from = cycles();
    for (int k = 0; bytes > k; ++k) Usb(0) = '.';
    uint32_t written = Usb(4) & 6, full = Usb(0x2C);
    if (done) Usb(4) = 1;
    watch(us, from);
    portEXIT_CRITICAL(&lock);
    SAY("%s %d bytes%s: conf %x, state %x; written %x, %x;", name, bytes, done ? " and WR_DONE" : "", (unsigned)before, (unsigned)state, (unsigned)written, (unsigned)full);
    for (int k = 0; changed > k; ++k) SAY(" %u:%x/%x/%x", (unsigned)changes[k].at, (unsigned)changes[k].conf, (unsigned)changes[k].raw, (unsigned)changes[k].state);
    SAY("\n");
}

static void stream(int packets)
{
    uint32_t at[40]; int n = 0;
    portENTER_CRITICAL(&lock);
    uint32_t from = cycles();
    for (; packets > n && 40000 * 240 > cycles() - from; ++n)
    {
        while (!(Usb(4) & 2) && 40000 * 240 > cycles() - from) { }
        at[n] = (cycles() - from) / 240;
        for (int k = 0; 64 > k; ++k) Usb(0) = 63 == k ? '\n' : ',';
        Usb(4) = 1;
    }
    portEXIT_CRITICAL(&lock);
    SAY("stream of %d packets:", packets); for (int k = 0; n > k; ++k) SAY(" %u", (unsigned)at[k]); SAY("\n");
}

static void host(const char* name)
{
    uint32_t frames = 0, polls = 0, first = Usb(0x24), last = 0, least = ~0u, most = 0;
    portENTER_CRITICAL(&lock);
    Usb(0x14) = ~0u; uint32_t from = cycles();
    while (20000 * 240 > cycles() - from)
    {
        uint32_t raw = Usb(8);
        if (raw & 1 << 1) { Usb(0x14) = 1 << 1; uint32_t now = cycles(); if (frames++) { least = min(least, now - last); most = max(most, now - last); } last = now; }
        if (raw & 1 << 8) { Usb(0x14) = 1 << 8; ++polls; }
    }
    portEXIT_CRITICAL(&lock);
    SAY("%s: 20 ms have %u frames %u to %u us apart (FRAM_NUM moved %u), %u polls without data; raw %x\n", name, (unsigned)frames, (unsigned)least / 240, (unsigned)most / 240,
        (unsigned)(Usb(0x24) - first & 0x7FF), (unsigned)polls, (unsigned)Usb(8));
}

static void registers(const char* name)
{
    SAY("%s:", name); for (uint32_t o : { 0x4, 0x8, 0x10, 0x18, 0x1C, 0x20, 0x28, 0x2C, 0x30, 0x34, 0x38, 0x3C, 0x40, 0x44, 0x48 }) SAY(" %x=%x", (unsigned)o, (unsigned)Usb(o)); SAY("\n");
}

static void cases(const char* name)
{
    host(name);
    send(name, 0, true, 3000);
    send(name, 1, true, 3000);
    send(name, 10, false, 3000);
    send(name, 0, true, 3000);
    send(name, 63, true, 3000);
    send(name, 64, false, 3000);
    send(name, 0, true, 3000);
    send(name, 64, true, 3000);
    send(name, 70, true, 3000);
    send(name, 130, true, 3000);
    stream(12);
}

static void receive()
{
    portENTER_CRITICAL(&lock);
    Usb(0x14) = ~0u;
    uint32_t from = cycles(), at = 0;
    while (!(Usb(4) & 4) && 2000000u * 240 > cycles() - from) { }
    at = cycles();
    // The first packet waits 5 ms.
    uint32_t state = Usb(0x3C), raw = Usb(8);
    while (5000 * 240 > cycles() - at) { }
    uint32_t later = Usb(0x3C), rawLater = Usb(8);
    portEXIT_CRITICAL(&lock);
    SAY("received: OUT_EP1_ST %x raw %x, 5 ms later %x raw %x\n", (unsigned)state, (unsigned)(raw & ~0x102), (unsigned)later, (unsigned)(rawLater & ~0x102));
    for (int packet = 0; 12 > packet; ++packet)
    {
        portENTER_CRITICAL(&lock);
        uint32_t start = cycles(); int n = 0; Usb(0x14) = 4;
        uint32_t sum = 0; while (Usb(4) & 4) { sum += Usb(0); ++n; if (128 == n) break; }
        uint32_t end = cycles(), after = Usb(0x3C), empty = Usb(0);
        while (!(Usb(4) & 4) && 20000 * 240 > cycles() - end) { }
        uint32_t next = cycles(), r = Usb(8); bool more = Usb(4) & 4;
        portEXIT_CRITICAL(&lock);
        SAY(" %d bytes (sum %u) in %u us, then OUT_EP1_ST %x, an empty read gives %x, next %s after %u us, raw %x\n", n, (unsigned)sum, (unsigned)(end - start) / 240, (unsigned)after, (unsigned)empty, more ? "packet" : "none", (unsigned)(next - end) / 240, (unsigned)(r & ~0x102));
        if (!more) break;
    }
}

// Without the Arduino core's driver, whose interrupts the cases have taken.
static void print(const char* line)
{
    while (*line)
    {
        for (uint32_t from = millis(); !(Usb(4) & 2) && 500 > millis() - from; ) { }
        for (int k = 0; 64 > k && *line; ++k) Usb(0) = *line++;
        Usb(4) = 1;
    }
}

void setup()
{
    Serial.begin(115200);
    delay(1500);
    Usb(0x10) = 0; // the core's driver is out of it from here
    registers("closed");
    cases("closed");
    registers("closed, after");
    delay(5000);
    registers("open");
    cases("open");
    delay(200);
    print("send\r\n");
    receive();
    delay(500);
    print("\r\nS3Usb\r\n");
    for (char* line = strtok(text, "\n"); line; line = strtok(nullptr, "\n")) { print(line); print("\r\n"); }
    print("end\r\n");
}

void loop() { delay(1000); }
