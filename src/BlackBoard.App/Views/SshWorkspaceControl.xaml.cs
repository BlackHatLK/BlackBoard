using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BlackBoard.App.ViewModels;
using BlackBoard.Core.Models;
using Microsoft.Win32;

namespace BlackBoard.App.Views;

public partial class SshWorkspaceControl : UserControl
{
    private SshWorkspaceViewModel? _vm;

    public SshWorkspaceControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        _vm = e.NewValue as SshWorkspaceViewModel;
        if (_vm is not null)
            _vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SshWorkspaceViewModel.TerminalOutput))
            Dispatcher.BeginInvoke(() => SshTerminalOutputBox.ScrollToEnd());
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

    private void SshTerminalInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Enter)
        {
            _vm.SendTerminalCommandCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            _vm.RecallHistory(-1);
            SshTerminalInputBox.CaretIndex = SshTerminalInputBox.Text.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            _vm.RecallHistory(1);
            SshTerminalInputBox.CaretIndex = SshTerminalInputBox.Text.Length;
            e.Handled = true;
        }
    }

    private void LocalPathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.RefreshLocalCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void RemotePathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.RefreshRemoteCommand.Execute(null);
            e.Handled = true;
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
