// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using UBoardSim.Hc11;

namespace UBoardSim.Ucsim.App.Views;

/// <summary>
/// Syntax coloring for the Source editor. Shortly after each change, the text is assembled (nothing is loaded into the
/// simulator), and each line is colored by how the assembler read it: the label in column 1, the mnemonic or
/// directive, the operand, and the comment. Because the colors come from the assembler itself, a column mistake shows
/// at once: an instruction typed in column 1 is colored as a label, a space inside an operand turns the rest into
/// comment color, and an unknown mnemonic is red. Lines with an error or warning get a tinted background, the word the
/// message is about is underlined, and pointing at the line shows the message.
/// </summary>
internal sealed class SourceHighlighter
{
    private readonly TextEditor editor;
    private readonly Func<Hc11Assembler> newAssembler;
    private readonly DispatcherTimer timer;
    private Dictionary<int, Hc11ListingLine> lines = new();
    private string? tipText;

    public SourceHighlighter(TextEditor editor, Func<Hc11Assembler> newAssembler)
    {
        this.editor = editor;
        this.newAssembler = newAssembler;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => { timer.Stop(); Analyze(); };
        editor.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        var view = editor.TextArea.TextView;
        view.LineTransformers.Add(new Colorizer(this));
        view.BackgroundRenderers.Add(new MessageBackground(this));
        view.PointerMoved += OnPointerMoved;
        view.PointerExited += (_, _) => ShowTip(null);
        editor.ActualThemeVariantChanged += (_, _) => view.Redraw();
    }

    /// <summary>Assembles the text now and recolors (also after the assembler settings change).</summary>
    public void Analyze()
    {
        timer.Stop();
        Hc11AssemblyResult result;
        try
        {
            result = newAssembler().Assemble(editor.Text ?? "");
        }
        catch (Exception)
        {
            return;   // coloring is a convenience; the Assemble button reports any problem
        }
        var byNumber = new Dictionary<int, Hc11ListingLine>();
        foreach (var line in result.Lines) byNumber.TryAdd(line.LineNumber, line);   // a long line can split in two
        lines = byNumber;
        editor.TextArea.TextView.Redraw();
    }

    /// <summary>The assembled line, if it still matches the text shown (it may be a moment behind while typing).</summary>
    private Hc11ListingLine? LineFor(DocumentLine line, TextDocument document) =>
        lines.TryGetValue(line.LineNumber, out var asm) && asm.Source == document.GetText(line) ? asm : null;

    private bool Dark => ThemeVariant.Dark == editor.ActualThemeVariant;

    private IBrush BrushFor(Hc11FieldKind kind) => (kind, Dark) switch
    {
        (Hc11FieldKind.Label, false) => Brush("#0B5CAD"),
        (Hc11FieldKind.Label, true) => Brush("#6CB6FF"),
        (Hc11FieldKind.Instruction, false) => Brush("#7B1FA2"),
        (Hc11FieldKind.Instruction, true) => Brush("#D2A8FF"),
        (Hc11FieldKind.Directive, false) => Brush("#00796B"),
        (Hc11FieldKind.Directive, true) => Brush("#4FD1C1"),
        (Hc11FieldKind.Unknown, false) => Brush("#C62828"),
        (Hc11FieldKind.Unknown, true) => Brush("#FF7B72"),
        (Hc11FieldKind.Operand, false) => Brush("#8A4B08"),
        (Hc11FieldKind.Operand, true) => Brush("#E3A869"),
        (_, false) => Brush("#5B7F5B"),                                   // comments
        (_, true) => Brush("#8FB38F"),
    };

    private static readonly Dictionary<string, IBrush> brushes = new();

    private static IBrush Brush(string color)
    {
        if (!brushes.TryGetValue(color, out var b)) brushes[color] = b = new ImmutableSolidColorBrush(Color.Parse(color));
        return b;
    }

