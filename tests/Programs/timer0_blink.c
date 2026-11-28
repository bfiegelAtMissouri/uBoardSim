// Timer0 blink: toggles PB5 (the Arduino Uno's built-in LED, pin 13) every 100 Timer0 overflows at 16 MHz.
// Timer0 is set up as the Arduino core sets it for millis() and delay(): fast PWM (WGM01:0 = 3) with the clock
// divided by 64, so it overflows every 64 * 256 = 16,384 cycles (1.024 ms), and the overflow interrupt counts.
// Build: avr-gcc -mmcu=atmega328p -Os -o timer0_blink.elf timer0_blink.c
//        avr-objcopy -O ihex -R .eeprom timer0_blink.elf timer0_blink.hex
#define F_CPU 16000000UL
#include <avr/io.h>
#include <avr/interrupt.h>
#include <util/atomic.h>

static volatile unsigned long overflowCount;

ISR(TIMER0_OVF_vect)
{
    ++overflowCount;
}

static unsigned long Overflows(void)
{
    unsigned long count;
    ATOMIC_BLOCK(ATOMIC_RESTORESTATE)
    {
        count = overflowCount;
    }
    return count;
}

int main(void)
{
    TCCR0A = _BV(WGM01) | _BV(WGM00);
    TCCR0B = _BV(CS01) | _BV(CS00);
    TIMSK0 = _BV(TOIE0);
    DDRB |= _BV(DDB5);
    sei();
    for (;;)
    {
        unsigned long start = Overflows();
        while (Overflows() - start < 100)
        {
        }
        PORTB ^= _BV(PORTB5);
    }
}
