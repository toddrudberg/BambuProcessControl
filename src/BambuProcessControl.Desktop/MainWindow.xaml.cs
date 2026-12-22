using System.ComponentModel;
using System.IO;
using System.Windows;

namespace BambuProcessControl.Desktop;

public partial class MainWindow : Window
{
    private readonly string preferencesPath;
    public MainViewModel ViewModel { get; }
    public MainWindow() : this(new UiServices(), UserPreferences.DefaultPath) { }
    public MainWindow(IUiServices ui, string preferencesPath)
    {
        this.preferencesPath = preferencesPath;
        var preferences = UserPreferences.Load(preferencesPath);
        ViewModel = new MainViewModel(ui, preferences);
        InitializeComponent();
        DataContext = ViewModel;
        Width = Math.Min(preferences.Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(preferences.Height, SystemParameters.WorkArea.Height);
        if (preferences.Maximized) WindowState = WindowState.Maximized;
    }
    private void Files_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !ViewModel.IsBusy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    private void Files_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        var point = e.GetPosition(DestinationPathBox);
        var destination = point.X >= 0 && point.Y >= 0 && point.X <= DestinationPathBox.ActualWidth && point.Y <= DestinationPathBox.ActualHeight;
        ViewModel.DropFiles(paths, destination);
        e.Handled = true;
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            e.Cancel = true;
            ViewModel.Status = "Please wait for the current operation to complete before closing.";
        }
        else
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            ViewModel.Preferences.Width = bounds.Width;
            ViewModel.Preferences.Height = bounds.Height;
            ViewModel.Preferences.Maximized = WindowState == WindowState.Maximized;
            try { ViewModel.Preferences.Save(preferencesPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Preferences are optional; archive errors are surfaced by the view model. */ }
        }
        base.OnClosing(e);
    }
}
