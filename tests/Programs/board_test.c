// Board test: uses the Arduino Uno pins of a tic-tac-toe board and most of the ATmega328P peripherals.
//   USART0, 9600 baud: prints "ready", then one line per event.
//   Timer0: overflow interrupt every 1.024 ms (as the Arduino core sets it for millis()); the main loop sleeps in
//     idle mode between overflows.
//   Keypad, 4 x 4: rows R1 to R4 on D2 to D5 (inputs with pull-ups), columns C1 to C4 on D6 to D9 (one driven low
//     at a time). A key press prints "key <char>".
//   Move counter: a CD4015 shift register (DATA on A3, CLOCK on A4, 8 bits, MSB first) feeding a CD4511 latch
//     (LE on A5, latched on the rising edge). Each key press shows the number of key presses (0 to 9).
//   LEDs: A1 high on odd key presses, A2 high on even key presses after the first.
//   SPI master, mode 0, clock / 4: CS on D10, DC on A0. Each key press sends command 0x2A (DC low), then the key
//     character as data (DC high), with CS low around both.
//   EEPROM: the number of key presses is kept at address 0x10; at reset it is read and printed as "eeprom <n>".
//   ADC: at reset the 1.1 V bandgap is read against AVCC and printed as "bandgap <n>".
// Build: avr-gcc -mmcu=atmega328p -Os -o board_test.elf board_test.c
//        avr-objcopy -O ihex -R .eeprom board_test.elf board_test.hex
#define F_CPU 16000000UL
#include <avr/eeprom.h>
#include <avr/interrupt.h>
#include <avr/io.h>
#include <avr/sleep.h>
#include <util/atomic.h>
#include <util/delay.h>

#define MOVE_COUNT_ADDRESS ((uint8_t *)0x10)
#define NO_KEY 0

static const char KEY_CHARS[4][4] = {
    {'1', '2', '3', 'A'},
    {'4', '5', '6', 'B'},
    {'7', '8', '9', 'C'},
    {'S', '0', 'X', 'D'},
};

static volatile uint16_t overflowCount;

ISR(TIMER0_OVF_vect)
{
    ++overflowCount;
}

static uint16_t Overflows(void)
{
    uint16_t count;
    ATOMIC_BLOCK(ATOMIC_RESTORESTATE)
    {
        count = overflowCount;
    }
    return count;
}

static void SerialInit(void)
{
    UBRR0 = 103; // 9600 baud at 16 MHz
    UCSR0B = _BV(TXEN0);
    UCSR0C = _BV(UCSZ01) | _BV(UCSZ00);
}

static void SerialWrite(char c)
{
    while (0 == (UCSR0A & _BV(UDRE0)))
    {
    }
    UDR0 = c;
}

static void SerialPrint(const char *text)
{
    while (*text)
    {
        SerialWrite(*text++);
    }
}

static void SerialPrintNumber(uint16_t value)
{
    char digits[6];
    uint8_t count = 0;
    do
    {
        digits[count] = (char)('0' + value % 10);
        ++count;
        value /= 10;
    } while (0 != value);
    while (0 != count)
    {
        --count;
        SerialWrite(digits[count]);
    }
}

static void SerialPrintLine(const char *label, uint16_t value)
{
    SerialPrint(label);
    SerialPrintNumber(value);
    SerialWrite('\n');
}

// Move counter: A3 = DATA, A4 = CLOCK, A5 = LE (pin numbers in PORTC).
#define COUNTER_DATA PC3
#define COUNTER_CLOCK PC4
#define COUNTER_LATCH PC5

static void CounterInit(void)
{
    PORTC |= _BV(COUNTER_LATCH); // LE high before it becomes an output
    DDRC |= _BV(COUNTER_LATCH) | _BV(COUNTER_DATA) | _BV(COUNTER_CLOCK);
}

static void CounterShow(uint8_t count)
{
    for (int8_t bit = 7; 0 <= bit; --bit)
    {
        if (count & (1 << bit))
        {
            PORTC |= _BV(COUNTER_DATA);
        }
        else
        {
            PORTC &= ~_BV(COUNTER_DATA);
        }
        PORTC |= _BV(COUNTER_CLOCK);
        PORTC &= ~_BV(COUNTER_CLOCK);
    }
    PORTC &= ~_BV(COUNTER_LATCH);
    PORTC |= _BV(COUNTER_LATCH);
}

// LEDs: A1 = player 1, A2 = player 2.
#define PLAYER_1_LED PC1
#define PLAYER_2_LED PC2

