namespace BlackBoard.Core.Models;

public sealed class ServerItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Category { get; set; } = "Web";
    public int Port { get; set; }
    public string ExecutablePath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public bool IsInstalled { get; set; }
    public string Status { get; set; } = "Stopped";
}
