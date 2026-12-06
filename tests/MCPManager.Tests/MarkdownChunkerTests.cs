using MCPManager.Core.Services;

namespace MCPManager.Tests;

public class MarkdownChunkerTests
{
    [Fact]
    public void ChunkMarkdown_PreservesHeadingHierarchyAndContent()
    {
        var md = """
            # Architecture
            High-level overview of the platform.

            ## Authentication
            Uses JWT bearer tokens with refresh rotation.

            ### Token Lifetime
            Access tokens expire in 15 minutes.
            """;

        var chunker = new MarkdownChunker();
        var chunks = chunker.ChunkMarkdown(md);

        Assert.Equal(3, chunks.Count);
        Assert.Equal("Architecture", chunks[0].SectionContext);
        Assert.Equal("Architecture > Authentication", chunks[1].SectionContext);
        Assert.Equal("Architecture > Authentication > Token Lifetime", chunks[2].SectionContext);
        Assert.Contains("15 minutes", chunks[2].Content);
        Assert.StartsWith("Architecture > Authentication > Token Lifetime", chunks[2].ToEmbeddingInput());
    }

    [Fact]
    public void ChunkMarkdown_DoesNotSplitInsideCodeBlockWhenSplittingParagraphs()
    {
        var md = """
            # API Usage

            First paragraph explaining how to configure the client before invoking endpoints.

            ```csharp
            var client = new HttpClient();
            var res = await client.GetAsync("http://localhost:5150/health");
            Console.WriteLine(res.StatusCode);
            ```

            Second paragraph summarizing error handling and retry policies in production.
            """;

        var chunker = new MarkdownChunker();
        var chunks = chunker.ChunkMarkdown(md, maxChunkChars: 220, overlapChars: 30);

        Assert.True(chunks.Count >= 2);
        var codeChunk = chunks.Single(c => c.Content.Contains("new HttpClient()"));
        Assert.Contains("```csharp", codeChunk.Content);
        Assert.Contains("Console.WriteLine", codeChunk.Content);
        Assert.Contains("```", codeChunk.Content);
    }

    [Fact]
    public void ChunkMarkdown_HandlesPersianAndEnglishBilingualText()
    {
        var md = """
            # راهنمای اتصال به سرور
            برای اتصال به دیتابیس SQL Server 2026 باید رشته اتصال را تنظیم کنید.
            """;

        var chunker = new MarkdownChunker();
        var chunks = chunker.ChunkMarkdown(md);

        Assert.Single(chunks);
        Assert.Equal("راهنمای اتصال به سرور", chunks[0].SectionContext);
        Assert.Contains("SQL Server 2026", chunks[0].Content);
    }
}
