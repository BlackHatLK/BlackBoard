using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using BlackBoard.App.ViewModels;
using BlackBoard.App.Views;
using BlackBoard.Core.Models;
using BlackBoard.Core.Services;
using Microsoft.Win32;

namespace BlackBoard.App;

public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    private readonly MainViewModel _viewModel;
    private bool _webViewInitialized;
    private double _savedSidebarWidth = 240;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.NavigateBrowserRequested += async url => await NavigateBrowserAsync(url);
        _viewModel.DownloadPackageRequested += OnDownloadPackageRequested;
        _viewModel.OpenAddSiteDialogRequested += OnOpenAddSiteDialogRequested;
        _viewModel.OpenServerConfigRequested += OnOpenServerConfigRequested;
        _viewModel.OpenEnvEditorRequested += OnOpenEnvEditorRequested;
        _viewModel.OpenScriptInstallerRequested += OnOpenScriptInstallerRequested;
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsSidebarVisible))
                ApplySidebarVisibility(_viewModel.IsSidebarVisible);
        };

        CodeEditorView.SearchInFilesShortcutPressed += () => CodeExplorerView.FocusSearchInput();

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
        ApplySidebarVisibility(_viewModel.IsSidebarVisible);
        await EnsureWebViewAsync();
    }

    private void ApplySidebarVisibility(bool visible)
    {
        if (visible)
        {
            SidebarBorder.Visibility = Visibility.Visible;
            SidebarSplitter.Visibility = Visibility.Visible;
            SidebarColumn.MinWidth = 175;
            SidebarColumn.Width = new GridLength(_savedSidebarWidth >= 175 ? _savedSidebarWidth : 240);
            SidebarSplitterColumn.Width = new GridLength(3);
        }
        else
        {
            if (SidebarColumn.ActualWidth >= 175)
                _savedSidebarWidth = SidebarColumn.ActualWidth;
            SidebarColumn.MinWidth = 0;
            SidebarColumn.Width = new GridLength(0);
            SidebarSplitterColumn.Width = new GridLength(0);
            SidebarBorder.Visibility = Visibility.Collapsed;
            SidebarSplitter.Visibility = Visibility.Collapsed;
        }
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

    private async void OnOpenServerConfigRequested(CatalogPackage package, ServerConfigService configService)
    {
        var dialog = new ServerConfigDialog(package, configService)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            await _viewModel.NotifyServerConfigSavedAsync(package, dialog.ResultMessage, dialog.RestartRequested);
        }
    }

    private void OnOpenEnvEditorRequested(LocalSite site)
    {
        var dialog = new EnvEditorDialog(site)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
            _viewModel.StatusBanner = $"Saved .env for {site.Domain}.";
    }

    private async void OnOpenScriptInstallerRequested(LocalSite? site, MariaDbService mariaDb, string packagesDir, int mariaDbPort)
    {
        var dialog = new ScriptInstallerDialog(_viewModel.Sites, site, mariaDb, packagesDir, mariaDbPort)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.CompletedResult is { Success: true } result)
        {
            await _viewModel.NotifyScriptInstalledAsync(result, dialog.LaunchBrowserRequested);
        }
    }

    private void BrowsePackagesDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select Packages Install Directory", InitialDirectory = _viewModel.PackagesDirectory };
        if (dlg.ShowDialog() == true) _viewModel.PackagesDirectory = dlg.FolderName;
    }

    private void BrowseWwwRoot_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select Default Local Sites (www) Root", InitialDirectory = _viewModel.DefaultWwwRoot };
        if (dlg.ShowDialog() == true) _viewModel.DefaultWwwRoot = dlg.FolderName;
    }

    private void BrowseAddonsDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select Addons Install Directory", InitialDirectory = _viewModel.AddonsDirectory };
        if (dlg.ShowDialog() == true) _viewModel.AddonsDirectory = dlg.FolderName;
    }

    private void OpenGitHubRepo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/BlackHatLK/BlackBoard") { UseShellExecute = true });
        }
        catch { }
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
            return;
        }

        if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _viewModel.ToggleSidebarCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (_viewModel.ActiveSection == "Code")
        {
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                _viewModel.Ide.UndoExplorerActionCommand.Execute(null);
                e.Handled = true;
            }
            else if (((e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) ||
                      (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))) &&
                     e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                _viewModel.Ide.RedoExplorerActionCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _viewModel.Ide.SaveActiveTabCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                _viewModel.Ide.SaveAllTabsCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _viewModel.Ide.OpenQuickOpenCommand.Execute(string.Empty);
                e.Handled = true;
            }
            else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _viewModel.Ide.OpenQuickOpenCommand.Execute(":");
                e.Handled = true;
            }
            else if (e.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                _viewModel.Ide.ShowSearchSidebarCommand.Execute(null);
                CodeExplorerView.FocusSearchInput();
                e.Handled = true;
            }
            else if (e.Key == Key.Oem3 && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _viewModel.Ide.ToggleTerminalCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _viewModel.Ide.CloseTabCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.F12 && _viewModel.ActiveSection == "Browser" && _webViewInitialized)
        {
            PreviewWebView.CoreWebView2?.OpenDevToolsWindow();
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

        try
        {
            if (string.Equals(PreviewWebView.Source?.AbsoluteUri, url, StringComparison.OrdinalIgnoreCase))
                PreviewWebView.Reload();
            else
                PreviewWebView.CoreWebView2?.Navigate(url);
        }
        catch { }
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
