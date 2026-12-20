// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Threading;
using UBoardSim.Ucsim.App.ViewModels;

namespace UBoardSim.Ucsim.App;

/// <summary>
/// Keeps the program in a work store between visits (the browser version): opens the program kept from the last visit,
/// then keeps the source and its file name as they change.
/// </summary>
public sealed class SourceKeeper(MainViewModel vm, IWorkStore store)
{
    private string? kept;
    private bool refused;
    private DispatcherTimer? timer;

    /// <summary>Opens the kept program, if there is one, and keeps the program every <see cref="WorkKeeping.Interval"/>.</summary>
    public void Start()
    {
        if (store.Load() is { } work)
        {
            vm.LoadSource(work.Text, work.FileName);
            vm.ShowMessage($"Your program from your last visit ({work.FileName}) is open again; this browser keeps it as " +
                "you work. Save keeps a copy on your computer, and New starts over.", false);
            kept = work.FileName + "\n" + work.Text;
        }
        timer = new DispatcherTimer { Interval = WorkKeeping.Interval };
        timer.Tick += (_, _) => Keep();
        timer.Start();
    }

    /// <summary>Keeps the program when it has changed since it was last kept.</summary>
    public void Keep()
    {
        string now = vm.FileName + "\n" + vm.SourceText;
        if (now == kept) return;
        if (store.Save(vm.SourceText, vm.FileName))
        {
            kept = now;
            refused = false;
        }
        else if (!refused)
        {
            refused = true;
            vm.ShowMessage("This browser would not keep the program (its storage is full or blocked); use Save to keep a copy.", true);
        }
    }
}
