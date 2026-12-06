using System.Data;
using System.Globalization;
using System.Text;
using MCPManager.Core.Models;
using MCPManager.Core.Utilities;
using Microsoft.Data.SqlClient;

namespace MCPManager.Core.Services;

/// <summary>
/// Manages SQL Server 2026 databases, native VECTOR(384) tables, chunk insertion, and cosine similarity search.
/// </summary>
public sealed class SqlServerVectorService
{
    public const int VectorDimension = 384;

    public static string BuildConnectionString(AppSettings settings, string? databaseName = null)
    {
        var server = string.IsNullOrWhiteSpace(settings.SqlServerHost) ? "localhost" : settings.SqlServerHost.Trim();
        if (settings.SqlServerPort is > 0)
        {
            server = $"{server},{settings.SqlServerPort.Value}";
        }

        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = string.IsNullOrWhiteSpace(databaseName) ? "master" : databaseName,
            TrustServerCertificate = settings.TrustServerCertificate,
            ConnectTimeout = 15
        };

        if (settings.SqlAuthMode == SqlAuthMode.Windows)
        {
            builder.IntegratedSecurity = true;
        }
        else
        {
            builder.IntegratedSecurity = false;
            builder.UserID = settings.SqlUsername;
            builder.Password = settings.SqlPassword;
        }

