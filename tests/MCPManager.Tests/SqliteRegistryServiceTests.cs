using MCPManager.Core.Models;
using MCPManager.Core.Services;
using Microsoft.Data.Sqlite;

namespace MCPManager.Tests;

public class SqliteRegistryServiceTests : IDisposable
{
    private readonly string _tempDbPath;

    public SqliteRegistryServiceTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"mcpmanager_test_{Guid.NewGuid():N}.db");
    }

    [Fact]
    public async Task Settings_SaveAndLoad_RoundTripsAllFieldsIncludingPassword()
    {
        var service = new SqliteRegistryService(_tempDbPath);
        var input = new AppSettings
        {
            SqlServerHost = @"localhost\SQL2026",
            SqlServerPort = 1433,
            SqlAuthMode = SqlAuthMode.SqlLogin,
            SqlUsername = "sa",
            SqlPassword = "Strong!Password#2026",
            TrustServerCertificate = true,
            McpPort = 5255,
            NetworkBindIp = "192.168.1.50",
            AutoStartMcpServer = false,
            MinimizeToTrayOnClose = false,
            CustomModelDirectory = @"C:\models\e5",
            DefaultTopK = 8,
            UseDarkTheme = false
        };

        await service.SaveSettingsAsync(input);
        var loaded = await service.GetSettingsAsync();

        Assert.Equal(input.SqlServerHost, loaded.SqlServerHost);
        Assert.Equal(input.SqlServerPort, loaded.SqlServerPort);
        Assert.Equal(input.SqlAuthMode, loaded.SqlAuthMode);
        Assert.Equal(input.SqlUsername, loaded.SqlUsername);
        Assert.Equal(input.SqlPassword, loaded.SqlPassword);
        Assert.Equal(input.McpPort, loaded.McpPort);
        Assert.Equal(input.NetworkBindIp, loaded.NetworkBindIp);
        Assert.Equal(input.AutoStartMcpServer, loaded.AutoStartMcpServer);
        Assert.Equal(input.MinimizeToTrayOnClose, loaded.MinimizeToTrayOnClose);
        Assert.Equal(input.CustomModelDirectory, loaded.CustomModelDirectory);
        Assert.Equal(input.DefaultTopK, loaded.DefaultTopK);
        Assert.Equal(input.UseDarkTheme, loaded.UseDarkTheme);
    }

    [Fact]
    public async Task KnowledgeBase_CrudAndActiveFiltering_Works()
    {
        var service = new SqliteRegistryService(_tempDbPath);

        var kb1 = await service.AddKnowledgeBaseAsync(new KnowledgeBaseInfo
        {
            Name = "Backend Docs",
            Slug = "backend-docs",
            DatabaseName = "kb_backend",
            Description = "ASP.NET Core architecture",
            IsActive = true,
            ExposeViaIp = true,
            ChunkCount = 42
        });

        var kb2 = await service.AddKnowledgeBaseAsync(new KnowledgeBaseInfo
        {
            Name = "Archive Docs",
            Slug = "archive-docs",
            DatabaseName = "kb_archive",
            Description = "Legacy notes",
            IsActive = false,
            ExposeViaIp = false,
            ChunkCount = 10
        });

        var all = await service.GetKnowledgeBasesAsync(activeOnly: false);
        var active = await service.GetKnowledgeBasesAsync(activeOnly: true);

        Assert.Equal(2, all.Count);
        Assert.Single(active);
        Assert.Equal(kb1.Slug, active[0].Slug);
        Assert.True(active[0].ExposeViaIp);

        kb2.IsActive = true;
        kb2.ExposeViaIp = true;
        kb2.ChunkCount = 15;
        await service.UpdateKnowledgeBaseAsync(kb2);

        var activeAfterUpdate = await service.GetKnowledgeBasesAsync(activeOnly: true);
        Assert.Equal(2, activeAfterUpdate.Count);
        Assert.All(activeAfterUpdate, k => Assert.True(k.ExposeViaIp));

        await service.DeleteKnowledgeBaseAsync(kb1.Id);
        var remaining = await service.GetKnowledgeBasesAsync(activeOnly: false);
        Assert.Single(remaining);
        Assert.Equal(kb2.Id, remaining[0].Id);
    }

    [Fact]
    public async Task InitializeAsync_MigratesLegacySchemaWithoutExposeViaIpColumn()
    {
        await using (var conn = new SqliteConnection($"Data Source={_tempDbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = new SqliteCommand("""
                CREATE TABLE KnowledgeBases (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Slug TEXT NOT NULL UNIQUE,
                    DatabaseName TEXT NOT NULL UNIQUE,
                    Description TEXT NOT NULL,
                    IsActive INTEGER NOT NULL DEFAULT 1,
                    ChunkCount INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );
                INSERT INTO KnowledgeBases (Name, Slug, DatabaseName, Description, IsActive, ChunkCount, CreatedAt, UpdatedAt)
                VALUES ('Legacy KB', 'legacy-kb', 'kb_legacy', 'Old schema row', 1, 3, '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                """, conn);
            await cmd.ExecuteNonQueryAsync();
        }

        var service = new SqliteRegistryService(_tempDbPath);
        var list = await service.GetKnowledgeBasesAsync();
        Assert.Single(list);
        Assert.Equal("legacy-kb", list[0].Slug);
        Assert.False(list[0].ExposeViaIp);
        Assert.True(list[0].IsVectorized);

        // After migration, adding multiple non-vectorized KBs without DatabaseName must succeed.
        var local1 = await service.AddKnowledgeBaseWithDocumentsAsync(
            new KnowledgeBaseInfo { Name = "Local Rules 1", Slug = "local-rules-1", Description = "Rules" },
            ["# Rule 1\nFull content 1"]);
        var local2 = await service.AddKnowledgeBaseWithDocumentsAsync(
            new KnowledgeBaseInfo { Name = "Local Rules 2", Slug = "local-rules-2", Description = "More rules" },
            ["# Rule 2\nFull content 2"]);

        Assert.False(local1.IsVectorized);
        Assert.Equal(string.Empty, local1.DatabaseName);
        Assert.False(local2.IsVectorized);
        Assert.Equal(string.Empty, local2.DatabaseName);
    }

    [Fact]
    public async Task LocalKnowledgeBase_DocumentsCrudAndCascadeDelete_Works()
    {
        var service = new SqliteRegistryService(_tempDbPath);

        var kb1 = await service.AddKnowledgeBaseWithDocumentsAsync(
            new KnowledgeBaseInfo
            {
                Name = "Coding Standards",
                Slug = "coding-standards",
                Description = "Full markdown rules",
                IsActive = true
            },
            ["# Doc 1\nFirst markdown body", "# Doc 2\nSecond markdown body", "   "]);

        var kb2 = await service.AddKnowledgeBaseWithDocumentsAsync(
            new KnowledgeBaseInfo
            {
                Name = "Release Notes",
                Slug = "release-notes",
                Description = "Changelog",
                IsActive = true
            },
            ["# v1.0\nInitial release"]);

        Assert.Equal(2, kb1.ChunkCount);
        Assert.Equal(1, kb2.ChunkCount);
        Assert.False(kb1.IsVectorized);

        var docs1 = await service.GetDocumentsAsync(kb1.Id);
        Assert.Equal(2, docs1.Count);
        Assert.Equal("# Doc 1\nFirst markdown body", docs1[0].Content);
        Assert.Equal("# Doc 2\nSecond markdown body", docs1[1].Content);

        int appended = await service.AddDocumentsAsync(kb1.Id, ["# Doc 3\nThird doc"]);
        Assert.Equal(1, appended);
        Assert.Equal(3, await service.GetDocumentCountAsync(kb1.Id));

        await service.ClearDocumentsAsync(kb1.Id);
        Assert.Equal(0, await service.GetDocumentCountAsync(kb1.Id));

        await service.DeleteKnowledgeBaseAsync(kb2.Id);
        Assert.Empty(await service.GetDocumentsAsync(kb2.Id));
    }

    public void Dispose()
    {
        if (File.Exists(_tempDbPath))
        {
            try { File.Delete(_tempDbPath); } catch { }
        }
    }
}
