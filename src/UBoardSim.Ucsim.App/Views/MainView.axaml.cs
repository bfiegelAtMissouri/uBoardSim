// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using UBoardSim.Ucsim.App.ViewModels;
using UBoardSim.Ucsim.ObjectFiles;

namespace UBoardSim.Ucsim.App.Views;

public partial class MainView : UserControl
{
    private static readonly FilePickerFileType AsmFiles = new("Assembly source (*.asm, *.S)") { Patterns = ["*.asm", "*.ASM", "*.S", "*.s"] };
    private static readonly FilePickerFileType ProgramFiles = new("Assembly source and programs (*.asm, *.S, *.hex, *.s19)")
    {
        Patterns = [.. AsmFiles.Patterns!, .. ObjectFile.Patterns, .. ObjectFile.Patterns.Select(pattern => pattern.ToUpperInvariant())],
    };
    private static readonly FilePickerFileType ListingFiles = new("Listing (*.lst)") { Patterns = ["*.lst"] };
    private static readonly FilePickerFileType ExerciseFiles = new("Exercise file (*.json)") { Patterns = ["*.json"], MimeTypes = ["application/json"] };
    private static readonly FilePickerFileType AllFiles = new("All files") { Patterns = ["*"] };

    private MainViewModel? subscribed;

    /// <summary>The source file opened or saved last, so Save can write it again without a picker.</summary>
    private IStorageFile? sourceFile
    {
        get;
        set
        {
            field = value;
            if (null != Vm) Vm.SourceFolder = Path.GetDirectoryName(value?.TryGetLocalPath());
        }
    }

