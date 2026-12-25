using System.Collections.ObjectModel;

namespace BlackBoard.Core.Models;

public sealed class FileTreeNode
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public string Icon => IsDirectory ? "📁" : GetFileIcon(Name);
    public ObservableCollection<FileTreeNode> Children { get; } = [];

    private static string GetFileIcon(string name)
    {
        string ext = Path.GetExtension(name).ToLowerInvariant();
        return ext switch
        {
            ".php" => "🐘",
            ".html" or ".htm" => "🌐",
            ".css" or ".scss" => "🎨",
            ".js" or ".ts" or ".jsx" or ".tsx" => "📜",
            ".json" => "{}",
            ".sql" => "🗄",
            ".png" or ".jpg" or ".jpeg" or ".ico" or ".svg" => "🖼",
            ".md" => "📝",
            _ => "📄"
        };
    }
}
