namespace MCPManager.Core.Models;

/// <summary>
/// Metadata describing a managed Knowledge Base registered in SQLite and backed either by
/// a SQL Server 2026 vector database or by full Markdown documents stored locally in SQLite.
/// </summary>
public sealed class KnowledgeBaseInfo
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string DatabaseName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsVectorized { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public bool ExposeViaIp { get; set; }
    public int ChunkCount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public string GetPerKbMcpUrl(int port) => $"http://localhost:{port}/mcp/kb/{Slug}";

    public string GetNetworkPerKbMcpUrl(string ipAddress, int port) =>
        $"http://{ipAddress}:{port}/mcp/kb/{Slug}";
}
