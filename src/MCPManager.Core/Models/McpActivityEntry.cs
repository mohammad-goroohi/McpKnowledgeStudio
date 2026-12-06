namespace MCPManager.Core.Models;

/// <summary>
/// Represents a single MCP request or tool invocation handled by the embedded server.
/// </summary>
public sealed record McpActivityEntry(
    DateTime Timestamp,
    string Endpoint,
    string ToolName,
    string Summary,
    long DurationMs,
    bool Success);
