using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace BlackBoard.Core.Models;

/// <summary>
/// A node in the VS Code-style Explorer tree. Observable so expansion, selection and
/// inline rename / new-item editing can be driven from the view model.
/// </summary>
public sealed class FileTreeNode : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private bool _isExpanded;
    private bool _isSelected;
    private bool _isEditing;
    private string _editText = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            Raise();
            Raise(nameof(BadgeText));
            Raise(nameof(BadgeColor));
            Raise(nameof(BadgeBgColor));
        }
    }

    public string FullPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public bool IsNew { get; set; }
    public FileTreeNode? Parent { get; set; }
    public ObservableCollection<FileTreeNode> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (_isExpanded != value) { _isExpanded = value; Raise(); } }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; Raise(); } }
    }

    public bool IsEditing
    {
        get => _isEditing;
        set { if (_isEditing != value) { _isEditing = value; Raise(); } }
    }

    public string EditText
    {
        get => _editText;
        set { if (_editText != value) { _editText = value; Raise(); } }
    }

    public string BadgeText => IsDirectory ? string.Empty : GetBadgeText(Name);
    public string BadgeColor => GetBadgeColor(Name);
    public string BadgeBgColor => GetBadgeBgColor(Name);

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public static string GetBadgeText(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower is ".gitignore" or ".gitattributes") return "GIT";
        if (lower.StartsWith(".env")) return "ENV";
        if (lower == ".htaccess") return "HT";

        return Path.GetExtension(lower) switch
        {
            ".php" => "PHP",
            ".html" or ".htm" => "HTM",
            ".css" => "CSS",
            ".scss" or ".sass" => "SCSS",
            ".js" or ".mjs" or ".cjs" => "JS",
            ".jsx" => "JSX",
            ".ts" => "TS",
            ".tsx" => "TSX",
            ".json" => "{ }",
            ".sql" => "SQL",
            ".md" or ".markdown" => "MD",
            ".xml" or ".xaml" or ".config" => "XML",
            ".yml" or ".yaml" => "YML",
            ".cs" => "C#",
            ".csproj" or ".slnx" or ".sln" => "SLN",
            ".py" => "PY",
            ".sh" or ".bat" or ".ps1" or ".cmd" => "SH",
            ".svg" => "SVG",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico" or ".bmp" => "IMG",
            ".zip" or ".7z" or ".rar" or ".gz" or ".tar" => "ZIP",
            ".lock" => "LCK",
            ".log" => "LOG",
            _ => "TXT"
        };
    }

    public static string GetBadgeColor(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower is ".gitignore" or ".gitattributes") return "#F05133";
        if (lower.StartsWith(".env")) return "#FACC15";
        if (lower == ".htaccess") return "#94A3B8";

        return Path.GetExtension(lower) switch
        {
            ".php" => "#A78BFA",
            ".html" or ".htm" => "#FB923C",
            ".css" => "#38BDF8",
            ".scss" or ".sass" => "#F472B6",
            ".js" or ".mjs" or ".cjs" or ".jsx" => "#FACC15",
            ".ts" or ".tsx" => "#60A5FA",
            ".json" => "#FBBF24",
            ".sql" => "#34D399",
            ".md" or ".markdown" => "#7DD3FC",
            ".xml" or ".xaml" or ".config" => "#2DD4BF",
            ".yml" or ".yaml" => "#F87171",
            ".cs" or ".csproj" or ".slnx" or ".sln" => "#4ADE80",
            ".py" => "#38BDF8",
            ".sh" or ".bat" or ".ps1" or ".cmd" => "#A3E635",
            ".svg" => "#FBBF24",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico" or ".bmp" => "#F472B6",
            ".zip" or ".7z" or ".rar" or ".gz" or ".tar" => "#FB7185",
            _ => "#94A3B8"
        };
    }

    public static string GetBadgeBgColor(string name) => "#26" + GetBadgeColor(name).TrimStart('#');
}
