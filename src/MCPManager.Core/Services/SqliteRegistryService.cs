using System.Security.Cryptography;
using System.Text;
using MCPManager.Core.Models;
using Microsoft.Data.Sqlite;

namespace MCPManager.Core.Services;

/// <summary>
/// Manages persistent application settings and Knowledge Base registry in a local SQLite database.
/// </summary>
public sealed class SqliteRegistryService
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public string DatabasePath { get; }

    public SqliteRegistryService(string? databasePath = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var folder = Path.Combine(appData, "MCPManager");
            Directory.CreateDirectory(folder);
            databasePath = Path.Combine(folder, "mcpmanager.db");
        }
        else
        {
            var dir = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        DatabasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;

        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;

            await using var conn = await OpenConnectionAsync(ct);

            var sql = """
                CREATE TABLE IF NOT EXISTS Settings (
                    [Key] TEXT PRIMARY KEY,
                    [Value] TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS KnowledgeBases (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Slug TEXT NOT NULL UNIQUE,
                    DatabaseName TEXT NULL,
                    Description TEXT NOT NULL,
                    IsVectorized INTEGER NOT NULL DEFAULT 1,
                    IsActive INTEGER NOT NULL DEFAULT 1,
                    ExposeViaIp INTEGER NOT NULL DEFAULT 0,
                    ChunkCount INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS KnowledgeDocuments (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    KnowledgeBaseId INTEGER NOT NULL,
                    Content TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    FOREIGN KEY (KnowledgeBaseId) REFERENCES KnowledgeBases(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_KnowledgeDocuments_KnowledgeBaseId
                ON KnowledgeDocuments(KnowledgeBaseId);
                """;

            await using var cmd = new SqliteCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);

            await EnsureColumnExistsAsync(conn, "KnowledgeBases", "ExposeViaIp", "INTEGER NOT NULL DEFAULT 0", ct);
            await EnsureColumnExistsAsync(conn, "KnowledgeBases", "IsVectorized", "INTEGER NOT NULL DEFAULT 1", ct);
            await EnsureDatabaseNameNullableAsync(conn, ct);

            await using var idxCmd = new SqliteCommand("""
                CREATE UNIQUE INDEX IF NOT EXISTS UX_KnowledgeBases_DatabaseName
                ON KnowledgeBases(LOWER(DatabaseName))
                WHERE DatabaseName IS NOT NULL AND DatabaseName <> '';
                """, conn);
            await idxCmd.ExecuteNonQueryAsync(ct);

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<AppSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new SqliteCommand("SELECT [Key], [Value] FROM Settings;", conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            dict[reader.GetString(0)] = reader.GetString(1);
        }

        var settings = new AppSettings();
        if (dict.TryGetValue(nameof(AppSettings.SqlServerHost), out var host)) settings.SqlServerHost = host;
        if (dict.TryGetValue(nameof(AppSettings.SqlServerPort), out var portStr) && int.TryParse(portStr, out var port)) settings.SqlServerPort = port;
        if (dict.TryGetValue(nameof(AppSettings.SqlAuthMode), out var authStr) && Enum.TryParse<SqlAuthMode>(authStr, out var auth)) settings.SqlAuthMode = auth;
        if (dict.TryGetValue(nameof(AppSettings.SqlUsername), out var user)) settings.SqlUsername = user;
        if (dict.TryGetValue(nameof(AppSettings.SqlPassword), out var encPwd)) settings.SqlPassword = UnprotectSecret(encPwd);
        if (dict.TryGetValue(nameof(AppSettings.TrustServerCertificate), out var trustStr) && bool.TryParse(trustStr, out var trust)) settings.TrustServerCertificate = trust;
        if (dict.TryGetValue(nameof(AppSettings.McpPort), out var mcpPortStr) && int.TryParse(mcpPortStr, out var mcpPort)) settings.McpPort = mcpPort;
        if (dict.TryGetValue(nameof(AppSettings.NetworkBindIp), out var netIp)) settings.NetworkBindIp = netIp;
        if (dict.TryGetValue(nameof(AppSettings.AutoStartMcpServer), out var autoStr) && bool.TryParse(autoStr, out var auto)) settings.AutoStartMcpServer = auto;
        if (dict.TryGetValue(nameof(AppSettings.MinimizeToTrayOnClose), out var trayStr) && bool.TryParse(trayStr, out var tray)) settings.MinimizeToTrayOnClose = tray;
        if (dict.TryGetValue(nameof(AppSettings.CustomModelDirectory), out var modelDir)) settings.CustomModelDirectory = modelDir;
        if (dict.TryGetValue(nameof(AppSettings.DefaultTopK), out var topKStr) && int.TryParse(topKStr, out var topK)) settings.DefaultTopK = topK;
        if (dict.TryGetValue(nameof(AppSettings.UseDarkTheme), out var darkStr) && bool.TryParse(darkStr, out var dark)) settings.UseDarkTheme = dark;

        return settings;
    }

    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        var pairs = new Dictionary<string, string>
        {
            [nameof(AppSettings.SqlServerHost)] = settings.SqlServerHost,
            [nameof(AppSettings.SqlServerPort)] = settings.SqlServerPort?.ToString() ?? string.Empty,
            [nameof(AppSettings.SqlAuthMode)] = settings.SqlAuthMode.ToString(),
            [nameof(AppSettings.SqlUsername)] = settings.SqlUsername,
            [nameof(AppSettings.SqlPassword)] = ProtectSecret(settings.SqlPassword),
            [nameof(AppSettings.TrustServerCertificate)] = settings.TrustServerCertificate.ToString(),
            [nameof(AppSettings.McpPort)] = settings.McpPort.ToString(),
            [nameof(AppSettings.NetworkBindIp)] = settings.NetworkBindIp,
            [nameof(AppSettings.AutoStartMcpServer)] = settings.AutoStartMcpServer.ToString(),
            [nameof(AppSettings.MinimizeToTrayOnClose)] = settings.MinimizeToTrayOnClose.ToString(),
            [nameof(AppSettings.CustomModelDirectory)] = settings.CustomModelDirectory,
            [nameof(AppSettings.DefaultTopK)] = settings.DefaultTopK.ToString(),
            [nameof(AppSettings.UseDarkTheme)] = settings.UseDarkTheme.ToString()
        };

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        foreach (var (key, value) in pairs)
        {
            await using var cmd = new SqliteCommand("""
                INSERT INTO Settings ([Key], [Value]) VALUES (@k, @v)
                ON CONFLICT([Key]) DO UPDATE SET [Value] = excluded.[Value];
                """, conn, (SqliteTransaction)tx);
            cmd.Parameters.AddWithValue("@k", key);
            cmd.Parameters.AddWithValue("@v", value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private const string SelectKnowledgeBaseColumns =
        "Id, Name, Slug, DatabaseName, Description, IsVectorized, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt";

    public async Task<List<KnowledgeBaseInfo>> GetKnowledgeBasesAsync(bool activeOnly = false, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        var list = new List<KnowledgeBaseInfo>();
        await using var conn = await OpenConnectionAsync(ct);

        var sql = activeOnly
            ? $"SELECT {SelectKnowledgeBaseColumns} FROM KnowledgeBases WHERE IsActive = 1 ORDER BY CreatedAt DESC;"
            : $"SELECT {SelectKnowledgeBaseColumns} FROM KnowledgeBases ORDER BY CreatedAt DESC;";

        await using var cmd = new SqliteCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadKnowledgeBase(reader));
        }

        return list;
    }

    public async Task<KnowledgeBaseInfo?> GetKnowledgeBaseBySlugAsync(string slug, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        await using var conn = await OpenConnectionAsync(ct);

        await using var cmd = new SqliteCommand($"""
            SELECT {SelectKnowledgeBaseColumns}
            FROM KnowledgeBases WHERE LOWER(Slug) = LOWER(@slug) LIMIT 1;
            """, conn);
        cmd.Parameters.AddWithValue("@slug", slug);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadKnowledgeBase(reader) : null;
    }

    public async Task<KnowledgeBaseInfo?> GetKnowledgeBaseByNameOrSlugAsync(string identifier, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        await using var conn = await OpenConnectionAsync(ct);

        await using var cmd = new SqliteCommand($"""
            SELECT {SelectKnowledgeBaseColumns}
            FROM KnowledgeBases
            WHERE LOWER(Slug) = LOWER(@id)
               OR LOWER(Name) = LOWER(@id)
               OR (DatabaseName IS NOT NULL AND DatabaseName <> '' AND LOWER(DatabaseName) = LOWER(@id))
            LIMIT 1;
            """, conn);
        cmd.Parameters.AddWithValue("@id", identifier.Trim());

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadKnowledgeBase(reader) : null;
    }

    public async Task<KnowledgeBaseInfo> AddKnowledgeBaseAsync(KnowledgeBaseInfo kb, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        await using var conn = await OpenConnectionAsync(ct);

        kb.CreatedAt = DateTime.UtcNow;
        kb.UpdatedAt = kb.CreatedAt;

        await using var cmd = new SqliteCommand("""
            INSERT INTO KnowledgeBases (Name, Slug, DatabaseName, Description, IsVectorized, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt)
            VALUES (@name, @slug, @db, @desc, @vectorized, @active, @exposeIp, @chunks, @created, @updated);
            SELECT last_insert_rowid();
            """, conn);

        cmd.Parameters.AddWithValue("@name", kb.Name);
        cmd.Parameters.AddWithValue("@slug", kb.Slug);
        cmd.Parameters.AddWithValue("@db", kb.IsVectorized && !string.IsNullOrWhiteSpace(kb.DatabaseName)
            ? kb.DatabaseName
            : DBNull.Value);
        cmd.Parameters.AddWithValue("@desc", kb.Description);
        cmd.Parameters.AddWithValue("@vectorized", kb.IsVectorized ? 1 : 0);
        cmd.Parameters.AddWithValue("@active", kb.IsActive ? 1 : 0);
        cmd.Parameters.AddWithValue("@exposeIp", kb.ExposeViaIp ? 1 : 0);
        cmd.Parameters.AddWithValue("@chunks", kb.ChunkCount);
        cmd.Parameters.AddWithValue("@created", kb.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("@updated", kb.UpdatedAt.ToString("O"));

        var idObj = await cmd.ExecuteScalarAsync(ct);
        kb.Id = Convert.ToInt64(idObj);
        return kb;
    }

    public async Task<KnowledgeBaseInfo> AddKnowledgeBaseWithDocumentsAsync(
        KnowledgeBaseInfo kb,
        IReadOnlyList<string> markdownContents,
        CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        var nonEmpty = markdownContents.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        await using var conn = await OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        kb.IsVectorized = false;
        kb.DatabaseName = string.Empty;
        kb.ChunkCount = nonEmpty.Count;
        kb.CreatedAt = DateTime.UtcNow;
        kb.UpdatedAt = kb.CreatedAt;
        var now = kb.CreatedAt.ToString("O");

        await using (var kbCmd = new SqliteCommand("""
            INSERT INTO KnowledgeBases (Name, Slug, DatabaseName, Description, IsVectorized, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt)
            VALUES (@name, @slug, NULL, @desc, 0, @active, @exposeIp, @chunks, @created, @updated);
            SELECT last_insert_rowid();
            """, conn, (SqliteTransaction)tx))
        {
            kbCmd.Parameters.AddWithValue("@name", kb.Name);
            kbCmd.Parameters.AddWithValue("@slug", kb.Slug);
            kbCmd.Parameters.AddWithValue("@desc", kb.Description);
            kbCmd.Parameters.AddWithValue("@active", kb.IsActive ? 1 : 0);
            kbCmd.Parameters.AddWithValue("@exposeIp", kb.ExposeViaIp ? 1 : 0);
            kbCmd.Parameters.AddWithValue("@chunks", kb.ChunkCount);
            kbCmd.Parameters.AddWithValue("@created", now);
            kbCmd.Parameters.AddWithValue("@updated", now);

            var idObj = await kbCmd.ExecuteScalarAsync(ct);
            kb.Id = Convert.ToInt64(idObj);
        }

        foreach (var content in nonEmpty)
        {
            ct.ThrowIfCancellationRequested();
            await using var docCmd = new SqliteCommand("""
                INSERT INTO KnowledgeDocuments (KnowledgeBaseId, Content, CreatedAt)
                VALUES (@kbId, @content, @created);
                """, conn, (SqliteTransaction)tx);
            docCmd.Parameters.AddWithValue("@kbId", kb.Id);
            docCmd.Parameters.AddWithValue("@content", content);
            docCmd.Parameters.AddWithValue("@created", now);
            await docCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return kb;
    }

    public async Task UpdateKnowledgeBaseAsync(KnowledgeBaseInfo kb, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        kb.UpdatedAt = DateTime.UtcNow;
        await using var conn = await OpenConnectionAsync(ct);

        await using var cmd = new SqliteCommand("""
            UPDATE KnowledgeBases
            SET Name = @name,
                Slug = @slug,
                Description = @desc,
                IsActive = @active,
                ExposeViaIp = @exposeIp,
                ChunkCount = @chunks,
                UpdatedAt = @updated
            WHERE Id = @id;
            """, conn);

        cmd.Parameters.AddWithValue("@id", kb.Id);
        cmd.Parameters.AddWithValue("@name", kb.Name);
        cmd.Parameters.AddWithValue("@slug", kb.Slug);
        cmd.Parameters.AddWithValue("@desc", kb.Description);
        cmd.Parameters.AddWithValue("@active", kb.IsActive ? 1 : 0);
        cmd.Parameters.AddWithValue("@exposeIp", kb.ExposeViaIp ? 1 : 0);
        cmd.Parameters.AddWithValue("@chunks", kb.ChunkCount);
        cmd.Parameters.AddWithValue("@updated", kb.UpdatedAt.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteKnowledgeBaseAsync(long id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        await using var conn = await OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var docsCmd = new SqliteCommand("DELETE FROM KnowledgeDocuments WHERE KnowledgeBaseId = @id;", conn, (SqliteTransaction)tx))
        {
            docsCmd.Parameters.AddWithValue("@id", id);
            await docsCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var kbCmd = new SqliteCommand("DELETE FROM KnowledgeBases WHERE Id = @id;", conn, (SqliteTransaction)tx))
        {
            kbCmd.Parameters.AddWithValue("@id", id);
            await kbCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<int> AddDocumentsAsync(long knowledgeBaseId, IReadOnlyList<string> markdownContents, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        var nonEmpty = markdownContents.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        if (nonEmpty.Count == 0) return 0;

        await using var conn = await OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var now = DateTime.UtcNow.ToString("O");

        foreach (var content in nonEmpty)
        {
            ct.ThrowIfCancellationRequested();
            await using var cmd = new SqliteCommand("""
                INSERT INTO KnowledgeDocuments (KnowledgeBaseId, Content, CreatedAt)
                VALUES (@kbId, @content, @created);
                """, conn, (SqliteTransaction)tx);
            cmd.Parameters.AddWithValue("@kbId", knowledgeBaseId);
            cmd.Parameters.AddWithValue("@content", content);
            cmd.Parameters.AddWithValue("@created", now);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return nonEmpty.Count;
    }

    public async Task<List<(long Id, string Content)>> GetDocumentsAsync(long knowledgeBaseId, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        var list = new List<(long Id, string Content)>();
        await using var conn = await OpenConnectionAsync(ct);

        await using var cmd = new SqliteCommand("""
            SELECT Id, Content
            FROM KnowledgeDocuments
            WHERE KnowledgeBaseId = @kbId
            ORDER BY Id ASC;
            """, conn);
        cmd.Parameters.AddWithValue("@kbId", knowledgeBaseId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add((reader.GetInt64(0), reader.GetString(1)));
        }

        return list;
    }

    public async Task<int> GetDocumentCountAsync(long knowledgeBaseId, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = new SqliteCommand(
            "SELECT COUNT(*) FROM KnowledgeDocuments WHERE KnowledgeBaseId = @kbId;",
            conn);
        cmd.Parameters.AddWithValue("@kbId", knowledgeBaseId);

        var result = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt32(result);
    }

    public async Task ClearDocumentsAsync(long knowledgeBaseId, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = new SqliteCommand(
            "DELETE FROM KnowledgeDocuments WHERE KnowledgeBaseId = @kbId;",
            conn);
        cmd.Parameters.AddWithValue("@kbId", knowledgeBaseId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var pragma = new SqliteCommand("PRAGMA foreign_keys = ON;", conn);
        await pragma.ExecuteNonQueryAsync(ct);
        return conn;
    }

    private static KnowledgeBaseInfo ReadKnowledgeBase(SqliteDataReader reader) =>
        new()
        {
            Id = reader.GetInt64(0),
            Name = reader.GetString(1),
            Slug = reader.GetString(2),
            DatabaseName = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
            Description = reader.GetString(4),
            IsVectorized = reader.GetInt64(5) == 1,
            IsActive = reader.GetInt64(6) == 1,
            ExposeViaIp = reader.GetInt64(7) == 1,
            ChunkCount = reader.GetInt32(8),
            CreatedAt = DateTime.Parse(reader.GetString(9), null, System.Globalization.DateTimeStyles.RoundtripKind),
            UpdatedAt = DateTime.Parse(reader.GetString(10), null, System.Globalization.DateTimeStyles.RoundtripKind)
        };

    private static async Task EnsureDatabaseNameNullableAsync(SqliteConnection conn, CancellationToken ct)
    {
        bool needsRebuild = false;
        await using (var pragma = new SqliteCommand("PRAGMA table_info(KnowledgeBases);", conn))
        await using (var reader = await pragma.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                if (string.Equals(reader.GetString(1), "DatabaseName", StringComparison.OrdinalIgnoreCase) &&
                    reader.GetInt64(3) == 1) // notnull == 1
                {
                    needsRebuild = true;
                    break;
                }
            }
        }

        if (!needsRebuild) return;

        await using (var fkOff = new SqliteCommand("PRAGMA foreign_keys = OFF;", conn))
        {
            await fkOff.ExecuteNonQueryAsync(ct);
        }

        try
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            await using var cmd = new SqliteCommand("""
                CREATE TABLE KnowledgeBases_new (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Slug TEXT NOT NULL UNIQUE,
                    DatabaseName TEXT NULL,
                    Description TEXT NOT NULL,
                    IsVectorized INTEGER NOT NULL DEFAULT 1,
                    IsActive INTEGER NOT NULL DEFAULT 1,
                    ExposeViaIp INTEGER NOT NULL DEFAULT 0,
                    ChunkCount INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                INSERT INTO KnowledgeBases_new (Id, Name, Slug, DatabaseName, Description, IsVectorized, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt)
                SELECT Id, Name, Slug, NULLIF(DatabaseName, ''), Description, IsVectorized, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt
                FROM KnowledgeBases;

                DROP TABLE KnowledgeBases;
                ALTER TABLE KnowledgeBases_new RENAME TO KnowledgeBases;
                """, conn, (SqliteTransaction)tx);
            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }
        finally
        {
            await using var fkOn = new SqliteCommand("PRAGMA foreign_keys = ON;", conn);
            await fkOn.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task EnsureColumnExistsAsync(
        SqliteConnection conn,
        string tableName,
        string columnName,
        string columnDefinition,
        CancellationToken ct)
    {
        await using var pragma = new SqliteCommand($"PRAGMA table_info({tableName});", conn);
        await using var reader = await pragma.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        await reader.CloseAsync();
        await using var alter = new SqliteCommand($"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};", conn);
        await alter.ExecuteNonQueryAsync(ct);
    }

    private static string ProtectSecret(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;

        var bytes = Encoding.UTF8.GetBytes(plainText);
        if (OperatingSystem.IsWindows())
        {
            var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(encrypted);
        }

        return "b64:" + Convert.ToBase64String(bytes);
    }

    private static string UnprotectSecret(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return string.Empty;

        try
        {
            if (stored.StartsWith("dpapi:", StringComparison.Ordinal) && OperatingSystem.IsWindows())
            {
                var encrypted = Convert.FromBase64String(stored["dpapi:".Length..]);
                var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }

            if (stored.StartsWith("b64:", StringComparison.Ordinal))
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored["b64:".Length..]));
            }
        }
        catch
        {
            return string.Empty;
        }

        return stored;
    }
}
