# Exercises in uCSim

An exercise file lets uCSim run a program against test cases and look at how it is written. Students use one to check their
own work, and anyone can write one.

## Checking your program

1. Open the exercise file in the **Check Exercise** tab. uCSim remembers it for next time.
2. Choose the exercise, and the processor it is for in the toolbar.
3. Press **Check**.

Each check says what it found. For a failed test case you see the inputs, what was expected, and what your program gave, and often a hint. To
find the mistake, type those inputs into your program and step through it.

Passing everything does not mean that the exercise is complete: the report ends with what it did not look at.

## Writing an exercise

Open the **Exercise file** part of the tab and press **New exercise**. The editor fills with a starter, and the full list of fields is beside it.
Press **Apply** to try your changes and **Save exercise file** to keep them. This one, for a 68HC11 program that finds the largest
of five values, is enough to start from:

```json
{
  "title": "My exercises",
  "exercises": [
    {
      "id": "largest",
      "title": "Largest value in a table",
      "inputs": [ "TABLE" ],
      "outputs": [ { "label": "BIGGEST" } ],
      "cases": [
        { "name": "typical", "set": { "TABLE": "23,7,91,42,64" }, "expect": { "BIGGEST": "91" } },
        { "name": "largest last", "set": { "TABLE": "1,2,3,4,$FF" }, "expect": { "BIGGEST": "$FF" } }
      ],
      "notChecked": "the comments."
    }
  ]
}
```

- `set` replaces the values on a labeled line of the program before it runs, so tell students which labels to use.
- `expect` is what the outputs must hold at the end. A register is an output too: `@A`, `@X`, or `@R16`.
- `processor` is `avr`, `rv32imc`, or `cortex-m0plus` for the other processors. Without it, the exercise is for the 68HC11.

Good cases look at the edges: the largest value first and last, all values equal, and, for unsigned numbers, $7F against $80. Other
fields can require or forbid instructions, ask for a header or comments, and check that a subroutine leaves the stack balanced.

## Checking many programs

**Check many programs** takes a .zip of submissions, or several files, and lists for each one what passed. Open a **reference solution** to let it
supply the expected values for cases with random inputs. **Save results** writes a .csv file, and **Save all reports** a .zip with one report a program.

Keep test cases you do not want to share in a file of your own, and hand out a shorter one.

## Putting exercises on a web page

If you host the browser version, put a file named `exercises.json` next to its `index.html`. It opens by itself for everyone who visits.
