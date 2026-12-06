using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MCPManager.Core.Models;
using MCPManager.Core.Services;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MCPManager.Tests;

public class McpHostServiceTests : IAsyncLifetime
{
    private readonly string _tempDbPath;
    private readonly SqliteRegistryService _registry;
    private readonly OnnxEmbeddingService _embedding;
    private readonly McpHostService _host;
    private int _port;

    public McpHostServiceTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"mcpmanager_mcp_test_{Guid.NewGuid():N}.db");
        _registry = new SqliteRegistryService(_tempDbPath);
        _embedding = new OnnxEmbeddingService();
        var sqlVector = new SqlServerVectorService();
        var coordinator = new KnowledgeBaseCoordinator(_registry, sqlVector, _embedding, new MarkdownChunker());
        _host = new McpHostService(coordinator);
    }

    public async Task InitializeAsync()
    {
        await _registry.InitializeAsync();
        await _registry.AddKnowledgeBaseAsync(new KnowledgeBaseInfo
        {
            Name = "API Guide",
            Slug = "api-guide",
            DatabaseName = "kb_api_guide",
            Description = "REST and gRPC API contracts",
            IsActive = true,
            ChunkCount = 12
        });
        await _registry.AddKnowledgeBaseAsync(new KnowledgeBaseInfo
        {
            Name = "Disabled KB",
            Slug = "disabled-kb",
            DatabaseName = "kb_disabled",
            Description = "Should not be exposed",
            IsActive = false,
            ChunkCount = 5
        });

        _port = GetFreeTcpPort();
        await _host.StartAsync(_port);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        _embedding.Dispose();
        if (File.Exists(_tempDbPath))
        {
            try { File.Delete(_tempDbPath); } catch { }
        }
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsRunningStatusAndActiveKbs()
    {
        using var http = new HttpClient();
        var response = await http.GetAsync($"http://localhost:{_port}/health");
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("running", doc.RootElement.GetProperty("status").GetString());
        var active = doc.RootElement.GetProperty("activeKnowledgeBases");
        Assert.Equal(1, active.GetArrayLength());
        Assert.Equal("api-guide", active[0].GetProperty("slug").GetString());
    }

    [Fact]
    public async Task MasterMcpEndpoint_ExposesMasterToolsAndListsOnlyActiveKbs()
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://localhost:{_port}/mcp")
        });

        await using var client = await McpClient.CreateAsync(transport);
        var tools = await client.ListToolsAsync();

        Assert.Contains(tools, t => t.Name == "list_knowledge_bases");
        Assert.Contains(tools, t => t.Name == "search_knowledge_base");
        Assert.Contains(tools, t => t.Name == "search_all_knowledge_bases");

        var callResult = await client.CallToolAsync("list_knowledge_bases");
        var text = callResult.Content.OfType<TextContentBlock>().First().Text;
        Assert.Contains("api-guide", text);
        Assert.DoesNotContain("disabled-kb", text);
    }

    [Fact]
    public async Task PerKbMcpEndpoint_ExposesDedicatedToolsForActiveKbAndHidesDisabledKb()
    {
        // Active KB dedicated URL
        var activeTransport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://localhost:{_port}/mcp/kb/api-guide")
        });
        await using var activeClient = await McpClient.CreateAsync(activeTransport);
        var activeTools = await activeClient.ListToolsAsync();

        Assert.Contains(activeTools, t => t.Name == "get_knowledge_base_info");
        Assert.Contains(activeTools, t => t.Name == "search_knowledge");
        Assert.DoesNotContain(activeTools, t => t.Name == "list_knowledge_bases");

        var infoRes = await activeClient.CallToolAsync("get_knowledge_base_info");
        var infoText = infoRes.Content.OfType<TextContentBlock>().First().Text;
        Assert.Contains("API Guide", infoText);

        // Disabled KB dedicated URL should expose no tools
        var disabledTransport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://localhost:{_port}/mcp/kb/disabled-kb")
        });
        await using var disabledClient = await McpClient.CreateAsync(disabledTransport);
        var disabledTools = await disabledClient.ListToolsAsync();
        Assert.Empty(disabledTools);
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
