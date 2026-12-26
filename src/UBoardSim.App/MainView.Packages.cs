// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Packages;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App;

/// <summary>
/// Packaged parts in the app: making the open design a part (its title, pins, and the files that come with it),
/// adding it to My parts, importing a part file, and a placed part's properties, from which its design opens in a
/// window of its own to study or change.
/// </summary>
public partial class MainView
{
    private static readonly FilePickerFileType PartFiles = new("uBoardSim part") { Patterns = ["*.ubpart"] };

    /// <summary>The user's packaged parts (<see cref="PartStore"/>).</summary>
    private List<Project> myParts = [];

    /// <summary>The user's packaged parts, as they are in My parts.</summary>
    public IReadOnlyList<Project> MyParts => myParts;

    private void LoadMyParts()
    {
        myParts = PartStore.Load();
        foreach (var design in myParts)
        {
            Canvas.Library.Add(PartPackages.Definition(design));
            PartPackages.Register(Canvas.Library, design);
            Drawing.PartArt.RememberPart(design);
        }
        Canvas.PackageSource = type => myParts.FirstOrDefault(design => type == design.Package!.Type);
    }

    /// <summary>
    /// Before a save: a packaged part keeps its microcontrollers' programs in the file, so it runs wherever it is
    /// placed, and any design keeps only the packaged parts it places.
    /// </summary>
    private void KeepPartsAndFirmware(Project project)
    {
        if (null != project.Package)
        {
            var firmware = programs.Where(pair => project.TryPart(pair.Key) is { } part && BoardKinds.RunsHex(part.Type))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            project.Firmware = 0 < firmware.Count ? firmware : null;
        }
        if (null != project.Packages)
        {
            project.Packages.RemoveAll(design => !project.Parts.Any(part => part.Type == design.Package?.Type));
            if (0 == project.Packages.Count)
            {
                project.Packages = null;
            }
        }
    }

    // ---- Making a part ------------------------------------------------------------------------------------------

    private void OnMakePart(object? sender, RoutedEventArgs e) => MakePart();

    /// <summary>Makes the open design a packaged part, titled after the file, with no pins yet.</summary>
    public void MakePart()
    {
        if (null != runner || null != Canvas.Project.Package)
        {
            return;
        }
        string title = Path.GetFileNameWithoutExtension(projectName);
        Canvas.Project.Package = new PackageInfo { Type = PartPackages.NewType(title), Title = title };
        OnEdited();
        Canvas.Select(null);
        StatusText.Text = "The design is a part: give it pins in the properties, then File > Add this part to My parts.";
    }

    private void OnAddToMyParts(object? sender, RoutedEventArgs e) => AddToMyParts();

    /// <summary>Adds the open design, a packaged part, to My parts (replacing an earlier copy of the same part), with
    /// its programs. Returns false, with the problems in Messages, when it can't be a part yet.</summary>
    public bool AddToMyParts()
    {
        var project = Canvas.Project;
        if (null == project.Package)
        {
            Message("Make the design a part first (File > Make this design a part).");
            BottomTabs.SelectedIndex = 1;
            return false;
        }
        var design = Project.FromJson(project.ToJson());
        KeepPartsAndFirmware(design);
        var problems = PartPackages.Problems(design, Canvas.Library);
        if (design.Parts.Any(part => part.Type == design.Package!.Type))
        {
            problems.Add("The part places itself.");
        }
        if (0 < problems.Count)
        {
            foreach (string problem in problems)
            {
                Message($"{design.Package!.Title}: {problem}");
            }
            BottomTabs.SelectedIndex = 1;
            StatusText.Text = "The part can't be added yet; see Messages.";
            return false;
        }
        foreach (var board in design.Parts.Where(part => BoardKinds.RunsHex(part.Type) && !programs.ContainsKey(part.Id)))
        {
            Message($"{design.Package!.Title}: {board.Id} has no program, so it will do nothing in the part.");
        }
        Keep(design);
        StatusText.Text = $"{design.Package!.Title} is in My parts.";
        return true;
    }

    /// <summary>Puts a packaged part in My parts and the parts list.</summary>
    private void Keep(Project design)
    {
        try
        {
            PartStore.Save(design);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Message($"Could not keep {design.Package!.Title} in My parts: {exception.Message}");
        }
        myParts.RemoveAll(other => other.Package!.Type == design.Package!.Type);
        myParts.Add(design);
        Canvas.Library.Add(PartPackages.Definition(design));
        PartPackages.Register(Canvas.Library, design);
        PartPackages.Register(Canvas.Library, Canvas.Project); // what the open design has already stays as it is there
        Drawing.PartArt.RememberPart(design);
        FillPalette(PaletteFilter.Text ?? "");
    }

