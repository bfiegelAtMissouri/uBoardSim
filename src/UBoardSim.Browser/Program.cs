// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Web;
using Avalonia;
using Avalonia.Browser;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using UBoardSim.App;
using UBoardSim.Circuit;

[assembly: SupportedOSPlatform("browser")]

namespace UBoardSim.Browser;

/// <summary>
/// The browser version. The page's address can open a project and load a program, so a link can hand out a design:
/// ?project=URL opens a project file, ?example=tic-tac-toe opens that example (or another of the examples by its file
/// name, such as lab2-binary-counter), ?hex=URL (or a .S file) loads the board's program, and &amp;run=1 runs the design.
/// URLs may be relative to the page.
/// </summary>
internal static class Program
{
    private static async Task Main(string[] args)
    {
        // The store first: CrashLog.Start reads the report of a crash that ended the last visit from it.
        UBoardSim.Reporting.WorkKeeping.Store = new UBoardSim.Reporting.BrowserWorkStore("uBoardSim");
        UBoardSim.Reporting.CrashLog.Start("uBoardSim");
        MainView.ComputerSound = new BrowserSound();
        MainView.ComputerCameras = new BrowserCamera();
        (DeviceChoices.Load, DeviceChoices.Save) = (BrowserDevices.LoadChoices, BrowserDevices.SaveChoices);
        await AppBuilder.Configure<UBoardSim.App.App>()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "avares://Avalonia.Fonts.Inter/Assets#Inter" })
            .StartBrowserAppAsync("out");
        try
        {
            await OpenFromAddress();
        }
        catch (Exception exception) when (exception is HttpRequestException or FormatException or JsonException or IOException)
        {
            Console.WriteLine($"uBoardSim: could not open the design in the address: {exception.Message}");
        }
    }

    private static async Task OpenFromAddress()
    {
        var location = JSHost.GlobalThis.GetPropertyAsJSObject("location")!;
        string page = location.GetPropertyAsString("href")!;
        var query = HttpUtility.ParseQueryString(location.GetPropertyAsString("search") ?? "");
        if (Avalonia.Application.Current?.ApplicationLifetime is not ISingleViewApplicationLifetime { MainView: MainView view })
        {
            return;
        }
        using var http = new HttpClient { BaseAddress = new Uri(page) };
        if (query["project"] is { } projectUrl)
        {
            string json = await http.GetStringAsync(projectUrl);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                view.Show(Project.FromJson(json), Path.GetFileName(new Uri(http.BaseAddress, projectUrl).LocalPath), null);
                view.OpenedFromAddress();
            });
        }
        else if (query["example"] is { } example && MainView.Examples.Any(entry => example == entry.Name))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                view.OpenExample(example);
                view.OpenedFromAddress();
            });
        }
        else if (null == query["hex"])
        {
            return; // the last visit's design does not start by itself
        }
        bool ready = true;
        if (query["hex"] is { } programUrl)
        {
            string text = await http.GetStringAsync(programUrl);
            string name = Path.GetFileName(new Uri(http.BaseAddress, programUrl).LocalPath);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var board = view.Board.Project.Parts.FirstOrDefault(part =>
                    part.Type.StartsWith("arduino", StringComparison.Ordinal));
                ready = null != board && view.SetProgram(board, name, text, null);
                if (null != query["project"] || null != query["example"]) view.OpenedFromAddress();
            });
        }
        if (ready && "1" == query["run"])
        {
            await Dispatcher.UIThread.InvokeAsync(view.Run);
        }
    }
}
