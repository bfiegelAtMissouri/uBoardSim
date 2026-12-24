# Troubleshooting

## The circuit does nothing

1. Read **Messages**, at the bottom.
2. Check that the board has a program: its name is in the toolbar.
3. Point at the pins that matter and read the status bar. A pin that is connected to nothing is a wire that missed its hole.
4. Check the supply. A chip on a breadboard needs both its supply pin and its ground wired, as on the bench.
5. Turn an LED around. Its anode (A) goes toward the plus side.

## A program does not see its button

An input that nothing drives has no certain level. Use the chip's pull-up, or a resistor. The BOOT button of a Feather only
does something if the program reads it (`board.BUTTON` in CircuitPython).

## A sensor is not found

Look at the addresses `i2c.scan()` returns. If the list is empty, check the cable or the SDA and SCL wires. Two boards with the
same address cannot share a bus.

## A library is not found

`ImportError: no module named ...` means that the library is not in the `lib` folder beside `code.py`. After you add it, press **Stop** and **Run**.

## The design runs slowly

When your computer cannot keep up, the status bar says about how fast the design runs. It takes longer than the real one, with the same results.

- Plug a laptop in. Many slow down on the battery.
- Close other busy programs, and stop the logic analyzer when you have your recording.
- Stop pausing at breakpoints (**Program > Pause CircuitPython code at breakpoints**).
- Use the desktop app rather than the browser.
- Designs with several boards, or with capacitors that charge and discharge all the time, take the most work.

**Help > About uBoardSim**, after a run, says where the time went. If simulating took most of it, the computer's processor is the limit.

A program that waits on a phone or on the internet expects answers in real time, so there the speed matters.

## Breakpoints do not appear in VS Code

Install Microsoft's **Python** extension. See [Debugging](debugging.md#circuitpython).

## My phone does not find the board

- Choose **This computer's Bluetooth** under **Bluetooth phones** before you press **Run**.
- Look for the computer's name, or for the service. The board's name does not appear on Windows.
- Read Messages. Some computers' Bluetooth cannot offer services, and it says so.

## The touch input reads True at first

The first `touchio.TouchIn` after a Feather is powered on takes its "untouched" level from pads that have not been measured yet, so
it reads as touched. The real board does the same. Make each one twice, with a pause between:

```python
touchio.TouchIn(board.D6).deinit()
time.sleep(0.1)
pad = touchio.TouchIn(board.D6)
```

## The app stopped

It shows a report the next time it starts, and your design was saved beside it. **Report on GitHub** opens an issue with the report in
it. You can read the text before you send it. For anything else that seems wrong, use **Help > Report a problem**.

## Is it me or the simulator?

[GAPS.md](../../GAPS.md) lists every known difference from a real board. If yours is not there and a real board behaves
differently, please report it.
