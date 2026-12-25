using System.Collections.ObjectModel;

namespace BlackBoard.Core.Models;

public sealed class FileTreeNode
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public string BadgeText => IsDirectory ? "▸" : GetBadgeText(Name);
    public string BadgeColor => IsDirectory ? "#EAB308" : GetBadgeColor(Name);
    public ObservableCollection<FileTreeNode> Children { get; } = [];

    private static string GetBadgeText(string name)
    {
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".php" => "PHP",
            ".html" or ".htm" => "HTM",
            ".css" or ".scss" => "CSS",
            ".js" or ".mjs" => "JS",
            ".ts" or ".tsx" => "TS",
            ".jsx" => "JSX",
            ".json" => "{ }",
            ".sql" => "SQL",
            ".md" => "MD",
            ".xml" or ".xaml" => "XML",
            ".cs" => "C#",
            ".py" => "PY",
            ".png" or ".jpg" or ".jpeg" or ".ico" or ".svg" or ".webp" => "IMG",
            _ => "TXT"
        };
    }

    private static string GetBadgeColor(string name)
    {
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".php" => "#8B5CF6",
            ".html" or ".htm" => "#F97316",
            ".css" or ".scss" => "#38BDF8",
            ".js" or ".mjs" or ".jsx" => "#FACC15",
            ".ts" or ".tsx" => "#3B82F6",
            ".json" => "#F59E0B",
            ".sql" => "#10B981",
            ".md" => "#60A5FA",
            ".cs" => "#22C55E",
            ".py" => "#38BDF8",
            ".png" or ".jpg" or ".jpeg" or ".ico" or ".svg" or ".webp" => "#EC4899",
            _ => "#94A3B8"
        };
    }
}
