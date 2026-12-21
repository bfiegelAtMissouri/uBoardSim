// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;

namespace UBoardSim.Tests;

static class TestThreads
{
    /// <summary>The emulation tests keep every thread of the pool busy for minutes, and the pool adds threads slowly
    /// beyond its minimum. With a higher minimum, a test's server and the simulated network's sockets run when they
    /// have something to do, rather than after the simulated program's timeouts.</summary>
    [ModuleInitializer]
    internal static void AllowMore()
    {
        ThreadPool.GetMinThreads(out int workers, out int completions);
        ThreadPool.SetMinThreads(Math.Max(128, workers), Math.Max(128, completions));
    }
}
