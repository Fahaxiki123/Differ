using System.Windows;
using System.Windows.Input;

namespace Differ.App;

internal partial class SnapshotProgressWindow : Window
{
    public SnapshotProgressWindow(string fileName)
    {
        InitializeComponent();
        FileName.Text = fileName;
        FileName.ToolTip = fileName;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}