    private sealed class Colorizer(SourceHighlighter owner) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            if (owner.LineFor(line, CurrentContext.Document) is not { } asm) return;
            foreach (var field in Hc11SourceFields.Of(asm))
            {
                int start = line.Offset + field.Start, end = Math.Min(start + field.Length, line.EndOffset);
                if (end <= start) continue;
                var brush = owner.BrushFor(field.Kind);
                bool bold = field.Kind is Hc11FieldKind.Instruction or Hc11FieldKind.Directive or Hc11FieldKind.Unknown;
                var problem = field.Problem;
                ChangeLinePart(start, end, element =>
                {
                    element.TextRunProperties.SetForegroundBrush(brush);
                    if (bold)
                    {
                        var t = element.TextRunProperties.Typeface;
                        element.TextRunProperties.SetTypeface(new Typeface(t.FontFamily, t.Style, FontWeight.Bold));
                    }
                    if (null != problem)
                    {
                        var color = Hc11MessageKind.Error == problem.Kind ? Colors.Red : Color.Parse("#E08A00");
                        element.TextRunProperties.SetTextDecorations(new TextDecorationCollection
                        {
                            new TextDecoration
                            {
                                Location = TextDecorationLocation.Underline,
                                Stroke = new ImmutableSolidColorBrush(color),
                                StrokeThickness = 2,
                            },
                        });
                    }
                });
            }
        }
    }

    /// <summary>Tints lines with an error (red) or warning (amber).</summary>
    private sealed class MessageBackground(SourceHighlighter owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (textView.Document is not { } document) return;
            foreach (var visual in textView.VisualLines)
            {
                if (owner.LineFor(visual.FirstDocumentLine, document) is not { Messages.Count: > 0 } asm) continue;
                bool error = asm.Messages.Any(m => Hc11MessageKind.Error == m.Kind);
                var brush = Brush(error ? (owner.Dark ? "#40FF5050" : "#30FF0000") : (owner.Dark ? "#38FFB000" : "#30FFB000"));
                double top = visual.VisualTop - textView.ScrollOffset.Y;
                drawingContext.FillRectangle(brush, new Rect(0, top, textView.Bounds.Width, visual.Height));
            }
        }
    }

    // ------------------------------------------------------------------ messages on hover

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var view = editor.TextArea.TextView;
        var position = view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset);
        string? text = null;
        if (position is { } p && view.Document is { } document && 1 <= p.Line && p.Line <= document.LineCount
            && LineFor(document.GetLineByNumber(p.Line), document) is { } asm)
        {
            var parts = new List<string>();
            // Pointing at an instruction or directive shows its Help entry.
            int column = p.Column - 1;
            foreach (var field in Hc11SourceFields.Of(asm))
            {
                if (column < field.Start || column >= field.Start + field.Length) continue;
                string word = asm.Source.Substring(field.Start, field.Length);
                if (Hc11FieldKind.Instruction == field.Kind && HelpFor(word) is { } help) parts.Add(help);
                if (Hc11FieldKind.Directive == field.Kind && Hc11InstructionHelp.Directive(word) is { } d)
                    parts.Add($"{d.Name}: {d.Title} (directive)\n{d.Syntax}\n{d.Notes}");
            }
            parts.AddRange(asm.Messages.Select(m =>
                $"{(Hc11MessageKind.Error == m.Kind ? "Error" : "Warning")}: {m.Text}{(m.Text.EndsWith('?') ? "" : ".")}"));
            if (0 < parts.Count) text = string.Join("\n\n", parts);
        }
        ShowTip(text);
    }

    /// <summary>The Help tab's entry for a mnemonic: its name, operation, and notes (an alias shows its instruction).</summary>
    private static string? HelpFor(string mnemonic)
    {
        string mn = mnemonic.ToUpperInvariant();
        string? alias = null;
        if (Hc11OpcodeTable.Aliases.TryGetValue(mn, out var official)) { alias = mn; mn = official.ToUpperInvariant(); }
        if (!Hc11InstructionHelp.Docs.TryGetValue(mn, out var doc)) return null;
        string text = $"{mn}: {doc.Name}{(null != alias ? $" (written {alias})" : "")}\n{doc.Operation}";
        if (0 < doc.Notes.Length) text += $"\n{doc.Notes}";
        return text + "\nThe Help tab has its addressing modes and cycles.";
    }

    private void ShowTip(string? text)
    {
        if (text == tipText) return;
        tipText = text;
        ToolTip.SetTip(editor, text);
        ToolTip.SetIsOpen(editor, null != text);
    }
}
