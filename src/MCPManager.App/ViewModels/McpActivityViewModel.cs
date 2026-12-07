using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MCPManager.App.Services;
using MCPManager.Core.Models;
using MCPManager.Core.Services;

namespace MCPManager.App.ViewModels;

public sealed record PerKbEndpointItem(
    string Name,
    string Slug,
    string Url,
    string NetworkUrl,
    bool HasNetworkUrl,
    bool IsActive,
    bool ExposeViaIp);

public sealed partial class McpActivityViewModel : ObservableObject
{
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly McpHostService _mcpHost;
    private readonly AppUiService _ui;

    public ObservableCollection<PerKbEndpointItem> PerKbEndpoints { get; } = [];
    public ObservableCollection<McpActivityEntry> ActivityLogs { get; } = [];

    [ObservableProperty]
    private string _masterUrl = "http://localhost:5150/mcp";

    [ObservableProperty]
    private string _masterConfigSnippet = string.Empty;

    [ObservableProperty]
    private bool _isServerRunning;

    [ObservableProperty]
    private string _networkBindSummary = "Network IP sharing: Disabled (localhost only)";

    public McpActivityViewModel(
        KnowledgeBaseCoordinator coordinator,
        McpHostService mcpHost,
        AppUiService ui)
    {
        _coordinator = coordinator;
        _mcpHost = mcpHost;
        _ui = ui;

        _mcpHost.ActivityLogged += (_, entry) => Application.Current.Dispatcher.Invoke(() =>
        {
            ActivityLogs.Insert(0, entry);
            while (ActivityLogs.Count > 200)
            {
                ActivityLogs.RemoveAt(ActivityLogs.Count - 1);
            }
        });

        _mcpHost.StatusChanged += (_, _) => Application.Current.Dispatcher.Invoke(() => _ = RefreshAsync());
        _coordinator.KnowledgeBasesChanged += (_, _) => Application.Current.Dispatcher.Invoke(() => _ = RefreshAsync());

        _ = RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var settings = await _coordinator.GetSettingsAsync();
        int port = _mcpHost.IsRunning ? _mcpHost.CurrentPort : settings.McpPort;
        string? networkIp = _mcpHost.IsRunning
            ? _mcpHost.CurrentNetworkIp
            : (string.IsNullOrWhiteSpace(settings.NetworkBindIp) ? null : settings.NetworkBindIp);

        IsServerRunning = _mcpHost.IsRunning;
        MasterUrl = $"http://localhost:{port}/mcp";
        MasterConfigSnippet = BuildClientConfigJson("knowledge-master", MasterUrl);

        NetworkBindSummary = string.IsNullOrWhiteSpace(networkIp)
            ? "Network IP sharing: Disabled (configure an adapter IP in Settings)"
            : $"Network IP bound: {networkIp}:{port} (only KBs with 'Share via IP' enabled are exposed; Master /mcp stays localhost-only)";

        PerKbEndpoints.Clear();
        var kbs = await _coordinator.GetKnowledgeBasesAsync(false);
        foreach (var kb in kbs)
        {
            bool hasNetUrl = kb.ExposeViaIp && !string.IsNullOrWhiteSpace(networkIp);
            var netUrl = hasNetUrl ? kb.GetNetworkPerKbMcpUrl(networkIp!, port) : string.Empty;
            PerKbEndpoints.Add(new PerKbEndpointItem(
                kb.Name,
                kb.Slug,
                kb.GetPerKbMcpUrl(port),
                netUrl,
                hasNetUrl,
                kb.IsActive,
                kb.ExposeViaIp));
        }
    }

    [RelayCommand]
    private void CopyMasterUrl()
    {
        Clipboard.SetText(MasterUrl);
        _ui.ShowSuccess("Copied", $"Master MCP URL copied: {MasterUrl}");
    }

    [RelayCommand]
    private void CopyMasterConfig()
    {
        Clipboard.SetText(MasterConfigSnippet);
        _ui.ShowSuccess("Copied", "MCP client JSON config copied to clipboard.");
    }

    [RelayCommand]
    private void CopyPerKbUrl(PerKbEndpointItem? item)
    {
        if (item is null) return;
        Clipboard.SetText(item.Url);
        _ui.ShowSuccess("Copied", $"Localhost URL copied: {item.Url}");
    }

    [RelayCommand]
    private void CopyPerKbConfig(PerKbEndpointItem? item)
    {
        if (item is null) return;
        var json = BuildClientConfigJson($"kb-{item.Slug}", item.Url);
        Clipboard.SetText(json);
        _ui.ShowSuccess("Copied", $"Localhost MCP config for '{item.Name}' copied.");
    }

    [RelayCommand]
    private void CopyPerKbNetworkUrl(PerKbEndpointItem? item)
    {
        if (item is null || !item.HasNetworkUrl) return;
        Clipboard.SetText(item.NetworkUrl);
        _ui.ShowSuccess("Copied", $"Network URL copied: {item.NetworkUrl}");
    }

    [RelayCommand]
    private void CopyPerKbNetworkConfig(PerKbEndpointItem? item)
    {
        if (item is null || !item.HasNetworkUrl) return;
        var json = BuildClientConfigJson($"kb-{item.Slug}", item.NetworkUrl);
        Clipboard.SetText(json);
        _ui.ShowSuccess("Copied", $"Network MCP config for '{item.Name}' copied.");
    }

    [RelayCommand]
    private void ClearLogs() => ActivityLogs.Clear();

    private static string BuildClientConfigJson(string serverKey, string url)
    {
        var payload = new
        {
            mcpServers = new Dictionary<string, object>
            {
                [serverKey] = new
                {
                    type = "http",
                    url
                }
            }
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }
}
