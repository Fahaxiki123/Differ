using System.ComponentModel;
using System.Windows;
using Differ.App.ViewModels;

namespace Differ.App;

public partial class UpdateDialog : Window
{
    private readonly UpdateDialogViewModel _viewModel;

    public UpdateDialog(UpdateDialogViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ = _viewModel.InitializeAsync();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _viewModel.CancelActiveOperation();
        _viewModel.Dispose();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
