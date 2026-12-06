using MCPManager.Core.Models;
using MCPManager.Core.Services;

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
            ChunkCount = 42
        });

        var kb2 = await service.AddKnowledgeBaseAsync(new KnowledgeBaseInfo
        {
            Name = "Archive Docs",
            Slug = "archive-docs",
            DatabaseName = "kb_archive",
            Description = "Legacy notes",
            IsActive = false,
            ChunkCount = 10
        });

        var all = await service.GetKnowledgeBasesAsync(activeOnly: false);
        var active = await service.GetKnowledgeBasesAsync(activeOnly: true);

        Assert.Equal(2, all.Count);
        Assert.Single(active);
        Assert.Equal(kb1.Slug, active[0].Slug);

        kb2.IsActive = true;
        kb2.ChunkCount = 15;
        await service.UpdateKnowledgeBaseAsync(kb2);

        var activeAfterUpdate = await service.GetKnowledgeBasesAsync(activeOnly: true);
        Assert.Equal(2, activeAfterUpdate.Count);

        await service.DeleteKnowledgeBaseAsync(kb1.Id);
        var remaining = await service.GetKnowledgeBasesAsync(activeOnly: false);
        Assert.Single(remaining);
        Assert.Equal(kb2.Id, remaining[0].Id);
    }

    public void Dispose()
    {
        if (File.Exists(_tempDbPath))
        {
            try { File.Delete(_tempDbPath); } catch { }
        }
    }
}
