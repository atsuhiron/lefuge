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
            // Lefuge.App.exe <video or folder> (e.g. dropped onto the exe or "Send to").
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && Exists(args[1])) _vm.OpenPath(Path.GetFullPath(args[1]));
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
        e.Effects = _vm.IsIdle && GetDroppedPath(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>A file opens in single-file mode, a folder in folder mode.</summary>
    private void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_vm.IsIdle && GetDroppedPath(e) is { } path) _vm.OpenPath(path);
    }

    private static string? GetDroppedPath(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths && Exists(paths[0]) ? paths[0] : null;

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private void LogBox_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
