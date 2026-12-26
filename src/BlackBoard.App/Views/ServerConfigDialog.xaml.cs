using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BlackBoard.Core.Models;
using BlackBoard.Core.Services;

namespace BlackBoard.App.Views;

public partial class ServerConfigDialog : Window
{
    private readonly CatalogPackage _package;
    private readonly ServerConfigService _configService;
    private readonly ServerConfigDocument _document;
    private readonly Dictionary<string, FrameworkElement> _controls = new(StringComparer.OrdinalIgnoreCase);

    public bool RestartRequested { get; private set; }
    public string ResultMessage { get; private set; } = string.Empty;

    public ServerConfigDialog(CatalogPackage package, ServerConfigService configService)
    {
        InitializeComponent();
        _package = package;
        _configService = configService;
        _document = configService.LoadSchema(package);

        TitleText.Text = $"{package.Name} Configuration";
        SubtitleText.Text = $"v{package.InstalledVersion} • Visual Form Editor";
        SummaryText.Text = _document.Summary;
        ConfigPathText.Text = _document.ConfigFilePath;

        if (package.IsRunning && package.IsBackgroundService)
            SaveAndRestartBtn.Visibility = Visibility.Visible;

        BuildForm();
    }

    private void BuildForm()
    {
        FormHost.Children.Clear();
        _controls.Clear();

        foreach (var group in _document.Fields.GroupBy(f => f.Section))
        {
            var header = new TextBlock
            {
                Text = group.Key.ToUpperInvariant(),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(2, 4, 0, 6)
            };
            header.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            FormHost.Children.Add(header);

            var card = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 12)
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

            var stack = new StackPanel();
            bool first = true;

            foreach (var field in group)
            {
                if (!first)
                {
                    var sep = new Border
                    {
                        Height = 1,
                        Margin = new Thickness(0, 7, 0, 7)
                    };
                    sep.SetResourceReference(Border.BackgroundProperty, "BorderSubtleBrush");
                    stack.Children.Add(sep);
                }
                first = false;

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });

                var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                var lbl = new TextBlock
                {
                    Text = field.Label,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold
                };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                labelStack.Children.Add(lbl);

                if (!string.IsNullOrWhiteSpace(field.Description))
                {
                    var desc = new TextBlock
                    {
                        Text = field.Description,
                        FontSize = 10.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 0)
                    };
                    desc.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                    labelStack.Children.Add(desc);
                }

                Grid.SetColumn(labelStack, 0);
                row.Children.Add(labelStack);

                FrameworkElement editor = CreateEditorControl(field);
                editor.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(editor, 1);
                row.Children.Add(editor);

                _controls[field.Key] = editor;
                stack.Children.Add(row);
            }

            card.Child = stack;
            FormHost.Children.Add(card);
        }
    }

    private FrameworkElement CreateEditorControl(ServerConfigField field)
    {
        switch (field.FieldType)
        {
            case ServerConfigFieldType.Toggle:
                var cb = new CheckBox
                {
                    IsChecked = field.BoolValue,
                    Content = field.BoolValue ? "Enabled" : "Disabled",
                    FontSize = 11.5,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Cursor = Cursors.Hand
                };
                cb.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
                cb.Checked += (_, _) => cb.Content = "Enabled";
                cb.Unchecked += (_, _) => cb.Content = "Disabled";
                return cb;

            case ServerConfigFieldType.Select:
                var combo = new ComboBox
                {
                    ItemsSource = field.Options,
                    SelectedItem = field.Options.Contains(field.Value) ? field.Value : field.Options.FirstOrDefault(),
                    Style = (Style)FindResource("ModernComboBoxStyle")
                };
                return combo;

            default:
                var tb = new TextBox
                {
                    Text = field.Value,
                    Style = (Style)FindResource("ModernTextBoxStyle"),
                    FontFamily = field.FieldType == ServerConfigFieldType.Number
                        ? new System.Windows.Media.FontFamily("Consolas")
                        : FontFamily
                };
                return tb;
        }
    }

    private void CollectFormValues()
    {
        foreach (var field in _document.Fields)
        {
            if (!_controls.TryGetValue(field.Key, out var ctrl)) continue;
            switch (ctrl)
            {
                case CheckBox cb:
                    field.BoolValue = cb.IsChecked == true;
                    break;
                case ComboBox combo:
                    field.Value = combo.SelectedItem?.ToString() ?? field.DefaultValue;
                    break;
                case TextBox tb:
                    field.Value = tb.Text.Trim();
                    break;
            }
        }
    }

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        foreach (var field in _document.Fields)
        {
            field.Value = field.DefaultValue;
            field.BoolValue = field.DefaultBoolValue;
        }
        BuildForm();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Commit(restart: false);
    private void SaveAndRestart_Click(object sender, RoutedEventArgs e) => Commit(restart: true);

    private void Commit(bool restart)
    {
        CollectFormValues();
        var (ok, msg, _) = _configService.SaveSchema(_package, _document);
        ResultMessage = msg;
        if (!ok)
        {
            MessageBox.Show(msg, "Configuration Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        RestartRequested = restart;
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
