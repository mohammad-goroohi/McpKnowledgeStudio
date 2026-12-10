using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MCPManager.Core.Models;
using MCPManager.Core.Utilities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;

namespace MCPManager.Core.Services;

/// <summary>
/// Hosts the embedded ASP.NET Core MCP server exposing both:
/// 1) Master endpoint (/mcp) across all active Knowledge Bases
/// 2) Dedicated per-KB endpoints (/mcp/kb/{slug}) for specialized agents
/// </summary>
public sealed class McpHostService : IAsyncDisposable
{
    private static readonly JsonElement EmptyObjectSchema = ParseSchema("""
        {
          "type": "object",
          "properties": {},
          "additionalProperties": false
        }
        """);

    private static readonly JsonElement SearchSingleKbSchema = ParseSchema("""
        {
          "type": "object",
          "properties": {
            "kb_identifier": {
              "type": "string",
              "description": "The slug or name of the active knowledge base to search (use list_knowledge_bases first if unsure)."
            },
            "query": {
              "type": "string",
              "description": "Natural language search query (English or Persian)."
            },
            "top_k": {
              "type": "integer",
              "description": "Maximum number of relevant chunks to return (1-20, default 5).",
              "minimum": 1,
              "maximum": 20
            }
          },
          "required": ["kb_identifier", "query"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonElement SearchQueryOnlySchema = ParseSchema("""
        {
          "type": "object",
          "properties": {
            "query": {
              "type": "string",
              "description": "Natural language search query (English or Persian)."
            },
            "top_k": {
              "type": "integer",
              "description": "Maximum number of relevant chunks to return (1-20, default 5).",
              "minimum": 1,
              "maximum": 20
            }
          },
          "required": ["query"],
          "additionalProperties": false
        }
        """);

    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private WebApplication? _app;
    private int _currentPort = 5150;
    private string? _currentNetworkIp;

    public bool IsRunning { get; private set; }
    public int CurrentPort => _currentPort;
    public string? CurrentNetworkIp => _currentNetworkIp;
    public string MasterUrl => $"http://localhost:{_currentPort}/mcp";
    public string? LastError { get; private set; }

    public event EventHandler? StatusChanged;
    public event EventHandler<McpActivityEntry>? ActivityLogged;

    public McpHostService(KnowledgeBaseCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    public Task StartAsync(int port, CancellationToken ct = default) =>
        StartAsync(port, null, ct);

    public async Task StartAsync(int port, string? networkBindIp, CancellationToken ct = default)
    {
        var normalizedNetworkIp = NetworkInterfaceHelper.TryParseNonLoopbackIpv4(networkBindIp, out var parsedBindIp)
            ? parsedBindIp!.ToString()
            : null;

        await _lifecycleLock.WaitAsync(ct);
        try
        {
            if (IsRunning &&
                _currentPort == port &&
                string.Equals(_currentNetworkIp, normalizedNetworkIp, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await StopInternalAsync();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = "MCPManager.Server"
            });

            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.ListenLocalhost(port);
                if (parsedBindIp is not null)
                {
                    options.Listen(parsedBindIp, port);
                }
            });

            builder.Services.AddHttpContextAccessor();
            builder.Services.AddCors(options =>
            {
                options.AddDefaultPolicy(policy =>
                    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());
            });

            builder.Services
                .AddMcpServer(options =>
                {
                    options.ServerInfo = new Implementation
                    {
                        Name = "MCPManager Knowledge Server",
                        Version = "1.0.0"
                    };
                })
                .WithHttpTransport(options =>
                {
                    options.SessionMode = HttpServerSessionMode.Stateless;
                })
                .WithListToolsHandler(async (context, token) =>
                {
                    var accessor = context.Services?.GetService<IHttpContextAccessor>();
                    var httpContext = accessor?.HttpContext;
                    var kbSlug = httpContext?.Request.RouteValues["slug"]?.ToString();
                    bool isLoopback = httpContext is null ||
                        NetworkInterfaceHelper.IsLoopbackLocalAddress(
                            httpContext.Connection.LocalIpAddress,
                            httpContext.Connection.RemoteIpAddress);

                    var tools = await BuildToolsForRouteAsync(kbSlug, isLoopback, token);
                    return new ListToolsResult
                    {
                        Tools = tools,
                        CacheScope = CacheScope.Private
                    };
                })
                .WithCallToolHandler(async (context, token) =>
                {
                    var accessor = context.Services?.GetService<IHttpContextAccessor>();
                    var httpContext = accessor?.HttpContext;
                    var kbSlug = httpContext?.Request.RouteValues["slug"]?.ToString();
                    var endpointPath = httpContext?.Request.Path.Value ?? "/mcp";
                    bool isLoopback = httpContext is null ||
                        NetworkInterfaceHelper.IsLoopbackLocalAddress(
                            httpContext.Connection.LocalIpAddress,
                            httpContext.Connection.RemoteIpAddress);

                    return await HandleToolCallAsync(kbSlug, endpointPath, isLoopback, context.Params, token);
                });

            var app = builder.Build();
            app.UseCors();

            // Enforce strict isolation for non-loopback (network IP) requests:
            // Master /mcp and /health stay localhost-only; /mcp/kb/{slug} requires IsActive && ExposeViaIp.
            app.Use(async (context, next) =>
            {
                if (!NetworkInterfaceHelper.IsLoopbackLocalAddress(
                        context.Connection.LocalIpAddress,
                        context.Connection.RemoteIpAddress))
                {
                    var path = context.Request.Path.Value ?? string.Empty;
                    if (!TryExtractPerKbSlugFromPath(path, out var slug))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        await context.Response.WriteAsync(
                            "Access denied: Master MCP and health endpoints are restricted to localhost.");
                        return;
                    }

                    var kb = await _coordinator.GetKnowledgeBaseBySlugAsync(slug, context.RequestAborted);
                    if (kb is null || !kb.IsActive || !kb.ExposeViaIp)
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        await context.Response.WriteAsync(
                            $"Access denied: Knowledge base '{slug}' is not exposed via network IP.");
                        return;
                    }
                }

                await next();
            });

            app.MapGet("/health", async (CancellationToken token) =>
            {
                var activeKbs = await _coordinator.GetKnowledgeBasesAsync(activeOnly: true, token);
                return Results.Ok(new
                {
                    status = "running",
                    port,
                    networkBindIp = normalizedNetworkIp,
                    masterUrl = $"http://localhost:{port}/mcp",
                    activeKnowledgeBases = activeKbs.Select(k => new
                    {
                        k.Name,
                        k.Slug,
                        k.Description,
                        k.IsVectorized,
                        k.ChunkCount,
                        k.ExposeViaIp,
                        url = k.GetPerKbMcpUrl(port),
                        networkUrl = k.ExposeViaIp && normalizedNetworkIp is not null
                            ? k.GetNetworkPerKbMcpUrl(normalizedNetworkIp, port)
                            : null
                    })
                });
            });

            // Method 1: Master MCP endpoint exposing all active Knowledge Bases (localhost only)
            app.MapMcp("/mcp");

            // Method 2: Specialized per-Knowledge-Base MCP endpoint (localhost + optionally shared via NIC IP)
            app.MapMcp("/mcp/kb/{slug}");

            await app.StartAsync(ct);

            _app = app;
            _currentPort = port;
            _currentNetworkIp = normalizedNetworkIp;
            IsRunning = true;
            LastError = null;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            IsRunning = false;
            StatusChanged?.Invoke(this, EventArgs.Empty);
            throw;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopInternalAsync();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopInternalAsync()
    {
        if (_app is not null)
        {
            try
            {
                await _app.StopAsync(CancellationToken.None);
            }
            catch
            {
                // Ignore shutdown errors.
            }
            finally
            {
                await _app.DisposeAsync();
                _app = null;
            }
        }

        IsRunning = false;
        _currentNetworkIp = null;
    }

    public static bool TryExtractPerKbSlugFromPath(string path, out string slug)
    {
        slug = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) return false;

        const string prefix = "/mcp/kb/";
        var trimmed = path.TrimEnd('/');
        if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var remainder = trimmed[prefix.Length..];
        if (string.IsNullOrWhiteSpace(remainder) || remainder.Contains('/'))
            return false;

        slug = Uri.UnescapeDataString(remainder);
        return true;
    }

    private async Task<IList<Tool>> BuildToolsForRouteAsync(string? kbSlug, bool isLoopback, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(kbSlug))
        {
            var kb = await _coordinator.GetKnowledgeBaseBySlugAsync(kbSlug, ct);
            if (kb is null || !kb.IsActive || (!isLoopback && !kb.ExposeViaIp))
            {
                return [];
            }

            return
            [
                new Tool
                {
                    Name = "get_knowledge_base_info",
                    Title = "Get Knowledge Base Info",
                    Description = $"Returns the description and statistics for the '{kb.Name}' knowledge base.",
                    InputSchema = EmptyObjectSchema
                },
                new Tool
                {
                    Name = "search_knowledge",
                    Title = $"Search {kb.Name}",
                    Description = kb.IsVectorized
                        ? (string.IsNullOrWhiteSpace(kb.Description)
                            ? $"Semantic vector search inside the '{kb.Name}' knowledge base."
                            : $"Semantic vector search inside '{kb.Name}'. Scope: {kb.Description}")
                        : (string.IsNullOrWhiteSpace(kb.Description)
                            ? $"Returns the full Markdown documents stored locally in the '{kb.Name}' knowledge base."
                            : $"Returns the full Markdown documents stored locally in '{kb.Name}'. Scope: {kb.Description}"),
                    InputSchema = SearchQueryOnlySchema
                }
            ];
        }

        if (!isLoopback)
        {
            return [];
        }

        return
        [
            new Tool
            {
                Name = "list_knowledge_bases",
                Title = "List Active Knowledge Bases",
                Description = "Lists all currently active knowledge bases, their slugs, descriptions, and chunk counts.",
                InputSchema = EmptyObjectSchema
            },
            new Tool
            {
                Name = "search_knowledge_base",
                Title = "Search Specific Knowledge Base",
                Description = "Performs semantic vector search inside a specific active knowledge base by slug or name.",
                InputSchema = SearchSingleKbSchema
            },
            new Tool
            {
                Name = "search_all_knowledge_bases",
                Title = "Search All Active Knowledge Bases",
                Description = "Performs semantic vector search simultaneously across all active knowledge bases and returns the most relevant excerpts.",
                InputSchema = SearchQueryOnlySchema
            }
        ];
    }

    private async Task<CallToolResult> HandleToolCallAsync(
        string? routeKbSlug,
        string endpointPath,
        bool isLoopback,
        CallToolRequestParams? request,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var toolName = request?.Name ?? string.Empty;

        try
        {
            CallToolResult result;
            string summary;

            if (!string.IsNullOrWhiteSpace(routeKbSlug))
            {
                (result, summary) = await ExecutePerKbToolAsync(routeKbSlug, isLoopback, toolName, request?.Arguments, ct);
            }
            else if (!isLoopback)
            {
                result = CreateErrorResult("Master MCP endpoint is restricted to localhost.");
                summary = "Blocked non-loopback master call";
            }
            else
            {
                (result, summary) = await ExecuteMasterToolAsync(toolName, request?.Arguments, ct);
            }

            sw.Stop();
            ActivityLogged?.Invoke(this, new McpActivityEntry(
                DateTime.Now,
                endpointPath,
                toolName,
                summary,
                sw.ElapsedMilliseconds,
                result.IsError != true));

            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            ActivityLogged?.Invoke(this, new McpActivityEntry(
                DateTime.Now,
                endpointPath,
                toolName,
                ex.Message,
                sw.ElapsedMilliseconds,
                false));

            return CreateErrorResult($"Tool execution failed: {ex.Message}");
        }
    }

    private async Task<(CallToolResult Result, string Summary)> ExecutePerKbToolAsync(
        string kbSlug,
        bool isLoopback,
        string toolName,
        IDictionary<string, JsonElement>? args,
        CancellationToken ct)
    {
        var kb = await _coordinator.GetKnowledgeBaseBySlugAsync(kbSlug, ct);
        if (kb is null)
        {
            return (CreateErrorResult($"Knowledge base '{kbSlug}' does not exist."), $"Missing KB '{kbSlug}'");
        }

        if (!kb.IsActive)
        {
            return (CreateErrorResult($"Knowledge base '{kb.Name}' is currently disabled."), $"Disabled KB '{kb.Slug}'");
        }

        if (!isLoopback && !kb.ExposeViaIp)
        {
            return (CreateErrorResult($"Knowledge base '{kb.Name}' is not exposed via network IP."), $"Blocked non-loopback KB '{kb.Slug}'");
        }

        switch (toolName)
        {
            case "get_knowledge_base_info":
            {
                var json = JsonSerializer.Serialize(new
                {
                    kb.Name,
                    kb.Slug,
                    kb.Description,
                    kb.IsVectorized,
                    kb.ChunkCount,
                    kb.IsActive
                }, new JsonSerializerOptions { WriteIndented = true });

                return (CreateTextResult(json), $"Info for '{kb.Slug}'");
            }

            case "search_knowledge":
            {
                var query = GetStringArg(args, "query") ?? string.Empty;
                if (kb.IsVectorized && string.IsNullOrWhiteSpace(query))
                {
                    return (CreateErrorResult("Missing required argument 'query'."), "Missing query");
                }

                int topK = GetIntArg(args, "top_k", await GetDefaultTopKAsync(ct));
                var hits = await _coordinator.SearchKnowledgeBaseAsync(kb.Slug, query, topK, requireActive: true, ct);
                var label = kb.IsVectorized ? $"Query: \"{Truncate(query, 60)}\"" : "Full SQLite docs";
                return (CreateTextResult(FormatSearchResults(query, hits)), $"{label} -> {hits.Count} hits");
            }

            default:
                return (CreateErrorResult($"Unknown tool '{toolName}' for knowledge base '{kb.Slug}'."), $"Unknown tool '{toolName}'");
        }
    }

    private async Task<(CallToolResult Result, string Summary)> ExecuteMasterToolAsync(
        string toolName,
        IDictionary<string, JsonElement>? args,
        CancellationToken ct)
    {
        switch (toolName)
        {
            case "list_knowledge_bases":
            {
                var active = await _coordinator.GetKnowledgeBasesAsync(activeOnly: true, ct);
                var payload = active.Select(k => new
                {
                    k.Name,
                    k.Slug,
                    k.Description,
                    k.IsVectorized,
                    k.ChunkCount
                });
                var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                return (CreateTextResult(json), $"Listed {active.Count} active KBs");
            }

            case "search_knowledge_base":
            {
                var kbId = GetStringArg(args, "kb_identifier");
                var query = GetStringArg(args, "query");
                if (string.IsNullOrWhiteSpace(kbId) || string.IsNullOrWhiteSpace(query))
                {
                    return (CreateErrorResult("Arguments 'kb_identifier' and 'query' are both required."), "Missing arguments");
                }

                int topK = GetIntArg(args, "top_k", await GetDefaultTopKAsync(ct));
                var hits = await _coordinator.SearchKnowledgeBaseAsync(kbId, query, topK, requireActive: true, ct);
                return (CreateTextResult(FormatSearchResults(query, hits)), $"[{kbId}] \"{Truncate(query, 50)}\" -> {hits.Count} hits");
            }

            case "search_all_knowledge_bases":
            {
                var query = GetStringArg(args, "query");
                if (string.IsNullOrWhiteSpace(query))
                {
                    return (CreateErrorResult("Missing required argument 'query'."), "Missing query");
                }

                int topK = GetIntArg(args, "top_k", await GetDefaultTopKAsync(ct));
                var hits = await _coordinator.SearchAllActiveAsync(query, topK, ct);
                return (CreateTextResult(FormatSearchResults(query, hits)), $"[ALL] \"{Truncate(query, 50)}\" -> {hits.Count} hits");
            }

            default:
                return (CreateErrorResult($"Unknown tool '{toolName}'."), $"Unknown tool '{toolName}'");
        }
    }

    private async Task<int> GetDefaultTopKAsync(CancellationToken ct)
    {
        var settings = await _coordinator.GetSettingsAsync(ct);
        return Math.Clamp(settings.DefaultTopK, 1, 20);
    }

    private static string FormatSearchResults(string query, IReadOnlyList<SearchResult> results)
    {
        if (results.Count == 0)
        {
            return $"No relevant knowledge found for query: \"{query}\"";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Found {results.Count} relevant knowledge excerpt(s) for \"{query}\":");
        sb.AppendLine();

        for (int i = 0; i < results.Count; i++)
        {
            var r = results[i];
            var scoreLabel = r.IsFullDocument
                ? "Full SQLite Document"
                : $"Similarity: {r.SimilarityScore:P1}";
            sb.AppendLine($"--- Result #{i + 1} | Knowledge Base: {r.KnowledgeBaseName} ({r.KnowledgeBaseSlug}) | {scoreLabel} ---");
            if (!string.IsNullOrWhiteSpace(r.SectionContext))
            {
                sb.AppendLine($"Section: {r.SectionContext}");
            }
            sb.AppendLine(r.Content);
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string? GetStringArg(IDictionary<string, JsonElement>? args, string name)
    {
        if (args is null || !args.TryGetValue(name, out var element)) return null;
        return element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString();
    }

    private static int GetIntArg(IDictionary<string, JsonElement>? args, string name, int fallback)
    {
        if (args is null || !args.TryGetValue(name, out var element)) return fallback;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int val))
        {
            return Math.Clamp(val, 1, 20);
        }
        return fallback;
    }

    private static CallToolResult CreateTextResult(string text) => new()
    {
        IsError = false,
        Content = [new TextContentBlock { Text = text }]
    };

    private static CallToolResult CreateErrorResult(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }]
    };

    private static JsonElement ParseSchema(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";

    public async ValueTask DisposeAsync()
    {
        await StopInternalAsync();
        _lifecycleLock.Dispose();
    }
}
