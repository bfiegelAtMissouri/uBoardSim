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
| USB connector of a Feather, or of a board of your own | Click it to pull the cable out, and again to plug it in |
| RFID reader | Click it to hold its card near, and again to take the card away |

A pressed button is bright orange with a ring around it.

![A Feather whose BOOT button is held down](images/pressed-button.png)

> [!TIP]
> Real switches bounce: one press can read as several. Switches here are clean unless you check **Contacts bounce** in their
> settings. Turn it on to find out whether your program copes.

## Running a Feather from a battery

Cable a battery to the Feather's JST socket ([Building a design](building.md#wires)), run the design, and click the USB connector. The program goes on, but the Serial
Monitor has nothing to show until you plug the cable back in. With no battery, pulling the cable turns the board off. To start a run
without the cable, clear **USB cable plugged in** in the board's settings.

The battery's charge is a setting and stays where you put it, so a run never empties it. Set it to 0 to see what your program does with an empty one.
CircuitPython can read the charge from the MAX17048 on the board. While the cable is in, the board charges the battery.

## Sound

Buzzers and speakers play through your computer's own speakers. Untick **Play through this computer's speakers** on a part to mute it.
**Which speakers**, under it, chooses between speakers and headphones when your computer has several.

- A **piezo buzzer** goes straight on a pin: `tone()` in an Arduino sketch, or `simpleio.tone()` in CircuitPython.
- A **speaker** needs an amplifier between it and the board. The PAM8302 amplifies an analog or PWM signal; the MAX98357A takes digital sound from I2S
  pins, such as CircuitPython's `audiobusio.I2SOut`.

**File > Examples > Feather: sound** has a Feather with an amplifier, a speaker, and a microphone. It plays a tune. After that, whenever its
screen says "Speak now", it records three seconds and plays them back.

If the design cannot keep up with real time, the sound has gaps, but its pitch is right.

A **microphone** in a design hears what your computer's microphone hears. uBoardSim asks before it uses it, and the status line says "Microphone on" while it
does. Click the part to have it hear a steady tone, a WAV file, or a quiet room instead, which makes a program easier to test, and to set how loud it is.
**Which microphone** and, on a camera, **Which camera** choose one of your computer's own. The choice holds for every design on this computer. uBoardSim
remembers earlier choices too: when the newest is not connected, it uses the one before it, and without any, the system's default.

- **Analog**, for an analog input: the MAX4466, whose trimmer sets the gain, and the MAX9814, which turns its gain down by itself when it is loud.
- **Digital**: the PDM microphone, for `audiobusio.PDMIn`, and the I2S microphone, for `audioi2sin.I2SIn` with `bit_depth=32`.

## The camera

The OV5640 camera in a design sees what your computer's camera sees. uBoardSim asks before it uses it, and the status line says "Camera on" while it does.
Click the part to have it see a drawn scene or a picture file instead. While a program uses the camera, its lens shows what is in front of it.

It works with a Feather, a Reverse TFT Feather, or an Arduino Nano ESP32, and takes most of the board's pins. **File > Examples > Feather: a camera's pictures on the screen** has it wired to
a Feather, with a program that shows what it sees. With the same wires, this program takes one JPEG picture:

```python
import board, espcamera

cam = espcamera.Camera(
    data_pins=[board.A0, board.D12, board.A1, board.D11, board.A2, board.D10, board.A3, board.D9],  # D2 to D9 of the camera
    pixel_clock_pin=board.D6, vsync_pin=board.D5, href_pin=board.A5, external_clock_pin=board.A4, reset_pin=board.D13,
    i2c=board.I2C(), external_clock_frequency=20_000_000,
    pixel_format=espcamera.PixelFormat.JPEG, frame_size=espcamera.FrameSize.QVGA, jpeg_quality=12)
cam.hmirror = True

picture = cam.take(1)
print(len(picture), "bytes")
```

The camera's pictures are mirrored unless `hmirror` is True, as on the real sensor.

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
