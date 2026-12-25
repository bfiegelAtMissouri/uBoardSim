// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components.Storage;

namespace UBoardSim.App;

/// <summary>A design's microSD cards in the computer, as in its card reader: while the design is stopped, files go to a card
/// and come from it.</summary>
public partial class MainView
{
    private FatVolume CardOf(PartInstance part)
    {
        byte[] image = memories.TryGetValue(part.Id, out var card) && part.Type == card.PartType ? card.Bytes : CircuitSimulation.NewCard();
        memories[part.Id] = new BoardMemory(part.Type, image);
        return new FatVolume(image, 0, image.Length);
    }

    /// <summary>The files on a microSD card, by path.</summary>
    public IReadOnlyList<string> CardFiles(PartInstance part) =>
        [.. CardOf(part).ListAll().Where(file => !file.Entry.IsDirectory).Select(file => file.Path)];

    /// <summary>Puts a file on a microSD card, in place of one of that name; a full card takes none.</summary>
    public void AddToCard(PartInstance part, string name, byte[] bytes)
    {
        try
        {
            CardOf(part).WriteAllBytes(name, bytes);
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or ArgumentException)
        {
            Message($"{part.Id}: {name} was not put on the card: {failure.Message}");
        }
    }

    /// <summary>Copies a microSD card's files to a new folder in <paramref name="folder"/>, and returns it.</summary>
    public string CopyCard(PartInstance part, string folder)
    {
        string target = Path.Combine(folder, $"{part.Id} card");
        for (int number = 2; Directory.Exists(target) || File.Exists(target); ++number) target = Path.Combine(folder, $"{part.Id} card {number}");
        Directory.CreateDirectory(target);
        var card = CardOf(part);
        foreach (string path in CardFiles(part))
        {
            string local = Path.GetFullPath(Path.Combine(target, path));
            if (!local.StartsWith(Path.GetFullPath(target) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.WriteAllBytes(local, card.ReadAllBytes(path));
        }
        return target;
    }

    private void CardProperties(PartInstance part, bool editing)
    {
        if (!editing)
        {
            Note("Stop the design to copy files to the card or from it.");
            return;
        }
        var files = CardFiles(part);
        const int Shown = 12;
        Field("Files on the card", new TextBlock
        {
            Text = 0 == files.Count ? "None" : string.Join('\n', files.Take(Shown)) + (Shown < files.Count ? $"\nand {files.Count - Shown} more" : ""),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var add = new Button { Content = "Add files..." };
        add.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            foreach (var file in await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Add files to the card", AllowMultiple = true }))
            {
                await using var stream = await file.OpenReadAsync();
                using var bytes = new MemoryStream();
                await stream.CopyToAsync(bytes);
                if (null == runner) AddToCard(part, file.Name, bytes.ToArray());
            }
            ShowProperties();
        };
        PropertiesPanel.Children.Add(add);
        if (!OperatingSystem.IsBrowser() && 0 < files.Count)
        {
            var copy = new Button { Content = "Copy its files to the computer..." };
            copy.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
                var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where to put the card's files" });
                if (0 == picked.Count || picked[0].TryGetLocalPath() is not { } folder || null != runner) return;
                try
                {
                    Message($"{part.Id}: the card's files are in {CopyCard(part, folder)}.");
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Message($"{part.Id}: the card's files could not be copied: {failure.Message}");
                }
            };
            PropertiesPanel.Children.Add(copy);
        }
        Note("The card keeps its files from one run to the next, until the design is closed.");
    }
}
