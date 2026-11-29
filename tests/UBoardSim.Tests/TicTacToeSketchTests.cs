// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The tic-tac-toe reference sketch, built with the Arduino core and its libraries, on the Uno with the project's
/// parts. The HEX file contains Arduino core code and is not part of this repository: build it with
/// tools/build_arduino_sketch.sh and set the environment variable UBOARDSIM_TICTACTOE_HEX to its path. Without it,
/// the tests are skipped.
/// </summary>
public class TicTacToeSketchTests
{
    private const string HexVariable = "UBOARDSIM_TICTACTOE_HEX";

    // RGB of the screen's colors as St7789Display shows them (RGB565 expanded to 8 bits per channel).
    private const int Black = 0x000000, White = 0xFFFFFF, Red = 0xFF0000, Green = 0x00FF00, Pink = 0xFFA29C,
        Purple = 0xAD00FF;

    /// <summary>The pixels of one 72 x 72 cell, and of the white grid (4 lines each way, 6 px wide, 240 px long).</summary>
    private const int CellPixels = 72 * 72, GridPixels = 8 * 6 * 240 - 16 * 36;

    private sealed class Board
    {
        public required ArduinoUno Uno { get; init; }
        public required MatrixKeypad Keypad { get; init; }
        public required SevenSegmentDisplay MoveCounter { get; init; }
        public required Led Player1Led { get; init; }
        public required Led Player2Led { get; init; }
        public required St7789Display Screen { get; init; }
        public required SerialTerminal Terminal { get; init; }
        public List<string> Lines { get; } = [];

        /// <summary>Presses and releases a key, each for 60 ms (the Keypad library debounces for 10 ms).</summary>
        public void Press(char key)
        {
            Keypad.Press(key);
            Uno.RunMilliseconds(60);
            Keypad.Release(key);
            Uno.RunMilliseconds(60);
        }

        public Dictionary<int, int> Colors()
        {
            var counts = new Dictionary<int, int>();
            for (int y = 0; Screen.Height > y; ++y)
            {
                for (int x = 0; Screen.Width > x; ++x)
                {
                    int pixel = Screen.GetPixel(x, y);
                    counts[pixel] = counts.GetValueOrDefault(pixel) + 1;
                }
            }
            return counts;
        }

        /// <summary>The log lines, without the board that follows each one.</summary>
        public List<string> LogLines => Lines.Where(line => line.Contains(',')).ToList();
    }

