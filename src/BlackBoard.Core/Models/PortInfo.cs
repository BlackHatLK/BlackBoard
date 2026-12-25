namespace BlackBoard.Core.Models;

public sealed class PortInfo
{
    public int Port { get; set; }
    public string LocalAddress { get; set; } = "127.0.0.1";
    public int Pid { get; set; }
    public string ProcessName { get; set; } = "Unknown";
    public string Protocol { get; set; } = "TCP";
    public string State { get; set; } = "LISTENING";
    public bool IsBlackBoard { get; set; }
    public string SourceTag => IsBlackBoard ? "BlackBoard" : "External";
    public bool IsConflict { get; set; }
}
