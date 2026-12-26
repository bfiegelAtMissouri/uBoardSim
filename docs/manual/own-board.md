# A board of your own

You can design a microcontroller board as you would for a circuit board maker, wire it on breadboards here, and turn it into one part
with pins, buttons, and lights. Others place it like a Pico or a Feather and load their programs into it. This page takes apart an
example.

## Try it

1. Choose **File > Examples > A board of your own: an RP2040 board made into a part**. The purple board is the part. A battery is cabled to its
   JST socket, and an LED is on its pin D4.
2. Click the board, then **Load program**, and choose a `.uf2` file built for a Raspberry Pi Pico. The LED on the board is on GPIO13, so
   Arduino's Blink needs `LED_BUILTIN` changed to 13. For the LED on the breadboard, use 6: D4 is the chip's GPIO6.
3. **Run**. The white ON light comes on, and the CHG light shows that USB is charging the battery.
4. Click the USB connector to pull the cable out. The program goes on from the battery, and the CHG light goes out. Click again to plug
   the cable back in.
5. Hold RESET. The program stops, and starts anew when you let go.

![The board running from its battery, with RESET held](images/own-board.png)

## Look inside

Click the board while the design is stopped, and open its design from the properties. It opens in a window of its own.

![The board's design on three breadboards](images/own-board-inside.png)

| Breadboard | What is on it |
|:--|:--|
| Top | The RP2040, its flash memory and crystal, the RESET and BOOT buttons, and two lights |
| Middle | The LSM6DSR motion sensor on I2C, and the microSD card on SPI, with their pull-up resistors |
| Bottom | The power: USB, the battery charger, and the 3.3 V regulator |

The RP2040, the sensor, the charger, and the regulator are **virtual DIPs**. The real ones are made only for soldering to a circuit
board, so no such part would fit your breadboard.

The power circuit is worth a look, because most boards with a battery have one like it. With the cable in, USB feeds the regulator
through a Schottky diode, and holds the MOSFET off, which keeps the battery out of the way while it charges. Pull the cable out, and the
MOSFET turns on and joins the battery to the regulator. The resistor from the charger's PROG pin to ground sets the charging current.

## Make one

1. Wire the design on breadboards, with as many as you need, and get it working there. It is much easier to measure and change before it
   is a part.
2. Choose **File > Make this design a part**, and give it a title and a description.
3. Add the pins in order. Each has a name, the pin of the design it stands for (such as `u1.GPIO26`), and a place. For a board that
   straddles the breadboard's gap, press **Place them in two rows**, and then drag any pin to its place on the finished board, as below: a Feather has
   16 pins on one side and 12 on the other.
4. Under **Programs loaded for the part go to**, choose the microcontroller.
5. Under **On the front**, check the buttons, lights, sockets, connectors, and text labels that belong on the front. Each one shows up on the **Finished board**
   view, ready to be put in its place.
6. Under **Files**, press **Attach files...** for anything others should have with the board: a starter program, a schematic, a page of instructions.
7. Choose **File > Add this part to My parts**, start a new design, and place your board from the parts list.

Messages says what is missing if the part cannot be added yet. To pass the board on, see [Sharing and teaching](sharing.md).

### Arrange the finished board

The **Finished board** tab, beside Breadboard and Schematic, shows the board as others will place it. The dots are breadboard holes.

- **Move a part or a pin:** drag it, or click a part and press the arrow keys. A part moves half a hole at a time, to center it on any board, and a pin from hole to hole.
- **Turn a part:** click it and press **R**. A connector should face the board's edge. A part with wire legs, such as an LED, lies as it does in the design.
- **Take a part off the front:** click it and press **Delete**. It stays in the design.
- **Set the board's size:** drag the blue squares, or type the width and height on the right, in holes, in inches (`2 in`), or in millimeters (`50.8 mm`). A Feather
  is 2 by 0.9 inches. The board cannot be so small that a pin is off it.

Parts look here as they do soldered on a board: a connector without its breakout board, and small surface-mount chips, buttons, and lights. On the
breadboards of the design they stay as they are.

A microSD card module, a **JST PH battery connector**, or a **STEMMA QT / Qwiic breakout** on the front is a socket of the finished board. Whoever places the board
finds the card's files in its settings, and can drag cables to the other two.

![The finished board, with the blue squares that set its size](images/finished-board.png)

### Files that come with it

Whoever gets the part, or a design with it, finds those files by clicking the board: **Files** is below the description in its settings. **Save a copy...** puts one
on their computer. An attached program does not run by itself: they save a copy, and then use **Load program**.

## Change it later

1. Place the part in any design, click it, and press **Open its design** in the properties. The design opens in a window of its own. (If you kept its
   `.ubsim` or `.ubpart` file, opening that does the same.)
2. Change the design. Click an empty place on the breadboard to see the part's own settings: title, pins, and front panel.
3. Raise the **Version** by one, and choose **File > Add this part to My parts**. New placements use the new version.
4. A design that already has the part keeps the one it was made with. Stop it, click the part, and press **Use version 2 from My parts** (or whatever the new
   number is). If you did not raise the version, the button says **Use the changed one from My parts**.

## What it does not prove

A circuit board with a USB-C socket needs a 5.1 kΩ resistor from each of its CC1 and CC2 pins to ground. The breakout in the parts list has them on it, so your design works
without a word about them, but a circuit board that lacks them gets no power from a USB-C to USB-C cable.

Working here does not prove that a circuit board would work. The simulator does not miss the capacitors beside a chip's supply pins, and
knows nothing of the copper between the parts. Check your schematic against each chip's data sheet too.
