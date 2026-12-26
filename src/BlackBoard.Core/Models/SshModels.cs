namespace BlackBoard.Core.Models;

public sealed class SshProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Production Server";
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "root";
    public string PrivateKeyPath { get; set; } = string.Empty;
    public string RemoteInitialPath { get; set; } = "/";
    public string LocalInitialPath { get; set; } = @"C:\www";

    public override string ToString() => string.IsNullOrWhiteSpace(Name)
        ? $"{Username}@{Host}"
        : $"{Name} ({Username}@{Host})";
}

public sealed class RemoteFileItem
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public bool IsParentLink { get; set; }
    public long SizeBytes { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public string Permissions { get; set; } = string.Empty;
    public string OctalPermissions { get; set; } = string.Empty;

    public string PermissionsDisplay => IsParentLink
        ? string.Empty
        : string.IsNullOrEmpty(OctalPermissions) ? Permissions : $"{OctalPermissions} {Permissions}";

    public string BadgeText => IsParentLink ? ".." : (IsDirectory ? "DIR" : FileTreeNode.GetBadgeText(Name));
    public string BadgeColor => IsDirectory || IsParentLink ? "#EAB308" : FileTreeNode.GetBadgeColor(Name);
    public string BadgeBgColor => IsDirectory || IsParentLink ? "#26EAB308" : FileTreeNode.GetBadgeBgColor(Name);
    public string SizeDisplay => IsDirectory || IsParentLink ? "" : FormatSize(SizeBytes);
    public string ModifiedDisplay => IsParentLink || ModifiedUtc == default ? "" : ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
    }
}