        return builder.ConnectionString;
    }

    public async Task<(bool Success, string Message, bool SupportsNativeVector)> TestConnectionAsync(
        AppSettings settings,
        CancellationToken ct = default)
    {
        try
        {
            await using var conn = new SqlConnection(BuildConnectionString(settings));
            await conn.OpenAsync(ct);

            await using var cmd = new SqlCommand("""
                SELECT
                    CAST(SERVERPROPERTY('ProductVersion') AS NVARCHAR(100)),
                    CAST(SERVERPROPERTY('ProductMajorVersion') AS INT),
                    CAST(SERVERPROPERTY('Edition') AS NVARCHAR(200));
                """, conn);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                var version = reader.IsDBNull(0) ? "Unknown" : reader.GetString(0);
                var major = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                var edition = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);

                // SQL Server 2025/2026 uses major version 17+ and natively supports VECTOR(n).
                bool supportsVector = major >= 17;
                if (!supportsVector)
                {
                    // Probe VECTOR_DISTANCE directly in case of CTP/Azure SQL.
                    supportsVector = await ProbeVectorSupportAsync(conn, ct);
                }

                var msg = supportsVector
                    ? $"Connected to SQL Server {version} ({edition}). Native VECTOR({VectorDimension}) supported."
                    : $"Connected to SQL Server {version} ({edition}), but native VECTOR type was not detected (requires SQL Server 2025/2026+).";

                return (true, msg, supportsVector);
            }

            return (true, "Connected to SQL Server.", false);
        }
        catch (Exception ex)
        {
            return (false, $"Connection failed: {ex.Message}", false);
        }
    }

    private static async Task<bool> ProbeVectorSupportAsync(SqlConnection conn, CancellationToken ct)
    {
        try
        {
            await using var probe = new SqlCommand("SELECT VECTOR_DISTANCE('cosine', CAST('[1,0]' AS VECTOR(2)), CAST('[1,0]' AS VECTOR(2)));", conn);
            await probe.ExecuteScalarAsync(ct);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> DatabaseExistsAsync(AppSettings settings, string databaseName, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(BuildConnectionString(settings));
        await conn.OpenAsync(ct);

        await using var cmd = new SqlCommand("SELECT COUNT(1) FROM sys.databases WHERE name = @name;", conn);
        cmd.Parameters.AddWithValue("@name", databaseName);
        var count = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        return count > 0;
    }

    public async Task EnsureDatabaseAndSchemaAsync(AppSettings settings, string databaseName, CancellationToken ct = default)
    {
        var (isValid, err) = SqlIdentifierHelper.ValidateDatabaseName(databaseName);
        if (!isValid)
        {
            throw new ArgumentException(err, nameof(databaseName));
        }

        var quotedDb = SqlIdentifierHelper.QuoteIdentifier(databaseName);

        await using (var masterConn = new SqlConnection(BuildConnectionString(settings, "master")))
        {
            await masterConn.OpenAsync(ct);
            var createDbSql = $"""
                IF DB_ID(@dbName) IS NULL
                BEGIN
                    CREATE DATABASE {quotedDb};
                END
                """;
            await using var createCmd = new SqlCommand(createDbSql, masterConn);
            createCmd.Parameters.AddWithValue("@dbName", databaseName);
            await createCmd.ExecuteNonQueryAsync(ct);
        }

        await using var dbConn = new SqlConnection(BuildConnectionString(settings, databaseName));
        await dbConn.OpenAsync(ct);

        var createTableSql = $"""
            IF OBJECT_ID(N'dbo.KnowledgeChunks', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.KnowledgeChunks (
                    Id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    SectionContext NVARCHAR(500) NULL,
                    Content NVARCHAR(MAX) NOT NULL,
                    Embedding VECTOR({VectorDimension}) NOT NULL,
                    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
                );
            END
            """;

        await using var tableCmd = new SqlCommand(createTableSql, dbConn);
        await tableCmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> InsertChunksAsync(
        AppSettings settings,
        string databaseName,
        IReadOnlyList<(KnowledgeChunk Chunk, float[] Embedding)> items,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (items.Count == 0) return 0;

        await using var conn = new SqlConnection(BuildConnectionString(settings, databaseName));
        await conn.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);

        const string sql = $"""
            INSERT INTO dbo.KnowledgeChunks (SectionContext, Content, Embedding)
            VALUES (@section, @content, CAST(@embedding AS VECTOR(384)));
            """;

        await using var cmd = new SqlCommand(sql, conn, tx);
        var sectionParam = cmd.Parameters.Add("@section", SqlDbType.NVarChar, 500);
        var contentParam = cmd.Parameters.Add("@content", SqlDbType.NVarChar, -1);
        var embeddingParam = cmd.Parameters.Add("@embedding", SqlDbType.VarChar, -1);

        int inserted = 0;
        foreach (var (chunk, vector) in items)
        {
            ct.ThrowIfCancellationRequested();

            if (vector.Length != VectorDimension)
            {
                throw new InvalidOperationException(
                    $"Embedding dimension mismatch: expected {VectorDimension}, got {vector.Length}.");
            }

            sectionParam.Value = string.IsNullOrWhiteSpace(chunk.SectionContext)
                ? DBNull.Value
                : Truncate(chunk.SectionContext, 500);
            contentParam.Value = chunk.Content;
            embeddingParam.Value = SerializeVectorToJson(vector);

            await cmd.ExecuteNonQueryAsync(ct);
            inserted++;

            if (inserted % 10 == 0 || inserted == items.Count)
            {
                progress?.Report((double)inserted / items.Count);
            }
        }

        await tx.CommitAsync(ct);
        return inserted;
    }

    public async Task<int> GetChunkCountAsync(AppSettings settings, string databaseName, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(BuildConnectionString(settings, databaseName));
        await conn.OpenAsync(ct);

        await using var cmd = new SqlCommand("""
            IF OBJECT_ID(N'dbo.KnowledgeChunks', N'U') IS NOT NULL
                SELECT COUNT(1) FROM dbo.KnowledgeChunks;
            ELSE
                SELECT 0;
            """, conn);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task ClearChunksAsync(AppSettings settings, string databaseName, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(BuildConnectionString(settings, databaseName));
        await conn.OpenAsync(ct);

        await using var cmd = new SqlCommand("""
            IF OBJECT_ID(N'dbo.KnowledgeChunks', N'U') IS NOT NULL
                TRUNCATE TABLE dbo.KnowledgeChunks;
            """, conn);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DropDatabaseAsync(AppSettings settings, string databaseName, CancellationToken ct = default)
    {
        var (isValid, err) = SqlIdentifierHelper.ValidateDatabaseName(databaseName);
        if (!isValid)
        {
            throw new ArgumentException(err, nameof(databaseName));
        }

        var quotedDb = SqlIdentifierHelper.QuoteIdentifier(databaseName);
        SqlConnection.ClearAllPools();

        await using var conn = new SqlConnection(BuildConnectionString(settings, "master"));
        await conn.OpenAsync(ct);

        var sql = $"""
            IF DB_ID(@dbName) IS NOT NULL
            BEGIN
                ALTER DATABASE {quotedDb} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE {quotedDb};
            END
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@dbName", databaseName);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<SearchResult>> SearchAsync(
        AppSettings settings,
        KnowledgeBaseInfo kb,
        float[] queryVector,
        int topK = 5,
        CancellationToken ct = default)
    {
        if (queryVector.Length != VectorDimension)
        {
            throw new InvalidOperationException(
                $"Query embedding dimension mismatch: expected {VectorDimension}, got {queryVector.Length}.");
        }

        topK = Math.Clamp(topK, 1, 50);
        var results = new List<SearchResult>();

        await using var conn = new SqlConnection(BuildConnectionString(settings, kb.DatabaseName));
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT TOP (@topK)
                Id,
                SectionContext,
                Content,
                VECTOR_DISTANCE('cosine', Embedding, CAST(@queryVec AS VECTOR(384))) AS Distance
            FROM dbo.KnowledgeChunks
            ORDER BY Distance ASC;
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@topK", topK);
        cmd.Parameters.Add(new SqlParameter("@queryVec", SqlDbType.VarChar, -1)
        {
            Value = SerializeVectorToJson(queryVector)
        });

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new SearchResult
            {
                ChunkId = reader.GetInt64(0),
                KnowledgeBaseId = kb.Id,
                KnowledgeBaseName = kb.Name,
                KnowledgeBaseSlug = kb.Slug,
                SectionContext = reader.IsDBNull(1) ? null : reader.GetString(1),
                Content = reader.GetString(2),
                Distance = reader.GetDouble(3)
            });
        }

        return results;
    }

    public static string SerializeVectorToJson(ReadOnlySpan<float> vector)
    {
        var sb = new StringBuilder(vector.Length * 11);
        sb.Append('[');
        for (int i = 0; i < vector.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(vector[i].ToString("G7", CultureInfo.InvariantCulture));
        }
        sb.Append(']');
        return sb.ToString();
    }

    private static string Truncate(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..maxLen];
}
