namespace BlackBoard.Core.Models;

public sealed class SearchMatch
{
    public string FilePath { get; set; } = string.Empty;
    public int Line { get; set; }
    public int Column { get; set; } = 1;
    public string Before { get; set; } = string.Empty;
    public string Match { get; set; } = string.Empty;
    public string After { get; set; } = string.Empty;
}

public sealed class SearchFileResult
{
    public string FilePath { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string RelativeDir { get; set; } = string.Empty;
    public List<SearchMatch> Matches { get; } = [];
    public int MatchCount => Matches.Count;

    public string BadgeText => FileTreeNode.GetBadgeText(Name);
    public string BadgeColor => FileTreeNode.GetBadgeColor(Name);
    public string BadgeBgColor => FileTreeNode.GetBadgeBgColor(Name);
}
