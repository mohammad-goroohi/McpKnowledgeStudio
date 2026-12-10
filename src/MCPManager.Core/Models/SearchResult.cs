namespace MCPManager.Core.Models;

/// <summary>
/// Represents a vector similarity search hit returned from SQL Server 2026.
/// </summary>
public sealed class SearchResult
{
    public long ChunkId { get; set; }
    public long KnowledgeBaseId { get; set; }
    public string KnowledgeBaseName { get; set; } = string.Empty;
    public string KnowledgeBaseSlug { get; set; } = string.Empty;
    public string? SectionContext { get; set; }
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Cosine distance returned by SQL Server VECTOR_DISTANCE (0 = identical, 2 = opposite).
    /// </summary>
    public double Distance { get; set; }

    /// <summary>
    /// True when this result is a full non-vectorized Markdown document stored in SQLite.
    /// </summary>
    public bool IsFullDocument { get; set; }

    /// <summary>
    /// Normalized similarity score in [0, 1] for display convenience.
    /// </summary>
    public double SimilarityScore => Math.Clamp(1.0 - Distance, 0.0, 1.0);
}