// Screen: CS on D10 (PB2), DC on A0 (PC0), MOSI on D11 (PB3), SCK on D13 (PB5).
#define SCREEN_CS PB2
#define SCREEN_DC PC0

static void ScreenInit(void)
{
    PORTB |= _BV(SCREEN_CS);
    DDRB |= _BV(SCREEN_CS) | _BV(PB3) | _BV(PB5);
    DDRC |= _BV(SCREEN_DC);
    SPCR = _BV(SPE) | _BV(MSTR);
}

static void SpiTransfer(uint8_t value)
{
    SPDR = value;
    while (0 == (SPSR & _BV(SPIF)))
    {
    }
    (void)SPDR;
}

static void ScreenSend(uint8_t command, uint8_t data)
{
    PORTB &= ~_BV(SCREEN_CS);
    PORTC &= ~_BV(SCREEN_DC);
    SpiTransfer(command);
    PORTC |= _BV(SCREEN_DC);
    SpiTransfer(data);
    PORTB |= _BV(SCREEN_CS);
}

// Keypad: rows on PD2 to PD5, columns on PD6, PD7, PB0, and PB1.
static void KeypadInit(void)
{
    PORTD |= _BV(PD2) | _BV(PD3) | _BV(PD4) | _BV(PD5); // row pull-ups
}

static void ColumnDrive(uint8_t column, uint8_t low)
{
    volatile uint8_t *ddr = (2 > column) ? &DDRD : &DDRB;
    uint8_t mask = (2 > column) ? _BV(PD6 + column) : _BV(column - 2);
    if (low)
    {
        *ddr |= mask; // output; PORT bit is 0, so the pin is low
    }
    else
    {
        *ddr &= ~mask; // input without pull-up
    }
}

static char KeypadScan(void)
{
    char key = NO_KEY;
    for (uint8_t column = 0; 4 > column; ++column)
    {
        ColumnDrive(column, 1);
        _delay_us(10);
        uint8_t rows = (PIND >> PD2) & 0x0F;
        ColumnDrive(column, 0);
        for (uint8_t row = 0; 4 > row; ++row)
        {
            if (0 == (rows & (1 << row)))
            {
                key = KEY_CHARS[row][column];
            }
        }
    }
    return key;
}

static uint16_t ReadBandgap(void)
{
    ADMUX = _BV(REFS0) | 14; // AVCC reference, 1.1 V bandgap input
    ADCSRA = _BV(ADEN) | _BV(ADSC) | _BV(ADPS2) | _BV(ADPS1) | _BV(ADPS0);
    while (ADCSRA & _BV(ADSC))
    {
    }
    return ADC;
}

int main(void)
{
    TCCR0A = _BV(WGM01) | _BV(WGM00);
    TCCR0B = _BV(CS01) | _BV(CS00);
    TIMSK0 = _BV(TOIE0);
    SerialInit();
    CounterInit();
    DDRC |= _BV(PLAYER_1_LED) | _BV(PLAYER_2_LED);
    ScreenInit();
    KeypadInit();
    set_sleep_mode(SLEEP_MODE_IDLE);
    sei();

    uint8_t presses = eeprom_read_byte(MOVE_COUNT_ADDRESS);
    if (9 < presses)
    {
        presses = 0;
    }
    SerialPrint("ready\n");
    SerialPrintLine("eeprom ", presses);
    SerialPrintLine("bandgap ", ReadBandgap());
    CounterShow(presses);

    char lastKey = NO_KEY;
    uint16_t lastScan = Overflows();
    for (;;)
    {
        sleep_mode(); // wakes on the next Timer0 overflow
        uint16_t now = Overflows();
        if (10 > (uint16_t)(now - lastScan))
        {
            continue;
        }
        lastScan = now;
        char key = KeypadScan();
        if (key == lastKey)
        {
            continue;
        }
        lastKey = key;
        if (NO_KEY == key)
        {
            continue;
        }
        presses = (uint8_t)((presses + 1) % 10);
        SerialPrint("key ");
        SerialWrite(key);
        SerialWrite('\n');
        CounterShow(presses);
        if (presses & 1)
        {
            PORTC = (PORTC | _BV(PLAYER_1_LED)) & ~_BV(PLAYER_2_LED);
        }
        else
        {
            PORTC = (PORTC | _BV(PLAYER_2_LED)) & ~_BV(PLAYER_1_LED);
        }
        ScreenSend(0x2A, (uint8_t)key);
        eeprom_write_byte(MOVE_COUNT_ADDRESS, presses);
    }
}
