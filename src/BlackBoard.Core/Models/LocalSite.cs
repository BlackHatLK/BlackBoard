using System.Text.Json.Serialization;

namespace BlackBoard.Core.Models;

public sealed class LocalSite
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Domain { get; set; } = "myapp.local";
    public string DocumentRoot { get; set; } = @"C:\www\myapp";
    public string WebServer { get; set; } = "Nginx";
    public string Runtime { get; set; } = "PHP 8.4 (NTS)";
    public string Database { get; set; } = "MariaDB";
    public int Port { get; set; } = 80;
    public bool SslEnabled { get; set; } = true;
    public string FaviconPath { get; set; } = string.Empty;
    public bool IsRunning { get; set; }

    [JsonIgnore]
    public string PreviewUrl => $"{(SslEnabled ? "https" : "http")}://{Domain}{(Port is 80 or 443 ? "" : $":{Port}")}";

    [JsonIgnore]
    public bool HasFavicon => !string.IsNullOrWhiteSpace(FaviconPath) && File.Exists(FaviconPath);

    [JsonIgnore]
    public string InitialLetter => string.IsNullOrWhiteSpace(Domain) ? "B" : Domain[..1].ToUpperInvariant();

    [JsonIgnore]
    public string SslButtonText => SslEnabled ? "🔒 SSL ON" : "SSL OFF";

    public override string ToString() => Domain;
}
