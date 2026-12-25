using System.Windows;
using BlackBoard.App.Services;
using BlackBoard.App.ViewModels;
using BlackBoard.App.Views;
using BlackBoard.Core.Services;

namespace BlackBoard.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settingsService = new SettingsService();
        var settings = settingsService.Load();

        ThemeManager.ApplyTheme(settings.ThemeMode);
        ThemeManager.ApplyAccent(settings.AccentHex);

        var splash = new SplashWindow();
        splash.Show();

        splash.UpdateStatus("Loading ElevantTech BlackBoard...", 18);
        await Task.Delay(150);

        var portScanner = new PortScanner();
        var catalogService = new PackageCatalogService();
        var downloaderService = new PackageDownloaderService();
        var processManager = new ServerProcessManager();
        var hostsService = new HostsFileService();
        var localSiteHost = new LocalSiteHostService();
        var tunnelService = new CloudflareTunnelService();

        splash.UpdateStatus("Syncing package catalog...", 45);
        var (manifest, _, catalogMsg) = await catalogService.LoadCatalogAsync(settings.CatalogUrl, settings.PackagesDirectory);

        splash.UpdateStatus("Starting required servers & local site router...", 72);
        int autoStarted = await Task.Run(() =>
        {
            localSiteHost.SyncAndStart(settings.Sites, settings.PackagesDirectory);
            return processManager.AutoStartRequiredServers(manifest.Packages, settings.Sites);
        });

        splash.UpdateStatus("Scanning active BlackBoard ports...", 90);
        var initialPorts = await Task.Run(() => portScanner.GetListeningPorts());

        string startupMsg = autoStarted > 0
            ? $"{catalogMsg} Auto-started {autoStarted} required server(s)."
            : catalogMsg;

        var viewModel = new MainViewModel(
            settingsService,
            portScanner,
            catalogService,
            downloaderService,
            processManager,
            hostsService,
            localSiteHost,
            tunnelService,
            settings,
            initialPorts,
            manifest,
            startupMsg);

        var mainWindow = new MainWindow(viewModel);
        MainWindow = mainWindow;

        splash.UpdateStatus("Ready", 100);
        await Task.Delay(150);

        mainWindow.Show();
        await splash.FadeOutAndCloseAsync();
    }
}
