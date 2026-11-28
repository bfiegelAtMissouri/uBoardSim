// Blink: toggles PB5 (the Arduino Uno's built-in LED, pin 13) every 500 ms at 16 MHz.
// Build: avr-gcc -mmcu=atmega328p -Os -o blink.elf blink.c
//        avr-objcopy -O ihex -R .eeprom blink.elf blink.hex
#define F_CPU 16000000UL
#include <avr/io.h>
#include <util/delay.h>

int main(void)
{
    DDRB |= _BV(DDB5);
    for (;;)
    {
        PORTB ^= _BV(PORTB5);
        _delay_ms(500);
    }
}
