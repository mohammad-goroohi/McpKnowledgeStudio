namespace MCPManager.Core.Models;

/// <summary>
/// Authentication mode used to connect to SQL Server 2026.
/// </summary>
public enum SqlAuthMode
{
    Windows = 0,
    SqlLogin = 1
}

/// <summary>
/// Persistent application settings stored in the local SQLite registry.
/// </summary>
public sealed class AppSettings
{
    public string SqlServerHost { get; set; } = "localhost";
    public int? SqlServerPort { get; set; }
    public SqlAuthMode SqlAuthMode { get; set; } = SqlAuthMode.Windows;
    public string SqlUsername { get; set; } = string.Empty;
    public string SqlPassword { get; set; } = string.Empty;
    public bool TrustServerCertificate { get; set; } = true;

    public int McpPort { get; set; } = 5150;

    /// <summary>
    /// Optional non-loopback IPv4 address from a local network adapter to bind alongside localhost
    /// for per-Knowledge-Base sharing (never exposes the Master /mcp endpoint).
    /// </summary>
    public string NetworkBindIp { get; set; } = string.Empty;

    public bool AutoStartMcpServer { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    /// <summary>
    /// Optional user-specified folder containing model.onnx and tokenizer.json.
    /// When empty, the app uses its cached local model folder.
    /// </summary>
    public string CustomModelDirectory { get; set; } = string.Empty;

    public int DefaultTopK { get; set; } = 5;
    public bool UseDarkTheme { get; set; } = true;
}
