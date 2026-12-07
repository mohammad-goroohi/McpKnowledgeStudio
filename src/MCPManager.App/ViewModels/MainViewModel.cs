using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MCPManager.App.Services;
using MCPManager.Core.Services;

namespace MCPManager.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly McpHostService _mcpHost;
    private readonly AppUiService _ui;

    [ObservableProperty]
    private bool _isMcpRunning;

    [ObservableProperty]
    private string _masterMcpUrl = "http://localhost:5150/mcp";

    [ObservableProperty]
    private string _mcpStatusText = "MCP Server Stopped";

    [ObservableProperty]
    private int _activeKbCount;

    [ObservableProperty]
    private int _totalKbCount;

    [ObservableProperty]
    private string _modelStatusText = "ONNX Model: Not downloaded yet (auto-downloads on first use)";

    public MainViewModel(
        KnowledgeBaseCoordinator coordinator,
        McpHostService mcpHost,
        OnnxEmbeddingService embedding,
        AppUiService ui)
    {
        _coordinator = coordinator;
        _mcpHost = mcpHost;
        _ui = ui;

        _mcpHost.StatusChanged += (_, _) => Application.Current.Dispatcher.Invoke(UpdateMcpState);
        _coordinator.KnowledgeBasesChanged += (_, _) => _ = RefreshCountsAsync();

        _ = InitializeStatusAsync(embedding);
    }

    private async Task InitializeStatusAsync(OnnxEmbeddingService embedding)
    {
        var settings = await _coordinator.GetSettingsAsync();
        MasterMcpUrl = $"http://localhost:{settings.McpPort}/mcp";

        var inspection = embedding.InspectModelFiles(settings.CustomModelDirectory);
        ModelStatusText = inspection.Exists
            ? $"ONNX Model: Ready ({Path.GetFileName(inspection.OnnxPath)})"
            : "ONNX Model: Will auto-download on first indexing/search";

        await RefreshCountsAsync();
        UpdateMcpState();
    }

    public async Task RefreshCountsAsync()
    {
        var kbs = await _coordinator.GetKnowledgeBasesAsync(false);
        TotalKbCount = kbs.Count;
        ActiveKbCount = kbs.Count(k => k.IsActive);
    }

    public void UpdateMcpState()
    {
        IsMcpRunning = _mcpHost.IsRunning;
        if (_mcpHost.IsRunning)
        {
            MasterMcpUrl = _mcpHost.MasterUrl;
            McpStatusText = string.IsNullOrWhiteSpace(_mcpHost.CurrentNetworkIp)
                ? $"MCP Running on localhost:{_mcpHost.CurrentPort}"
                : $"MCP Running on localhost:{_mcpHost.CurrentPort} + {_mcpHost.CurrentNetworkIp}";
        }
        else if (!string.IsNullOrWhiteSpace(_mcpHost.LastError))
        {
            McpStatusText = $"MCP Error: {_mcpHost.LastError}";
        }
        else
        {
            McpStatusText = "MCP Server Stopped";
        }
    }

    [RelayCommand]
    private async Task ToggleMcpServerAsync()
    {
        try
        {
            if (_mcpHost.IsRunning)
            {
                await _mcpHost.StopAsync();
                _ui.ShowInfo("MCP Server", "Embedded MCP server stopped.");
            }
            else
            {
                var settings = await _coordinator.GetSettingsAsync();
                await _mcpHost.StartAsync(settings.McpPort, settings.NetworkBindIp);
                _ui.ShowSuccess("MCP Server", $"Listening at {_mcpHost.MasterUrl}");
            }
        }
        catch (Exception ex)
        {
            _ui.ShowError("MCP Server Error", ex.Message);
        }
    }

    [RelayCommand]
    private void CopyMasterUrl()
    {
        Clipboard.SetText(MasterMcpUrl);
        _ui.ShowSuccess("Copied", $"Master MCP URL copied: {MasterMcpUrl}");
    }
}