    private async void OnImportPart(object? sender, RoutedEventArgs e)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (null == storage)
        {
            return;
        }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a part", FileTypeFilter = [PartFiles, FilePickerFileTypes.All], AllowMultiple = true,
        });
        foreach (var file in files)
        {
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            ImportPart(file.Name, await reader.ReadToEndAsync());
        }
    }

    /// <summary>Adds a part file's part to My parts. Returns false, with the reason in Messages, when the file is not
    /// a part.</summary>
    public bool ImportPart(string name, string json)
    {
        Project design;
        try
        {
            design = Project.FromJson(json);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or NotSupportedException)
        {
            Message($"Could not import {name}: {exception.Message}");
            return false;
        }
        if (null == design.Package)
        {
            Message($"{name} is a project, not a part: open it, then use File > Make this design a part.");
            return false;
        }
        var problems = PartPackages.Problems(design, Canvas.Library);
        foreach (string problem in problems)
        {
            Message($"{name}: {problem}");
        }
        if (0 < problems.Count)
        {
            BottomTabs.SelectedIndex = 1;
            return false;
        }
        Keep(design);
        StatusText.Text = $"Imported {design.Package.Title} into My parts.";
        return true;
    }

    /// <summary>Opens a packaged part's design (a copy) in a window of its own, with its firmware loaded.</summary>
    public MainWindow OpenPartDesign(Project design)
    {
        var window = new MainWindow();
        window.View.Show(Project.FromJson(design.ToJson()), $"{design.Package!.Title}.ubpart", null);
        window.Show();
        return window;
    }

    // ---- The part's properties ----------------------------------------------------------------------------------

    /// <summary>The open design's part settings: title, author, version, description, pins, and files.</summary>
    private void PartEditor(bool editing)
    {
        var info = Canvas.Project.Package!;
        Heading("This design is a part");
        TextSetting("Title", info.Title, editing, false, text => info.Title = text);
        TextSetting("Author", info.Author ?? "", editing, false, text => info.Author = 0 == text.Length ? null : text);
        TextSetting("Version", info.Version.ToString(CultureInfo.InvariantCulture), editing, false, text =>
        {
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) && 0 < version)
            {
                info.Version = version;
            }
        });
        TextSetting("Description", info.Description ?? "", editing, true,
            text => info.Description = 0 == text.Length ? null : text);
        FileList(info, editing, true);
        var arrange = new Button { Content = "Arrange the finished board" };
        arrange.Click += (_, _) => ShowingFinishedBoard = true;
        PropertiesPanel.Children.Add(arrange);

        PropertiesPanel.Children.Add(new TextBlock { Text = "Pins, in order", FontWeight = FontWeight.SemiBold });
        Note("Each pin stands for a pin of the design, written as part.pin, as the status bar names it under the mouse " +
            "(u1.PC4, bb.j17). Without a place, the pins are one row, as a module's header. A place is a distance across and down in holes, such as " +
            "3, 6, from the part's upper left pin.");
        for (int i = 0; info.Pins.Count > i; ++i)
        {
            var pin = info.Pins[i];
            var name = new TextBox { Text = pin.Name, PlaceholderText = "Name", IsEnabled = editing, Width = 58 };
            var net = new TextBox { Text = pin.Net, PlaceholderText = "part.pin", IsEnabled = editing, Width = 86 };
            var at = new TextBox { Text = PlaceText(pin.At), PlaceholderText = "place", IsEnabled = editing, Width = 58 };
            at.LostFocus += (_, _) =>
            {
                if (at.Text != PlaceText(pin.At)) ChangePart(() => pin.At = ParsePlace(at.Text), true);
            };
            var remove = new Button { Content = "×", IsEnabled = editing };
            name.LostFocus += (_, _) => ChangePart(() => pin.Name = (name.Text ?? "").Trim());
            net.LostFocus += (_, _) => ChangePart(() => pin.Net = (net.Text ?? "").Trim());
            remove.Click += (_, _) => ChangePart(() => info.Pins.Remove(pin), true);
            PropertiesPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4, Children = { name, net, at, remove },
            });
        }
        var add = new Button { Content = "Add a pin", IsEnabled = editing };
        add.Click += (_, _) => ChangePart(() => info.Pins.Add(new PackagePin
        {
            Name = $"P{info.Pins.Count + 1}", Net = "",
        }), true);
        PropertiesPanel.Children.Add(add);
        var apart = new TextBox { Text = "6", IsEnabled = editing, Width = 50 };
        var twoRows = new Button { Content = "Place them in two rows", IsEnabled = editing && 1 < info.Pins.Count };
        twoRows.Click += (_, _) =>
        {
            if (int.TryParse(apart.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int width) && width is >= 3 and <= 40)
            {
                ChangePart(() => PartPackages.PlaceInTwoRows(info, width), true);
            }
        };
        PropertiesPanel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { twoRows, apart },
        });
        Note("The number is how many holes apart the rows are. They are numbered as a chip's: the first half of the list along the lower row, the rest " +
            "back along the upper one.");

        var controllers = Canvas.Project.Parts.Where(inner => Programmable(inner.Type)).Select(inner => inner.Id).ToList();
        if (0 < controllers.Count)
        {
            const string none = "none: it keeps its firmware";
            var target = new ComboBox { ItemsSource = controllers.Prepend(none).ToList(), SelectedItem = info.Programmable ?? none, IsEnabled = editing };
            target.SelectionChanged += (_, _) => ChangePart(() => info.Programmable = none == target.SelectedItem as string ? null : target.SelectedItem as string);
            Field("Programs loaded for the part go to", target);
        }

        FrontPanelList(info, editing);
        foreach (string problem in PartPackages.Problems(Canvas.Project, Canvas.Library))
        {
            Note(problem);
        }
        Note("File > Add this part to My parts puts it in the parts list, with its microcontrollers' programs. Save As " +
            "keeps it as a .ubpart file to share.");
    }

    /// <summary>The settings beside the finished board: its size and what is on its front.</summary>
    private void BoardEditor(bool editing)
    {
        var info = Canvas.Project.Package!;
        Heading(info.Title);
        Note("This is the board others will place. Drag a part to its place, half a hole at a time, or a pin from hole to hole. The arrow keys move the selected part, R turns it, " +
            "and Delete takes it off the board.");
        var (wide, high) = FinishedBoard.Size;
        PropertiesPanel.Children.Add(new TextBlock { Text = "Board size", FontWeight = FontWeight.SemiBold });
        static string Holes(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        var width = new TextBox { Name = "BoardWidth", Text = Holes(wide), IsEnabled = editing, Width = 70 };
        var height = new TextBox { Name = "BoardHeight", Text = Holes(high), IsEnabled = editing, Width = 70 };
        void Apply()
        {
            if ((width.Text, height.Text) == (Holes(wide), Holes(high))) return;
            if (ParseLength(width.Text) is { } w && ParseLength(height.Text) is { } h) FinishedBoard.SetSize(w, h);
            else StatusText.Text = "A size: a number of holes, such as 20, or 2 in, or 50.8 mm.";
        }
        foreach (var box in new[] { width, height })
        {
            box.LostFocus += (_, _) => Apply();
            box.KeyDown += (_, e) =>
            {
                if (Key.Enter == e.Key) Apply();
            };
        }
        PropertiesPanel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { width, new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center }, height },
        });
        Note($"{Drawing.FinishedBoardCanvas.SizeText(wide, high)}. Width and height in holes, a tenth of an inch each; 2 in or 50.8 mm work too. Or drag the blue squares around " +
            "the board. A pin cannot be off the board.");
        var fit = new Button { Content = "Fit it to the pins", IsEnabled = editing && null != info.Board };
        fit.Click += (_, _) => FinishedBoard.SetSize(null, null);
        PropertiesPanel.Children.Add(fit);
        FrontPanelList(info, editing);
        foreach (string problem in PartPackages.Problems(Canvas.Project, Canvas.Library)) Note(problem);
    }

    /// <summary>A length in holes from text such as "20", "2 in", or "50.8 mm"; null if it is not one.</summary>
    public static double? ParseLength(string? text)
    {
        string number = (text ?? "").Trim().ToLowerInvariant();
        double unit = 1;
        foreach (var (suffix, holes) in new[] { ("mm", 1 / 2.54), ("in", 10.0), ("\"", 10.0) })
        {
            if (!number.EndsWith(suffix, StringComparison.Ordinal)) continue;
            (number, unit) = (number[..^suffix.Length].Trim(), holes);
            break;
        }
        const double Largest = 200;
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && 0 < value && Largest >= value * unit
            ? Math.Round(value * unit, 3) : null;
    }

    /// <summary>The design's parts, each with a box that puts it on the finished board's front, where it can be seen and arranged.</summary>
    private void FrontPanelList(PackageInfo info, bool editing)
    {
        PropertiesPanel.Children.Add(new TextBlock { Text = "On the front", FontWeight = FontWeight.SemiBold });
        Note("The parts checked here are on the finished board and work while a design runs: buttons take clicks, screens and lights show, and " +
            "sockets take cables. The rest stay inside.");
        foreach (var inner in Canvas.Project.Parts.Where(inner => !inner.Type.StartsWith("breadboard", StringComparison.Ordinal)))
        {
            var check = new CheckBox
            {
                Content = $"{inner.Id} ({Canvas.Library.Definition(inner.Type).Title})",
                IsChecked = info.Panel?.Contains(inner.Id) ?? false, IsEnabled = editing,
            };
            check.IsCheckedChanged += (_, _) =>
            {
                FinishedBoard.ShowPart(inner.Id, true == check.IsChecked);
                OnEdited();
                if (true == check.IsChecked) ShowingFinishedBoard = true; // where it is to be put
            };
            PropertiesPanel.Children.Add(check);
        }
    }

    private static string PlaceText(GridPoint? place) => place is { } at ? $"{at.X}, {at.Y}" : "";

    /// <summary>A place from text such as "3, 6"; null if it is not one.</summary>
    private static GridPoint? ParsePlace(string? text)
    {
        var numbers = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        return 2 == numbers.Length && int.TryParse(numbers[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(numbers[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y) ? new GridPoint(x, y) : null;
    }

    /// <summary>The type of the microcontroller that runs a part's program: its own, or that of a packaged board's microcontroller which
    /// takes the programs.</summary>
    private string ProgramType(PartInstance part)
    {
        var design = Canvas.Project.Packages?.FirstOrDefault(other => part.Type == other.Package?.Type);
        return design?.Package?.Programmable is { } id && design.TryPart(id) is { } inner ? inner.Type : part.Type;
    }

    /// <summary>A text box for one of the part's settings, applied when it loses focus (or on Enter, on one line).</summary>
    private void TextSetting(string label, string text, bool editing, bool multiline, Action<string> apply)
    {
        var box = new TextBox
        {
            Text = text, IsEnabled = editing, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        void Apply()
        {
            if ((box.Text ?? "") != text)
            {
                text = (box.Text ?? "").Trim();
                ChangePart(() => apply(text));
            }
        }
        box.LostFocus += (_, _) => Apply();
        box.KeyDown += (_, e) =>
        {
            if (Key.Enter == e.Key && !multiline)
            {
                Apply();
            }
        };
        Field(label, box);
    }

    /// <summary>Changes the part's settings as an edit; <paramref name="refresh"/> rebuilds the properties.</summary>
    private void ChangePart(Action change, bool refresh = false)
    {
        change();
        OnEdited();
        if (refresh)
        {
            ShowProperties();
        }
    }

    /// <summary>The files that come with a part: each can be saved; with <paramref name="own"/>, attached and
    /// removed.</summary>
    private void FileList(PackageInfo info, bool editing, bool own)
    {
        PropertiesPanel.Children.Add(new TextBlock { Text = "Files", FontWeight = FontWeight.SemiBold });
        if (own)
        {
            Note("Files that come with the part for others to learn from and build on: its source, a sketch, notes.");
        }
        foreach (var file in info.Files ?? [])
        {
            var save = new Button { Content = "Save a copy..." };
            save.Click += async (_, _) => await SaveAttachedFile(file);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(new TextBlock
            {
                Text = $"{file.Name} ({SizeText(file)})", VerticalAlignment = VerticalAlignment.Center, MaxWidth = 140,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(save);
            if (own)
            {
                var remove = new Button { Content = "×", IsEnabled = editing };
                remove.Click += (_, _) => ChangePart(() =>
                {
                    info.Files!.Remove(file);
                    if (0 == info.Files.Count)
                    {
                        info.Files = null;
                    }
                }, true);
                row.Children.Add(remove);
            }
            PropertiesPanel.Children.Add(row);
        }
        if (null == info.Files && !own)
        {
            Note("No files come with it.");
        }
        if (own)
        {
            var attach = new Button { Content = "Attach files...", IsEnabled = editing };
            attach.Click += async (_, _) => await AttachFiles(info);
            PropertiesPanel.Children.Add(attach);
        }
    }

    private static string SizeText(PackageFile file)
    {
        long bytes = file.Content.Length / 4 * 3;
        return bytes switch
        {
            >= 1 << 20 => $"{bytes / (double)(1 << 20):0.#} MB",
            >= 1 << 10 => $"{bytes / 1024.0:0.#} kB",
            _ => $"{bytes} bytes",
        };
    }

    private async Task AttachFiles(PackageInfo info)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (null == storage)
        {
            return;
        }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Attach files to the part", AllowMultiple = true,
        });
        foreach (var file in files)
        {
            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            AttachFile(info, file.Name, memory.ToArray());
        }
    }

    /// <summary>Attaches a file to the part, replacing one of the same name.</summary>
    public void AttachFile(PackageInfo info, string name, byte[] content) => ChangePart(() =>
    {
        info.Files ??= [];
        info.Files.RemoveAll(file => name == file.Name);
        info.Files.Add(new PackageFile { Name = name, Content = Convert.ToBase64String(content) });
    }, true);

    private async Task SaveAttachedFile(PackageFile file)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (null == storage)
        {
            return;
        }
        var target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Save a copy of {file.Name}", SuggestedFileName = file.Name,
        });
        if (null == target)
        {
            return;
        }
        try
        {
            await using var stream = await target.OpenWriteAsync();
            stream.SetLength(0);
            byte[] content = Convert.FromBase64String(file.Content);
            await stream.WriteAsync(content);
            StatusText.Text = $"Saved {target.Name}.";
        }
        catch (Exception exception) when (exception is IOException or FormatException)
        {
            Message($"Could not save {file.Name}: {exception.Message}");
        }
    }

    /// <summary>A placed packaged part: what it is, its pins, its files, its design, and an update when My parts has
    /// a newer version.</summary>
    private void PlacedPartProperties(PartInstance part, bool editing)
    {
        var design = Canvas.Project.Packages?.FirstOrDefault(other => part.Type == other.Package?.Type);
        if (null == design)
        {
            Note("The design of this part is missing from the file.");
            return;
        }
        var info = design.Package!;
        Field("Version", new TextBlock { Text = info.Version.ToString(CultureInfo.InvariantCulture) });
        if (null != info.Author)
        {
            Field("Author", new TextBlock { Text = info.Author, TextWrapping = TextWrapping.Wrap });
        }
        if (null != info.Description)
        {
            Field("Description", new TextBlock { Text = info.Description, TextWrapping = TextWrapping.Wrap });
        }
        FileList(info, editing, false);
        foreach (var card in design.Parts.Where(inner => "microsd" == inner.Type && true == info.Panel?.Contains(inner.Id)))
        {
            PropertiesPanel.Children.Add(new TextBlock { Text = "microSD card", FontWeight = FontWeight.SemiBold });
            CardProperties(new PartInstance { Id = $"{part.Id}/{card.Id}", Type = card.Type, X = 0, Y = 0 }, editing);
        }
        Field("Pins", new TextBlock
        {
            Text = string.Join("\n", info.Pins.Select(pin => $"{pin.Name}: {pin.Net}")), TextWrapping = TextWrapping.Wrap,
        });
        if (null != info.Programmable)
        {
            Field("Program", new TextBlock
            {
                Text = programNames.TryGetValue(part.Id, out string? program) ? program : "No program", TextWrapping = TextWrapping.Wrap,
            });
            var load = new Button { Content = "Load program..." };
            load.Click += OnLoadProgram;
            PropertiesPanel.Children.Add(load);
        }
        var open = new Button { Content = "Open its design" };
        open.Click += (_, _) => OpenPartDesign(design);
        PropertiesPanel.Children.Add(open);
        Note("Its design opens in a window of its own, to study or change; Add this part to My parts there keeps " +
            "the change for new placements.");
        if (myParts.FirstOrDefault(other => part.Type == other.Package!.Type) is { } stored &&
            stored.ToJson() != design.ToJson())
        {
            string which = stored.Package!.Version != info.Version ? $"version {stored.Package.Version}" : "the changed one";
            var update = new Button { Content = $"Use {which} from My parts", IsEnabled = editing };
            update.Click += (_, _) => UsePartVersion(stored);
            PropertiesPanel.Children.Add(update);
        }
    }

    /// <summary>Replaces the design that a part type's placed parts run with <paramref name="design"/>.</summary>
    public void UsePartVersion(Project design)
    {
        var packages = Canvas.Project.Packages ??= [];
        packages.RemoveAll(other => other.Package?.Type == design.Package!.Type);
        packages.Add(Project.FromJson(design.ToJson()));
        PartPackages.Register(Canvas.Library, Canvas.Project);
        Drawing.PartArt.Remember(Canvas.Project);
        OnEdited();
        Canvas.InvalidateVisual();
        ShowProperties();
    }
}
