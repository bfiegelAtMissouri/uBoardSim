// GAPS V6: what a program reads from OCDR (I/O 0x31) on an Arduino Mega 2560, whose fuses leave OCDEN and JTAGEN
// unprogrammed. The datasheet says a write sets IDRD (bit 7 of a read) and a read gives OCDR's 7 low bits, but also
// that where OCDR shares an I/O location a program reaches it only with OCDEN programmed and a debugger enabling it.
// Upload with the Arduino IDE (board: Arduino Mega or Mega 2560), open the Serial Monitor at 115200 baud, and copy
// everything it prints. The sketch changes no fuses or lock bits.

#define OCDR_IO _SFR_IO8(0x31)

static const uint8_t WRITTEN_VALUES[] = {0x00, 0x55, 0x2A, 0x7F, 0x80, 0xFF, 0x01};

void printHex(uint8_t value)
{
  if (0x10 > value) Serial.print('0');
  Serial.print(value, HEX);
}

void setup()
{
  uint8_t atReset = OCDR_IO;
  uint8_t mcucr = MCUCR;
  Serial.begin(115200);
  while (!Serial)
  {
  }
  Serial.println(F("V6 OCDR on the ATmega2560"));
  Serial.print(F("MCUCR 0x"));
  printHex(mcucr);
  Serial.print(F("  OCDR after reset 0x"));
  printHex(atReset);
  Serial.println();
  for (uint8_t index = 0; sizeof WRITTEN_VALUES > index; ++index)
  {
    uint8_t written = WRITTEN_VALUES[index];
    OCDR_IO = written;
    uint8_t first = OCDR_IO;
    uint8_t second = OCDR_IO;
    Serial.print(F("wrote 0x"));
    printHex(written);
    Serial.print(F(" read 0x"));
    printHex(first);
    Serial.print(F(" then 0x"));
    printHex(second);
    Serial.println();
  }
  Serial.println(F("done"));
}

void loop()
{
}
