using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BlackBoard.App.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace BlackBoard.App.Views;

public partial class VsCodeEditorControl : UserControl
{
    private IdeWorkspaceViewModel? _vm;
    private bool _webViewInitialized;
    private bool _monacoReady;

    public event Action? SearchInFilesShortcutPressed;

    public VsCodeEditorControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += async (_, _) => await EnsureMonacoAsync();
    }

    public void FocusQuickOpen()
    {
        Dispatcher.BeginInvoke(() =>
        {
            QuickOpenBox.Focus();
            QuickOpenBox.SelectAll();
        });
    }

    public void FocusTerminalInput()
    {
        Dispatcher.BeginInvoke(() => TerminalInputBox.Focus());
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.MonacoOpenModel -= OnMonacoOpenModel;
            _vm.MonacoRevealLocation -= OnMonacoRevealLocation;
            _vm.MonacoCloseModel -= OnMonacoCloseModel;
            _vm.MonacoRenameModel -= OnMonacoRenameModel;
            _vm.MonacoThemeChanged -= OnMonacoThemeChanged;
            _vm.MonacoRequestSave -= OnMonacoRequestSave;
            _vm.MonacoRunAction -= OnMonacoRunAction;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }

        _vm = e.NewValue as IdeWorkspaceViewModel;
        if (_vm is not null)
        {
            _vm.MonacoOpenModel += OnMonacoOpenModel;
            _vm.MonacoRevealLocation += OnMonacoRevealLocation;
            _vm.MonacoCloseModel += OnMonacoCloseModel;
            _vm.MonacoRenameModel += OnMonacoRenameModel;
            _vm.MonacoThemeChanged += OnMonacoThemeChanged;
            _vm.MonacoRequestSave += OnMonacoRequestSave;
            _vm.MonacoRunAction += OnMonacoRunAction;
            _vm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IdeWorkspaceViewModel.IsQuickOpenVisible) && _vm?.IsQuickOpenVisible == true)
            FocusQuickOpen();
        else if (e.PropertyName == nameof(IdeWorkspaceViewModel.IsTerminalVisible) && _vm?.IsTerminalVisible == true)
            FocusTerminalInput();
        else if (e.PropertyName == nameof(IdeWorkspaceViewModel.TerminalOutput))
            Dispatcher.BeginInvoke(() => TerminalOutputBox.ScrollToEnd());
    }

    private async Task EnsureMonacoAsync()
    {
        if (_webViewInitialized) return;
        try
        {
            await CodeWebView.EnsureCoreWebView2Async();
            _webViewInitialized = true;
            CodeWebView.CoreWebView2.WebMessageReceived += CodeWebView_WebMessageReceived;

            string htmlPath = Path.Combine(AppContext.BaseDirectory, "Assets", "monaco-editor.html");
            if (File.Exists(htmlPath))
                CodeWebView.CoreWebView2.NavigateToString(File.ReadAllText(htmlPath));
        }
        catch { }
    }

    private async void CodeWebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_vm is null) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            string type = doc.RootElement.GetProperty("type").GetString() ?? string.Empty;

            switch (type)
            {
                case "ready":
                    _monacoReady = true;
                    _vm.NotifyThemeChanged();
                    if (_vm.ActiveTab is { } tab)
                        await ExecAsync($"openModel({Js(tab.FullPath)}, {Js(tab.Content)}, {Js(tab.Language)}, null);");
                    break;

                case "dirty":
                    _vm.NotifyMonacoDirty(
                        doc.RootElement.GetProperty("path").GetString() ?? string.Empty,
                        doc.RootElement.GetProperty("isDirty").GetBoolean());
                    break;

                case "cursor":
                    _vm.NotifyMonacoCursor(
                        doc.RootElement.GetProperty("line").GetInt32(),
                        doc.RootElement.GetProperty("column").GetInt32(),
                        doc.RootElement.TryGetProperty("selectionLength", out var sl) ? sl.GetInt32() : 0);
                    break;

                case "save":
                    _vm.CommitMonacoSave(
                        doc.RootElement.GetProperty("path").GetString() ?? string.Empty,
                        doc.RootElement.GetProperty("content").GetString() ?? string.Empty);
                    break;

                case "shortcut":
                    HandleMonacoShortcut(doc.RootElement.GetProperty("name").GetString() ?? string.Empty);
                    break;
            }
        }
        catch { }
    }

    private void HandleMonacoShortcut(string name)
    {
        if (_vm is null) return;
        switch (name)
        {
            case "quickOpen":
                _vm.OpenQuickOpenCommand.Execute(string.Empty);
                break;
            case "goToLine":
                _vm.OpenQuickOpenCommand.Execute(":");
                break;
            case "searchInFiles":
                _vm.ShowSearchSidebarCommand.Execute(null);
                SearchInFilesShortcutPressed?.Invoke();
                break;
            case "toggleTerminal":
                _vm.ToggleTerminalCommand.Execute(null);
                break;
            case "closeTab":
                _vm.CloseTabCommand.Execute(null);
                break;
        }
    }

    private async void OnMonacoOpenModel(string path, string content, string lang, string theme)
    {
        await EnsureMonacoAsync();
        if (!_monacoReady) return;
        await ExecAsync($"openModel({Js(path)}, {Js(content)}, {Js(lang)}, {Js(theme)});");
    }

    private async void OnMonacoRevealLocation(string path, int line, int col)
    {
        if (!_monacoReady) return;
        await ExecAsync($"revealLocation({Js(path)}, {line}, {col});");
    }

    private async void OnMonacoCloseModel(string path)
    {
        if (!_monacoReady) return;
        await ExecAsync($"closeModel({Js(path)});");
    }

    private async void OnMonacoRenameModel(string oldPath, string newPath, string newLang)
    {
        if (!_monacoReady) return;
        await ExecAsync($"renameModel({Js(oldPath)}, {Js(newPath)}, {Js(newLang)});");
    }

    private async void OnMonacoThemeChanged(string themeMode, string accentHex)
    {
        if (!_monacoReady) return;
        await ExecAsync($"applyTheme({Js(themeMode)}, {Js(accentHex)});");
    }

    private async void OnMonacoRequestSave(string targetPath)
    {
        if (!_monacoReady) return;
        await ExecAsync($"saveModel({Js(targetPath)});");
    }

    private async void OnMonacoRunAction(string action)
    {
        if (!_monacoReady) return;
        await ExecAsync($"runEditorAction({Js(action)});");
    }

    private async Task ExecAsync(string script)
    {
        if (!_webViewInitialized) return;
        try { await CodeWebView.CoreWebView2.ExecuteScriptAsync(script); } catch { }
    }

    private static string Js(string value) => JsonSerializer.Serialize(value);

    private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is EditorTab tab)
            _vm?.SelectTabCommand.Execute(tab);
    }

    private void Tab_MiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement fe && fe.DataContext is EditorTab tab)
        {
            _vm?.CloseTabCommand.Execute(tab);
            e.Handled = true;
        }
    }

    private void QuickOpenBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Escape)
        {
            _vm.CloseQuickOpenCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _vm.AcceptQuickOpenCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && QuickOpenList.Items.Count > 0)
        {
            QuickOpenList.SelectedIndex = Math.Min(QuickOpenList.Items.Count - 1, QuickOpenList.SelectedIndex + 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && QuickOpenList.Items.Count > 0)
        {
            QuickOpenList.SelectedIndex = Math.Max(0, QuickOpenList.SelectedIndex - 1);
            e.Handled = true;
        }
    }

    private void QuickOpenList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (QuickOpenList.SelectedItem is QuickOpenItem item)
            _vm?.AcceptQuickOpenCommand.Execute(item);
    }

    private void TerminalInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.RunTerminalCommandCommand.Execute(null);
            e.Handled = true;
        }
    }
}
