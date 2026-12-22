using System.Windows;

namespace BambuProcessControl.Desktop;

public partial class TransferPreviewWindow : Window
{
    public TransferPreviewWindow(string output, IReadOnlyList<Difference> changes, int selected, int valueChanges)
    {
        InitializeComponent();
        Summary.Text = $"{selected} selected parameters · {valueChanges} actual value changes · {changes.Count} modified JSON parameters including metadata.\nNew output: {output}";
        ChangesGrid.ItemsSource = changes;
        ChangesGrid.SelectedIndex = changes.Count > 0 ? 0 : -1;
    }
    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
