using System.Text.Json.Serialization;

namespace BlackBoard.Core.Models;

public sealed class CatalogManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("updatedAt")]
    public string UpdatedAt { get; set; } = string.Empty;

    [JsonPropertyName("publisher")]
    public string Publisher { get; set; } = "ElevantTech";

    [JsonPropertyName("packages")]
    public List<CatalogPackage> Packages { get; set; } = [];
}

public sealed class CatalogPackage
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = "Server";

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("defaultPort")]
    public int DefaultPort { get; set; }

    [JsonPropertyName("downloadUrl")]
    public string DownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("archiveType")]
    public string ArchiveType { get; set; } = "zip";

    [JsonPropertyName("executableRelativePath")]
    public string ExecutableRelativePath { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsInstalled { get; set; }

    [JsonIgnore]
    public string InstalledVersion { get; set; } = string.Empty;

    [JsonIgnore]
    public string InstalledDirectory { get; set; } = string.Empty;

    [JsonIgnore]
    public string ResolvedExecutablePath { get; set; } = string.Empty;

    [JsonIgnore]
    public int ConfiguredPort { get; set; }

    [JsonIgnore]
    public bool IsRunning { get; set; }

    [JsonIgnore]
    public int RunningPid { get; set; }

    [JsonIgnore]
    public bool IsBackgroundService => Id.ToLowerInvariant() is
        "mariadb" or "redis" or "mailpit" or "smtp4dev" or "mailhog" or "meilisearch" or "minio" or "pocketbase";

    [JsonIgnore]
    public bool HasUpdate => IsInstalled &&
                             !string.IsNullOrWhiteSpace(InstalledVersion) &&
                             !string.Equals(InstalledVersion, Version, StringComparison.OrdinalIgnoreCase) &&
                             !string.Equals(Version, "latest", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string RunStateLabel => !IsBackgroundService
        ? "On-Demand (Ready)"
        : (IsRunning ? $"Auto-Running (PID {RunningPid})" : "Stopped");

    [JsonIgnore]
    public string StartStopButtonText => IsRunning ? "■ Stop" : "▶ Start";

    [JsonIgnore]
    public string StatusLabel => IsInstalled
        ? (HasUpdate ? $"Update v{Version}" : $"v{InstalledVersion}")
        : "Available";
}
