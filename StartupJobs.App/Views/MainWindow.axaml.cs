using Avalonia.Controls;
using StartupJobs.App.ViewModels;

namespace StartupJobs.App.Views;

public partial class MainWindow : Window
{
    private bool _readyToClose;

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnWindowClosing;
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_readyToClose || DataContext is not MainViewModel vm)
            return;

        e.Cancel = true;
        await vm.FlushPendingSavesAsync();
        _readyToClose = true;
        Close();
    }
}
