# Quick start

This page runs an example: an Adafruit Feather ESP32-S3 TFT with six I2C boards, programmed in CircuitPython.

![The Feather example running, with sensor readings on its screen and in the Serial Monitor](images/feather-example.png)

## Run it

1. Start uBoardSim and choose **File > Examples > Feather: six Adafruit I2C boards on STEMMA QT cables, in CircuitPython**.
2. Press **Run**. The first time, the app downloads the chip's boot ROM, which takes a moment.
3. Watch the **Serial Monitor** at the bottom. The board lists the sensors it found, and then prints their readings. The same text
   is on the Feather's own screen.

## Change what a sensor feels

While the design runs, click the green **VL53L1X** board. Its settings appear on the right. Drag the distance slider below 20 cm,
and the program notices: it buzzes the motor on the purple board.

The other sensors have sliders too, for temperature, light, tilt, and dust. The mouse wheel over a sensor moves its first slider.

## Change the program

1. Click the Feather, and press **Edit program** on the right. The program, `code.py`, opens in VS Code, or in your computer's
   text editor if you do not have VS Code.
2. Find `NEAR_CM = 20` and change the number.
3. Save. The board starts the new program at once, as a real Feather does when you save to its CIRCUITPY drive.

The file is yours, in `uBoardSim examples` in your documents. To get the original back, delete it and open the example again.

## Stop

**Stop** turns the power off and lets you change the wiring again.

Next: [build a circuit of your own](first-circuit.md).
