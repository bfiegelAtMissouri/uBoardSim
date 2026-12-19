// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit.Rendering;

namespace UBoardSim.Ucsim.App.Views;

/// <summary>
/// Draws each tab in the Source editor up to the next tab stop (every <see cref="TabSize"/> columns; Wookie uses 8), so
/// the label, mnemonic, operand, and comment columns line up. (The editor's own tabs are a fixed width, which makes
/// LDX→#TABLE and LDAB→#COUNT start their operands in different columns.) With <see cref="Show"/>, each tab is drawn
/// as a faint arrow.
/// </summary>
internal sealed class TabStopGenerator(TextView view) : VisualLineElementGenerator
{
    /// <summary>The columns between tab stops (the "Tab width" setting).</summary>
    public int TabSize { get; set; } = 8;

    /// <summary>Draws an arrow in each tab (the "Show tabs" setting).</summary>
    public bool Show { get; set; }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        var document = CurrentContext.Document;
        int end = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
        for (int i = startOffset; i < end; ++i)
            if ('\t' == document.GetCharAt(i)) return i;
        return -1;
    }

    public override VisualLineElement ConstructElement(int offset)
    {
        var document = CurrentContext.Document;
        var line = document.GetLineByOffset(offset);
        int column = 0;
        for (int i = line.Offset; i < offset; ++i)
            column = '\t' == document.GetCharAt(i) ? (column / TabSize + 1) * TabSize : column + 1;
        return new TabStopElement(TabSize - column % TabSize, Show ? view.NonPrintableCharacterBrush : null);
    }

    private sealed class TabStopElement(int columns, IBrush? arrow) : VisualLineElement(columns, 1)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            var p = TextRunProperties;
            var digit = new FormattedText("0", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, p.Typeface,
                                          p.FontRenderingEmSize, p.ForegroundBrush);
            return new TabRun(VisualLength, new Size(digit.WidthIncludingTrailingWhitespace * VisualLength, digit.Height),
                              digit.Baseline, p, arrow);
        }

        public override bool IsWhitespace(int visualColumn) => true;
    }

    private sealed class TabRun(int columns, Size size, double baseline, TextRunProperties properties, IBrush? arrow) : DrawableTextRun
    {
        /// <summary>The run covers all of the tab's columns (one run per tab, not one per column).</summary>
        public override int Length => columns;
        public override Size Size => size;
        public override double Baseline => baseline;
        public override TextRunProperties Properties => properties;

        public override void Draw(DrawingContext drawingContext, Point origin)
        {
            if (null == arrow) return;
            var text = new FormattedText("→", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, properties.Typeface,
                                         properties.FontRenderingEmSize, arrow);
            drawingContext.DrawText(text, origin);
        }
    }
}
