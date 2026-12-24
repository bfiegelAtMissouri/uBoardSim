# Debugging

A debugger stops your program at a line, shows its variables, and goes on one line at a time. While it is stopped, the whole
design waits.

## CircuitPython

You need [VS Code](https://code.visualstudio.com) with Microsoft's **Python** extension, which brings **Python Debugger** along.
Install it from the Extensions view (Ctrl+Shift+X).

> [!IMPORTANT]
> Without the extension, VS Code sets no breakpoint in a Python file: "Toggle Breakpoint" does nothing, and no red dot appears.

1. In uBoardSim, stop the design. Select the Feather and choose **Program > Set up debugging in VS Code and the Arduino IDE**.
2. Press **Run**.
3. In VS Code, choose **File > Open Folder** and open the folder that holds `code.py`.
4. Click left of a line number. A red dot marks the breakpoint.
5. Open **Run and Debug** (Ctrl+Shift+D), choose the entry that starts with "uBoardSim", and press the green arrow (F5).

The program stops at your line. F10 runs one line, F11 goes into a function, and F5 goes on. Point at a variable to see its value.
Under **Watch**, add any expression, such as `count * 2`. To stop only sometimes, right-click the red dot, choose **Edit Breakpoint**,
and type a condition, such as `count == 20`.
A line that runs only once, at the start, has already gone by; press the board's RESET to reach it.

Only your own files stop: `code.py` and the modules beside it. Adafruit's libraries run through. To run at full speed again, turn off **Program > Pause CircuitPython
code at breakpoints**.

## Arduino sketches

A Pico, a XIAO, a Nano ESP32, or a Feather with a compiled sketch is debugged from VS Code or the Arduino IDE 2.

1. In the Arduino IDE, turn on **Sketch > Optimize for Debugging**, and then choose **Sketch > Export Compiled Binary**.
2. Load the program into the board in uBoardSim, choose **Program > Set up debugging in VS Code and the Arduino IDE**, and press **Run**.
3. In VS Code, with Microsoft's **C/C++** extension, open the sketch's folder and start the "uBoardSim" entry in Run and Debug.
   In the Arduino IDE, press **Start Debugging**.

After a change to the sketch, export it and load it again. The debugger does not do that for you.

> [!NOTE]
> The command writes `debug_custom.json` in the sketch's folder. While it is there, the Arduino IDE debugs the simulated board.
> Delete it to debug a real one.

An Uno, a Mega, or an AVR chip is debugged in VS Code only, and needs `avr-gdb`, which Arduino does not include on Windows or the Mac.

The [reference](../reference/assembler-and-debugger.md) has the details and limits.
