// GAPS G19: what an AVR chip does with opcodes that are no instruction, erased flash (0xFFFF) among them, and with
// instructions of other AVR cores. Each opcode runs twice, between a known pattern in r0 to r31 and SREG (rN = N with
// SREG 0x00, then rN = 0x80 + N with SREG 0x40, T set) and a capture of the registers, SREG, SP, and a 64-byte scratch
// buffer that X, Y, and Z point into for the load and store opcodes. Two LDI instructions after the opcode show a skip,
// and a pushed return address and Z show a return or a jump. Timer/Counter1, counting the CPU clock, times each run:
// "t=" is the count from just before the opcode to just after, which the control lines calibrate. A line reads "as NOP"
// when nothing but the time was seen to change. g19_cases.S and g19_cases.h come from gen_cases.py.
// Upload with the Arduino IDE (board: Arduino Mega or Mega 2560, or Arduino Uno), open the Serial Monitor at 115200
// baud, and copy everything it prints, including a last line that never finishes if the board stops there. The sketch
// changes no fuses or lock bits.

#include "g19_cases.h"

extern "C" uint8_t g19_after[35];
extern "C" uint8_t g19_pattern[33];
extern "C" uint8_t g19_scratch[64];
extern "C" uint16_t g19_savedSp;
extern "C" uint8_t g19_timer[2];

#if defined(__AVR_3_BYTE_PC__)
static const int8_t RETURN_ADDRESS_BYTES = 3;
#else
static const int8_t RETURN_ADDRESS_BYTES = 2;
#endif

static void printHex(uint8_t value)
{
  if (0x10 > value) Serial.print('0');
  Serial.print(value, HEX);
}

static void printHex16(uint16_t value)
{
  printHex(value >> 8);
  printHex(value & 0xFF);
}

static void runCase(uint8_t caseIndex, uint8_t pattern)
{
  G19Case entry;
  memcpy_P(&entry, &G19_TABLE[caseIndex], sizeof entry);
  const uint8_t base = 0 == pattern ? 0x00 : 0x80;
  const uint8_t sreg = 0 == pattern ? 0x00 : 0x40;
  const uint16_t scratch = (uint16_t)g19_scratch;
  for (uint8_t reg = 0; 32 > reg; ++reg) g19_pattern[reg] = base + reg;
  g19_pattern[24] = 0;
  g19_pattern[25] = 0;
  if (entry.mode)
  {
    for (uint8_t pair = 0; 3 > pair; ++pair)
    {
      uint16_t pointer = scratch + 16 * (pair + 1);
      g19_pattern[26 + 2 * pair] = pointer & 0xFF;
      g19_pattern[27 + 2 * pair] = pointer >> 8;
    }
  }
  g19_pattern[32] = sreg;
  for (uint8_t index = 0; 64 > index; ++index) g19_scratch[index] = 0xC0 + index;

  printHex16(entry.opcode);
  Serial.print(0 == pattern ? F(" A ") : F(" B "));
  Serial.flush();
  entry.run();

  bool changed = false;
  for (uint8_t reg = 0; 32 > reg; ++reg)
  {
    if (24 == reg || 25 == reg) continue;
    if (2 == entry.mode && 30 <= reg) continue; // Z held the landing label's address
    if (g19_pattern[reg] != g19_after[reg])
    {
      Serial.print('r');
      Serial.print(reg);
      Serial.print(' ');
      printHex(g19_pattern[reg]);
      Serial.print(F("->"));
      printHex(g19_after[reg]);
      Serial.print(F("; "));
      changed = true;
    }
  }
  uint8_t marker = g19_after[24], skipMarker = g19_after[25];
  if (0x77 == marker)
  {
    Serial.print(F("returned or jumped to the landing label; "));
    changed = true;
  }
  else if (0x22 != marker || 0x11 != skipMarker)
  {
    Serial.print(F("skip markers r25 "));
    printHex(skipMarker);
    Serial.print(F(" r24 "));
    printHex(marker);
    Serial.print(0 == skipMarker && 0x22 == marker ? F(" (skipped one word); ") : F("; "));
    changed = true;
  }
  if (sreg != g19_after[32])
  {
    Serial.print(F("SREG "));
    printHex(sreg);
    Serial.print(F("->"));
    printHex(g19_after[32]);
    Serial.print(F("; "));
    changed = true;
  }
  uint16_t sp = g19_after[33] | (uint16_t)g19_after[34] << 8;
  int16_t spChange = (int16_t)(sp - g19_savedSp) + RETURN_ADDRESS_BYTES;
  if (0 != spChange)
  {
    Serial.print(F("SP changed by "));
    Serial.print(spChange);
    Serial.print(F("; "));
    changed = true;
  }
  for (uint8_t index = 0; 64 > index; ++index)
  {
    if ((uint8_t)(0xC0 + index) != g19_scratch[index])
    {
      Serial.print(F("scratch["));
      Serial.print(index);
      Serial.print(F("] "));
      printHex(0xC0 + index);
      Serial.print(F("->"));
      printHex(g19_scratch[index]);
      Serial.print(F("; "));
      changed = true;
    }
  }
  if (!changed) Serial.print(F("as NOP; "));
  Serial.print(F("t="));
  Serial.print((uint8_t)(g19_timer[1] - g19_timer[0]));
  Serial.print(F("  ("));
  Serial.print((const __FlashStringHelper *)entry.description);
  Serial.println(')');
}

void setup()
{
  Serial.begin(115200);
  TCCR1A = 0;
  TCCR1B = 1; // Timer/Counter1 in normal mode on the CPU clock
  TIMSK1 = 0;
#if defined(__AVR_ATmega2560__)
  Serial.println(F("G19 undefined opcodes on the ATmega2560"));
#else
  Serial.println(F("G19 undefined opcodes on the ATmega328P"));
#endif
  for (uint8_t index = 0; G19_CASES > index; ++index)
  {
    if (G19_CONTROLS == index) Serial.println(F("Reserved opcodes:"));
    if (G19_OTHER_CORES_FIRST == index) Serial.println(F("Instructions of other AVR cores:"));
    for (uint8_t pattern = 0; 2 > pattern; ++pattern) runCase(index, pattern);
  }
  Serial.println(F("done"));
}

void loop()
{
}
