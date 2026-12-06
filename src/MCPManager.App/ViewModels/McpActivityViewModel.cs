using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MCPManager.App.Services;
using MCPManager.Core.Models;
using MCPManager.Core.Services;

namespace MCPManager.App.ViewModels;

public sealed record PerKbEndpointItem(string Name, string Slug, string Url, bool IsActive);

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

        IsServerRunning = _mcpHost.IsRunning;
        MasterUrl = $"http://localhost:{port}/mcp";
        MasterConfigSnippet = BuildClientConfigJson("knowledge-master", MasterUrl);

        PerKbEndpoints.Clear();
        var kbs = await _coordinator.GetKnowledgeBasesAsync(false);
        foreach (var kb in kbs)
        {
            PerKbEndpoints.Add(new PerKbEndpointItem(kb.Name, kb.Slug, kb.GetPerKbMcpUrl(port), kb.IsActive));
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
        _ui.ShowSuccess("Copied", $"URL copied: {item.Url}");
    }

    [RelayCommand]
    private void CopyPerKbConfig(PerKbEndpointItem? item)
    {
        if (item is null) return;
        var json = BuildClientConfigJson($"kb-{item.Slug}", item.Url);
        Clipboard.SetText(json);
        _ui.ShowSuccess("Copied", $"Dedicated MCP config for '{item.Name}' copied.");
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
