using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BambuProcessControl;
using BambuProcessControl.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/BambuProcessControl.Desktop;component/Theme.xaml", UriKind.Relative) });
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var exit = 1;
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { exit = await RunAsync(args); }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(exit); }
        }));
        app.Run();
        return exit;
    }

    private static async Task<int> RunAsync(string[] args)
    {
        var folder = Path.Combine(Path.GetTempPath(), "BambuDesktop-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var traceText = new StringBuilder();
        using var traceWriter = new StringWriter(traceText);
        using var listener = new TextWriterTraceListener(traceWriter);
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        MainWindow? window = null;
        try
        {
            var source = Path.Combine(folder, "source.3mf");
            var destination = Path.Combine(folder, "destination.3mf");
            if (args.Length >= 2)
            {
                File.Copy(args[0], source);
                File.Copy(args[1], destination);
            }
            else
            {
                Make(source, """{"wall_loops":"10","enable_support":"1","printer_model":"H3C","filament_settings_id":["source"],"machine_start_gcode":"source\nG28","different_settings_to_system":["wall_loops;enable_support",""]}""");
                Make(destination, """{"wall_loops":"2","enable_support":"0","printer_model":"X2D","filament_settings_id":["destination"],"machine_start_gcode":"destination\nG28","different_settings_to_system":["",""]}""");
            }
            var sourceHash = Hash(source);
            var destinationHash = Hash(destination);
            var ui = new FakeUi();
            var preferencesPath = Path.Combine(folder, "preferences.json");
            window = new MainWindow(ui, preferencesPath);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000; window.Top = -20000;
            window.ShowActivated = false; window.ShowInTaskbar = false;
            window.Width = 1380; window.Height = 940;
            window.Show();
            var vm = window.ViewModel;
            vm.DropFiles([source, destination], false);
            Assert(vm.SourcePath == source && vm.DestinationPath == destination, "Drop paths");
            await vm.SwapCommand.ExecuteAsync();
            Assert(vm.SourcePath == destination && vm.DestinationPath == source, "Swap paths");
            await vm.SwapCommand.ExecuteAsync();
            vm.DropFiles(["bad.txt"], false);
            Assert(vm.SourcePath == source && vm.Status.StartsWith("Drop one"), "Invalid drop");
            Console.WriteLine("PASS Drag/drop validation and swap");

            var comparison = vm.CompareCommand.ExecuteAsync();
            Assert(vm.IsBusy && !vm.SwapCommand.CanExecute(null) && !vm.CompareCommand.CanExecute(null), "Conflicting commands enabled");
            vm.SourcePath = "must-be-ignored-during-processing";
            await comparison;
            Assert(!vm.IsBusy && vm.SourcePath == source && ui.Errors.Count == 0, "Compare failed or input changed while busy");
            await vm.SelectLostCommand.ExecuteAsync();
            var expectedSelection = args.Length >= 2 ? 23 : 2;
            Assert(vm.SelectedCount == expectedSelection && vm.SelectedChangeCount == expectedSelection, "Lost selection");
            Assert(vm.SourceSummary!.PrinterModel.Contains("H3C") && vm.DestinationSummary!.PrinterModel.Contains("X2D"), "Summaries");
            Console.WriteLine("PASS Async comparison, concurrency guard and production selection");

            // Instantiate and lay out the real XAML with bindings and data templates on the STA dispatcher.
            window.Measure(new Size(1380, 940));
            window.Arrange(new Rect(0, 0, 1380, 940));
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var grid = (DataGrid)window.FindName("ParameterGrid");
            Assert(grid.Columns.Count == 6 && grid.Items.Count == Project.Read(source).Select(p => p.Key).Union(Project.Read(destination).Select(p => p.Key)).Count(), "Grid omits parameters");
            Assert(grid.ActualHeight >= 120, "Grid layout too small");
            vm.RowsView!.SortDescriptions.Add(new("Name", System.ComponentModel.ListSortDirection.Descending));
            Assert(((ParameterRow)vm.RowsView.Cast<object>().First()).Name == vm.RowsView.Cast<ParameterRow>().Max(r => r.Name), "Grid sorting");
            vm.RowsView.SortDescriptions.Clear();
            if (args.Length == 3)
            {
                var bitmap = new RenderTargetBitmap(1380, 940, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = new FileStream(args[2], FileMode.CreateNew);
                encoder.Save(stream);
            }
            window.Width = 1080; window.Height = 760;
            vm.DetailExpanded = true;
            window.UpdateLayout();
            var statusText = (TextBlock)window.FindName("StatusText");
            Assert(statusText.TransformToAncestor(window).Transform(new Point(0, statusText.ActualHeight)).Y <= window.ActualHeight, "Detail panel clips small-window controls");
            vm.ReportExpanded = true;
            Assert(!vm.DetailExpanded, "Details and report should share the available window space");
            window.UpdateLayout();
            Assert(statusText.TransformToAncestor(window).Transform(new Point(0, statusText.ActualHeight)).Y <= window.ActualHeight, "Report panel clips small-window controls");
            vm.ReportExpanded = false;
            window.Width = 1380; window.Height = 940;
            Console.WriteLine("PASS Main window XAML, sorting, six-column grid and small-window layout");

            vm.SelectedFilter = vm.Filters.Single(f => f.Value == ParameterFilter.Machine);
            vm.SearchText = "not found";
            Assert(!vm.RowsView!.Cast<object>().Any() && vm.SelectedCount == expectedSelection, "Filter modified selection");
            var csv = Path.Combine(folder, "full.csv");
            ui.Saves.Enqueue(csv);
            await vm.ExportFullCsvCommand.ExecuteAsync();
            Assert(File.ReadAllText(csv).Contains("different_settings_to_system"), "Full export follows hidden view filter");
            var selectionPath = Path.Combine(folder, "selection.json");
            ui.Saves.Enqueue(selectionPath);
            await vm.ExportSelectionCommand.ExecuteAsync();
            await vm.ClearSelectionCommand.ExecuteAsync();
            ui.Opens.Enqueue(selectionPath);
            await vm.ImportSelectionCommand.ExecuteAsync();
            Assert(vm.SelectedCount == expectedSelection, "Selection file round trip");
            File.WriteAllText(Path.Combine(folder, "bad-selection.json"), "[\"machine_start_gcode\"]");
            ui.Opens.Enqueue(Path.Combine(folder, "bad-selection.json"));
            await vm.ImportSelectionCommand.ExecuteAsync();
            Assert(ui.Errors.Count == 1 && vm.SelectedCount == expectedSelection, "Invalid import not atomic");
            Console.WriteLine("PASS Filters, complete CSV export and atomic CLI selection import/export");

            vm.SelectedFilter = vm.Filters[0]; vm.SearchText = "";
            var output = Path.Combine(folder, "converted.3mf");
            ui.Confirm = false;
            ui.Saves.Enqueue(output);
            await vm.SaveConvertedCommand.ExecuteAsync();
            Assert(!File.Exists(output) && ui.PreviewChanges.Count == expectedSelection + 1, "Cancelled preview wrote an archive or omits changes");
            var previewWindow = new TransferPreviewWindow(output, ui.PreviewChanges, vm.SelectedCount, vm.SelectedChangeCount);
            previewWindow.Measure(new Size(1040, 700)); previewWindow.Arrange(new Rect(0, 0, 1040, 700)); previewWindow.UpdateLayout();
            previewWindow.Close();
            ui.Confirm = true;
            ui.Saves.Enqueue(output);
            await vm.SaveConvertedCommand.ExecuteAsync();
            Assert(File.Exists(output) && vm.VerificationReport.Contains("Verified ") && vm.OpenGeneratedCommand.CanExecute(null), "Save/verify failed");
            Assert(Hash(source) == sourceHash && Hash(destination) == destinationHash, "Input files modified");
            Assert(vm.ReportExpanded, "Modified parameters report not shown");
            var verification = Path.Combine(folder, "verification.txt");
            ui.Saves.Enqueue(verification);
            await vm.ExportVerificationCommand.ExecuteAsync();
            Assert(File.ReadAllText(verification) == vm.VerificationReport, "Verification export");
            ui.Saves.Enqueue(Path.Combine(folder, "selected.csv"));
            await vm.ExportSelectedCsvCommand.ExecuteAsync();
            Assert(File.ReadAllText(Path.Combine(folder, "selected.csv")).Contains("\"wall_loops\"") == (args.Length < 2), "Selected CSV includes an unselected retained override");
            Console.WriteLine("PASS Preview cancellation, archive generation, independent verification and reports");

            var outputHash = Hash(output);
            ui.Saves.Enqueue(output);
            await vm.SaveConvertedCommand.ExecuteAsync();
            Assert(Hash(output) == outputHash && ui.Errors.Count == 2, "Existing output overwritten");
            await vm.OpenGeneratedCommand.ExecuteAsync(); await vm.OpenFolderCommand.ExecuteAsync();
            Assert(ui.OpenedFile == output && ui.OpenedFolder == output, "Generated file actions");
            Console.WriteLine("PASS Existing output protection and generated-file actions");

            using (var archive = ZipFile.Open(source, ZipArchiveMode.Update)) archive.CreateEntry("changed-on-disk");
            var staleOutput = Path.Combine(folder, "stale-output.3mf");
            ui.Saves.Enqueue(staleOutput);
            await vm.SaveConvertedCommand.ExecuteAsync();
            Assert(!File.Exists(staleOutput) && vm.VerificationReport.StartsWith("FAILED:") && ui.Errors.Count == 3, "Stale input was accepted");
            Assert(!vm.OpenGeneratedCommand.CanExecute(null) && vm.ExportVerificationCommand.CanExecute(null), "Failure report or open actions incorrect");
            vm.DestinationPath = source;
            Assert(vm.RowsView == null && vm.SelectedCount == 0 && !vm.SaveConvertedCommand.CanExecute(null), "Path edit did not invalidate comparison");
            Console.WriteLine("PASS Stale archive detection, failure reporting and path invalidation");

            vm.Preferences.Width = 1200; vm.Preferences.Height = 800;
            vm.Preferences.Save(preferencesPath);
            Assert(UserPreferences.Load(preferencesPath).Width == 1200 && UserPreferences.Load(preferencesPath).SourceDirectory == folder, "Preference round trip");
            File.WriteAllText(preferencesPath, "invalid json");
            Assert(UserPreferences.Load(preferencesPath).Width == 1380, "Corrupt preferences recovery");
            listener.Flush();
            Assert(traceText.Length == 0, "WPF binding errors: " + traceText);
            Console.WriteLine("PASS Local preferences and zero WPF binding errors");
            Console.WriteLine("8/8 desktop workflow checks passed.");
            return 0;
        }
        finally
        {
            window?.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            Directory.Delete(folder, true);
        }
    }

    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Make(string path, string json)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry(Project.SettingsPath).Open());
        writer.Write(json);
    }

    private sealed class FakeUi : IUiServices
    {
        public Queue<string> Opens { get; } = new();
        public Queue<string> Saves { get; } = new();
        public List<string> Errors { get; } = [];
        public bool Confirm { get; set; } = true;
        public IReadOnlyList<Difference> PreviewChanges { get; private set; } = [];
        public string? OpenedFile { get; private set; }
        public string? OpenedFolder { get; private set; }
        public string? OpenFile(string title, string filter, string directory) => Opens.TryDequeue(out var path) ? path : null;
        public string? SaveFile(string title, string filter, string filename, string directory) => Saves.TryDequeue(out var path) ? path : null;
        public bool ConfirmTransfer(string output, IReadOnlyList<Difference> changes, int selectedCount, int valueChanges) { PreviewChanges = changes; return Confirm; }
        public void ShowError(string message) => Errors.Add(message);
        public void OpenGeneratedFile(string path) => OpenedFile = path;
        public void OpenFolder(string path) => OpenedFolder = path;
    }

}
