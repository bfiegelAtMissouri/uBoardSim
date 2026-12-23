// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>What differs from one GNU assembler to another before instructions count: the chip's headers, with whose they are
/// ("ESP-IDF's"), the macros the compiler defines, what starts a comment, and the names of the function a program starts
/// at.</summary>
internal sealed record GnuLanguage(ChipHeaders Headers, string HeadersOf, IReadOnlyList<(string Name, string Body)> Macros, char CommentStart,
    IReadOnlyList<string> MainNames);
