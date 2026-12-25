# Boards and parts in the code

How boards and parts are built.

Parts are wired to a board's connections, not to the board: header pins by name (`IDigitalPin`, such as "D10"),
the SPI bus (`ISpiBus`), the I2C bus (`II2cBus`), the RESET line, and the simulated time (`TimeSeconds` and
`Schedule`, for parts whose outputs change over time), all reached through `IBoard`. The parts are
in their own project, `UBoardSim.Components`, which does not reference the simulator, so the compiler keeps them
independent of any board or microcontroller. A board for another microcontroller (an Adafruit Feather with an
ESP32-S3 or RP2040, say) implements `IBoard`, and the same parts work on it. Chips are wired to each other with
`DigitalSignal`, a logic level with one source and any number of inputs.

The tic-tac-toe board, for example, is wired like this (from `ArduinoUnoTests.cs`):

```csharp
IBoard board = uno;
var keypad = new MatrixKeypad(
    [board.Pin("D2"), board.Pin("D3"), board.Pin("D4"), board.Pin("D5")],
    [board.Pin("D6"), board.Pin("D7"), board.Pin("D8"), board.Pin("D9")],
    MatrixKeypad.TicTacToeLayout);
var shiftRegister = new Cd4015Section(board.Pin("A4").Signal(), board.Pin("A3").Signal(), DigitalSignal.Low());
var q = shiftRegister.Q;
var decoder = new Cd4511(q[0], q[1], q[2], q[3], board.Pin("A5").Signal(undrivenLevel: true),
    DigitalSignal.High(), DigitalSignal.High());
var moveCounter = new SevenSegmentDisplay(decoder.Segments);
var player1Led = new Led(board.Pin("A1").Signal());
var screen = new St7789Display(board.Spi, board.Pin("D10"), board.Pin("A0"), board.ResetLine);
```

The parts model logic levels and timing as the firmware sees them. Current, voltage drops, propagation delays,
contact bounce, and brightness are not modeled. `St7789Display` shows the frame memory turned 180 degrees, the
orientation in which Adafruit_ST7789 rotation 0 draws upright, and assumes an IPS panel that shows colors as
written when INVON is set, as Adafruit_ST7789 sets it. LCMCTRL (0xC0) reverses MADCTL's orientation and color order bits and the
inversion, as the ST7789V data sheet has it: CircuitPython on the Feathers clears its XBGR bit and sets MADCTL's BGR bit, which shows red as red. Raising CS does not end a memory write: pixel data sent
after CS falls again continues it, as drivers that send the command and the pixels in separate transactions expect.
The sensors report the values a program or the user sets (`Distance`; `Acceleration`, `AngularRate`, and
`Temperature`; `Temperature`, `Pressure`, and `Humidity`) through the registers their drivers use, and a new sample is
ready whenever a driver asks: without a clock, measurement times are not modeled, nor is noise. The BME280 gives the raw readings
that its calibration words compensate back to the set values.
