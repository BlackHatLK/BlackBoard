using System.Text.Json.Serialization;

namespace BlackBoard.Core.Models;

public sealed class AddonCatalogManifest
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("updatedAt")] public string UpdatedAt { get; set; } = string.Empty;
    [JsonPropertyName("publisher")] public string Publisher { get; set; } = "ElevantTech";
    [JsonPropertyName("addons")] public List<BlackBoardAddon> Addons { get; set; } = [];
}

public sealed class BlackBoardAddon
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("version")] public string Version { get; set; } = "1.0.0";
    [JsonPropertyName("author")] public string Author { get; set; } = "Community";
    [JsonPropertyName("category")] public string Category { get; set; } = "Extension";
    [JsonPropertyName("featureKey")] public string FeatureKey { get; set; } = string.Empty;
    [JsonPropertyName("icon")] public string Icon { get; set; } = "🧩";
    [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;
    [JsonPropertyName("repoUrl")] public string RepoUrl { get; set; } = string.Empty;
    [JsonPropertyName("downloadUrl")] public string DownloadUrl { get; set; } = string.Empty;

    [JsonIgnore] public bool IsInstalled { get; set; }
    [JsonIgnore] public bool IsEnabled { get; set; }
    [JsonIgnore] public bool IsCustomGitHub { get; set; }
    [JsonIgnore] public string InstalledDirectory { get; set; } = string.Empty;

    [JsonIgnore] public bool IsActive => IsInstalled && IsEnabled;
    [JsonIgnore] public string StatusBadge => !IsInstalled ? "Not Installed" : (IsEnabled ? "Active" : "Disabled");
    [JsonIgnore] public string ToggleEnableText => IsEnabled ? "Disable" : "Enable";
}
