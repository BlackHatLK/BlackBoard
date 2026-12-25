using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using BlackBoard.Core.Models;
using Microsoft.Win32;

namespace BlackBoard.App.Views;

public partial class AddSiteDialog : Window
{
    private readonly string _defaultWwwRoot;
    private string _selectedFaviconPath = string.Empty;
    private bool _customRootEdited;
    private bool _isInitialized;

    public LocalSite? CreatedSite { get; private set; }

    public AddSiteDialog(string defaultWwwRoot)
    {
        _defaultWwwRoot = string.IsNullOrWhiteSpace(defaultWwwRoot) ? @"C:\www" : defaultWwwRoot;
        InitializeComponent();
        DocumentRootBox.Text = Path.Combine(_defaultWwwRoot, "myproject");
        DocumentRootBox.TextChanged += (_, _) => _customRootEdited = true;
        _isInitialized = true;
        UpdatePreviewUrl(this, null);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void ChooseFavicon_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose Website Favicon",
            Filter = "Icon & Image Files (*.ico;*.png;*.jpg;*.jpeg)|*.ico;*.png;*.jpg;*.jpeg|All Files (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == true)
        {
            _selectedFaviconPath = dlg.FileName;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(_selectedFaviconPath);
                bmp.EndInit();

                FaviconPreviewImg.Source = bmp;
                FaviconPreviewImg.Visibility = Visibility.Visible;
                FaviconFallbackText.Visibility = Visibility.Collapsed;
            }
            catch
            {
                _selectedFaviconPath = string.Empty;
            }
        }
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select Custom www Document Root",
            InitialDirectory = Directory.Exists(_defaultWwwRoot) ? _defaultWwwRoot : @"C:\"
        };

        if (dlg.ShowDialog(this) == true)
        {
            DocumentRootBox.Text = dlg.FolderName;
            _customRootEdited = true;
        }
    }

    private void UpdatePreviewUrl(object sender, RoutedEventArgs? e)
    {
        if (!_isInitialized || LivePreviewUrlText is null || DomainNameBox is null) return;

        string clean = NormalizeSlug(DomainNameBox.Text);
        if (string.IsNullOrEmpty(clean)) clean = "myproject";

        if (!_customRootEdited && DocumentRootBox is not null)
        {
            bool prev = _customRootEdited;
            DocumentRootBox.Text = Path.Combine(_defaultWwwRoot, clean);
            _customRootEdited = prev;
        }

        if (string.IsNullOrEmpty(_selectedFaviconPath) && FaviconFallbackText is not null)
        {
            FaviconFallbackText.Text = clean[..1].ToUpperInvariant();
        }

        bool ssl = SslCheckBox?.IsChecked == true;
        int port = int.TryParse(PortBox?.Text, out int p) && p > 0 ? p : 80;
        string portSuffix = port is 80 or 443 ? "" : $":{port}";

        LivePreviewUrlText.Text = $"Preview: {(ssl ? "https" : "http")}://{clean}.local{portSuffix}";
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        string slug = NormalizeSlug(DomainNameBox.Text);
        if (string.IsNullOrWhiteSpace(slug))
        {
            MessageBox.Show(this, "Please enter a valid local domain name.", "BlackBoard", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string domain = slug.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ? slug : $"{slug}.local";
        int port = int.TryParse(PortBox.Text, out int p) && p > 0 ? p : 80;

        string webServer = (WebServerCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Nginx";
        string runtime = (RuntimeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "PHP 8.4 (NTS)";
        string database = (DatabaseCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "None";

        CreatedSite = new LocalSite
        {
            Domain = domain,
            DocumentRoot = string.IsNullOrWhiteSpace(DocumentRootBox.Text)
                ? Path.Combine(_defaultWwwRoot, slug)
                : DocumentRootBox.Text.Trim(),
            WebServer = webServer,
            Runtime = runtime,
            Database = database,
            Port = port,
            SslEnabled = SslCheckBox.IsChecked == true,
            FaviconPath = _selectedFaviconPath
        };

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static string NormalizeSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.Trim().ToLowerInvariant();
        if (s.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            s = s[..^6];
        return new string(s.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '.').ToArray()).Trim('.');
    }
}
