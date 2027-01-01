// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Avr;

/// <summary>The C preprocessor before <see cref="AvrAssembler"/>, with #include &lt;avr/io.h&gt;: the chip's
/// <see cref="AvrDeviceNames"/>, with _SFR_IO_ADDR, _SFR_MEM_ADDR, _BV, and __SFR_OFFSET.</summary>
internal sealed class AvrPreprocessor : AssemblyPreprocessor
{
    private readonly AvrDeviceNames? device;

    /// <summary>Whether the program included &lt;avr/io.h&gt;.</summary>
    public bool DeviceIncluded { get; private set; }

    public AvrPreprocessor(AvrDeviceNames? device, string chipName, Func<string, byte[]?>? readFile, Action<int, string> report)
        : base(AvrAssembler.CommentStart, readFile, report)
    {
        this.device = device;
        Macros["__ASSEMBLER__"] = new(null, "1");
        Macros["__AVR__"] = new(null, "1");
        Macros[$"__AVR_{chipName}__"] = new(null, "1");
    }

    /// <summary>Whether <paramref name="expression"/> uses a name of the chip's that needs &lt;avr/io.h&gt;, which the
    /// program did not include: that name, or null.</summary>
    public string? NeedsInclude(string expression)
    {
        if (DeviceIncluded || null == device)
        {
            return null;
        }
        for (int i = 0; expression.Length > i;)
        {
            if (!IsStart(expression[i]))
            {
                ++i;
                continue;
            }
            int end = NameEnd(expression, i);
            string name = expression[i..end];
            if (device.Macros.ContainsKey(name) || name is "_SFR_IO_ADDR" or "_SFR_MEM_ADDR" or "_BV")
            {
                return name;
            }
            i = end;
        }
        return null;
    }

    /// <summary>
    /// The first name of a register in a source line that does not turn it into an I/O address, with the I/O address it has; or null. A
    /// program that defines __SFR_OFFSET as 0 gives the names their I/O addresses.
    /// </summary>
    public (string Register, int Address)? RegisterWithoutIoAddress(string line)
    {
        if (!DeviceIncluded || null == device || !Macros.TryGetValue("__SFR_OFFSET", out var offset) || "0" == offset.Body.Trim())
        {
            return null;
        }
        bool inBlockComment = false;
        string text = WithoutComments(line, ref inBlockComment);
        return UsesConversion(text) ? null : RegisterIn(text, 0);
    }

    /// <summary>Whether a line has _SFR_IO_ADDR or its like, itself or in a macro of the program's.</summary>
    private bool UsesConversion(string text) => text.Contains("SFR_", StringComparison.Ordinal)
        || System.Text.RegularExpressions.Regex.Matches(text, @"\b[A-Za-z_]\w*").Any(name => !device!.Macros.ContainsKey(name.Value)
            && Macros.TryGetValue(name.Value, out var macro) && macro.Body.Contains("SFR_", StringComparison.Ordinal));

    private (string Register, int Address)? RegisterIn(string text, int depth)
    {
        for (int i = 0; text.Length > i;)
        {
            if (!IsStart(text[i]))
            {
                ++i;
                continue;
            }
            int end = NameEnd(text, i);
            string name = text[i..end];
            i = end;
            if (device!.Macros.TryGetValue(name, out string? body))
            {
                if (body.StartsWith("_SFR_", StringComparison.Ordinal) && AddressOf(body) is int address) return (name, address);
            }
            else if (8 > depth && Macros.TryGetValue(name, out var macro) && !macro.Body.Contains("SFR_", StringComparison.Ordinal)
                && RegisterIn(macro.Body, depth + 1) is { } register)
            {
                return register;
            }
        }
        return null;
    }

    /// <summary>The I/O address in a register's definition, such as _SFR_IO8(0x05) or _SFR_MEM8(0x6E).</summary>
    private int? AddressOf(string body)
    {
        int open = body.IndexOf('('), close = body.IndexOf(')');
        if (0 > open || open > close || !body[(open + 1)..close].Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(body[(open + 1)..close].Trim()[2..], System.Globalization.NumberStyles.HexNumber, null, out int address))
        {
            return null;
        }
        return body.StartsWith("_SFR_IO", StringComparison.Ordinal) ? address : address - device!.IoOffset;
    }

    /// <summary>The chip's name for an interrupt vector's symbol, such as TIMER0_OVF_vect for __vector_16, or
    /// null.</summary>
    public string? NameOfVector(string symbol) =>
        device?.Macros.FirstOrDefault(macro => $"_VECTOR({symbol["__vector_".Length..]})" == macro.Value).Key;

    protected override string Headers => "<avr/io.h>";

    protected override bool IncludeHeader(int line, string file)
    {
        if (file is not ("avr/io.h" or "avr/interrupt.h" or "avr/sfr_defs.h")) return false;
        Macros.TryAdd("__SFR_OFFSET", new(null, $"0x{device?.IoOffset ?? 0x20:X2}"));
        Macros["_SFR_IO8"] = Macros["_SFR_IO16"] = new(["a"], "((a) + __SFR_OFFSET)");
        Macros["_SFR_MEM8"] = Macros["_SFR_MEM16"] = new(["a"], "(a)");
        Macros["_SFR_IO_ADDR"] = new(["a"], "((a) - __SFR_OFFSET)");
        Macros["_SFR_MEM_ADDR"] = new(["a"], "(a)");
        Macros["_BV"] = new(["b"], "(1 << (b))");
        Macros["_VECTOR"] = new(["n"], "__vector_ ## n");
        if ("avr/sfr_defs.h" == file)
        {
            return true;
        }
        if (null == device)
        {
            Error(line, "the names of this chip's registers are not known here");
            return true;
        }
        DeviceIncluded = true;
        foreach (var (key, body) in device.Macros)
        {
            Macros[key] = new(null, body);
        }
        return true;
    }
}
