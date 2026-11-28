// TFT test: sets up an ST7789 240 x 320 display on hardware SPI with the command sequence of Adafruit_ST7789
// (SWRESET, SLPOUT, COLMOD 16-bit, MADCTL, CASET, RASET, INVON, NORON, DISPON), turns it to rotation 3 (MADCTL MX and
// MV), fills the screen black, draws a 10 x 5 red rectangle at (0, 0) and one green pixel at (319, 239) in rotation
// 3 coordinates, then prints "done" on the USART at 9600 baud.
//   CS on D10 (PB2), DC on A0 (PC0), MOSI on D11 (PB3), SCK on D13 (PB5). SPI mode 0 at clock / 2.
// Build: avr-gcc -mmcu=atmega328p -Os -o tft_test.elf tft_test.c
//        avr-objcopy -O ihex -R .eeprom tft_test.elf tft_test.hex
#define F_CPU 16000000UL
#include <avr/io.h>
#include <util/delay.h>

#define SCREEN_CS PB2
#define SCREEN_DC PC0

#define SWRESET 0x01
#define SLPOUT 0x11
#define NORON 0x13
#define INVON 0x21
#define DISPON 0x29
#define CASET 0x2A
#define RASET 0x2B
#define RAMWR 0x2C
#define MADCTL 0x36
#define COLMOD 0x3A

#define MADCTL_MX 0x40
#define MADCTL_MV 0x20

#define COLOR_BLACK 0x0000
#define COLOR_RED 0xF800
#define COLOR_GREEN 0x07E0

static void SpiWrite(uint8_t value)
{
    SPDR = value;
    while (0 == (SPSR & _BV(SPIF)))
    {
    }
}

static void Command(uint8_t command)
{
    PORTC &= ~_BV(SCREEN_DC);
    SpiWrite(command);
    PORTC |= _BV(SCREEN_DC);
}

static void Data16(uint16_t value)
{
    SpiWrite((uint8_t)(value >> 8));
    SpiWrite((uint8_t)value);
}

static void Select(void)
{
    PORTB &= ~_BV(SCREEN_CS);
}

static void Deselect(void)
{
    PORTB |= _BV(SCREEN_CS);
}

static void SetWindow(uint16_t x, uint16_t y, uint16_t width, uint16_t height)
{
    Command(CASET);
    Data16(x);
    Data16((uint16_t)(x + width - 1));
    Command(RASET);
    Data16(y);
    Data16((uint16_t)(y + height - 1));
    Command(RAMWR);
}

static void FillRect(uint16_t x, uint16_t y, uint16_t width, uint16_t height, uint16_t color)
{
    Select();
    SetWindow(x, y, width, height);
    for (uint32_t count = (uint32_t)width * height; 0 != count; --count)
    {
        Data16(color);
    }
    Deselect();
}

static void SerialPrint(const char *text)
{
    while (*text)
    {
        while (0 == (UCSR0A & _BV(UDRE0)))
        {
        }
        UDR0 = *text++;
    }
}

int main(void)
{
    UBRR0 = 103;
    UCSR0B = _BV(TXEN0);

    PORTB |= _BV(SCREEN_CS);
    DDRB |= _BV(SCREEN_CS) | _BV(PB3) | _BV(PB5);
    DDRC |= _BV(SCREEN_DC);
    SPCR = _BV(SPE) | _BV(MSTR);
    SPSR = _BV(SPI2X);

    Select();
    Command(SWRESET);
    Deselect();
    _delay_ms(150);
    Select();
    Command(SLPOUT);
    Deselect();
    _delay_ms(10);
    Select();
    Command(COLMOD);
    SpiWrite(0x55);
    Command(MADCTL);
    SpiWrite(0x08);
    Command(CASET);
    Data16(0);
    Data16(240);
    Command(RASET);
    Data16(0);
    Data16(320);
    Command(INVON);
    Command(NORON);
    Command(DISPON);
    Command(MADCTL); // rotation 3
    SpiWrite(MADCTL_MX | MADCTL_MV);
    Deselect();

    FillRect(0, 0, 320, 240, COLOR_BLACK);
    FillRect(0, 0, 10, 5, COLOR_RED);
    FillRect(319, 239, 1, 1, COLOR_GREEN);
    SerialPrint("done\n");
    for (;;)
    {
    }
}
