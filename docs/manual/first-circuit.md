# Your first circuit

You will build an LED that lights while a button is held, on a Feather. If you would rather look first, open the finished design,
[first-circuit.ubsim](files/first-circuit.ubsim), with **File > Open**.

![The finished circuit running with its button held down](images/first-circuit.png)

## Place the parts

Choose **File > New**. In the parts list on the left, click a part, then click where it should go. The search box above the list
finds a part by name.

1. A **400-point breadboard**.
2. An **Adafruit Feather ESP32-S3 TFT**, above the breadboard.
3. A **Resistor**, with its legs in b10 and b14. Click it and set it to 330 Ω on the right.
4. An **LED**, with its anode (A) in a14 and its cathode (K) in a15.
5. A **Pushbutton** across the center gap, with its top legs in e21 and e23.

The status bar at the bottom names the hole under the mouse. You can drag a part to move it, or drag one leg of a resistor or an
LED to move that leg alone.

## Wire it

Choose a wire color on the toolbar, then drag from a Feather pin to a hole. Five holes in a column are joined inside a breadboard,
so any free hole of the same column will do.

| From | To | Why |
|:--|:--|:--|
| Feather D5 | a10 | drives the LED through the resistor |
| Feather D6 | a21 | reads the button |
| Feather GND | a23 | the button's other side |
| b15 | b23 | the LED's return to ground |

## Write the program

Save this as `code.py`, in a new folder, with any text editor:

```python
import board
import digitalio

led = digitalio.DigitalInOut(board.D5)
led.direction = digitalio.Direction.OUTPUT

button = digitalio.DigitalInOut(board.D6)
button.pull = digitalio.Pull.UP

while True:
    led.value = not button.value
```

The pull-up holds D6 high until the button joins it to ground, so the pin reads `False` while the button is down.

Click the Feather, press **Load program** on the toolbar, and choose the file.

## Run it

Press **Run**, give CircuitPython about five seconds to start, and hold the mouse button down on the pushbutton. It turns orange, and
the LED lights.

If it does not, point at the hole where the resistor meets D5: the status bar gives its voltage and what is connected to it. A
missing wire shows there at once. **Messages** at the bottom lists what the simulator noticed, such as an LED that is in backwards.

## The same idea without a Feather

An Arduino Uno needs only a program file. Put an **Arduino Uno R3 (ATmega328P)** on an empty design and load this assembly program, saved as
`blink.S` (or [download it](files/blink.S)):

```asm
; Blinks the Uno's LED, on pin 13 (PB5), about once a second.
#include <avr/io.h>

        .global main
main:
        sbi   _SFR_IO_ADDR(DDRB), 5     ; pin 13 is an output
loop:
        sbi   _SFR_IO_ADDR(PINB), 5     ; writing 1 to PINB inverts the pin
        ldi   r20, 31                   ; 31 x 65,536 x 4 cycles is half a second at 16 MHz
wait:
        ldi   r24, 0
        ldi   r25, 0
count:
        sbiw  r24, 1                    ; r25:r24 counts down from 65,536
        brne  count
        dec   r20
        brne  wait
        rjmp  loop
```

Press **Run**, and the board's own LED blinks. Programs from the Arduino IDE are covered in [Loading programs](programs.md).
