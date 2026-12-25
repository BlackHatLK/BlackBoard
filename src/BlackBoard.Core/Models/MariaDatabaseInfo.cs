namespace BlackBoard.Core.Models;

public sealed class MariaDatabaseInfo
{
    public string Name { get; set; } = string.Empty;
    public int TableCount { get; set; }
    public string SizeDisplay { get; set; } = "0 KB";
    public int Port { get; set; } = 3306;
    public string ConnectionString => $"mysql://root@127.0.0.1:{Port}/{Name}";
    public string TablesSummary => TableCount == 1 ? "1 table" : $"{TableCount} tables";
}
