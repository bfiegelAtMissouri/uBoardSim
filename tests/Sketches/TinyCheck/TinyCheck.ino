// Checks an ATtiny85, ATtiny84, or ATtiny4313 built with ATTinyCore: Wire (the USI as an I2C master) wakes an
// MPU-6050 at 0x68 and reads its WHO_AM_I register, and the results and millis() go to the serial output: the
// ATtiny85's SoftwareSerial on PB3 (its built-in serial shares PB0 with SDA), the ATtiny84's built-in serial on PA1,
// and the ATtiny4313's USART on PD1. A byte received on the serial input is echoed as "rx" and its value.
#include <Wire.h>
#if defined(__AVR_ATtiny85__)
#include <SoftwareSerial.h>
SoftwareSerial out(4, 3); // RX PB4, TX PB3
#else
#define out Serial
#endif

void setup() {
  out.begin(9600);
  Wire.begin();
  Wire.beginTransmission(0x68);
  Wire.write(0x6B); // PWR_MGMT_1
  Wire.write(0);    // wake
  byte wake = Wire.endTransmission();
  Wire.beginTransmission(0x68);
  Wire.write(0x75); // WHO_AM_I
  Wire.endTransmission(false);
  Wire.requestFrom(0x68, 1);
  int who = Wire.read();
  out.print("wake ");
  out.println(wake);
  out.print("who 0x");
  out.println(who, HEX);
}

void loop() {
  out.print("ms ");
  out.println(millis());
  for (int i = 0; 100 > i; ++i) {
    if (out.available()) {
      out.print("rx ");
      out.println(out.read());
    }
    delay(1);
  }
}
