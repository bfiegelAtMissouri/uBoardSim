// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;
public static class ArmProcessor { internal static readonly GnuMemoryLayout Layout = new(0x10000200, 0x100FFFFF, 0x10100000, 0x101FFFFF, 0x200000C0, 0x20041FFF); internal static string OpcodeText(byte[] c) => System.Convert.ToHexString(c); }
