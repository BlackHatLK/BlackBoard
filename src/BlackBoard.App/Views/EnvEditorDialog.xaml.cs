using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BlackBoard.Core.Models;

namespace BlackBoard.App.Views;

public partial class EnvEditorDialog : Window
{
    private readonly string _envPath;
    private readonly List<(TextBox KeyBox, TextBox ValBox, Grid Row)> _rows = [];

    public EnvEditorDialog(LocalSite site)
    {
        InitializeComponent();
        Directory.CreateDirectory(site.DocumentRoot);
        _envPath = Path.Combine(site.DocumentRoot, ".env");

        TitleText.Text = $".env Manager — {site.Domain}";
        PathText.Text = _envPath;
        LoadEnv(site);
    }

    private void LoadEnv(LocalSite site)
    {
        if (File.Exists(_envPath))
        {
            foreach (var raw in File.ReadAllLines(_envPath))
            {
                string line = raw.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;
                int eq = line.IndexOf('=');
                if (eq > 0)
                    AddRow(line[..eq].Trim(), line[(eq + 1)..].Trim());
            }
        }
        else
        {
            AddRow("APP_NAME", site.Domain);
            AddRow("APP_ENV", "local");
            AddRow("APP_URL", site.PreviewUrl);
            AddRow("DB_HOST", "127.0.0.1");
            AddRow("DB_PORT", "3306");
            AddRow("DB_USERNAME", "root");
            AddRow("DB_PASSWORD", "");
        }
    }

    private void AddRow(string key, string value)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var keyBox = new TextBox
        {
            Text = key,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            Style = (Style)FindResource("ModernTextBoxStyle"),
            Margin = new Thickness(0, 0, 6, 0)
        };
        var valBox = new TextBox
        {
            Text = value,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            Style = (Style)FindResource("ModernTextBoxStyle"),
            Margin = new Thickness(0, 0, 6, 0)
        };
        var delBtn = new Button
        {
            Content = "✕",
            Style = (Style)FindResource("DangerButtonStyle"),
            Padding = new Thickness(7, 3, 7, 3)
        };

        var entry = (keyBox, valBox, row);
        delBtn.Click += (_, _) =>
        {
            _rows.Remove(entry);
            RowsPanel.Children.Remove(row);
        };

        Grid.SetColumn(keyBox, 0);
        Grid.SetColumn(valBox, 1);
        Grid.SetColumn(delBtn, 2);

        row.Children.Add(keyBox);
        row.Children.Add(valBox);
        row.Children.Add(delBtn);

        _rows.Add(entry);
        RowsPanel.Children.Add(row);
    }

    private void AddRow_Click(object sender, RoutedEventArgs e) => AddRow("NEW_KEY", "");

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var lines = new List<string> { "# Managed by BlackBoard .env Addon" };
        foreach (var (k, v, _) in _rows)
        {
            string key = k.Text.Trim();
            if (string.IsNullOrEmpty(key)) continue;
            lines.Add($"{key}={v.Text}");
        }
        File.WriteAllLines(_envPath, lines);
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
