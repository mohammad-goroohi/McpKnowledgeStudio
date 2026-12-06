namespace MCPManager.Core.Models;

/// <summary>
/// Represents a descriptive Markdown chunk prepared for embedding and vector storage.
/// Source file paths and names are intentionally excluded.
/// </summary>
public sealed record KnowledgeChunk(
    string? SectionContext,
    string Content)
{
    /// <summary>
    /// Combines section context and chunk body to produce richer semantic embeddings.
    /// </summary>
    public string ToEmbeddingInput() =>
        string.IsNullOrWhiteSpace(SectionContext)
            ? Content
            : $"{SectionContext}\n\n{Content}";
}
