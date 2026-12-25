# Running a design

**Run** (F5) powers the design on, and **Stop** (Shift+F5) turns it off. While it runs you can press, slide, and turn things, but
not rewire them. **Reset** presses the board's reset button. You can also press the button on the board itself: the board starts when you let it go.

## Things you can touch

| Part | What to do |
|:--|:--|
| Pushbutton, keypad key, a board's own buttons (reset, BOOTSEL, BOOT) | Hold the mouse button down on it |
| Two buttons at once | **Shift+click** the first. It stays down until you click it again |
| Slide switch, DIP switch | Click it |
| Rotary encoder | Click its left or right half to turn it, and its center to press it |
| Potentiometer, sensor | Click it and move the sliders on the right, or use the mouse wheel over it |
| PIR motion sensor, joystick press | Hold the mouse button down on it |
| Touch pin of a Feather or Nano ESP32 (`touchio`, `touchRead`) | Hold the mouse button down on the pin, or on a hole wired to it |
| Touch screen | Hold the mouse button down where you want to touch |
| RFID reader | Click it to hold its card near, and again to take the card away |

A pressed button is bright orange with a ring around it.

![A Feather whose BOOT button is held down](images/pressed-button.png)

> [!TIP]
> Real switches bounce: one press can read as several. Switches here are clean unless you check **Contacts bounce** in their
> settings. Turn it on to find out whether your program copes.

## Sound

Buzzers and speakers play through your computer's own speakers. Untick **Play through this computer's speakers** on a part to mute it.

- A **piezo buzzer** goes straight on a pin: `tone()` in an Arduino sketch, or `simpleio.tone()` in CircuitPython.
- A **speaker** needs an amplifier between it and the board. The PAM8302 amplifies an analog or PWM signal; the MAX98357A takes digital sound from I2S
  pins, such as CircuitPython's `audiobusio.I2SOut`.

If the design cannot keep up with real time, the sound has gaps, but its pitch is right.

A **microphone** in a design hears what your computer's microphone hears. uBoardSim asks before it uses it, and the status line says "Microphone on" while it
does. Click the part to have it hear a steady tone, a WAV file, or a quiet room instead, which makes a program easier to test, and to set how loud it is.

- **Analog**, for an analog input: the MAX4466, whose trimmer sets the gain, and the MAX9814, which turns its gain down by itself when it is loud.
- **Digital**: the PDM microphone, for `audiobusio.PDMIn`, and the I2S microphone, for `audioi2sin.I2SIn` with `bit_depth=32`.

## The Serial Monitor

It shows what the board sends and has a box for text to send back. For an Arduino, set the same baud rate as the program's
`Serial.begin`. A microcontroller chip on its own has no USB, so its settings ask which pin to listen to.

## Speed

The status bar shows the time in the design. When your computer cannot keep up, it adds about how fast the design runs, such as "about
70 % of real time". That does not make results wrong: a second in the design is still exactly a second to every part in it. It only takes
longer to watch. [Troubleshooting](troubleshooting.md#the-design-runs-slowly) has ways to speed it up.

## What a board remembers

As on your desk, a board keeps its EEPROM, its saved settings, and its Bluetooth pairings from one run to the next, and a microSD card keeps its files.
**Program > Erase what the boards saved** makes them new again, and so does opening a design.

To put files on a microSD card or take them off, stop the design and select the card's module: **Add files** and **Copy its files to the computer**
do what your computer's card reader does.

## Messages

The simulator lists what looks wrong in **Messages**: a supply that is shorted, a board without a program, a chip without power.
Read it first when a circuit does nothing.
