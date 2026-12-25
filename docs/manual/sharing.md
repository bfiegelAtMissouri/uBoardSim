# Sharing and teaching

## Handing in or passing on a design

Put the `.ubsim` file and the programs of its boards in one folder, and zip the folder. Whoever unzips it and opens the design has
everything.

## Making a part of your own

A finished design can become a part that others place on their breadboards, such as an I2C board you designed, with its firmware in
it. **File > Make this design a part** asks for a title and the pins, and which buttons and displays show on the front.
**File > Add this part to My parts** puts it in the parts list, and Save As keeps it as a `.ubpart` file for others, who use
**File > Import a part file**.

The pins are one row at first, as on a sensor module. **Place them in two rows** makes a board that straddles the breadboard's gap, as a
Feather or a Nano does. If the board has a microcontroller for others to program, choose it under **Programs loaded for the part go to**.
[A board of your own](own-board.md) goes through a complete one.

Anyone who places the part can open the design inside, so it is also a way to show how something works.

![A part's settings](images/part-editor.png)

## Links that open a design

The browser version opens what its address names:

| Address ends with | Opens |
|:--|:--|
| `uboardsim/?example=tic-tac-toe` | an example |
| `uboardsim/?example=lab5-decade-counter-display&run=1` | an example, running |
| `uboardsim/?project=URL` | a design file |
| `uboardsim/?project=URL&hex=URL&run=1` | a design with a program in its board, running |

Links like these fit in a course page, so that a demonstration is one click away. [Try the second
one](https://bfiegelatmissouri.github.io/uBoardSim/uboardsim/?example=lab5-decade-counter-display&run=1).

The browser keeps one design from visit to visit. Looking at a linked design leaves it alone; changing the linked design puts that one in its
place, so use Save first if you want both.

## The lab examples

**File > Examples** has eight digital electronics labs, wired on a breadboard with a bench supply: a 555 clock, counters, an encoder,
latches, a shift register, a register on a bus, and an H-bridge with a motor. They run without any program.

![Lab 5: a decade counter on a 7-segment digit, powered by a bench supply](images/lab-counter.png)

## Exercise files for uCSim

uCSim's **Check Exercise** tab checks an assembly program against an exercise file: its results for given inputs, its comments and
header, and which instructions it uses. It reports what passed. It gives no grade and no points.

- **New exercise** starts a file in the built-in editor, beside a description of every field.
- **Check many programs** takes a zip of submissions from a learning management system and makes a table of the results, with a
  reference solution to supply the expected values if you like.
- A file named `exercises.json` next to the app, or next to the page of a browser version you host, loads by itself.

Give students a shorter file than your own if you want to keep some test cases to yourself.

## Hosting the browser versions

Each release has a `-browser.zip` for both apps. They are plain static sites that any web server can hold.