    public MainView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (null != subscribed)
            {
                subscribed.ScrollToRowRequested -= ScrollToRow;
                subscribed.PropertyChanged -= OnViewModelPropertyChanged;
            }
            subscribed = DataContext as MainViewModel;
            if (null != subscribed)
            {
                subscribed.ScrollToRowRequested += ScrollToRow;
                subscribed.PropertyChanged += OnViewModelPropertyChanged;
                ShowSourceText(subscribed.SourceText);
                ApplyWhitespace(subscribed.ShowWhitespace);
                ApplyTabWidth(subscribed.TabWidth);
            }
        };
        // The Source editor: line numbers, tabs kept as tabs (they separate the columns), and syntax coloring.
        SourceEditor.Options.ConvertTabsToSpaces = false;
        tabStops = new TabStopGenerator(SourceEditor.TextArea.TextView);
        SourceEditor.Options.IndentationSize = tabStops.TabSize;
        SourceEditor.TextArea.TextView.ElementGenerators.Insert(0, tabStops);
        SourceEditor.Options.EnableHyperlinks = false;
        SourceEditor.Options.EnableEmailHyperlinks = false;
        highlighter = new SourceHighlighter(SourceEditor, () => Vm?.Processor ?? FallbackProcessor);
        SourceEditor.TextChanged += (_, _) =>
        {
            if (null != Vm && SourceEditor.Text != Vm.SourceText) Vm.SourceText = SourceEditor.Text;
        };
        // On the window and tunneling, so the shortcuts work wherever the focus is (except Space and Ctrl+A while typing), and when nothing
        // has it: Assemble hides the Source editor, which loses the focus with it.
        TopLevel? shortcutRoot = null;
        AttachedToVisualTree += (_, _) =>
        {
            shortcutRoot = TopLevel.GetTopLevel(this);
            shortcutRoot?.AddHandler(KeyDownEvent, OnShortcutKeyDown, RoutingStrategies.Tunnel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            shortcutRoot?.RemoveHandler(KeyDownEvent, OnShortcutKeyDown);
            shortcutRoot = null;
        };
        SizeChanged += (_, e) => ApplyLayout(e.NewSize);
        // Files opened from Explorer or Finder (see SimulatorApp.RequestOpen) wait until the view can reach storage.
        InitSections();
        Loaded += (_, _) => SimulatorApp.SetFileOpener(path => Dispatcher.UIThread.InvokeAsync(() => OpenExternalFileAsync(path)));
    }

    /// <summary>The processor the Source editor's coloring uses before the view has its view model.</summary>
    private static readonly UBoardSim.Ucsim.Processors.IProcessor FallbackProcessor =
        UBoardSim.Ucsim.Processors.ProcessorCatalog.Create(UBoardSim.Ucsim.Processors.ProcessorCatalog.DefaultId)!;

    // ------------------------------------------------------------------ panels and columns

    /// <summary>The key of the Program panel (Source, List View, Help, Check Exercise).</summary>
    private const string CodeKey = "Code";

    /// <summary>The columns of panels, left to right and top to bottom, as uCSim first shows them.</summary>
    private static readonly string[][] DefaultColumns =
    [
        ["Cpu", "Watch", "Stack"],
        [CodeKey],
        ["Peripherals", "Memory", "Cache", "Scope", "Serial", "MemoryMap", "Converter"],
    ];

    /// <summary>The panels expanded the first time uCSim runs; the others start collapsed.</summary>
    private static readonly string[] DefaultExpandedSections = [CodeKey, "Cpu", "Watch", "Stack", "Peripherals", "Memory", "Cache"];

    /// <summary>The width of a new column of panels, and the space between columns (where the divider is).</summary>
    private const double DefaultColumnWidth = 432, ColumnGap = 8;

    private Dictionary<string, Expander> sections = new();

    /// <summary>The panels in each column, left to right, each column top to bottom. A column is never empty.</summary>
    private readonly List<List<string>> columns = new();

    /// <summary>The width of each column (null: the default). The column with the Program panel takes the rest of the
    /// window, so its entry is not used.</summary>
    private readonly List<double?> columnWidths = new();

    /// <summary>The Program panel's height when other panels share its column below it (null: 60% of the column).</summary>
    private double? codeHeight;

    /// <summary>True on a phone-sized screen, where all panels are shown in one column and cannot be moved.</summary>
    private bool narrowLayout;

    /// <summary>Puts the panels in the saved columns and order, expands the saved ones, and saves whenever they change.</summary>
    private void InitSections()
    {
        sections = SectionHolder.Children.OfType<Expander>().ToDictionary(x => (string)x.Tag!);
        SectionHolder.Children.Clear();
        MainColumns.Children.Remove(SectionHolder);
        var settings = SimulatorApp.Settings;
        LoadColumns(settings.PanelColumns, settings.PanelColumnWidths);
        codeHeight = settings.CodePanelHeight is > 50 ? settings.CodePanelHeight : null;
        var expanded = settings.ExpandedSections?.ToList() ?? DefaultExpandedSections.ToList();
        if (null == settings.PanelColumns && !expanded.Contains(CodeKey)) expanded.Add(CodeKey);   // settings from before the Program panel
        foreach (var (key, section) in sections)
        {
            section.IsExpanded = expanded.Contains(key);
            section.PropertyChanged += (_, e) =>
            {
                if (Expander.IsExpandedProperty != e.Property) return;
                if (key == CodeKey) BuildLayout();          // the Program panel's row changes between filling and its title only
                SaveSections();
            };
        }
        BuildLayout();
    }

    /// <summary>Sets the columns from the saved layout. Panels it does not list (a newer uCSim's, or every panel when
    /// nothing was saved) go to their default column.</summary>
    private void LoadColumns(List<List<string>>? saved, List<double>? widths)
    {
        columns.Clear();
        columnWidths.Clear();
        var placed = new HashSet<string>();
        if (null != saved)
        {
            foreach (var column in saved)
            {
                var keys = column.Where(k => sections.ContainsKey(k) && placed.Add(k)).ToList();
                if (0 == keys.Count) continue;
                columnWidths.Add(null != widths && columns.Count < widths.Count && 50 < widths[columns.Count] ? widths[columns.Count] : null);
                columns.Add(keys);
            }
        }
        if (0 == columns.Count)
        {
            foreach (var column in DefaultColumns)
            {
                columns.Add(column.Where(sections.ContainsKey).ToList());
                columnWidths.Add(null);
            }
            placed.UnionWith(columns.SelectMany(c => c));
        }
        foreach (var key in sections.Keys.Where(k => !placed.Contains(k)))
        {
            int home = Array.FindIndex(DefaultColumns, c => c.Contains(key));
            columns[Math.Clamp(home, 0, columns.Count - 1)].Add(key);
        }
    }

    /// <summary>Builds the columns: a divider between neighbors, the Program panel's column taking the rest of the width,
    /// and in that column a divider below the Program panel when other panels follow it.</summary>
    private void BuildLayout()
    {
        foreach (var section in sections.Values) (section.Parent as Panel)?.Children.Remove(section);
        MainColumns.Children.Clear();
        MainColumns.ColumnDefinitions.Clear();
        var shown = narrowLayout ? [columns.SelectMany(c => c).ToList()] : columns;
        for (int i = 0; i < shown.Count; ++i)
        {
            if (0 < i)
            {
                MainColumns.ColumnDefinitions.Add(new ColumnDefinition(ColumnGap, GridUnitType.Pixel));
                var divider = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
                divider.DragCompleted += (_, _) => SaveColumnWidths();
                Grid.SetColumn(divider, 2 * i - 1);
                MainColumns.Children.Add(divider);
            }
            bool hasCode = shown[i].Contains(CodeKey);
            MainColumns.ColumnDefinitions.Add(hasCode || narrowLayout
                ? new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 200 }
                : new ColumnDefinition(columnWidths[i] ?? DefaultColumnWidth, GridUnitType.Pixel) { MinWidth = 120 });
            var content = BuildColumn(shown[i]);
            Grid.SetColumn(content, 2 * i);
            MainColumns.Children.Add(content);
        }
        FitColumns(MainColumns.Bounds.Width);
        foreach (var section in sections.Values)
            if (section.Header is Control header)
                foreach (var button in header.GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("move")))
                    button.IsVisible = !narrowLayout;
    }

    /// <summary>The narrowest the Program panel's column gets before the other columns are narrowed to fit.</summary>
    private const double MinimumCodeWidth = 360;

    /// <summary>
    /// Shows the fixed-width columns at their set widths when they fit beside the Program panel's column, and narrows
    /// them in proportion when they do not, so no column is cut off at the window's edge. The set widths are kept.
    /// </summary>
    private void FitColumns(double available)
    {
        if (narrowLayout || 0 >= available) return;
        var definitions = MainColumns.ColumnDefinitions;
        double fixedTotal = 0;
        for (int i = 0; i < columns.Count; ++i)
            if (!columns[i].Contains(CodeKey)) fixedTotal += Width(i);
        double room = available - ColumnGap * (columns.Count - 1) - MinimumCodeWidth;
        double scale = fixedTotal > room && 0 < fixedTotal ? Math.Max(0.3, room / fixedTotal) : 1;
        for (int i = 0; i < columns.Count && 2 * i < definitions.Count; ++i)
            if (!columns[i].Contains(CodeKey)) definitions[2 * i].Width = new GridLength(Math.Max(120, Width(i) * scale));

        double Width(int i) => (columnWidths[i] ?? DefaultColumnWidth) + (asciiWidenedColumn == i ? AsciiExtraWidth : 0);
    }

    private Control BuildColumn(List<string> keys)
    {
        int at = keys.IndexOf(CodeKey);
        if (0 > at) return PanelScroller(keys);
        var grid = new Grid();
        void AddRow(GridLength height, Control control)
        {
            Grid.SetRow(control, grid.RowDefinitions.Count);
            grid.RowDefinitions.Add(new RowDefinition(height));
            grid.Children.Add(control);
        }
        var above = keys.Take(at).ToList();
        var below = keys.Skip(at + 1).ToList();
        var code = sections[CodeKey];
        if (0 < above.Count) AddRow(GridLength.Auto, PanelScroller(above));
        bool divider = code.IsExpanded && 0 < below.Count;
        int codeRow = grid.RowDefinitions.Count;
        double height = codeHeight ?? Math.Max(300, (0 < MainColumns.Bounds.Height ? MainColumns.Bounds.Height : 700) * 0.6);
        AddRow(divider ? new GridLength(height, GridUnitType.Pixel) : code.IsExpanded ? new GridLength(1, GridUnitType.Star) : GridLength.Auto, code);
        if (divider)
        {
            var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = Brushes.Transparent };
            splitter.DragCompleted += (_, _) =>
            {
                codeHeight = grid.RowDefinitions[codeRow].ActualHeight;
                SaveSections();
            };
            AddRow(new GridLength(ColumnGap, GridUnitType.Pixel), splitter);
        }
        if (0 < below.Count) AddRow(new GridLength(1, GridUnitType.Star), PanelScroller(below));
        else if (!code.IsExpanded) AddRow(new GridLength(1, GridUnitType.Star), new Panel());
        return grid;
    }

    /// <summary>A scrolling column of panels. On a phone the panels keep their designed width and scroll sideways.</summary>
    private ScrollViewer PanelScroller(IEnumerable<string> keys)
    {
        var stack = new StackPanel { MinWidth = narrowLayout ? 460 : 0 };
        foreach (var key in keys) stack.Children.Add(sections[key]);
        return new ScrollViewer
        {
            Content = stack,
            HorizontalScrollBarVisibility = narrowLayout ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        };
    }

    private void SaveColumnWidths()
    {
        if (narrowLayout) return;
        for (int i = 0; i < columns.Count && 2 * i < MainColumns.ColumnDefinitions.Count; ++i)
        {
            var definition = MainColumns.ColumnDefinitions[2 * i];
            if (definition.Width.IsAbsolute) columnWidths[i] = definition.ActualWidth - (asciiWidenedColumn == i ? AsciiExtraWidth : 0);
        }
        SaveSections();
    }

    private void SaveSections()
    {
        var settings = SimulatorApp.Settings;
        settings.PanelColumns = columns.Select(c => c.ToList()).ToList();
        settings.PanelColumnWidths = columnWidths.Select(w => w ?? 0).ToList();
        settings.CodePanelHeight = codeHeight;
        settings.ExpandedSections = sections.Where(kv => kv.Value.IsExpanded).Select(kv => kv.Key).ToList();
        settings.Save();
    }

    /// <summary>The column and row of a panel button's panel.</summary>
    private (int Column, int Row, string Key)? Locate(object? sender)
    {
        if ((sender as Control)?.FindAncestorOfType<Expander>() is not { Tag: string key }) return null;
        int c = columns.FindIndex(col => col.Contains(key));
        return 0 > c ? null : (c, columns[c].IndexOf(key), key);
    }

    private void OnPanelUpClick(object? sender, RoutedEventArgs e) => MoveSection(sender, -1);

    private void OnPanelDownClick(object? sender, RoutedEventArgs e) => MoveSection(sender, +1);

    /// <summary>Moves the panel that holds the ▲ or ▼ button one place up or down in its column.</summary>
    private void MoveSection(object? sender, int step)
    {
        if (Locate(sender) is not var (c, r, _)) return;
        var column = columns[c];
        int to = r + step;
        if (0 > to || to >= column.Count) return;
        (column[r], column[to]) = (column[to], column[r]);
        BuildLayout();
        SaveSections();
    }

    private void OnPanelLeftClick(object? sender, RoutedEventArgs e) => MoveSectionAcross(sender, -1);

    private void OnPanelRightClick(object? sender, RoutedEventArgs e) => MoveSectionAcross(sender, +1);

    /// <summary>
    /// Moves the panel that holds the ◀ or ▶ button to the column on that side, at the same place from the top (or the
    /// bottom when that column is shorter). Past the outermost column it starts a new column; a column left empty
    /// disappears.
    /// </summary>
    private void MoveSectionAcross(object? sender, int step)
    {
        if (Locate(sender) is not var (c, r, key)) return;
        int to = c + step;
        if (0 > to)
        {
            columns.Insert(0, new List<string>());
            columnWidths.Insert(0, null);
            ++c;
            to = 0;
        }
        else if (to == columns.Count)
        {
            columns.Add(new List<string>());
            columnWidths.Add(null);
        }
        columns[c].RemoveAt(r);
        columns[to].Insert(Math.Min(r, columns[to].Count), key);
        if (0 == columns[c].Count)
        {
            columns.RemoveAt(c);
            columnWidths.RemoveAt(c);
        }
        asciiWidenedColumn = null;
        BuildLayout();
        SaveSections();
    }

    private void OnResetPanelsClick(object? sender, RoutedEventArgs e)
    {
        LoadColumns(null, null);
        codeHeight = null;
        asciiWidenedColumn = null;
        foreach (var (key, section) in sections) section.IsExpanded = DefaultExpandedSections.Contains(key);
        BuildLayout();
        SaveSections();
    }

    /// <summary>How much wider the Memory panel's column gets while it shows ASCII, and which column was widened.</summary>
    private const double AsciiExtraWidth = 130;

    private int? asciiWidenedColumn;

    /// <summary>Widens the Memory panel's column while it shows ASCII, so the characters fit, and narrows it again after.</summary>
    private void ApplyMemoryAscii(bool show)
    {
        if (narrowLayout) return;
        if (show)
        {
            int c = columns.FindIndex(col => col.Contains("Memory"));
            if (0 > c || columns[c].Contains(CodeKey) || null != asciiWidenedColumn) return;
            asciiWidenedColumn = c;
            FitColumns(MainColumns.Bounds.Width);
        }
        else if (null != asciiWidenedColumn)
        {
            asciiWidenedColumn = null;
            FitColumns(MainColumns.Bounds.Width);
        }
    }

    // ------------------------------------------------------------------ Settings page

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => SettingsOverlay.IsVisible = true;

    private void OnSettingsCloseClick(object? sender, RoutedEventArgs e) => CloseSettings();

    /// <summary>A click outside the page closes it.</summary>
    private void OnSettingsBackgroundPressed(object? sender, PointerPressedEventArgs e) => CloseSettings();

    /// <summary>Keeps a click on the page itself from reaching the background.</summary>
    private void OnSettingsPagePressed(object? sender, PointerPressedEventArgs e) => e.Handled = true;

    private void CloseSettings()
    {
        SettingsOverlay.IsVisible = false;
        Focus();
    }

    /// <summary>Below this width (phones, tablets in portrait) or height (phones in landscape) all panels are shown in
    /// one column.</summary>
    private const double NarrowWidth = 900, NarrowHeight = 600;

    /// <summary>
    /// Desktop and tablet: the panels in the columns the user arranged. Phone-sized screens: all panels in one column,
    /// with the toolbar scrolling sideways. (The desktop window is never narrower than 900.)
    /// </summary>
    private void ApplyLayout(Size size)
    {
        bool narrow = size.Width < NarrowWidth || size.Height < NarrowHeight;
        // The instruction and cycle counters go below the status text when the status bar is too narrow for both.
        bool countersBelow = 600 > size.Width;
        Grid.SetColumn(CountersBlock, countersBelow ? 0 : 1);
        Grid.SetRow(CountersBlock, countersBelow ? 1 : 0);
        CountersBlock.Margin = countersBelow ? new Thickness(0, 2, 0, 0) : new Thickness(12, 0, 0, 0);
        if (narrow == narrowLayout) { FitColumns(size.Width - 16); return; }
        narrowLayout = narrow;
        asciiWidenedColumn = null;
        MainTabs.Classes.Set("compact", narrow);
        MainTabs.Classes.Set("medium", !narrow);
        ToolbarScroll.HorizontalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        ToolbarRows.Orientation = narrow ? Avalonia.Layout.Orientation.Horizontal : Avalonia.Layout.Orientation.Vertical;
        BuildLayout();
    }

    /// <summary>
    /// Wookie's shortcuts: F10 Start/Stop, Space or F11 Step, F1 smaller and F2 larger text, Ctrl+N new, Ctrl+L load, Ctrl+S save, Ctrl+A save as, Ctrl+P or
    /// Ctrl+T save the listing (uCSim's replacement for printing). uCSim also keeps F5 (Run/Stop), F7 (Assemble),
    /// and Ctrl+Shift+S (save as). In a text box, Space and Ctrl+A keep their usual meaning.
    /// </summary>
    private void OnShortcutKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (DialogOverlay.IsVisible)
        {
            // While the message box is open, only its keys work.
            if (e.Key is Key.Enter or Key.Y) CloseDialog(true);
            else if (e.Key is Key.Escape or Key.N) CloseDialog(false);
            e.Handled = e.Key is not Key.Tab;
            return;
        }
        if (SettingsOverlay.IsVisible)
        {
            // While Settings is open, Escape closes it and every other key goes to its controls.
            if (Key.Escape == e.Key)
            {
                CloseSettings();
                e.Handled = true;
            }
            return;
        }
        bool typing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox or AvaloniaEdit.Editing.TextArea;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        void Run(System.Windows.Input.ICommand command)
        {
            if (command.CanExecute(null)) command.Execute(null);
            e.Handled = true;
        }
        switch (e.Key)
        {
            case Key.F10 when e.KeyModifiers == KeyModifiers.None: Run(vm.RunStopCommand); break;
            case Key.F11 when e.KeyModifiers == KeyModifiers.None: Run(vm.StepCommand); break;
            case Key.F11 when e.KeyModifiers == KeyModifiers.Shift: Run(vm.StepBackCommand); break;
            case Key.F1 when e.KeyModifiers == KeyModifiers.None: Run(vm.SmallerFontCommand); break;
            case Key.F2 when e.KeyModifiers == KeyModifiers.None: Run(vm.LargerFontCommand); break;
            case Key.Space when e.KeyModifiers == KeyModifiers.None && !typing: Run(vm.StepCommand); break;
            case Key.L when ctrl: e.Handled = true; OnOpenClick(this, new RoutedEventArgs()); break;
            case Key.N when ctrl: e.Handled = true; OnNewClick(this, new RoutedEventArgs()); break;
            case Key.X when ctrl && !typing && TopLevel.GetTopLevel(this) is Window window:
                e.Handled = true;
                window.Close();                                     // Exit (desktop only; Ctrl+X in a text box is Cut)
                break;
            case Key.S when ctrl && shift: e.Handled = true; OnSaveAsClick(this, new RoutedEventArgs()); break;
            case Key.S when ctrl: e.Handled = true; OnSaveClick(this, new RoutedEventArgs()); break;
            case Key.A when ctrl && !typing: e.Handled = true; OnSaveAsClick(this, new RoutedEventArgs()); break;
            case Key.P or Key.T when ctrl && vm.HasProgram: e.Handled = true; OnSaveListingClick(this, new RoutedEventArgs()); break;
        }
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>Colors the Source editor and marks the lines with errors and warnings.</summary>
    private readonly SourceHighlighter highlighter;

    /// <summary>Puts the view model's source into the editor (after Open, New, or Recent).</summary>
    private void ShowSourceText(string text)
    {
        if (SourceEditor.Text == text) return;
        SourceEditor.Text = text;
        SourceEditor.ScrollToHome();
        highlighter.Analyze();
    }

    private readonly TabStopGenerator tabStops;

    private void ApplyWhitespace(bool show)
    {
        tabStops.Show = show;                       // the tab-stop element draws the tab arrows
        SourceEditor.Options.ShowTabs = false;
        SourceEditor.Options.ShowSpaces = show;
        SourceEditor.TextArea.TextView.Redraw();
    }

    private void ApplyTabWidth(int width)
    {
        tabStops.TabSize = width;
        SourceEditor.Options.IndentationSize = width;
        SourceEditor.TextArea.TextView.Redraw();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (null == Vm) return;
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.SourceText):
                ShowSourceText(Vm.SourceText);
                return;
            case nameof(MainViewModel.ShowWhitespace):
                ApplyWhitespace(Vm.ShowWhitespace);
                return;
            case nameof(MainViewModel.TabWidth):
                ApplyTabWidth(Vm.TabWidth);
                return;
            case nameof(MainViewModel.StrictSyntax):
            case nameof(MainViewModel.BehaviorIndex):
            case nameof(MainViewModel.Processor):
                highlighter.Analyze();          // the coloring follows the assembler settings
                return;
        }
        if (e.PropertyName == nameof(MainViewModel.ShowMemoryAscii)) ApplyMemoryAscii(Vm.ShowMemoryAscii);
    }

    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    private void ScrollToRow(ListingRowViewModel row)
    {
        // Containers exist only after layout, so defer until the List View has been arranged.
        Dispatcher.UIThread.Post(() =>
        {
            if (null == Vm) return;
            int index = Vm.Listing.IndexOf(row);
            if (0 <= index) ListingItems.ContainerFromIndex(index)?.BringIntoView();
        }, DispatcherPriority.Background);
    }

    /// <summary>Puts a double-clicked byte's address and value into the boxes under the memory, ready to type the new value.</summary>
    private void OnMemoryCellDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: MemoryCellViewModel cell } || Vm is not { } vm || !vm.ChooseMemoryCell(cell)) return;
        e.Handled = true;
        PokeValueBox.Focus();
        PokeValueBox.SelectAll();
    }

    /// <summary>Enter in the value's box does what Set does.</summary>
    private void OnPokeValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (Key.Enter != e.Key || Vm is not { } vm) return;
        vm.PokeCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>Sets or deletes a breakpoint after asking, as Wookie does.</summary>
    private async void OnListingRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: ListingRowViewModel row } || Vm is not { } vm) return;
        if (row.MessageLine is int line) { ShowSourceLine(line); return; }
        if (vm.BreakpointQuestion(row) is { } question && await AskAsync(question)) vm.ToggleBreakpoint(row);
    }

    /// <summary>Switches to the Source tab and selects a line (1-based), so an error can be fixed where it is.</summary>
    private void ShowSourceLine(int lineNumber)
    {
        if (null == Vm) return;
        var document = SourceEditor.Document;
        if (1 > lineNumber || lineNumber > document.LineCount) return;
        var line = document.GetLineByNumber(lineNumber);   // the editor counts CR LF, LF, and CR line ends as the assembler does
        Vm.SelectedTab = 0;
        // After the tab switch, so the editor is visible and can scroll to the line.
        Dispatcher.UIThread.Post(() =>
        {
            SourceEditor.Focus();
            SourceEditor.TextArea.Caret.Offset = line.Offset;
            SourceEditor.Select(line.Offset, line.Length);
            SourceEditor.ScrollToLine(lineNumber);
        }, DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------------ message box

    private TaskCompletionSource<bool>? dialogAnswer;

    /// <summary>The control that had the keyboard focus before the message box opened; it gets it back after.</summary>
    private IInputElement? focusBeforeDialog;

    /// <summary>Asks a Yes/No question; true for Yes.</summary>
    private Task<bool> AskAsync(string question) => ShowDialog(question, yesNo: true);

    /// <summary>Shows a message with an OK button.</summary>
    private Task ShowMessageBoxAsync(string message, bool reportButton = false) => ShowDialog(message, yesNo: false, reportButton);

    private Task<bool> ShowDialog(string text, bool yesNo, bool reportButton = false)
    {
        DialogReport.IsVisible = reportButton;
        dialogAnswer?.TrySetResult(false);
        dialogAnswer = new TaskCompletionSource<bool>();
        DialogText.Text = text;
        DialogYes.Content = yesNo ? "Yes" : "OK";
        DialogNo.IsVisible = yesNo;
        focusBeforeDialog ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        DialogOverlay.IsVisible = true;
        DialogYes.Focus();
        return dialogAnswer.Task;
    }

    private void CloseDialog(bool answer)
    {
        DialogOverlay.IsVisible = false;
        if (focusBeforeDialog is InputElement { IsEffectivelyVisible: true } previous) previous.Focus();
        else Focus();
        focusBeforeDialog = null;
        dialogAnswer?.TrySetResult(answer);
        dialogAnswer = null;
    }

    private void OnDialogYesClick(object? sender, RoutedEventArgs e) => CloseDialog(true);

    private void OnDialogNoClick(object? sender, RoutedEventArgs e) => CloseDialog(false);

    private async void OnAboutClick(object? sender, RoutedEventArgs e) => await ShowMessageBoxAsync(Vm?.AboutText ?? "", reportButton: true);

    private async void OnDialogReportClick(object? sender, RoutedEventArgs e) => await CrashReportPanel.ReportProblemAsync(this);

    // ------------------------------------------------------------------ recent files

    /// <summary>Keeps a source file in the recent-files list, when it has a path (not in the browser or on Android).</summary>
    private static void RememberRecent(IStorageFile file)
    {
        if (file.TryGetLocalPath() is { } path) SimulatorApp.Settings.AddRecentFile(path);
    }

    /// <summary>Shows the recent files under the Recent button.</summary>
    private void OnRecentClick(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        var recent = SimulatorApp.Settings.RecentFiles;
        if (0 == recent.Count)
            menu.Items.Add(new MenuItem { Header = "(no recent files)", IsEnabled = false });
        for (int k = 0; k < recent.Count; ++k)
        {
            string path = recent[k];
            var item = new MenuItem { Header = $"_{k + 1} {Path.GetFileName(path)}" };
            ToolTip.SetTip(item, path);
            item.Click += async (_, _) => await OpenRecentAsync(path);
            menu.Items.Add(item);
        }
        menu.ShowAt(RecentButton);
    }

    private Task OpenRecentAsync(string path) => OpenPathAsync(path, fromRecent: true);

    /// <summary>Opens a file from Explorer or Finder. Asks first when the editor has changes that were not saved.</summary>
    private async Task OpenExternalFileAsync(string path)
    {
        if (null == Vm) return;
        if (Vm.HasUnsavedChanges &&
            !await AskAsync($"Your changes to {Vm.FileName} have not been saved. Open {Path.GetFileName(path)} anyway?"))
            return;
        await OpenPathAsync(path, fromRecent: false);
    }

    /// <summary>Opens a source file by its path (the recent files, and files opened from Explorer or Finder).</summary>
    private async Task OpenPathAsync(string path, bool fromRecent)
    {
        if (Storage is not { } storage || null == Vm) return;
        IStorageFile? file = null;
        try
        {
            file = await storage.TryGetFileFromPathAsync(path);
        }
        catch (Exception) { }
        if (null == file)
        {
            if (fromRecent)
            {
                SimulatorApp.Settings.RemoveRecentFile(path);
                Vm.ShowMessage($"{path} was not found; it was removed from the recent files.", true);
            }
            else Vm.ShowMessage($"{path} could not be opened.", true);
            return;
        }
        await OpenFileAsync(file);
    }

    /// <summary>Shows a file in the editor. Save never writes over a .hex or .s19 file with the source made from it.</summary>
    private async Task OpenFileAsync(IStorageFile file)
    {
        if (null == Vm) return;
        await using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream);
        if (!Vm.OpenText(await reader.ReadToEndAsync(), file.Name)) return;
        sourceFile = ObjectFile.IsNamed(file.Name) ? null : file;
        RememberRecent(file);
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        if (Storage is not { CanOpen: true } storage || null == Vm) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open assembly source or a program",
            AllowMultiple = false,
            FileTypeFilter = [ProgramFiles, AllFiles],
        });
        if (0 < files.Count) await OpenFileAsync(files[0]);
    }

    private async void OnOpenExerciseFileClick(object? sender, RoutedEventArgs e)
    {
        if (Storage is not { CanOpen: true } storage || null == Vm) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open exercise file",
            AllowMultiple = false,
            FileTypeFilter = [ExerciseFiles, AllFiles],
        });
        if (0 == files.Count) return;
        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        Vm.ExerciseCheck.LoadFile(await reader.ReadToEndAsync(), files[0].Name);
    }

    private static readonly FilePickerFileType ZipFiles = new("Zip archive (*.zip)") { Patterns = ["*.zip"], MimeTypes = ["application/zip"] };
    private static readonly FilePickerFileType CsvFiles = new("CSV (*.csv)") { Patterns = ["*.csv"], MimeTypes = ["text/csv"] };

    private static async Task<byte[]> ReadAllBytesAsync(IStorageFile file)
    {
        await using var stream = await file.OpenReadAsync();
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        return ms.ToArray();
    }

    private async void OnOpenSubmissionsClick(object? sender, RoutedEventArgs e)
    {
        if (Storage is not { CanOpen: true } storage || null == Vm) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open programs (.zip, .asm, or .S)",
            AllowMultiple = true,
            FileTypeFilter = [ZipFiles, AsmFiles, AllFiles],
        });
        if (0 == files.Count) return;
        var loaded = new List<(string, byte[])>();
        foreach (var f in files) loaded.Add((f.Name, await ReadAllBytesAsync(f)));
        Vm.Batch.SetSubmissions(loaded);
    }

    private async void OnOpenReferenceClick(object? sender, RoutedEventArgs e)
    {
        if (Storage is not { CanOpen: true } storage || null == Vm) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open reference solution",
            AllowMultiple = false,
            FileTypeFilter = [AsmFiles, AllFiles],
        });
        if (0 == files.Count) return;
        Vm.Batch.SetReference(UBoardSim.Ucsim.Checking.BatchChecker.DecodeSource(await ReadAllBytesAsync(files[0])), files[0].Name);
    }

    private async void OnSaveResultsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Batch.ResultsCsv is { } csv) await SaveTextAsync(csv, "results.csv", "csv", CsvFiles);
    }

    private async void OnSaveReportsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Batch.ReportsZip is { } bytes) await SaveBytesAsync(bytes, Vm.Batch.ReportsZipName, "zip", ZipFiles);
    }

    private async void OnSaveExerciseFileClick(object? sender, RoutedEventArgs e)
    {
        if (null == Vm) return;
        await SaveTextAsync(Vm.ExerciseCheck.ExerciseFileText, Vm.ExerciseCheck.ExerciseFileName, "json", ExerciseFiles);
    }

    /// <summary>Shows a save picker and writes the bytes.</summary>
    private async Task SaveBytesAsync(byte[] bytes, string suggestedName, string extension, FilePickerFileType type)
    {
        if (Storage is not { CanSave: true } storage)
        {
            Vm?.ShowMessage("This browser does not allow saving files. Use the desktop app or Chrome or Edge.", true);
            return;
        }
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save",
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = [type, AllFiles],
            ShowOverwritePrompt = true,
        });
        if (null == file) return;
        await using var stream = await file.OpenWriteAsync();
        stream.SetLength(0);
        await stream.WriteAsync(bytes);
        Vm?.ShowMessage($"Saved {file.Name}.", false);
    }

    /// <summary>Starts a new, empty program (Wookie's File, New).</summary>
    private void OnNewClick(object? sender, RoutedEventArgs e)
    {
        if (null == Vm) return;
        Vm.LoadSource("", "untitled.asm");
        sourceFile = null;
    }

    /// <summary>Saves to the file opened or saved last; asks for a file the first time.</summary>
    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (null == Vm) return;
        if (null != sourceFile)
        {
            try
            {
                string text = Vm.SourceText;
                await WriteTextAsync(sourceFile, text);
                if (Vm.SourceText == text) Vm.MarkSaved();
                Vm.ShowMessage($"Saved {sourceFile.Name}.", false);
                return;
            }
            catch (Exception)
            {
                // Some platforms (the browser) do not allow writing to an opened file; ask for a file instead.
                sourceFile = null;
            }
        }
        OnSaveAsClick(sender, e);
    }

    private async void OnSaveAsClick(object? sender, RoutedEventArgs e)
    {
        if (null == Vm) return;
        string text = Vm.SourceText;
        var file = await SaveTextFileAsync(text, Vm.FileName, "asm", AsmFiles);
        if (null == file) return;
        if (Vm.SourceText == text) Vm.MarkSaved();
        sourceFile = file;
        Vm.FileName = file.Name;
        RememberRecent(file);
    }

    private async void OnSaveListingClick(object? sender, RoutedEventArgs e)
    {
        if (null == Vm) return;
        await SaveTextAsync(Vm.ListingText, Path.ChangeExtension(Vm.FileName, ".lst"), "lst", ListingFiles);
    }

    /// <summary>Shows a save picker and writes the text. Returns the chosen file name, or null if canceled or unsupported.</summary>
    private async Task<string?> SaveTextAsync(string text, string suggestedName, string extension, FilePickerFileType type) =>
        (await SaveTextFileAsync(text, suggestedName, extension, type))?.Name;

    private static async Task WriteTextAsync(IStorageFile file, string text)
    {
        await using var stream = await file.OpenWriteAsync();
        stream.SetLength(0);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
    }

    /// <summary>Shows a save picker and writes the text. Returns the file, or null if canceled or unsupported.</summary>
    private async Task<IStorageFile?> SaveTextFileAsync(string text, string suggestedName, string extension, FilePickerFileType type)
    {
        if (Storage is not { CanSave: true } storage)
        {
            // Some browsers (for example Safari) do not allow web pages to save files with a picker.
            Vm?.ShowMessage("This browser does not allow saving files. Copy the text from the Source tab instead.", true);
            return null;
        }
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save",
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = [type, AllFiles],
            ShowOverwritePrompt = true,
        });
        if (null == file) return null;
        await WriteTextAsync(file, text);
        Vm?.ShowMessage($"Saved {file.Name}.", false);
        return file;
    }
}
