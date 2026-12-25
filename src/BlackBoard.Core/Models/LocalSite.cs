namespace BlackBoard.Core.Models;

public sealed class LocalSite
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Domain { get; set; } = "myapp.test";
    public string DocumentRoot { get; set; } = @"C:\www\myapp";
    public string Mode { get; set; } = "Static / PHP";
    public int Port { get; set; } = 80;
    public bool SslEnabled { get; set; }
    public bool IsRunning { get; set; }
    public string PreviewUrl => $"{(SslEnabled ? "https" : "http")}://{Domain}{(Port is 80 or 443 ? "" : $":{Port}")}";
}
