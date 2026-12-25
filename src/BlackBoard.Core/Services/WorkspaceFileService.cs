using System.Text.RegularExpressions;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public static class WorkspaceFileService
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "vendor", "bin", "obj", ".vs", ".idea"
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".bmp", ".zip", ".7z", ".rar", ".gz", ".tar",
        ".exe", ".dll", ".pdb", ".woff", ".woff2", ".ttf", ".eot", ".otf", ".mp3", ".mp4", ".mov", ".pdf",
        ".sqlite", ".db", ".lock"
    };

    public static bool IsIgnoredDirectory(string name) => IgnoredDirectories.Contains(name);

    public static bool IsBinaryFile(string path) => BinaryExtensions.Contains(Path.GetExtension(path));

    /// <summary>Builds the Explorer tree: folders first, then files, both sorted by name.</summary>
    public static List<FileTreeNode> LoadTree(string rootDirectory, int maxDepth = 8)
    {
        var result = new List<FileTreeNode>();
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
            return result;

        Populate(rootDirectory, null, result, 0, maxDepth);
        return result;
    }

    private static void Populate(string directory, FileTreeNode? parent, ICollection<FileTreeNode> target, int depth, int maxDepth)
    {
        if (depth > maxDepth) return;

        try
        {
            foreach (var subDir in Directory.GetDirectories(directory)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(subDir);
                if (IgnoredDirectories.Contains(name)) continue;

                var node = new FileTreeNode
                {
                    Name = name,
                    FullPath = subDir,
                    IsDirectory = true,
                    Parent = parent
                };
                Populate(subDir, node, node.Children, depth + 1, maxDepth);
                target.Add(node);
            }

            foreach (var file in Directory.GetFiles(directory)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                target.Add(new FileTreeNode
                {
                    Name = Path.GetFileName(file),
                    FullPath = file,
                    IsDirectory = false,
                    Parent = parent
                });
            }
        }
        catch
        {
            // Skip unreadable folders gracefully
        }
    }

    /// <summary>Enumerates all text-ish files under a root (used by Quick Open).</summary>
    public static IEnumerable<string> EnumerateFiles(string root, int limit = 20000)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            yield break;

        int count = 0;
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0 && count < limit)
        {
            string dir = stack.Pop();
            string[] files;
            string[] subDirs;
            try
            {
                files = Directory.GetFiles(dir);
                subDirs = Directory.GetDirectories(dir);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (++count > limit) yield break;
                yield return file;
            }

            foreach (var sub in subDirs)
            {
                if (!IgnoredDirectories.Contains(Path.GetFileName(sub)))
                    stack.Push(sub);
            }
        }
    }

    /// <summary>Search in files (VS Code "Search" view) with match-case and regex options.</summary>
    public static List<SearchFileResult> Search(
        string siteRoot,
        string searchFolder,
        string query,
        bool matchCase,
        bool useRegex,
        int maxMatches,
        CancellationToken ct)
    {
        var results = new List<SearchFileResult>();
        if (string.IsNullOrEmpty(query) || !Directory.Exists(searchFolder))
            return results;

        Regex? rx = null;
        if (useRegex)
        {
            rx = new Regex(query,
                (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
        }

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int total = 0;

        foreach (var file in EnumerateFiles(searchFolder))
        {
            ct.ThrowIfCancellationRequested();
            if (total >= maxMatches) break;
            if (IsBinaryFile(file)) continue;

            string[] lines;
            try
            {
                var info = new FileInfo(file);
                if (info.Length > 1024 * 1024) continue;
                lines = File.ReadAllLines(file);
            }
            catch
            {
                continue;
            }

            SearchFileResult? fileResult = null;

            for (int i = 0; i < lines.Length && total < maxMatches; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;

                if (rx is not null)
                {
                    foreach (Match m in rx.Matches(line))
                    {
                        if (m.Length == 0) continue;
                        fileResult ??= CreateFileResult(siteRoot, file);
                        fileResult.Matches.Add(BuildMatch(file, i + 1, line, m.Index, m.Length));
                        if (++total >= maxMatches) break;
                    }
                }
                else
                {
                    int idx = 0;
                    while ((idx = line.IndexOf(query, idx, comparison)) >= 0)
                    {
                        fileResult ??= CreateFileResult(siteRoot, file);
                        fileResult.Matches.Add(BuildMatch(file, i + 1, line, idx, query.Length));
                        idx += query.Length;
                        if (++total >= maxMatches) break;
                    }
                }
            }

            if (fileResult is not null)
                results.Add(fileResult);
        }

        return results.OrderBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static SearchFileResult CreateFileResult(string siteRoot, string file)
    {
        string rel = Path.GetRelativePath(siteRoot, file);
        string? relDir = Path.GetDirectoryName(rel);
        return new SearchFileResult
        {
            FilePath = file,
            RelativePath = rel,
            Name = Path.GetFileName(file),
            RelativeDir = string.IsNullOrEmpty(relDir) ? string.Empty : relDir
        };
    }

    private static SearchMatch BuildMatch(string file, int lineNumber, string line, int index, int length)
    {
        int start = Math.Max(0, index - 28);
        string before = line.Substring(start, index - start);
        if (start == 0) before = before.TrimStart();
        else before = "…" + before;

        string match = line.Substring(index, Math.Min(length, 120));
        int afterStart = index + length;
        string after = afterStart < line.Length
            ? line.Substring(afterStart, Math.Min(90, line.Length - afterStart))
            : string.Empty;

        return new SearchMatch
        {
            FilePath = file,
            Line = lineNumber,
            Column = index + 1,
            Before = before,
            Match = match,
            After = after
        };
    }
}
