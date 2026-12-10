using CommunityToolkit.Mvvm.ComponentModel;
using MCPManager.Core.Models;

namespace MCPManager.App.ViewModels;

public sealed partial class KnowledgeBaseItemViewModel : ObservableObject
{
    private readonly Func<KnowledgeBaseItemViewModel, bool, Task> _onActiveToggled;
    private readonly Func<KnowledgeBaseItemViewModel, bool, Task> _onExposeViaIpToggled;
    private bool _suppressToggleCallback;
    private int _mcpPort;
    private string? _networkIp;

    public KnowledgeBaseInfo Model { get; }

    public long Id => Model.Id;
    public string Name => Model.Name;
    public string Slug => Model.Slug;
    public string DatabaseName => Model.DatabaseName;
    public bool IsVectorized => Model.IsVectorized;
    public string StorageBadgeText => Model.IsVectorized ? $"DB: {Model.DatabaseName}" : "SQLite (Full .md)";
    public string CountBadgeText => Model.IsVectorized ? $"{Model.ChunkCount} chunks" : $"{Model.ChunkCount} docs";
    public string ClearButtonText => Model.IsVectorized ? "Clear Chunks" : "Clear Docs";
    public string Description => string.IsNullOrWhiteSpace(Model.Description) ? "No description provided." : Model.Description;
    public int ChunkCount => Model.ChunkCount;
    public string CreatedAtText => Model.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    [ObservableProperty]
    private string _perKbMcpUrl = string.Empty;

    [ObservableProperty]
    private string _networkPerKbMcpUrl = string.Empty;

    [ObservableProperty]
    private bool _hasNetworkMcpUrl;

    [ObservableProperty]
    private bool _needsNetworkIpInSettings;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _exposeViaIp;

    public KnowledgeBaseItemViewModel(
        KnowledgeBaseInfo model,
        int mcpPort,
        string? networkIp,
        Func<KnowledgeBaseItemViewModel, bool, Task> onActiveToggled,
        Func<KnowledgeBaseItemViewModel, bool, Task> onExposeViaIpToggled)
    {
        Model = model;
        _mcpPort = mcpPort;
        _networkIp = networkIp;
        _onActiveToggled = onActiveToggled;
        _onExposeViaIpToggled = onExposeViaIpToggled;

        _suppressToggleCallback = true;
        _isActive = model.IsActive;
        _exposeViaIp = model.ExposeViaIp;
        _suppressToggleCallback = false;

        RefreshEndpointUrls();
    }

    partial void OnIsActiveChanged(bool value)
    {
        if (_suppressToggleCallback) return;
        _ = _onActiveToggled(this, value);
    }

    partial void OnExposeViaIpChanged(bool value)
    {
        if (_suppressToggleCallback) return;
        RefreshEndpointUrls();
        _ = _onExposeViaIpToggled(this, value);
    }

    public void SetActiveSilently(bool active)
    {
        _suppressToggleCallback = true;
        IsActive = active;
        Model.IsActive = active;
        _suppressToggleCallback = false;
    }

    public void SetExposeViaIpSilently(bool exposeViaIp)
    {
        _suppressToggleCallback = true;
        ExposeViaIp = exposeViaIp;
        Model.ExposeViaIp = exposeViaIp;
        _suppressToggleCallback = false;
        RefreshEndpointUrls();
    }

    public void UpdateEndpointInfo(int mcpPort, string? networkIp)
    {
        _mcpPort = mcpPort;
        _networkIp = networkIp;
        RefreshEndpointUrls();
    }

    private void RefreshEndpointUrls()
    {
        PerKbMcpUrl = Model.GetPerKbMcpUrl(_mcpPort);
        bool hasIp = !string.IsNullOrWhiteSpace(_networkIp);
        HasNetworkMcpUrl = ExposeViaIp && hasIp;
        NeedsNetworkIpInSettings = ExposeViaIp && !hasIp;
        NetworkPerKbMcpUrl = HasNetworkMcpUrl
            ? Model.GetNetworkPerKbMcpUrl(_networkIp!, _mcpPort)
            : string.Empty;
    }
}
