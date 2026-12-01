using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lefuge.Core;

namespace Lefuge.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _closeWhenStopped;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(new WpfUiService(this), AppSettings.Load(AppSettings.DefaultPath), AppSettings.DefaultPath);
        DataContext = _vm;
        Loaded += (_, _) =>
        {
            _vm.Initialize();
            // Lefuge.App.exe <video> (e.g. a file dropped onto the exe or "Send to").
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1])) _vm.OpenFile(args[1]);
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_vm.IsRunning)
        {
            e.Cancel = true;
            if (_closeWhenStopped) return;

            var answer = MessageBox.Show(this, "変換中です。中止して終了しますか？", "Lefuge",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;

            // Stop ffmpeg first (it would otherwise keep running), then close.
            _closeWhenStopped = true;
            _vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.IsRunning) && !_vm.IsRunning)
                    Dispatcher.BeginInvoke(Close);
            };
            _vm.RunCancelCommand.Execute(null);
            return;
        }

        _vm.SaveSettings();
        base.OnClosing(e);
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = _vm.IsIdle && GetDroppedFile(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_vm.IsIdle && GetDroppedFile(e) is { } path) _vm.OpenFile(path);
    }

    private static string? GetDroppedFile(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && File.Exists(files[0]) ? files[0] : null;

    private void LogBox_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
