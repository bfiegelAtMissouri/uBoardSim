# Measuring

## Point at it

While a design runs, the status bar gives the voltage of the pin or hole under the mouse. For many questions that is enough.

## The meter

The **Meter** tab at the bottom is a multimeter.

- **DC volts** reads the red lead's pin against the black lead's. Type or choose the pins; the black lead starts on ground.
- **DC current** reads the current through a resistor, an LED, a diode, or a transistor. You do not have to open the circuit, as
  you would on a real bench.

- **Resistance** reads the ohms between two pins, as with the power off. Everything that joins the pins counts, so a resistor with
  another path around it reads less than its own value, as on a bench. **OL** means nothing joins them, a good way to find a missing wire.

For volts and current, the large number is an average, as on a real meter, so a PWM output reads between 0 and the supply. The value now, the least, and the greatest are
beside it.

![The meter reading the current through a resistor that a PWM output drives](images/meter.png)

**Unknown** means that the simulator finds no voltage there that fits all the parts, and Messages names the nets. It happens in
circuits whose parts switch each other back and forth with nothing to slow them, which on a bench would oscillate or settle by the
parts' own delays. A capacitor or a resistor in the loop, as a real design would have, usually gives it an answer.

## The logic analyzer

The **Logic analyzer** tab records pins over time.

1. Check the pins to record. The filter box shortens the list.
2. Press **Record**. If the design is stopped, the recording starts with the next run, so you catch the board's first moments.
3. Press **Stop** when you have what you need, and **Fit** to see it all. The wheel zooms, and dragging moves.

![The logic analyzer with a square wave](images/logic-analyzer.png)

To read a bus, choose a **Decoder**, name its lines, and press **Add decoder**. It understands UART, SPI, I2C, and I2S, and marks
errors in red. An I2C device that does not answer shows as a NAK after its address.

**Save .vcd** writes a file that PulseView and GTKWave open.
