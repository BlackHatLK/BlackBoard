using System.Windows;
using BlackBoard.Core.Models;
using BlackBoard.Core.Services;

namespace BlackBoard.App.Views;

public partial class DownloadDialog : Window
{
    private readonly CatalogPackage _package;
    private readonly string _packagesRoot;
    private readonly PackageDownloaderService _downloader;
    private readonly CancellationTokenSource _cts = new();
    private bool _finished;

    public bool InstallSucceeded { get; private set; }
    public string? InstalledPath { get; private set; }
    public string? ErrorMessage { get; private set; }

    public DownloadDialog(CatalogPackage package, string packagesRoot, PackageDownloaderService downloader)
    {
        InitializeComponent();
        _package = package;
        _packagesRoot = packagesRoot;
        _downloader = downloader;

        TitleText.Text = $"Installing {package.Name} v{package.Version}";
        SubtitleText.Text = package.DownloadUrl;

        Loaded += async (_, _) => await StartDownloadAsync();
    }

    private async Task StartDownloadAsync()
    {
        var progress = new Progress<DownloadProgressInfo>(info =>
        {
            StageText.Text = info.Stage;
            PercentText.Text = $"{info.Percent:0}%";
            ProgressFill.Width = Math.Clamp(info.Percent, 0, 100) / 100.0 * 384.0;

            if (info.TotalBytes is > 0)
            {
                BytesText.Text = $"{FormatMb(info.BytesReceived)} / {FormatMb(info.TotalBytes.Value)}";
            }
            else if (info.BytesReceived > 0)
            {
                BytesText.Text = FormatMb(info.BytesReceived);
            }

            SpeedText.Text = info.SpeedBytesPerSecond > 0
                ? $"{info.SpeedBytesPerSecond / (1024 * 1024):0.00} MB/s"
                : string.Empty;
        });

        try
        {
            InstalledPath = await _downloader.DownloadAndInstallAsync(_package, _packagesRoot, progress, _cts.Token);
            InstallSucceeded = true;
            _finished = true;
            CancelOrCloseBtn.Content = "Done";
            await Task.Delay(500);
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "Download canceled by user.";
            _finished = true;
            DialogResult = false;
            Close();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StageText.Text = $"Error: {ex.Message}";
            PercentText.Text = "Failed";
            _finished = true;
            CancelOrCloseBtn.Content = "Close";
        }
    }

    private void CancelOrClose_Click(object sender, RoutedEventArgs e)
    {
        if (!_finished)
        {
            CancelOrCloseBtn.IsEnabled = false;
            StageText.Text = "Canceling...";
            _cts.Cancel();
        }
        else
        {
            DialogResult = InstallSucceeded;
            Close();
        }
    }

    private static string FormatMb(long bytes) => $"{bytes / (1024.0 * 1024.0):0.0} MB";
}
