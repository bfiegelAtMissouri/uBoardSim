// An Uno as the I2C master of tests/Sketches/TinySlave: every 50 ms it writes a byte to 0x2A, reads one back, and
// prints both on Serial.
#include <Wire.h>

byte value = 0x10;

void setup() {
  Serial.begin(115200);
  Wire.begin();
}

void loop() {
  Wire.beginTransmission(0x2A);
  Wire.write(value);
  byte sent = Wire.endTransmission();
  byte count = Wire.requestFrom(0x2A, 1);
  int answer = Wire.available() ? Wire.read() : -1;
  Serial.print("sent ");
  Serial.print(value, HEX);
  Serial.print(" status ");
  Serial.print(sent);
  Serial.print(" got ");
  Serial.print(count);
  Serial.print(" ");
  Serial.println(answer, HEX);
  ++value;
  delay(50);
}
