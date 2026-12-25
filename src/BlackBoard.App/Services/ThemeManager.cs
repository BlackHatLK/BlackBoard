using System.Windows;
using System.Windows.Media;

namespace BlackBoard.App.Services;

public static class ThemeManager
{
    public static string CurrentTheme { get; private set; } = "Dark";
    public static string CurrentAccentHex { get; private set; } = "#2B88B8";

    public static void ApplyTheme(string mode)
    {
        CurrentTheme = string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        var appResources = Application.Current.Resources;
        var merged = appResources.MergedDictionaries;

        var existingTheme = merged.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase)));

        var newTheme = new ResourceDictionary
        {
            Source = new Uri($"Themes/{CurrentTheme}.xaml", UriKind.Relative)
        };

        if (existingTheme is not null)
        {
            int idx = merged.IndexOf(existingTheme);
            merged[idx] = newTheme;
        }
        else
        {
            merged.Insert(0, newTheme);
        }

        // Re-apply active accent on top of new theme
        ApplyAccent(CurrentAccentHex);
    }

    public static bool ApplyAccent(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is not Color baseColor)
                return false;

            CurrentAccentHex = hex;
            var hoverColor = AdjustBrightness(baseColor, CurrentTheme == "Dark" ? 1.15 : 0.88);

            var res = Application.Current.Resources;
            res["AccentColor"] = baseColor;
            res["AccentHoverColor"] = hoverColor;
            res["AccentBrush"] = new SolidColorBrush(baseColor);
            res["AccentHoverBrush"] = new SolidColorBrush(hoverColor);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Color AdjustBrightness(Color c, double factor)
    {
        byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
        return Color.FromArgb(c.A, Clamp(c.R * factor), Clamp(c.G * factor), Clamp(c.B * factor));
    }
}
