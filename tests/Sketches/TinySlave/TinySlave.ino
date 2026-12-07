// An ATtiny85 built with ATTinyCore as an I2C slave at 0x2A on its USI: it answers each request with one more than
// the last byte written to it. Its master is tests/Sketches/TinySlaveMaster on an Uno.
#include <Wire.h>

volatile byte last = 0;

void received(int count) {
  while (Wire.available()) {
    last = Wire.read();
  }
}

void requested() {
  Wire.write((byte)(last + 1));
}

void setup() {
  Wire.begin(0x2A);
  Wire.onReceive(received);
  Wire.onRequest(requested);
}

void loop() {
}
