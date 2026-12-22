using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Data;

namespace BambuProcessControl.Desktop;

public sealed record FilterChoice(ParameterFilter Value, string Label);

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly IUiServices ui;
    private readonly List<AsyncCommand> commands = [];
    private ComparisonSession? session;
    private bool busy;
    private bool changingSelection;
    private string sourcePath = "";
    private string destinationPath = "";
    private string search = "";
    private string status = "Choose source and target 3MF files, then compare. You can also drop files onto the path fields.";
    private string report = "No conversion has been generated.";
    private string? outputPath;
    private bool reportAvailable;
    private bool reportExpanded;
    private bool detailExpanded;
    private ICollectionView? rowsView;
    private ParameterRow? currentRow;
    private FilterChoice selectedFilter;
    public UserPreferences Preferences { get; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public MainViewModel(IUiServices ui, UserPreferences preferences)
    {
        this.ui = ui;
        Preferences = preferences;
        selectedFilter = Filters[0];
        BrowseSourceCommand = Command(() => Browse(true));
        BrowseDestinationCommand = Command(() => Browse(false));
        SwapCommand = Command(() =>
        {
            (sourcePath, destinationPath) = (destinationPath, sourcePath);
            Notify(nameof(SourcePath)); Notify(nameof(DestinationPath)); Invalidate();
            return Task.CompletedTask;
        });
        CompareCommand = Command(CompareAsync, () => !string.IsNullOrWhiteSpace(SourcePath) && !string.IsNullOrWhiteSpace(DestinationPath));
        SelectLostCommand = Command(() => ChangeSelection(() => session!.SelectLost()), () => session != null);
        SelectDifferencesCommand = Command(() => ChangeSelection(() => session!.SelectDifferences()), () => session != null);
        ClearSelectionCommand = Command(() => ChangeSelection(() => session!.ClearSelection()), () => session != null);
        ImportSelectionCommand = Command(ImportSelectionAsync, () => session != null);
        ExportSelectionCommand = Command(() => ExportAsync("selection.json", "JSON files|*.json", () => session!.ExportSelection()), () => SelectedCount > 0);
        ExportFullCsvCommand = Command(() => ExportCsvAsync(false), () => session != null);
        ExportSelectedCsvCommand = Command(() => ExportCsvAsync(true), () => SelectedCount > 0);
        ExportVerificationCommand = Command(() => ExportAsync("transfer-verification.txt", "Text reports|*.txt", () => Encoding.UTF8.GetBytes(VerificationReport)), () => reportAvailable);
        SaveConvertedCommand = Command(SaveConvertedAsync, () => SelectedCount > 0);
        OpenGeneratedCommand = Command(() => { ui.OpenGeneratedFile(outputPath!); return Task.CompletedTask; }, () => outputPath != null);
        OpenFolderCommand = Command(() => { ui.OpenFolder(outputPath!); return Task.CompletedTask; }, () => outputPath != null);
    }
    public IReadOnlyList<FilterChoice> Filters { get; } = new[]
    {
        new FilterChoice(ParameterFilter.All, "All parameters"), new(ParameterFilter.Changed, "Changed parameters"),
        new(ParameterFilter.Process, "Process parameters"), new(ParameterFilter.Filament, "Filament parameters"),
        new(ParameterFilter.Machine, "Machine parameters"), new(ParameterFilter.LostOverrides, "Lost process overrides"),
        new(ParameterFilter.Selected, "Selected parameters")
    };
    public AsyncCommand BrowseSourceCommand { get; }
    public AsyncCommand BrowseDestinationCommand { get; }
    public AsyncCommand SwapCommand { get; }
    public AsyncCommand CompareCommand { get; }
    public AsyncCommand SelectLostCommand { get; }
    public AsyncCommand SelectDifferencesCommand { get; }
    public AsyncCommand ClearSelectionCommand { get; }
    public AsyncCommand ImportSelectionCommand { get; }
    public AsyncCommand ExportSelectionCommand { get; }
    public AsyncCommand ExportFullCsvCommand { get; }
    public AsyncCommand ExportSelectedCsvCommand { get; }
    public AsyncCommand ExportVerificationCommand { get; }
    public AsyncCommand SaveConvertedCommand { get; }
    public AsyncCommand OpenGeneratedCommand { get; }
    public AsyncCommand OpenFolderCommand { get; }

    public bool IsBusy { get => busy; private set { busy = value; Notify(); Notify(nameof(IsReady)); UpdateCommands(); } }
    public bool IsReady => !IsBusy;
    public string SourcePath { get => sourcePath; set { if (IsBusy || sourcePath == value) return; sourcePath = value; Notify(); Invalidate(); } }
    public string DestinationPath { get => destinationPath; set { if (IsBusy || destinationPath == value) return; destinationPath = value; Notify(); Invalidate(); } }
    public ProjectSummary? SourceSummary => session?.SourceSummary;
    public ProjectSummary? DestinationSummary => session?.DestinationSummary;
    public ICollectionView? RowsView { get => rowsView; private set { rowsView = value; Notify(); } }
    public ParameterRow? CurrentRow { get => currentRow; set { currentRow = value; Notify(); } }
    public string SearchText { get => search; set { search = value; Notify(); Refresh(); } }
    public FilterChoice SelectedFilter { get => selectedFilter; set { selectedFilter = value; Notify(); Refresh(); } }
    public string Status { get => status; set { status = value; Notify(); } }
    public string VerificationReport { get => report; private set { report = value; Notify(); } }
    public bool ReportExpanded
    {
        get => reportExpanded;
        set { reportExpanded = value; if (value) { detailExpanded = false; Notify(nameof(DetailExpanded)); } Notify(); }
    }
    public bool DetailExpanded
    {
        get => detailExpanded;
        set { detailExpanded = value; if (value) { reportExpanded = false; Notify(nameof(ReportExpanded)); } Notify(); }
    }
    public int SelectedCount => session?.SelectedCount ?? 0;
    public int SelectedChangeCount => session?.SelectedChangeCount ?? 0;
    public string SelectionSummary => $"{SelectedCount} selected  ·  {SelectedChangeCount} actual value changes";
    public string ComparisonSummary => session == null ? "No comparison loaded" :
        $"{session.Rows.Count} parameters  ·  {session.Rows.Count(r => r.IsDifferent)} changed  ·  {session.Rows.Count(r => r.IsLostOverride)} lost overrides";
    public string VisibleSummary => RowsView == null ? "" : $"{RowsView.Cast<object>().Count()} visible";

    private AsyncCommand Command(Func<Task> action, Func<bool>? enabled = null)
    {
        var command = new AsyncCommand(() => RunAsync(action), () => !IsBusy && (enabled?.Invoke() ?? true));
        commands.Add(command);
        return command;
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await action(); }
        catch (Exception ex)
        {
            Status = "Operation failed: " + ex.Message;
            ui.ShowError(ex.Message);
        }
        finally { IsBusy = false; }
    }
    private void UpdateCommands() { foreach (var command in commands) command.RaiseCanExecuteChanged(); }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    private void Invalidate()
    {
        if (session != null) foreach (var row in session.Rows) row.PropertyChanged -= SelectionChanged;
        session = null;
        RowsView = null;
        CurrentRow = null;
        outputPath = null;
        reportAvailable = false;
        ReportExpanded = false;
        VerificationReport = "No conversion has been generated for these files.";
        Notify(nameof(SourceSummary)); Notify(nameof(DestinationSummary)); Notify(nameof(ComparisonSummary));
        RefreshSelection();
        Status = "File selection changed. Compare to load current settings.";
    }
    private Task Browse(bool source)
    {
        var path = ui.OpenFile(source ? "Select source 3MF" : "Select target 3MF", "3MF projects|*.3mf", source ? Preferences.SourceDirectory : Preferences.DestinationDirectory);
        if (path == null) return Task.CompletedTask;
        // RunAsync owns the busy flag; update the backing field as one deliberate operation.
        if (source) { sourcePath = path; Preferences.SourceDirectory = Path.GetDirectoryName(path)!; Notify(nameof(SourcePath)); }
        else { destinationPath = path; Preferences.DestinationDirectory = Path.GetDirectoryName(path)!; Notify(nameof(DestinationPath)); }
        Invalidate();
        return Task.CompletedTask;
    }
    public void DropFiles(IReadOnlyList<string> paths, bool destinationTarget)
    {
        if (IsBusy) return;
        if (paths.Count is < 1 or > 2 || paths.Any(p => !string.Equals(Path.GetExtension(p), ".3mf", StringComparison.OrdinalIgnoreCase)))
        { Status = "Drop one 3MF onto either file field, or two 3MF files to set source and target."; return; }
        if (paths.Count == 2) { SourcePath = paths[0]; DestinationPath = paths[1]; }
        else if (destinationTarget) DestinationPath = paths[0];
        else SourcePath = paths[0];
    }
    private async Task CompareAsync()
    {
        Invalidate();
        Status = "Reading archives and comparing all JSON parameters…";
        var loaded = await Task.Run(() => ComparisonSession.Load(SourcePath, DestinationPath));
        session = loaded;
        foreach (var row in session.Rows) row.PropertyChanged += SelectionChanged;
        Preferences.SourceDirectory = Path.GetDirectoryName(session.SourcePath)!;
        Preferences.DestinationDirectory = Path.GetDirectoryName(session.DestinationPath)!;
        RowsView = CollectionViewSource.GetDefaultView(session.Rows);
        RowsView.Filter = row => ComparisonSession.Matches((ParameterRow)row, SelectedFilter.Value, SearchText);
        CurrentRow = session.Rows.FirstOrDefault(r => r.IsLostOverride) ?? session.Rows.FirstOrDefault();
        Notify(nameof(SourceSummary)); Notify(nameof(DestinationSummary)); Notify(nameof(ComparisonSummary));
        RefreshSelection();
        Status = "Comparison complete. All parameters remain available through the filters; only eligible process overrides can be selected.";
    }
    private Task ChangeSelection(Action action)
    {
        changingSelection = true;
        try { action(); }
        finally { changingSelection = false; RefreshSelection(); }
        return Task.CompletedTask;
    }
    private void SelectionChanged(object? sender, PropertyChangedEventArgs e) { if (!changingSelection) RefreshSelection(); }
    private void RefreshSelection()
    {
        Notify(nameof(SelectedCount)); Notify(nameof(SelectedChangeCount)); Notify(nameof(SelectionSummary));
        Refresh(); UpdateCommands();
    }
    private void Refresh() { RowsView?.Refresh(); Notify(nameof(VisibleSummary)); }
    private async Task ImportSelectionAsync()
    {
        var path = ui.OpenFile("Import CLI selection JSON", "Selection JSON|*.json", Preferences.ReportDirectory);
        if (path == null) return;
        var json = await File.ReadAllTextAsync(path);
        await ChangeSelection(() => session!.ImportSelection(json));
        Preferences.ReportDirectory = Path.GetDirectoryName(path)!;
        Status = "Selection imported and validated. " + SelectionSummary;
    }
    private async Task ExportAsync(string filename, string filter, Func<byte[]> contents)
    {
        var path = ui.SaveFile("Export to a new report file", filter, filename, Preferences.ReportDirectory);
        if (path == null) return;
        var bytes = contents();
        await Task.Run(() => Project.WriteNew(path, bytes));
        Preferences.ReportDirectory = Path.GetDirectoryName(path)!;
        Status = "Exported " + path;
    }
    private async Task ExportCsvAsync(bool selectedOnly)
    {
        var path = ui.SaveFile("Export parameter comparison CSV", "CSV files|*.csv", selectedOnly ? "selected-parameters.csv" : "full-comparison.csv", Preferences.ReportDirectory);
        if (path == null) return;
        var rows = session!.ComparisonReport(selectedOnly);
        await Task.Run(() => Project.WriteCsv(path, rows));
        Preferences.ReportDirectory = Path.GetDirectoryName(path)!;
        Status = $"Exported {rows.Count} parameters to {path}.";
    }
    private async Task SaveConvertedAsync()
    {
        var path = ui.SaveFile("Save converted 3MF to a new file", "3MF projects|*.3mf", Path.GetFileNameWithoutExtension(DestinationPath) + "-converted.3mf", Preferences.OutputDirectory);
        if (path == null) return;
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Choose a new output filename. Existing files and input files cannot be overwritten.");
        var preview = session!.Preview();
        if (!ui.ConfirmTransfer(path, preview, SelectedCount, SelectedChangeCount)) { Status = "Conversion cancelled; no archive written."; return; }
        outputPath = null;
        reportAvailable = false;
        VerificationReport = "Conversion in progress…";
        var progress = new Progress<string>(message => Status = message);
        try
        {
            var result = await Task.Run(() => session.Generate(path, progress));
            outputPath = result.OutputPath;
            VerificationReport = result.Report;
            reportAvailable = true;
            ReportExpanded = true;
            Preferences.OutputDirectory = Path.GetDirectoryName(outputPath)!;
            Status = $"Verified conversion: {result.Changes.Count} modified parameters. Review filament assignments and re-slice in Bambu Studio before printing.";
        }
        catch (Exception ex)
        {
            VerificationReport = $"FAILED: {ex.Message}\nRequested output: {path}\nIf an output file exists, it has not passed this operation's independent verification.";
            reportAvailable = true;
            ReportExpanded = true;
            throw;
        }
    }
}
