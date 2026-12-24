// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using Avalonia.VisualTree;
using UBoardSim.App;

namespace UBoardSim.App.Tests;

/// <summary>Opening a board's program in an editor.</summary>
public class ProgramEditorTests
{
    private static string Folder(Environment.SpecialFolder folder) => "/" + folder;

    private static string[] Command(string path, OSPlatformKind system, params string[] there)
    {
        var command = ProgramEditor.Command(path, system, there.Contains, Folder);
        return [command.FileName, .. command.ArgumentList];
    }

    [Fact(DisplayName = "Edit program: VS Code opens the program's folder and the program, or the text editor the program, and never the program's own handler, which may be Python")]
    public void Editors()
    {
        string path = Path.Combine("/work", "lab", "code.py"), folder = Path.GetDirectoryName(path)!;
        string own = Path.Combine("/LocalApplicationData", "Programs", "Microsoft VS Code", "Code.exe"), shared = Path.Combine("/ProgramFiles", "Microsoft VS Code", "Code.exe");
        Assert.Equal([own, folder, path], Command(path, OSPlatformKind.Windows, own, shared));
        Assert.Equal([shared, folder, path], Command(path, OSPlatformKind.Windows, shared));
        Assert.Equal(["notepad.exe", path], Command(path, OSPlatformKind.Windows));
        Assert.Equal(["/usr/bin/open", "-a", "Visual Studio Code", folder, path], Command(path, OSPlatformKind.Mac, "/Applications/Visual Studio Code.app"));
        Assert.Equal(["/usr/bin/open", "-t", path], Command(path, OSPlatformKind.Mac));
        Assert.Equal(["/usr/bin/code", folder, path], Command(path, OSPlatformKind.Linux, "/usr/bin/code"));
    }

    [Fact(DisplayName = "Edit program: the button is there for CircuitPython code, and not for a board without a program")]
    public void ButtonForText() => Gui.Run(window =>
    {
        UBoardSim.Circuit.PartInstance Part(string id) => window.View.Board.Project.Parts.Single(part => id == part.Id);
        bool Offered() => window.GetVisualDescendants().OfType<Button>().Any(button => "Edit program" == button.Content as string);
        window.View.OpenExample("feather-i2c-sensors");
        window.View.Board.Select(Part("feather"));
        Gui.Settle();
        Assert.True(Offered());
        Part("feather").Program = null;
        window.View.Board.Select(Part("weather"));
        window.View.Board.Select(Part("feather"));
        Gui.Settle();
        Assert.False(Offered());
        Directory.Delete(MainView.ExamplesFolder, true);
    });

    [Fact(DisplayName = "Edit program: CircuitPython code and assembly are text; HEX, UF2, and compiled programs are not")]
    public void TextPrograms()
    {
        Assert.All(new[] { "code.py", "code.txt", "blink.S", "blink.asm" }, name => Assert.True(ProgramEditor.IsText(name)));
        Assert.All(new[] { "blink.hex", "blink.uf2", "blink.bin", null }, name => Assert.False(ProgramEditor.IsText(name)));
    }
}
