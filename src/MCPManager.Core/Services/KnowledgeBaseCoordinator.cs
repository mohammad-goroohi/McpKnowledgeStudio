using MCPManager.Core.Models;
using MCPManager.Core.Utilities;

namespace MCPManager.Core.Services;

/// <summary>
/// Coordinates operations across the local SQLite registry, ONNX embedding engine, and SQL Server 2026 vector stores.
/// </summary>
public sealed class KnowledgeBaseCoordinator
{
    private readonly SqliteRegistryService _registry;
    private readonly SqlServerVectorService _sqlVector;
    private readonly OnnxEmbeddingService _embedding;
    private readonly MarkdownChunker _chunker;

    public KnowledgeBaseCoordinator(
        SqliteRegistryService registry,
        SqlServerVectorService sqlVector,
        OnnxEmbeddingService embedding,
        MarkdownChunker chunker)
    {
        _registry = registry;
        _sqlVector = sqlVector;
        _embedding = embedding;
        _chunker = chunker;
    }

    public event EventHandler? KnowledgeBasesChanged;

    public Task<AppSettings> GetSettingsAsync(CancellationToken ct = default) =>
        _registry.GetSettingsAsync(ct);

    public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) =>
        _registry.SaveSettingsAsync(settings, ct);

    public Task<List<KnowledgeBaseInfo>> GetKnowledgeBasesAsync(bool activeOnly = false, CancellationToken ct = default) =>
        _registry.GetKnowledgeBasesAsync(activeOnly, ct);

    public Task<KnowledgeBaseInfo?> GetKnowledgeBaseBySlugAsync(string slug, CancellationToken ct = default) =>
        _registry.GetKnowledgeBaseBySlugAsync(slug, ct);

    public async Task<KnowledgeBaseInfo> CreateKnowledgeBaseAsync(
        string displayName,
        string databaseName,
        string description,
        IReadOnlyList<string> markdownContents,
        bool isActive = true,
        IProgress<(string Status, double Progress)>? progress = null,
        CancellationToken ct = default,
        bool exposeViaIp = false)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new ArgumentException("Knowledge base display name is required.", nameof(displayName));
        }

        var (isValidDb, dbError) = SqlIdentifierHelper.ValidateDatabaseName(databaseName);
        if (!isValidDb)
        {
            throw new ArgumentException(dbError, nameof(databaseName));
        }

        databaseName = databaseName.Trim();
        displayName = displayName.Trim();
        description = description?.Trim() ?? string.Empty;

        var existing = await _registry.GetKnowledgeBasesAsync(false, ct);
        if (existing.Any(k => k.DatabaseName.Equals(databaseName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"A knowledge base with database '{databaseName}' is already registered.");
        }

        var baseSlug = SqlIdentifierHelper.CreateSlug(displayName.Length > 0 ? displayName : databaseName);
        var slug = baseSlug;
        int suffix = 2;
        while (existing.Any(k => k.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)))
        {
            slug = $"{baseSlug}-{suffix++}";
        }

        var settings = await _registry.GetSettingsAsync(ct);

        progress?.Report(("Ensuring embedding model is ready...", 0.05));
        await _embedding.EnsureModelReadyAsync(settings.CustomModelDirectory, progress, ct);

        progress?.Report(($"Creating SQL Server database '{databaseName}'...", 0.25));
        await _sqlVector.EnsureDatabaseAndSchemaAsync(settings, databaseName, ct);

        var allChunks = ChunkMarkdownDocuments(markdownContents);
        progress?.Report(($"Vectorizing {allChunks.Count} descriptive chunks...", 0.35));

        var embedded = await EmbedChunksAsync(allChunks, settings.CustomModelDirectory, p =>
            progress?.Report(($"Vectorizing chunks ({(int)(p * allChunks.Count)}/{allChunks.Count})...", 0.35 + p * 0.45)), ct);

        progress?.Report(("Storing vectors in SQL Server 2026...", 0.80));
        await _sqlVector.InsertChunksAsync(settings, databaseName, embedded, new Progress<double>(p =>
            progress?.Report(("Storing vectors in SQL Server 2026...", 0.80 + p * 0.18))), ct);

        var totalCount = await _sqlVector.GetChunkCountAsync(settings, databaseName, ct);

        var kb = new KnowledgeBaseInfo
        {
            Name = displayName,
            Slug = slug,
            DatabaseName = databaseName,
            Description = description,
            IsActive = isActive,
            ExposeViaIp = exposeViaIp,
            ChunkCount = totalCount
        };

        var saved = await _registry.AddKnowledgeBaseAsync(kb, ct);
        progress?.Report(("Knowledge base created successfully.", 1.0));
        KnowledgeBasesChanged?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public async Task<int> AppendMarkdownContentAsync(
        long knowledgeBaseId,
        IReadOnlyList<string> markdownContents,
        IProgress<(string Status, double Progress)>? progress = null,
        CancellationToken ct = default)
    {
        var all = await _registry.GetKnowledgeBasesAsync(false, ct);
        var kb = all.FirstOrDefault(k => k.Id == knowledgeBaseId)
            ?? throw new KeyNotFoundException($"Knowledge base {knowledgeBaseId} not found.");

        var settings = await _registry.GetSettingsAsync(ct);

        progress?.Report(("Preparing embedding model...", 0.05));
        await _embedding.EnsureModelReadyAsync(settings.CustomModelDirectory, progress, ct);
        await _sqlVector.EnsureDatabaseAndSchemaAsync(settings, kb.DatabaseName, ct);

        var chunks = ChunkMarkdownDocuments(markdownContents);
        if (chunks.Count == 0)
        {
            return 0;
        }

        var embedded = await EmbedChunksAsync(chunks, settings.CustomModelDirectory, p =>
            progress?.Report(($"Vectorizing chunks ({(int)(p * chunks.Count)}/{chunks.Count})...", 0.2 + p * 0.55)), ct);

        int inserted = await _sqlVector.InsertChunksAsync(settings, kb.DatabaseName, embedded, new Progress<double>(p =>
            progress?.Report(("Saving vectors to SQL Server 2026...", 0.75 + p * 0.25))), ct);

        kb.ChunkCount = await _sqlVector.GetChunkCountAsync(settings, kb.DatabaseName, ct);
        await _registry.UpdateKnowledgeBaseAsync(kb, ct);
        KnowledgeBasesChanged?.Invoke(this, EventArgs.Empty);
        return inserted;
    }

    public async Task SetActiveAsync(long knowledgeBaseId, bool isActive, CancellationToken ct = default)
    {
        var all = await _registry.GetKnowledgeBasesAsync(false, ct);
        var kb = all.FirstOrDefault(k => k.Id == knowledgeBaseId);
        if (kb is null) return;

        kb.IsActive = isActive;
        await _registry.UpdateKnowledgeBaseAsync(kb, ct);
        KnowledgeBasesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetExposeViaIpAsync(long knowledgeBaseId, bool exposeViaIp, CancellationToken ct = default)
    {
        var all = await _registry.GetKnowledgeBasesAsync(false, ct);
        var kb = all.FirstOrDefault(k => k.Id == knowledgeBaseId);
        if (kb is null) return;

        kb.ExposeViaIp = exposeViaIp;
        await _registry.UpdateKnowledgeBaseAsync(kb, ct);
        KnowledgeBasesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task UpdateMetadataAsync(long knowledgeBaseId, string name, string description, CancellationToken ct = default)
    {
        var all = await _registry.GetKnowledgeBasesAsync(false, ct);
        var kb = all.FirstOrDefault(k => k.Id == knowledgeBaseId)
            ?? throw new KeyNotFoundException($"Knowledge base {knowledgeBaseId} not found.");

        kb.Name = name.Trim();
        kb.Description = description.Trim();
        await _registry.UpdateKnowledgeBaseAsync(kb, ct);
        KnowledgeBasesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ClearChunksAsync(long knowledgeBaseId, CancellationToken ct = default)
    {
        var all = await _registry.GetKnowledgeBasesAsync(false, ct);
        var kb = all.FirstOrDefault(k => k.Id == knowledgeBaseId)
            ?? throw new KeyNotFoundException($"Knowledge base {knowledgeBaseId} not found.");

        var settings = await _registry.GetSettingsAsync(ct);
        await _sqlVector.ClearChunksAsync(settings, kb.DatabaseName, ct);
        kb.ChunkCount = 0;
        await _registry.UpdateKnowledgeBaseAsync(kb, ct);
        KnowledgeBasesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteKnowledgeBaseAsync(long knowledgeBaseId, bool dropSqlDatabase, CancellationToken ct = default)
    {
        var all = await _registry.GetKnowledgeBasesAsync(false, ct);
        var kb = all.FirstOrDefault(k => k.Id == knowledgeBaseId);
        if (kb is null) return;

        if (dropSqlDatabase)
        {
            var settings = await _registry.GetSettingsAsync(ct);
            await _sqlVector.DropDatabaseAsync(settings, kb.DatabaseName, ct);
        }

        await _registry.DeleteKnowledgeBaseAsync(knowledgeBaseId, ct);
        KnowledgeBasesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<List<SearchResult>> SearchKnowledgeBaseAsync(
        string identifierOrSlug,
        string query,
        int topK = 5,
        bool requireActive = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];

        var kb = await _registry.GetKnowledgeBaseByNameOrSlugAsync(identifierOrSlug, ct)
            ?? throw new KeyNotFoundException($"Knowledge base '{identifierOrSlug}' was not found.");

        if (requireActive && !kb.IsActive)
        {
            throw new InvalidOperationException($"Knowledge base '{kb.Name}' is currently inactive.");
        }

        var settings = await _registry.GetSettingsAsync(ct);
        var queryVector = await _embedding.EmbedQueryAsync(query, settings.CustomModelDirectory, ct);
        return await _sqlVector.SearchAsync(settings, kb, queryVector, topK, ct);
    }

    public async Task<List<SearchResult>> SearchAllActiveAsync(
        string query,
        int topK = 5,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];

        var activeKbs = await _registry.GetKnowledgeBasesAsync(activeOnly: true, ct);
        if (activeKbs.Count == 0) return [];

        var settings = await _registry.GetSettingsAsync(ct);
        var queryVector = await _embedding.EmbedQueryAsync(query, settings.CustomModelDirectory, ct);

        var tasks = activeKbs.Select(kb => _sqlVector.SearchAsync(settings, kb, queryVector, topK, ct));
        var perDbResults = await Task.WhenAll(tasks);

        return perDbResults
            .SelectMany(r => r)
            .OrderBy(r => r.Distance)
            .Take(topK)
            .ToList();
    }

    public async Task RefreshChunkCountsAsync(CancellationToken ct = default)
    {
        var settings = await _registry.GetSettingsAsync(ct);
        var kbs = await _registry.GetKnowledgeBasesAsync(false, ct);
        bool changed = false;

        foreach (var kb in kbs)
        {
            try
            {
                if (await _sqlVector.DatabaseExistsAsync(settings, kb.DatabaseName, ct))
                {
                    int actual = await _sqlVector.GetChunkCountAsync(settings, kb.DatabaseName, ct);
                    if (actual != kb.ChunkCount)
                    {
                        kb.ChunkCount = actual;
                        await _registry.UpdateKnowledgeBaseAsync(kb, ct);
                        changed = true;
                    }
                }
            }
            catch
            {
                // Ignore transient per-DB errors during background count refresh.
            }
        }

        if (changed)
        {
            KnowledgeBasesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private List<KnowledgeChunk> ChunkMarkdownDocuments(IReadOnlyList<string> markdownContents)
    {
        var allChunks = new List<KnowledgeChunk>();
        foreach (var md in markdownContents)
        {
            if (string.IsNullOrWhiteSpace(md)) continue;
            allChunks.AddRange(_chunker.ChunkMarkdown(md));
        }
        return allChunks;
    }

    private async Task<List<(KnowledgeChunk Chunk, float[] Embedding)>> EmbedChunksAsync(
        IReadOnlyList<KnowledgeChunk> chunks,
        string? customModelDir,
        Action<double>? onProgress,
        CancellationToken ct)
    {
        var result = new List<(KnowledgeChunk, float[])>(chunks.Count);
        for (int i = 0; i < chunks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = chunks[i];
            var vec = await _embedding.EmbedPassageAsync(chunk.ToEmbeddingInput(), customModelDir, ct);
            result.Add((chunk, vec));
            onProgress?.Invoke((double)(i + 1) / chunks.Count);
        }
        return result;
    }
}
