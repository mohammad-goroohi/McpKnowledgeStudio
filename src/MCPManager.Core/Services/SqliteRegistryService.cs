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

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);

            var sql = """
                CREATE TABLE IF NOT EXISTS Settings (
                    [Key] TEXT PRIMARY KEY,
                    [Value] TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS KnowledgeBases (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Slug TEXT NOT NULL UNIQUE,
                    DatabaseName TEXT NOT NULL UNIQUE,
                    Description TEXT NOT NULL,
                    IsActive INTEGER NOT NULL DEFAULT 1,
                    ExposeViaIp INTEGER NOT NULL DEFAULT 0,
                    ChunkCount INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );
                """;

            await using var cmd = new SqliteCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);

            await EnsureColumnExistsAsync(conn, "KnowledgeBases", "ExposeViaIp", "INTEGER NOT NULL DEFAULT 0", ct);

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

    public async Task<List<KnowledgeBaseInfo>> GetKnowledgeBasesAsync(bool activeOnly = false, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        var list = new List<KnowledgeBaseInfo>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        var sql = activeOnly
            ? "SELECT Id, Name, Slug, DatabaseName, Description, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt FROM KnowledgeBases WHERE IsActive = 1 ORDER BY CreatedAt DESC;"
            : "SELECT Id, Name, Slug, DatabaseName, Description, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt FROM KnowledgeBases ORDER BY CreatedAt DESC;";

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

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new SqliteCommand("""
            SELECT Id, Name, Slug, DatabaseName, Description, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt
            FROM KnowledgeBases WHERE LOWER(Slug) = LOWER(@slug) LIMIT 1;
            """, conn);
        cmd.Parameters.AddWithValue("@slug", slug);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadKnowledgeBase(reader) : null;
    }

    public async Task<KnowledgeBaseInfo?> GetKnowledgeBaseByNameOrSlugAsync(string identifier, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new SqliteCommand("""
            SELECT Id, Name, Slug, DatabaseName, Description, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt
            FROM KnowledgeBases
            WHERE LOWER(Slug) = LOWER(@id) OR LOWER(Name) = LOWER(@id) OR LOWER(DatabaseName) = LOWER(@id)
            LIMIT 1;
            """, conn);
        cmd.Parameters.AddWithValue("@id", identifier.Trim());

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadKnowledgeBase(reader) : null;
    }

    public async Task<KnowledgeBaseInfo> AddKnowledgeBaseAsync(KnowledgeBaseInfo kb, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        kb.CreatedAt = DateTime.UtcNow;
        kb.UpdatedAt = kb.CreatedAt;

        await using var cmd = new SqliteCommand("""
            INSERT INTO KnowledgeBases (Name, Slug, DatabaseName, Description, IsActive, ExposeViaIp, ChunkCount, CreatedAt, UpdatedAt)
            VALUES (@name, @slug, @db, @desc, @active, @exposeIp, @chunks, @created, @updated);
            SELECT last_insert_rowid();
            """, conn);

        cmd.Parameters.AddWithValue("@name", kb.Name);
        cmd.Parameters.AddWithValue("@slug", kb.Slug);
        cmd.Parameters.AddWithValue("@db", kb.DatabaseName);
        cmd.Parameters.AddWithValue("@desc", kb.Description);
        cmd.Parameters.AddWithValue("@active", kb.IsActive ? 1 : 0);
        cmd.Parameters.AddWithValue("@exposeIp", kb.ExposeViaIp ? 1 : 0);
        cmd.Parameters.AddWithValue("@chunks", kb.ChunkCount);
        cmd.Parameters.AddWithValue("@created", kb.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("@updated", kb.UpdatedAt.ToString("O"));

        var idObj = await cmd.ExecuteScalarAsync(ct);
        kb.Id = Convert.ToInt64(idObj);
        return kb;
    }

    public async Task UpdateKnowledgeBaseAsync(KnowledgeBaseInfo kb, CancellationToken ct = default)
    {
        await InitializeAsync(ct);

        kb.UpdatedAt = DateTime.UtcNow;
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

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

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new SqliteCommand("DELETE FROM KnowledgeBases WHERE Id = @id;", conn);
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static KnowledgeBaseInfo ReadKnowledgeBase(SqliteDataReader reader) =>
        new()
        {
            Id = reader.GetInt64(0),
            Name = reader.GetString(1),
            Slug = reader.GetString(2),
            DatabaseName = reader.GetString(3),
            Description = reader.GetString(4),
            IsActive = reader.GetInt64(5) == 1,
            ExposeViaIp = reader.GetInt64(6) == 1,
            ChunkCount = reader.GetInt32(7),
            CreatedAt = DateTime.Parse(reader.GetString(8), null, System.Globalization.DateTimeStyles.RoundtripKind),
            UpdatedAt = DateTime.Parse(reader.GetString(9), null, System.Globalization.DateTimeStyles.RoundtripKind)
        };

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
