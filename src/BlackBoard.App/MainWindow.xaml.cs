using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BlackBoard.App.ViewModels;
using BlackBoard.App.Views;
using BlackBoard.Core.Models;
using BlackBoard.Core.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace BlackBoard.App;

public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    private readonly MainViewModel _viewModel;
    private bool _webViewInitialized;
    private bool _codeWebViewInitialized;
    private bool _monacoReady;
    private Point _dragStartPoint;
    private FileTreeNode? _draggedNode;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.NavigateBrowserRequested += async url => await NavigateBrowserAsync(url);
        _viewModel.DownloadPackageRequested += OnDownloadPackageRequested;
        _viewModel.OpenAddSiteDialogRequested += OnOpenAddSiteDialogRequested;
        _viewModel.EditorFileLoaded += async (content, lang, theme) => await PushFileToMonacoAsync(content, lang, theme);
        _viewModel.EditorThemeChanged += async theme => await PushThemeToMonacoAsync(theme);
        _viewModel.RequestMonacoSave += async () => await TriggerMonacoSaveAsync();
        _viewModel.RequestMonacoAction += async action => await RunMonacoActionAsync(action);

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closed += (_, _) => _viewModel.ShutdownServers();
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ClampToWorkArea();
        await EnsureWebViewAsync();
        await EnsureCodeWebViewAsync();
    }

    /// <summary>
    /// Ensures the window never opens underneath a top-, left-, right-, or bottom-docked taskbar.
    /// </summary>
    private void ClampToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        if (Width > work.Width) Width = work.Width - 20;
        if (Height > work.Height) Height = work.Height - 20;
        if (Left < work.Left) Left = work.Left + 10;
        if (Top < work.Top) Top = work.Top + 10;
        if (Left + Width > work.Right) Left = Math.Max(work.Left, work.Right - Width);
        if (Top + Height > work.Bottom) Top = Math.Max(work.Top, work.Bottom - Height);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            WmGetMinMaxInfoHandler(hwnd, lParam);
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Clamps Maximized window bounds to the monitor's rcWork area so a top-docked taskbar never overlaps the titlebar.
    /// </summary>
    private static void WmGetMinMaxInfoHandler(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);

        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref monitorInfo))
            {
                RectStruct rcWork = monitorInfo.rcWork;
                RectStruct rcMonitor = monitorInfo.rcMonitor;

                mmi.ptMaxPosition.X = Math.Abs(rcWork.Left - rcMonitor.Left);
                mmi.ptMaxPosition.Y = Math.Abs(rcWork.Top - rcMonitor.Top);
                mmi.ptMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
                mmi.ptMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);
            }
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }

    private void OnOpenAddSiteDialogRequested(string defaultWwwRoot)
    {
        var dialog = new AddSiteDialog(defaultWwwRoot)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.CreatedSite is not null)
        {
            _viewModel.AddCreatedSite(dialog.CreatedSite);
        }
    }

    private void OnDownloadPackageRequested(CatalogPackage package, string packagesRoot, PackageDownloaderService downloader)
    {
        var dialog = new DownloadDialog(package, packagesRoot, downloader)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.InstallSucceeded && !string.IsNullOrEmpty(dialog.InstalledPath))
        {
            _viewModel.NotifyPackageInstalled(package, dialog.InstalledPath);
        }
        else if (!string.IsNullOrEmpty(dialog.ErrorMessage))
        {
            _viewModel.StatusBanner = dialog.ErrorMessage;
        }
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            var pos = PointToScreen(e.GetPosition(this));
            WindowState = WindowState.Normal;
            Left = pos.X - (Width / 2);
            Top = Math.Max(SystemParameters.WorkArea.Top, pos.Y - 16);
        }

        DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "BlackBoard v0.1.0\nLocal Developer Server & Site Control Center\n\nDeveloped by ElevantTech",
            "About BlackBoard",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && _viewModel.ActiveSection == "Code")
        {
            _viewModel.SaveOpenFileCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F12 && _viewModel.ActiveSection == "Browser" && _webViewInitialized)
        {
            PreviewWebView.CoreWebView2?.OpenDevToolsWindow();
            e.Handled = true;
        }
    }

    private void FileTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FileTreeNode node)
            _viewModel.SelectExplorerNode(node);
    }

    private void FileTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _draggedNode = FindTreeNodeFromVisual(e.OriginalSource as DependencyObject);
    }

    private void FileTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedNode is null)
            return;

        Vector diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var nodeToDrag = _draggedNode;
            _draggedNode = null;
            DragDrop.DoDragDrop(CodeFileTreeView, new DataObject(typeof(FileTreeNode), nodeToDrag), DragDropEffects.Move);
        }
    }

    private void FileTree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(FileTreeNode)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void FileTree_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(FileTreeNode))) return;
        if (e.Data.GetData(typeof(FileTreeNode)) is not FileTreeNode sourceNode) return;

        var targetNode = FindTreeNodeFromVisual(e.OriginalSource as DependencyObject);
        string? targetDir = targetNode switch
        {
            null => null, // Dropped on empty space → move to site root
            { IsDirectory: true } => targetNode.FullPath,
            _ => Path.GetDirectoryName(targetNode.FullPath)
        };

        _viewModel.MoveExplorerItem(sourceNode, targetDir);
        e.Handled = true;
    }

    private static FileTreeNode? FindTreeNodeFromVisual(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is TreeViewItem item && item.DataContext is FileTreeNode node)
                return node;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private void FileTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null && source is not TreeViewItem)
            source = VisualTreeHelper.GetParent(source);

        if (source is TreeViewItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void NewExplorerItemBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.CreateNewCodeFileCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.CancelNewExplorerItemCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ImportPackage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Manual Server Package",
            Filter = "Packages & Executables (*.zip;*.7z;*.exe)|*.zip;*.7z;*.exe|All files (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
            _viewModel.ImportManualPackageCommand.Execute(dialog.FileName);
    }

    private async Task EnsureCodeWebViewAsync()
    {
        if (_codeWebViewInitialized) return;
        try
        {
            await CodeWebView.EnsureCoreWebView2Async();
            _codeWebViewInitialized = true;
            CodeWebView.CoreWebView2.WebMessageReceived += CodeWebView_WebMessageReceived;

            string htmlPath = Path.Combine(AppContext.BaseDirectory, "Assets", "monaco-editor.html");
            if (File.Exists(htmlPath))
            {
                CodeWebView.CoreWebView2.NavigateToString(File.ReadAllText(htmlPath));
            }
        }
        catch { }
    }

    private async void CodeWebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            string type = doc.RootElement.GetProperty("type").GetString() ?? string.Empty;

            if (type == "ready")
            {
                _monacoReady = true;
                if (!string.IsNullOrEmpty(_viewModel.OpenFilePath))
                {
                    await PushFileToMonacoAsync(
                        _viewModel.EditorContent,
                        MainViewModel.DetectMonacoLanguage(_viewModel.OpenFileName),
                        _viewModel.CurrentTheme);
                }
                else
                {
                    await PushThemeToMonacoAsync(_viewModel.CurrentTheme);
                }
            }
            else if (type == "dirty")
            {
                _viewModel.MarkEditorDirty();
            }
            else if (type == "cursor")
            {
                int line = doc.RootElement.GetProperty("line").GetInt32();
                int col = doc.RootElement.GetProperty("column").GetInt32();
                _viewModel.UpdateCursorPosition(line, col);
            }
            else if (type == "save")
            {
                string content = doc.RootElement.GetProperty("content").GetString() ?? string.Empty;
                _viewModel.CommitEditorSave(content);
            }
        }
        catch { }
    }

    private async Task PushFileToMonacoAsync(string content, string language, string theme)
    {
        await EnsureCodeWebViewAsync();
        if (!_codeWebViewInitialized || !_monacoReady) return;
        try
        {
            string script = $"setFileContent({JsonSerializer.Serialize(content)}, {JsonSerializer.Serialize(language)}, {JsonSerializer.Serialize(theme)});";
            await CodeWebView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch { }
    }

    private async Task PushThemeToMonacoAsync(string theme)
    {
        if (!_codeWebViewInitialized || !_monacoReady) return;
        try
        {
            string script = $"applyTheme({JsonSerializer.Serialize(theme)});";
            await CodeWebView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch { }
    }

    private async Task TriggerMonacoSaveAsync()
    {
        if (!_codeWebViewInitialized || !_monacoReady) return;
        try
        {
            await CodeWebView.CoreWebView2.ExecuteScriptAsync("requestSaveFromHost();");
        }
        catch { }
    }

    private async Task RunMonacoActionAsync(string action)
    {
        if (!_codeWebViewInitialized || !_monacoReady) return;
        try
        {
            await CodeWebView.CoreWebView2.ExecuteScriptAsync($"runEditorAction({JsonSerializer.Serialize(action)});");
        }
        catch { }
    }

    private async Task EnsureWebViewAsync()
    {
        if (_webViewInitialized) return;
        try
        {
            await PreviewWebView.EnsureCoreWebView2Async();
            _webViewInitialized = true;
            if (!string.IsNullOrWhiteSpace(_viewModel.BrowserUrl))
                PreviewWebView.CoreWebView2.Navigate(_viewModel.BrowserUrl);
        }
        catch { }
    }

    private async Task NavigateBrowserAsync(string url)
    {
        await EnsureWebViewAsync();
        if (!_webViewInitialized) return;

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = $"http://{url}";
        }

        try { PreviewWebView.CoreWebView2?.Navigate(url); } catch { }
    }

    private async void BrowserUrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await NavigateBrowserAsync(BrowserUrlBox.Text.Trim());
            e.Handled = true;
        }
    }

    private void BrowserBack_Click(object sender, RoutedEventArgs e)
    {
        if (_webViewInitialized && PreviewWebView.CanGoBack) PreviewWebView.GoBack();
    }

    private void BrowserReload_Click(object sender, RoutedEventArgs e)
    {
        if (_webViewInitialized) PreviewWebView.Reload();
    }

    private void OpenDevTools_Click(object sender, RoutedEventArgs e)
    {
        if (_webViewInitialized) PreviewWebView.CoreWebView2?.OpenDevToolsWindow();
    }

    private void ViewportDesktop_Click(object sender, RoutedEventArgs e)
    {
        PreviewWebView.Width = double.NaN;
        PreviewWebView.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    private void ViewportMobile_Click(object sender, RoutedEventArgs e)
    {
        PreviewWebView.Width = 390;
        PreviewWebView.HorizontalAlignment = HorizontalAlignment.Center;
    }

    #region Win32 Monitor WorkArea Interop

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public PointStruct ptReserved;
        public PointStruct ptMaxSize;
        public PointStruct ptMaxPosition;
        public PointStruct ptMinTrackSize;
        public PointStruct ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int cbSize;
        public RectStruct rcMonitor;
        public RectStruct rcWork;
        public uint dwFlags;
    }

    #endregion
}
