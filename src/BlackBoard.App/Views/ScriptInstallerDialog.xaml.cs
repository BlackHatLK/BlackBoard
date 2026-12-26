using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BlackBoard.Core.Models;
using BlackBoard.Core.Services;

namespace BlackBoard.App.Views;

public partial class ScriptInstallerDialog : Window
{
    private readonly List<InstallableScript> _allScripts = ScriptInstallerService.GetAvailableScripts();
    private readonly ScriptInstallerService _installer = new();
    private readonly MariaDbService _mariaDbService;
    private readonly string _packagesDirectory;
    private readonly int _mariaDbPort;

    private string _activeCategory = "All";
    private CancellationTokenSource? _installCts;
    private bool _isInstalling;

    public ScriptInstallResult? CompletedResult { get; private set; }
    public bool LaunchBrowserRequested { get; private set; }

    public ScriptInstallerDialog(
        IEnumerable<LocalSite> sites,
        LocalSite? preselectedSite,
        MariaDbService mariaDbService,
        string packagesDirectory,
        int mariaDbPort)
    {
        InitializeComponent();
        _mariaDbService = mariaDbService;
        _packagesDirectory = packagesDirectory;
        _mariaDbPort = mariaDbPort;

        var siteList = sites.ToList();
        TargetSiteCombo.ItemsSource = siteList;
        TargetSiteCombo.SelectedItem = preselectedSite ?? siteList.FirstOrDefault();

        ApplyFilter();
        if (ScriptsListBox.Items.Count > 0)
            ScriptsListBox.SelectedIndex = 0;
    }

    private void ApplyFilter()
    {
        string q = FilterBox.Text.Trim();
        var filtered = _allScripts.Where(s =>
            (_activeCategory == "All" || s.Category.Equals(_activeCategory, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrEmpty(q) ||
             s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             s.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             s.Description.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var prev = ScriptsListBox.SelectedItem as InstallableScript;
        ScriptsListBox.ItemsSource = filtered;
        if (prev is not null && filtered.Contains(prev))
            ScriptsListBox.SelectedItem = prev;
        else if (filtered.Count > 0)
            ScriptsListBox.SelectedIndex = 0;
    }

    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button clicked || clicked.Tag is not string cat) return;
        _activeCategory = cat;

        foreach (var child in CategoryPanel.Children.OfType<Button>())
            child.Style = (Style)FindResource(ReferenceEquals(child, clicked) ? "AccentButtonStyle" : "SubtleButtonStyle");

        ApplyFilter();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ScriptsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectedScriptDetails();
    private void TargetSiteCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectedScriptDetails();
    private void InstallPathOption_Changed(object sender, TextChangedEventArgs e) => UpdateResolvedPathPreview();

    private void UpdateSelectedScriptDetails()
    {
        if (ScriptsListBox.SelectedItem is not InstallableScript script) return;

        SelectedNameText.Text = script.Name;
        SelectedMetaText.Text = $"v{script.Version} • {script.Category}";
        SelectedDescText.Text = script.Description;
        SelectedIconText.Text = script.Icon;

        try
        {
            SelectedBadgeBorder.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(script.BadgeColor)!;
        }
        catch { }

        CreateDbCheckBox.IsChecked = script.RequiresDatabase;
        ClearTargetCheckBox.IsChecked = !script.IsSinglePhpFile;

        if (TargetSiteCombo.SelectedItem is LocalSite site)
            DbNameBox.Text = ScriptInstallerService.SuggestDatabaseName(site, script);

        UpdateResolvedPathPreview();
    }

    private void UpdateResolvedPathPreview()
    {
        if (TargetSiteCombo.SelectedItem is not LocalSite site)
        {
            ResolvedPathText.Text = "Create a Local Site first before installing an app.";
            return;
        }

        string sub = SubfolderBox.Text.Trim().Trim('/', '\\');
        string full = string.IsNullOrEmpty(sub)
            ? site.DocumentRoot
            : Path.Combine(site.DocumentRoot, sub.Replace('/', Path.DirectorySeparatorChar));
        ResolvedPathText.Text = $"Target: {full}";
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling) return;
        if (ScriptsListBox.SelectedItem is not InstallableScript script) return;
        if (TargetSiteCombo.SelectedItem is not LocalSite site)
        {
            MessageBox.Show("Please create a Local Site first.", "No Local Site", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _isInstalling = true;
        _installCts = new CancellationTokenSource();
        InstallBtn.IsEnabled = false;
        OpenInstalledBtn.Visibility = Visibility.Collapsed;
        CancelBtn.Content = "Cancel Download";
        InstallProgressBar.Visibility = Visibility.Visible;
        InstallProgressBar.IsIndeterminate = true;
        InstallProgressBar.Value = 0;

        var progress = new Progress<ScriptInstallProgress>(p =>
        {
            InstallProgressBar.IsIndeterminate = p.IsIndeterminate;
            if (!p.IsIndeterminate) InstallProgressBar.Value = p.Percent;
            ProgressStatusText.Text = p.Status;
        });

        var result = await _installer.InstallAsync(
            script,
            site,
            SubfolderBox.Text,
            ClearTargetCheckBox.IsChecked == true,
            CreateDbCheckBox.IsChecked == true,
            DbNameBox.Text,
            _packagesDirectory,
            _mariaDbPort,
            _mariaDbService,
            progress,
            _installCts.Token);

        _isInstalling = false;
        _installCts.Dispose();
        _installCts = null;
        InstallProgressBar.IsIndeterminate = false;
        CancelBtn.Content = "Close";
        InstallBtn.IsEnabled = true;

        CompletedResult = result;
        ProgressStatusText.Text = result.Message;

        if (result.Success)
        {
            InstallProgressBar.Value = 100;
            OpenInstalledBtn.Visibility = Visibility.Visible;
        }
    }

    private void OpenInstalled_Click(object sender, RoutedEventArgs e)
    {
        LaunchBrowserRequested = true;
        DialogResult = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling)
        {
            _installCts?.Cancel();
            return;
        }

        DialogResult = CompletedResult?.Success == true;
        Close();
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