    /// <summary>The Uno with the parts wired as the project's pin plan has them, started and past its start-up.</summary>
    private static Board Start()
    {
        string? path = Environment.GetEnvironmentVariable(HexVariable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{HexVariable} does not name a built HEX file.");
        var uno = new ArduinoUno();
        uno.LoadHex(File.ReadAllText(path!));
        uno.PowerOn();
        IBoard board = uno;
        var keypad = new MatrixKeypad(
            [board.Pin("D2"), board.Pin("D3"), board.Pin("D4"), board.Pin("D5")],
            [board.Pin("D6"), board.Pin("D7"), board.Pin("D8"), board.Pin("D9")],
            MatrixKeypad.TicTacToeLayout);
        var shiftRegister = new Cd4015Section(board.Pin("A4").Signal(), board.Pin("A3").Signal(), DigitalSignal.Low());
        var q = shiftRegister.Q;
        var decoder = new Cd4511(q[0], q[1], q[2], q[3], board.Pin("A5").Signal(undrivenLevel: true),
            DigitalSignal.High(), DigitalSignal.High());
        var result = new Board
        {
            Uno = uno,
            Keypad = keypad,
            MoveCounter = new SevenSegmentDisplay(decoder.Segments),
            Player1Led = new Led(board.Pin("A1").Signal()),
            Player2Led = new Led(board.Pin("A2").Signal()),
            Screen = new St7789Display(board.Spi, board.Pin("D10"), board.Pin("A0"), board.ResetLine),
            Terminal = new SerialTerminal(board, board.Pin("D1"), board.Pin("D0")),
        };
        result.Terminal.LineReceived += result.Lines.Add;
        uno.RunMilliseconds(2000); // the screen's start-up and the three new-game flashes
        return result;
    }

    [Fact(DisplayName = "Tic-tac-toe sketch: starts with an empty grid, move counter 0, and player 1's LED lit")]
    public void StartUp()
    {
        var game = Start();
        Assert.Single(game.LogLines);
        Assert.EndsWith(",0,-,1,new-game,-", game.LogLines[0]);
        Assert.Equal('0', game.MoveCounter.Digit);
        Assert.True(game.Player1Led.IsOn);
        Assert.False(game.Player2Led.IsOn);
        var colors = game.Colors();
        Assert.Equal(GridPixels, colors[White]);
        Assert.Equal(240 * 320 - GridPixels, colors[Black]);
    }

    [Fact(DisplayName = "Tic-tac-toe sketch: player 1 wins the top row; the log, counter, LEDs, and screen show it")]
    public void Player1Wins()
    {
        var game = Start();
        game.Lines.Clear();
        foreach (char key in "1040205")
        {
            game.Press(key);
        }
        game.Press('0');
        game.Press('3');
        var colors = game.Colors();
        Assert.Equal(2 * CellPixels, colors[Red]);
        Assert.Equal(2 * CellPixels, colors[Green]);
        Assert.Equal(CellPixels, colors[Pink]); // player 1's selection
        game.Press('0');

        var log = game.LogLines.Select(line => line[(line.IndexOf(',') + 1)..]).ToList(); // without millis
        Assert.Equal(
        [
            "0,1,1,select,1", "0,0,1,place,1", "1,4,2,select,4", "1,0,2,place,4", "2,2,1,select,2", "2,0,1,place,2",
            "3,5,2,select,5", "3,0,2,place,5", "4,3,1,select,3", "4,0,1,place,3", "5,-,1,win,1-2-3",
        ], log);
        Assert.Equal('5', game.MoveCounter.Digit);
        colors = game.Colors();
        Assert.Equal(3 * CellPixels, colors[Purple]); // the winning line
        Assert.Equal(2 * CellPixels, colors[Green]);
        Assert.False(colors.ContainsKey(Red));

        // The winner's LED blinks, 100 ms on and 100 ms off; player 2's is dark.
        var samples = new List<bool>();
        for (int sample = 0; 8 > sample; ++sample)
        {
            game.Uno.RunMilliseconds(50);
            samples.Add(game.Player1Led.IsOn);
            Assert.False(game.Player2Led.IsOn);
        }
        Assert.Equal(4, samples.Count(on => on));
        Assert.Contains(samples.Zip(samples.Skip(2)), pair => pair.First != pair.Second);
    }

    [Fact(DisplayName = "Tic-tac-toe sketch: a draw blinks the LEDs in turn; keys after the game are ignored; START from the Serial Monitor starts a new game")]
    public void DrawThenNewGame()
    {
        var game = Start();
        game.Lines.Clear();
        // X O X / X O O / O X X: no line. Player 1 moves first and last.
        foreach (char cell in "123546879")
        {
            game.Press(cell);
            game.Press('0');
        }
        Assert.EndsWith(",9,-,-,draw,-", game.LogLines[^1]);
        Assert.Equal('9', game.MoveCounter.Digit);
        for (int sample = 0; 6 > sample; ++sample)
        {
            game.Uno.RunMilliseconds(30);
            Assert.NotEqual(game.Player1Led.IsOn, game.Player2Led.IsOn);
        }

        game.Press('5');
        Assert.EndsWith(",9,5,1,ignored,-", game.LogLines[^1]);

        game.Lines.Clear();
        game.Terminal.Send("s");
        game.Uno.RunMilliseconds(1500);
        Assert.EndsWith(",9,START,1,new-game,-", game.LogLines[0]);
        Assert.Equal('0', game.MoveCounter.Digit);
        Assert.Equal(GridPixels, game.Colors()[White]);
        Assert.Equal(240 * 320 - GridPixels, game.Colors()[Black]);
    }
}
