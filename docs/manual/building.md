# Building a design

![The window: the parts list, the breadboard, the selected part's settings, and the Serial Monitor](images/tic-tac-toe.png)

The parts list is on the left, the breadboard in the middle, and the selected part's settings on the right. The tabs above the
breadboard change the view, and the tabs below it hold the Serial Monitor, Messages, Nets, and Meter.

## Parts

- **Place:** click a part in the list, then click the breadboard.
- **Move:** drag it. A leg that lands on a hole is in that hole. Drag one leg of a resistor, an LED, or a capacitor to move only that leg.
- **Turn:** press R. **Remove:** press Delete, which takes the part's wires too.
- **Copy:** Ctrl+C, then Ctrl+V. The copy follows the mouse until you click, and Esc drops it. The copy keeps the settings and the
  program, and it can go into another design.
- **Set it up:** click it. A resistor's resistance, an LED's color, and a board's program are on the right.

Places that connect are marked in lime green.

### Chips that do not fit a breadboard

Some microcontrollers, such as the RP2040 on a Raspberry Pi Pico, are not made in a package that fits a breadboard. The parts list has the RP2040, the
RP2350, the ESP32-S3, the ESP32-C3, and the ESP32-C6 as **virtual DIPs**: the same chip with its pins spread out in two rows. You cannot buy it that way. Use it to learn what a chip needs around it before you design a
circuit board: open **File > Examples > RP2040 chip** (or **RP2350 chip**, or **ESP32-S3 chip**), load a program built for the Pico (or the Pico 2, or the
Arduino IDE's **ESP32S3 Dev Module**), and run it. Take a wire away, and the Messages tab says what the
chip is missing. The number at each leg is the pin's number on the real chip.

## Wires

- **Add one:** drag from a hole or a pin to another.
- **Bend it:** drag the wire where the bend should be. Double-click a bend to remove it.
- **Move all of it:** hold Shift and drag.

Boards with STEMMA QT sockets can be cabled instead. Drag from one socket to another, and the cable joins ground, power, SDA, and
SCL at once. Each socket takes one cable. While you drag, orange rings mark the sockets the cable fits; let go near one, and the cable goes in.

To take a cable to the breadboard, place a **STEMMA QT / Qwiic breakout**, push its pins into the holes, and drag the cable to its socket. VIN, GND, SCL,
and SDA are then on the breadboard, for a part that has no socket. The same four signals are also on the header pins of the board with the socket.

A **lithium polymer battery** has a JST plug, and both Feathers have a JST socket for it. Drag from the plug to the socket. The cable joins
+ and −, so it cannot be backwards.

## Checking the wiring

Point at any pin or hole, and the status bar names everything on its net. The **Nets** tab lists them all.

The **Schematic** tab draws the same circuit as symbols. It is made from the breadboard, so the two always agree. Drag the symbols to
arrange them; the wiring itself is changed on the breadboard. Pins that carry the same label are connected.

![A design's schematic](images/schematic.png)

## Saving

**File > Save** keeps the design as a `.ubsim` file, and offers to add a note about this version. **File > Version notes** lists the
notes. The design records where each board's program is, relative to the design, so keep the two in one folder when you move or
hand in your work.

The browser version also keeps your open design in the browser, so a closed tab loses nothing. Save a copy anyway.

## Keyboard shortcuts

| Key | Action |
|:--|:--|
| Ctrl+N, Ctrl+O, Ctrl+S | New, open, save |
| Ctrl+Z, Ctrl+Y | Undo, redo |
| Ctrl+X, Ctrl+C, Ctrl+V | Cut, copy, paste a part |
| R, Delete | Turn, remove |
| Arrow keys | Move the selected part or wire one hole |
| Ctrl+L | Load a program |
| F5, Shift+F5 | Run, stop |
| Ctrl+0 | Fit the design to the window |
| Ctrl+T | Turn the view a quarter turn |
| F1 | Open this manual |

Drag empty space to move the view, and use the wheel to zoom.
