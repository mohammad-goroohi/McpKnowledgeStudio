using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MCPManager.Core.Models;
using MCPManager.Core.Services;
using MCPManager.Core.Utilities;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MCPManager.Tests;

public class McpHostServiceTests : IAsyncLifetime
{
    private readonly string _tempDbPath;
    private readonly SqliteRegistryService _registry;
    private readonly OnnxEmbeddingService _embedding;
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly McpHostService _host;
    private int _port;

    public McpHostServiceTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"mcpmanager_mcp_test_{Guid.NewGuid():N}.db");
        _registry = new SqliteRegistryService(_tempDbPath);
        _embedding = new OnnxEmbeddingService();
        var sqlVector = new SqlServerVectorService();
        _coordinator = new KnowledgeBaseCoordinator(_registry, sqlVector, _embedding, new MarkdownChunker());
        _host = new McpHostService(_coordinator);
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
            ExposeViaIp = true,
            ChunkCount = 12
        });
        await _registry.AddKnowledgeBaseAsync(new KnowledgeBaseInfo
        {
            Name = "Private Local KB",
            Slug = "private-local-kb",
            DatabaseName = "kb_private_local",
            Description = "Only allowed on localhost",
            IsActive = true,
            ExposeViaIp = false,
            ChunkCount = 7
        });
        await _registry.AddKnowledgeBaseAsync(new KnowledgeBaseInfo
        {
            Name = "Disabled KB",
            Slug = "disabled-kb",
            DatabaseName = "kb_disabled",
            Description = "Should not be exposed",
            IsActive = false,
            ExposeViaIp = true,
            ChunkCount = 5
        });

        _port = GetFreeTcpPort();
        var nicIp = NetworkInterfaceHelper.GetAvailableIpv4Addresses().FirstOrDefault()?.IpAddress;
        await _host.StartAsync(_port, nicIp);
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
        Assert.Equal(2, active.GetArrayLength());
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

    [Fact]
    public async Task NetworkIpEndpoint_AllowsOnlyExposeViaIpActiveKbsAndBlocksMaster()
    {
        var nicIp = _host.CurrentNetworkIp;
        if (string.IsNullOrWhiteSpace(nicIp))
        {
            // Skip network-socket assertion in environments without a non-loopback IPv4 adapter.
            return;
        }

        using var http = new HttpClient();

        // Master /mcp and /health must be forbidden over network IP
        var masterRes = await http.PostAsync($"http://{nicIp}:{_port}/mcp", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.Forbidden, masterRes.StatusCode);

        var healthRes = await http.GetAsync($"http://{nicIp}:{_port}/health");
        Assert.Equal(HttpStatusCode.Forbidden, healthRes.StatusCode);

        // Active KB with ExposeViaIp=false must be forbidden over network IP
        var privateRes = await http.PostAsync($"http://{nicIp}:{_port}/mcp/kb/private-local-kb", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.Forbidden, privateRes.StatusCode);

        // Disabled KB even with ExposeViaIp=true must be forbidden over network IP
        var disabledRes = await http.PostAsync($"http://{nicIp}:{_port}/mcp/kb/disabled-kb", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.Forbidden, disabledRes.StatusCode);

        // Active KB with ExposeViaIp=true must work via MCP client over network IP
        var sharedTransport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://{nicIp}:{_port}/mcp/kb/api-guide")
        });
        await using var sharedClient = await McpClient.CreateAsync(sharedTransport);
        var tools = await sharedClient.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "search_knowledge");

        var infoRes = await sharedClient.CallToolAsync("get_knowledge_base_info");
        var infoText = infoRes.Content.OfType<TextContentBlock>().First().Text;
        Assert.Contains("API Guide", infoText);
    }

    [Fact]
    public async Task NonVectorizedSqliteKb_CreateAppendAndQueryViaMcp_ReturnsFullMarkdownDocuments()
    {
        var created = await _coordinator.CreateKnowledgeBaseAsync(
            displayName: "Local Team Rules",
            databaseName: string.Empty,
            description: "Full markdown guidelines stored in SQLite",
            markdownContents:
            [
                "# Architecture Rules\nAlways use clean layers.",
                "# Naming Conventions\nUse PascalCase for public types."
            ],
            isActive: true,
            exposeViaIp: false,
            isVectorized: false);

        Assert.False(created.IsVectorized);
        Assert.Equal(string.Empty, created.DatabaseName);
        Assert.Equal(2, created.ChunkCount);

        int added = await _coordinator.AppendMarkdownContentAsync(
            created.Id,
            ["# Testing Rules\nWrite unit tests for services."]);
        Assert.Equal(1, added);

        // Query dedicated per-KB MCP endpoint
        var perKbTransport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://localhost:{_port}/mcp/kb/{created.Slug}")
        });
        await using var perKbClient = await McpClient.CreateAsync(perKbTransport);

        var infoRes = await perKbClient.CallToolAsync("get_knowledge_base_info");
        var infoText = infoRes.Content.OfType<TextContentBlock>().First().Text;
        Assert.Contains("Local Team Rules", infoText);
        Assert.Contains("\"IsVectorized\": false", infoText);

        var searchRes = await perKbClient.CallToolAsync(
            "search_knowledge",
            new Dictionary<string, object?> { ["query"] = "anything" });
        var searchText = searchRes.Content.OfType<TextContentBlock>().First().Text;
        Assert.Contains("Always use clean layers.", searchText);
        Assert.Contains("Use PascalCase for public types.", searchText);
        Assert.Contains("Write unit tests for services.", searchText);
        Assert.Contains("Full SQLite Document", searchText);

        // Query Master MCP endpoint search_knowledge_base
        var masterTransport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://localhost:{_port}/mcp")
        });
        await using var masterClient = await McpClient.CreateAsync(masterTransport);
        var masterRes = await masterClient.CallToolAsync(
            "search_knowledge_base",
            new Dictionary<string, object?>
            {
                ["kb_identifier"] = created.Slug,
                ["query"] = "rules"
            });
        var masterText = masterRes.Content.OfType<TextContentBlock>().First().Text;
        Assert.Contains("Always use clean layers.", masterText);
        Assert.Contains("Write unit tests for services.", masterText);

        // Cleanup so other tests seeing active KBs aren't affected if run in different order
        await _coordinator.DeleteKnowledgeBaseAsync(created.Id, dropSqlDatabase: false);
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
