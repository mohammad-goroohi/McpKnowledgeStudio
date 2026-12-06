using System.Text;
using System.Text.RegularExpressions;

namespace MCPManager.Core.Utilities;

/// <summary>
/// Validation and formatting helpers for SQL Server database names and MCP route slugs.
/// </summary>
public static partial class SqlIdentifierHelper
{
    private static readonly HashSet<string> ReservedDatabases = new(StringComparer.OrdinalIgnoreCase)
    {
        "master", "model", "msdb", "tempdb", "resource", "distribution"
    };

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_\-]{0,127}$")]
    private static partial Regex ValidDbNameRegex();

    [GeneratedRegex(@"[^a-z0-9\-]+")]
    private static partial Regex SlugCleanupRegex();

    [GeneratedRegex(@"-{2,}")]
    private static partial Regex MultiHyphenRegex();

    /// <summary>
    /// Validates whether the provided string is a safe, valid SQL Server user database name.
    /// </summary>
    public static (bool IsValid, string? ErrorMessage) ValidateDatabaseName(string? databaseName)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            return (false, "Database name cannot be empty.");
        }

        var trimmed = databaseName.Trim();
        if (trimmed.Length > 128)
        {
            return (false, "Database name cannot exceed 128 characters.");
        }

        if (ReservedDatabases.Contains(trimmed))
        {
            return (false, $"'{trimmed}' is a reserved SQL Server system database.");
        }

        if (!ValidDbNameRegex().IsMatch(trimmed))
        {
            return (false, "Database name must start with a letter or '_' and contain only letters, digits, '_' or '-'.");
        }

        return (true, null);
    }

    /// <summary>
    /// Quotes a SQL Server identifier safely with brackets.
    /// </summary>
    public static string QuoteIdentifier(string identifier) =>
        "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    /// <summary>
    /// Converts a display name or database name into a clean lowercase URL slug for MCP routing.
    /// </summary>
    public static string CreateSlug(string input, string fallbackPrefix = "kb")
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return $"{fallbackPrefix}-{Guid.NewGuid():N}"[..11];
        }

        var normalized = input.Trim().ToLowerInvariant()
            .Replace('_', '-')
            .Replace(' ', '-');

        var cleaned = SlugCleanupRegex().Replace(normalized, "-");
        cleaned = MultiHyphenRegex().Replace(cleaned, "-").Trim('-');

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            // Input might be non-ASCII (e.g., Persian); create deterministic short suffix
            var bytes = Encoding.UTF8.GetBytes(input.Trim());
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..8].ToLowerInvariant();
            return $"{fallbackPrefix}-{hash}";
        }

        return cleaned.Length > 64 ? cleaned[..64].TrimEnd('-') : cleaned;
    }
}
