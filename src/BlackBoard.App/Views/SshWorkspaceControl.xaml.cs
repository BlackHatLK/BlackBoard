using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BlackBoard.App.ViewModels;
using BlackBoard.Core.Models;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace BlackBoard.App.Views;

public partial class SshWorkspaceControl : UserControl
{
    private SshWorkspaceViewModel? _vm;
    private Task? _webViewInitTask;
    private bool _webViewInitialized;
    private bool _terminalReady;
    private readonly StringBuilder _pendingOutput = new();
    private readonly object _pendingLock = new();

    public SshWorkspaceControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += async (_, _) => await EnsureTerminalWebViewAsync();
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true)
            {
                await EnsureTerminalWebViewAsync();
                if (_terminalReady)
                {
                    PostTerminalMessage(new { type = "fit" });
                    PostTerminalMessage(new { type = "focus" });
                }
            }
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.TerminalOutputChunk -= OnTerminalOutputChunk;
            _vm.TerminalClearRequested -= OnTerminalClearRequested;
            _vm.TerminalFocusRequested -= OnTerminalFocusRequested;
            _vm.TerminalThemeChanged -= OnTerminalThemeChanged;
        }

        _vm = e.NewValue as SshWorkspaceViewModel;
        if (_vm is not null)
        {
            _vm.TerminalOutputChunk += OnTerminalOutputChunk;
            _vm.TerminalClearRequested += OnTerminalClearRequested;
            _vm.TerminalFocusRequested += OnTerminalFocusRequested;
            _vm.TerminalThemeChanged += OnTerminalThemeChanged;
        }
    }

    private Task EnsureTerminalWebViewAsync()
    {
        if (_webViewInitialized) return Task.CompletedTask;
        _webViewInitTask ??= InitializeTerminalWebViewCoreAsync();
        return _webViewInitTask;
    }

    private async Task InitializeTerminalWebViewCoreAsync()
    {
        try
        {
            await SshTerminalWebView.EnsureCoreWebView2Async();
            _webViewInitialized = true;
            SshTerminalWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            SshTerminalWebView.CoreWebView2.WebMessageReceived += SshTerminalWebView_WebMessageReceived;

            string htmlPath = Path.Combine(AppContext.BaseDirectory, "Assets", "ssh-terminal.html");
            if (File.Exists(htmlPath))
                SshTerminalWebView.CoreWebView2.NavigateToString(File.ReadAllText(htmlPath));
        }
        catch
        {
            _webViewInitTask = null;
        }
    }

    private void SshTerminalWebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_vm is null) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            string type = doc.RootElement.GetProperty("type").GetString() ?? string.Empty;

            switch (type)
            {
                case "ready":
                    _terminalReady = true;
                    _vm.NotifyThemeChanged();
                    if (doc.RootElement.TryGetProperty("cols", out var c) && doc.RootElement.TryGetProperty("rows", out var r))
                        _vm.ResizeTerminal(c.GetInt32(), r.GetInt32());

                    string buffered;
                    lock (_pendingLock)
                    {
                        buffered = _pendingOutput.ToString();
                        _pendingOutput.Clear();
                    }
                    if (!string.IsNullOrEmpty(buffered))
                        PostTerminalMessage(new { type = "write", data = buffered });
                    break;

                case "input":
                    string data = doc.RootElement.GetProperty("data").GetString() ?? string.Empty;
                    if (!string.IsNullOrEmpty(data))
                        _vm.SendRawTerminalInput(data);
                    break;

                case "resize":
                    _vm.ResizeTerminal(
                        doc.RootElement.GetProperty("cols").GetInt32(),
                        doc.RootElement.GetProperty("rows").GetInt32());
                    break;

                case "copy":
                    string sel = doc.RootElement.GetProperty("text").GetString() ?? string.Empty;
                    if (!string.IsNullOrEmpty(sel))
                        try { Clipboard.SetText(sel); } catch { }
                    break;

                case "requestPaste":
                    _vm.PasteToTerminalCommand.Execute(null);
                    break;
            }
        }
        catch { }
    }

    private void OnTerminalOutputChunk(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;

        if (!_terminalReady)
        {
            lock (_pendingLock)
            {
                _pendingOutput.Append(chunk);
                if (_pendingOutput.Length > 32000)
                    _pendingOutput.Remove(0, _pendingOutput.Length - 24000);
            }
            return;
        }

        Dispatcher.BeginInvoke(() => PostTerminalMessage(new { type = "write", data = chunk }));
    }

    private void OnTerminalClearRequested() =>
        Dispatcher.BeginInvoke(() => PostTerminalMessage(new { type = "clear" }));

    private void OnTerminalFocusRequested() =>
        Dispatcher.BeginInvoke(() =>
        {
            SshTerminalWebView.Focus();
            PostTerminalMessage(new { type = "focus" });
        });

    private void OnTerminalThemeChanged(string mode, string accent) =>
        Dispatcher.BeginInvoke(() => PostTerminalMessage(new { type = "theme", mode, accent }));

    private void PostTerminalMessage(object payload)
    {
        if (!_webViewInitialized || SshTerminalWebView.CoreWebView2 is null) return;
        try
        {
            SshTerminalWebView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
        }
        catch { }
    }

    private void SshPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            _vm.Password = SshPasswordBox.Password;
    }

    private void LoginInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.ToggleConnectCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void BrowseKey_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Select SSH Private Key",
            Filter = "SSH Keys (*.pem;*.ppk;*.key;id_*)|*.pem;*.ppk;*.key;id_*|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
            _vm.PrivateKeyPath = dlg.FileName;
    }

    private void LocalPathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.RefreshLocalCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async void RemotePathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm is not null)
        {
            await _vm.NavigateRemotePathAsync();
            e.Handled = true;
        }
    }

    private void InlineBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.SelectAll();
            });
        }
    }

    private void LocalInlineBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.CommitLocalInlineCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm?.CancelLocalInlineCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void RemoteInlineBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.CommitRemoteInlineCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm?.CancelRemoteInlineCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ChmodBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.CommitChmodCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm?.CancelChmodCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null && source is not ListBoxItem)
            source = VisualTreeHelper.GetParent(source);

        if (source is ListBoxItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void LocalList_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.F2) { _vm.BeginLocalInlineCommand.Execute("Rename"); e.Handled = true; }
        else if (e.Key == Key.Delete) { _vm.DeleteLocalSelectedCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Back) { _vm.NavigateLocalUpCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.F5) { _vm.RefreshLocalCommand.Execute(null); e.Handled = true; }
    }

    private void RemoteList_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.F2) { _vm.BeginRemoteInlineCommand.Execute("Rename"); e.Handled = true; }
        else if (e.Key == Key.Delete) { _vm.DeleteRemoteSelectedCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Back) { _vm.NavigateRemoteUpCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.F5) { _vm.RefreshRemoteCommand.Execute(null); e.Handled = true; }
    }

    private void LocalList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is RemoteFileItem item)
            _vm?.ActivateLocalItem(item);
    }

    private async void RemoteList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is RemoteFileItem item && _vm is not null)
            await _vm.ActivateRemoteItemAsync(item);
    }
}
