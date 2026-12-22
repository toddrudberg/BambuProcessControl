using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace BambuProcessControl.Desktop;

public interface IUiServices
{
    string? OpenFile(string title, string filter, string directory);
    string? SaveFile(string title, string filter, string filename, string directory);
    bool ConfirmTransfer(string output, IReadOnlyList<Difference> changes, int selectedCount, int valueChanges);
    void ShowError(string message);
    void OpenGeneratedFile(string path);
    void OpenFolder(string path);
}

public sealed class UiServices : IUiServices
{
    public string? OpenFile(string title, string filter, string directory)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true, Multiselect = false };
        if (Directory.Exists(directory)) dialog.InitialDirectory = directory;
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }
    public string? SaveFile(string title, string filter, string filename, string directory)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = filename, AddExtension = true, OverwritePrompt = false };
        dialog.FileOk += (_, e) =>
        {
            if (!File.Exists(dialog.FileName) && !Directory.Exists(dialog.FileName)) return;
            e.Cancel = true;
            MessageBox.Show(Application.Current.MainWindow, "Choose a new filename. Existing files cannot be overwritten.", "New output required", MessageBoxButton.OK, MessageBoxImage.Information);
        };
        if (Directory.Exists(directory)) dialog.InitialDirectory = directory;
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }
    public bool ConfirmTransfer(string output, IReadOnlyList<Difference> changes, int selectedCount, int valueChanges)
    {
        var window = new TransferPreviewWindow(output, changes, selectedCount, valueChanges) { Owner = Application.Current.MainWindow };
        return window.ShowDialog() == true;
    }
    public void ShowError(string message) => MessageBox.Show(Application.Current.MainWindow, message, "Operation failed", MessageBoxButton.OK, MessageBoxImage.Error);
    public void OpenGeneratedFile(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    public void OpenFolder(string path)
    {
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        start.ArgumentList.Add(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Process.Start(start);
    }
}
