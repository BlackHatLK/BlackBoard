using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public static class WorkspaceFileService
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "vendor", "bin", "obj", ".vs"
    };

    public static List<FileTreeNode> LoadTree(string rootDirectory, int maxDepth = 4)
    {
        var result = new List<FileTreeNode>();
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
            return result;

        PopulateChildren(rootDirectory, result, 0, maxDepth);
        return result;
    }

    private static void PopulateChildren(string directory, ICollection<FileTreeNode> target, int depth, int maxDepth)
    {
        if (depth > maxDepth) return;

        try
        {
            foreach (var subDir in Directory.GetDirectories(directory).OrderBy(Path.GetFileName))
            {
                string name = Path.GetFileName(subDir);
                if (IgnoredDirectories.Contains(name)) continue;

                var node = new FileTreeNode
                {
                    Name = name,
                    FullPath = subDir,
                    IsDirectory = true
                };
                PopulateChildren(subDir, node.Children, depth + 1, maxDepth);
                target.Add(node);
            }

            foreach (var file in Directory.GetFiles(directory).OrderBy(Path.GetFileName))
            {
                target.Add(new FileTreeNode
                {
                    Name = Path.GetFileName(file),
                    FullPath = file,
                    IsDirectory = false
                });
            }
        }
        catch
        {
            // Skip unreadable system folders gracefully
        }
    }
}
