# CircuitPython on the Feather

The Feather ESP32-S3 TFT and Reverse TFT run the real CircuitPython 10.3.2, not an imitation of it. Code that works on the simulated
board is meant to work on yours, and the other way around.

## The folder is the drive

A real Feather shows up as a drive named CIRCUITPY. Here, the folder that holds your `code.py` takes its place:

```
my-project/
    code.py
    settings.toml       (optional: the Wi-Fi name and password)
    helper.py           (optional: a module of your own that code.py imports)
    images/             (optional: pictures or data that code.py opens)
    lib/
        adafruit_bme280/
        ...
```

Select the Feather, press **Load program**, and choose the `code.py`.

- **Edit program**, in the Feather's settings, opens the file.
- **Saving it restarts the program** while the design runs. So does saving `settings.toml`, a module of your own, a file in `lib`, or one that
  the program opens.
- **Pictures and data** go to the board when your code names the file, as in `open("/cat.bmp")`, or its folder, as in
  `"/images/" + name`. Other files in the folder stay on your computer.
- **What the program writes** to its drive stays in the simulated board, and does not appear in your folder.

To move a project to a real Feather, copy the contents of the folder to its CIRCUITPY drive.

## Libraries

Adafruit's libraries go in `lib`, as on the board. The Feather example's folder, `uBoardSim examples/feather-i2c-sensors` in your
documents, already has those for its six boards, and you can copy them from there. Others come from the
[library bundle](https://circuitpython.org/libraries), in the version for CircuitPython 10.

## The I2C boards

Drag a cable from the Feather's STEMMA QT socket to the first board, and on from board to board, in any order.

| Board | Measures or does | Address |
|:--|:--|:--|
| BME280 | temperature, humidity, pressure | 0x77 |
| LSM6DSOX | acceleration and rotation | 0x6A |
| VL53L1X | distance | 0x29 |
| PMSA003I | fine dust | 0x12 |
| LTR-390UV | light and ultraviolet | 0x53 |
| DRV2605L | drives a vibration motor | 0x5A |

In a program, `board.STEMMA_I2C()` is the bus.

> [!TIP]
> A real PMSA003I spoils a message now and then, and a program should expect it. Its settings have a checkbox that simulates that.
> The box starts unchecked.

## When the program fails

CircuitPython prints the error and its line in the Serial Monitor and on the board's screen. Fix the line, save, and it runs again.
To stop at a line and look at the variables, see [Debugging](debugging.md#circuitpython).
