// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Simulation;

public sealed partial class CircuitSimulation
{
    /// <summary>The boards that run in rounds of their chip (the Raspberry Pi and ESP32 boards, and the Arduino Nano Every) rather
    /// than in cycles of an <see cref="UBoardSim.Core.Boards.AvrBoard"/>.</summary>
    private readonly List<RoundBoard> roundBoards = [];

    /// <summary>The board of <see cref="roundBoards"/> running now, in turns with others: the design's time is its
    /// time.</summary>
    private RoundBoard? runningRound;

    /// <summary>A board that runs in rounds of its chip, in turns with the design's other microcontrollers.</summary>
    private abstract class RoundBoard(string id)
    {
        public string Id { get; } = id;

        /// <summary>Where the running turn ends; a timer set while it runs can bring it closer.</summary>
        public double Limit { get; set; }

        /// <summary>The board's time since the design powered on, in seconds.</summary>
        public abstract double TimeSeconds { get; }

        /// <summary>The time up to which the board sleeps on, unless something outside wakes it: its own time while it works.</summary>
        public virtual double SleepsUntil => TimeSeconds;

        /// <summary>True while a debugger holds the chip halted.</summary>
        public abstract bool Halted { get; }

        public abstract void PowerOn();

        /// <summary>Runs rounds of the chip until <paramref name="limit"/> (or <see cref="Limit"/>, if a timer brings
        /// it closer), at least one.</summary>
        public abstract void RunTo(double limit);
    }
}
