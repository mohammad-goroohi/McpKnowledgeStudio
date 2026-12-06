using System.Text;
using System.Text.RegularExpressions;
using MCPManager.Core.Models;

namespace MCPManager.Core.Services;

/// <summary>
/// Splits Markdown documents into semantically coherent, heading-aware descriptive chunks.
/// Does not retain file names, paths, or source metadata.
/// </summary>
public sealed partial class MarkdownChunker
{
    public const int DefaultMaxChunkChars = 1100;
    public const int DefaultOverlapChars = 150;

    [GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(`{3,}|~{3,})")]
    private static partial Regex FenceRegex();

    /// <summary>
    /// Chunks raw Markdown text into descriptive <see cref="KnowledgeChunk"/> items.
    /// </summary>
    public IReadOnlyList<KnowledgeChunk> ChunkMarkdown(
        string markdownContent,
        int maxChunkChars = DefaultMaxChunkChars,
        int overlapChars = DefaultOverlapChars)
    {
        if (string.IsNullOrWhiteSpace(markdownContent))
        {
            return [];
        }

        if (maxChunkChars < 100) maxChunkChars = 100;
        if (overlapChars < 0 || overlapChars >= maxChunkChars) overlapChars = maxChunkChars / 5;

        var normalized = markdownContent.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sections = SplitIntoSections(normalized);
        var chunks = new List<KnowledgeChunk>();

        foreach (var (context, body) in sections)
        {
            var trimmedBody = body.Trim();
            if (string.IsNullOrWhiteSpace(trimmedBody))
            {
                // Keep standalone headings only if there's no body? Usually empty heading-only sections have little value unless top-level.
                continue;
            }

            if (trimmedBody.Length <= maxChunkChars)
            {
                chunks.Add(new KnowledgeChunk(context, trimmedBody));
                continue;
            }

            foreach (var piece in SplitLargeSection(trimmedBody, maxChunkChars, overlapChars))
            {
                if (!string.IsNullOrWhiteSpace(piece))
                {
                    chunks.Add(new KnowledgeChunk(context, piece.Trim()));
                }
            }
        }

        return chunks;
    }

    private static List<(string? Context, string Body)> SplitIntoSections(string text)
    {
        var lines = text.Split('\n');
        var headingStack = new SortedDictionary<int, string>();
        var currentBody = new StringBuilder();
        var sections = new List<(string? Context, string Body)>();

        string? currentFence = null;
        string? activeContext = null;

        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            var fenceMatch = FenceRegex().Match(trimmed);
            if (fenceMatch.Success)
            {
                var fenceToken = fenceMatch.Groups[1].Value;
                if (currentFence is null)
                {
                    currentFence = fenceToken;
                }
                else if (fenceToken[0] == currentFence[0] && fenceToken.Length >= currentFence.Length)
                {
                    currentFence = null;
                }

                currentBody.AppendLine(line);
                continue;
            }

            if (currentFence is null)
            {
                var headingMatch = HeadingRegex().Match(line);
                if (headingMatch.Success)
                {
                    if (currentBody.Length > 0)
                    {
                        sections.Add((activeContext, currentBody.ToString()));
                        currentBody.Clear();
                    }

                    int level = headingMatch.Groups[1].Value.Length;
                    string title = headingMatch.Groups[2].Value.Trim();

                    foreach (var key in headingStack.Keys.Where(k => k >= level).ToList())
                    {
                        headingStack.Remove(key);
                    }

                    headingStack[level] = title;
                    activeContext = string.Join(" > ", headingStack.Values);
                    continue;
                }
            }

            currentBody.AppendLine(line);
        }

        if (currentBody.Length > 0)
        {
            sections.Add((activeContext, currentBody.ToString()));
        }

        return sections;
    }

    private static IEnumerable<string> SplitLargeSection(string body, int maxChars, int overlapChars)
    {
        var blocks = SplitIntoAtomicBlocks(body);
        var buffer = new StringBuilder();

        foreach (var block in blocks)
        {
            if (block.Length > maxChars)
            {
                if (buffer.Length > 0)
                {
                    yield return buffer.ToString();
                    buffer.Clear();
                }

                foreach (var slice in SliceOversizedBlock(block, maxChars, overlapChars))
                {
                    yield return slice;
                }
                continue;
            }

            int separatorLen = buffer.Length > 0 ? 2 : 0;
            if (buffer.Length + separatorLen + block.Length > maxChars && buffer.Length > 0)
            {
                var completed = buffer.ToString();
                yield return completed;

                buffer.Clear();
                if (overlapChars > 0 && completed.Length > overlapChars)
                {
                    var tail = ExtractCleanOverlap(completed, overlapChars);
                    if (!string.IsNullOrWhiteSpace(tail))
                    {
                        buffer.Append(tail);
                    }
                }
            }

            if (buffer.Length > 0)
            {
                buffer.Append("\n\n");
            }
            buffer.Append(block);
        }

        if (buffer.Length > 0)
        {
            yield return buffer.ToString();
        }
    }

    private static List<string> SplitIntoAtomicBlocks(string body)
    {
        // Keep fenced code blocks together; split normal text by blank lines.
        var blocks = new List<string>();
        var current = new StringBuilder();
        var lines = body.Split('\n');
        string? currentFence = null;

        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            var fenceMatch = FenceRegex().Match(trimmed);
            if (fenceMatch.Success)
            {
                var token = fenceMatch.Groups[1].Value;
                if (currentFence is null)
                {
                    currentFence = token;
                }
                else if (token[0] == currentFence[0] && token.Length >= currentFence.Length)
                {
                    currentFence = null;
                }

                current.AppendLine(line);
                continue;
            }

            if (currentFence is null && string.IsNullOrWhiteSpace(line))
            {
                if (current.Length > 0)
                {
                    blocks.Add(current.ToString().TrimEnd());
                    current.Clear();
                }
                continue;
            }

            current.AppendLine(line);
        }

        if (current.Length > 0)
        {
            blocks.Add(current.ToString().TrimEnd());
        }

        return blocks;
    }

    private static IEnumerable<string> SliceOversizedBlock(string block, int maxChars, int overlapChars)
    {
        int start = 0;
        while (start < block.Length)
        {
            int end = Math.Min(start + maxChars, block.Length);
            if (end < block.Length)
            {
                int breakPoint = block.LastIndexOf('\n', end - 1, Math.Min(maxChars / 2, end - start));
                if (breakPoint <= start)
                {
                    breakPoint = block.LastIndexOf(' ', end - 1, Math.Min(maxChars / 3, end - start));
                }
                if (breakPoint > start)
                {
                    end = breakPoint;
                }
            }

            yield return block[start..end].Trim();
            if (end >= block.Length) break;

            int nextStart = end - overlapChars;
            start = nextStart > start ? nextStart : end;
        }
    }

    private static string ExtractCleanOverlap(string text, int overlapChars)
    {
        int startIndex = Math.Max(0, text.Length - overlapChars);
        int spaceIndex = text.IndexOf(' ', startIndex);
        if (spaceIndex > startIndex && spaceIndex < text.Length - 1)
        {
            return text[(spaceIndex + 1)..].Trim();
        }
        return text[startIndex..].Trim();
    }
}
