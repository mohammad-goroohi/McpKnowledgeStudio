using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MCPManager.App.Services;
using MCPManager.Core.Services;

namespace MCPManager.App.ViewModels;

public sealed partial class KnowledgeBasesViewModel : ObservableObject
{
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly McpHostService _mcpHost;
    private readonly AppUiService _ui;

    public ObservableCollection<KnowledgeBaseItemViewModel> KnowledgeBases { get; } = [];

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _masterMcpUrl = "http://localhost:5150/mcp";

    [ObservableProperty]
    private bool _isMcpRunning;

    [ObservableProperty]
    private string _filterText = string.Empty;

    private List<KnowledgeBaseItemViewModel> _allItems = [];

    public event EventHandler? RequestNewKnowledgeBase;
    public event EventHandler<KnowledgeBaseItemViewModel>? RequestAddMarkdown;
    public event EventHandler<KnowledgeBaseItemViewModel>? RequestEditKnowledgeBase;
    public event EventHandler<KnowledgeBaseItemViewModel>? RequestDeleteKnowledgeBase;

    public KnowledgeBasesViewModel(
        KnowledgeBaseCoordinator coordinator,
        McpHostService mcpHost,
        AppUiService ui)
    {
        _coordinator = coordinator;
        _mcpHost = mcpHost;
        _ui = ui;

        _coordinator.KnowledgeBasesChanged += (_, _) => Application.Current.Dispatcher.Invoke(() => _ = LoadAsync());
        _mcpHost.StatusChanged += (_, _) => Application.Current.Dispatcher.Invoke(() => _ = SyncServerBannerAsync());

        _ = LoadAsync();
    }

    private async Task SyncServerBannerAsync()
    {
        var settings = await _coordinator.GetSettingsAsync();
        int port = _mcpHost.IsRunning ? _mcpHost.CurrentPort : settings.McpPort;
        string? networkIp = _mcpHost.IsRunning
            ? _mcpHost.CurrentNetworkIp
            : (string.IsNullOrWhiteSpace(settings.NetworkBindIp) ? null : settings.NetworkBindIp);

        IsMcpRunning = _mcpHost.IsRunning;
        MasterMcpUrl = $"http://localhost:{port}/mcp";
        foreach (var item in _allItems)
        {
            item.UpdateEndpointInfo(port, networkIp);
        }
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var settings = await _coordinator.GetSettingsAsync();
            int port = _mcpHost.IsRunning ? _mcpHost.CurrentPort : settings.McpPort;
            string? networkIp = _mcpHost.IsRunning
                ? _mcpHost.CurrentNetworkIp
                : (string.IsNullOrWhiteSpace(settings.NetworkBindIp) ? null : settings.NetworkBindIp);

            MasterMcpUrl = $"http://localhost:{port}/mcp";
            IsMcpRunning = _mcpHost.IsRunning;

            var list = await _coordinator.GetKnowledgeBasesAsync(activeOnly: false);
            _allItems = list
                .Select(kb => new KnowledgeBaseItemViewModel(
                    kb,
                    port,
                    networkIp,
                    HandleActiveToggledAsync,
                    HandleExposeViaIpToggledAsync))
                .ToList();

            ApplyFilter();
        }
        catch (Exception ex)
        {
            _ui.ShowError("Load Error", ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task RefreshCountsFromSqlAsync()
    {
        IsLoading = true;
        try
        {
            await _coordinator.RefreshChunkCountsAsync();
            await LoadAsync();
            _ui.ShowSuccess("Synced", "Chunk counts refreshed from SQL Server 2026.");
        }
        catch (Exception ex)
        {
            _ui.ShowError("Sync Failed", ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyFilter()
    {
        KnowledgeBases.Clear();
        var query = FilterText?.Trim() ?? string.Empty;

        var filtered = string.IsNullOrEmpty(query)
            ? _allItems
            : _allItems.Where(k =>
                k.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                k.DatabaseName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                k.Slug.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                k.Description.Contains(query, StringComparison.OrdinalIgnoreCase));

        foreach (var item in filtered)
        {
            KnowledgeBases.Add(item);
        }
    }

    private async Task HandleActiveToggledAsync(KnowledgeBaseItemViewModel item, bool newState)
    {
        try
        {
            await _coordinator.SetActiveAsync(item.Id, newState);
            item.Model.IsActive = newState;
            _ui.ShowInfo(
                item.Name,
                newState ? "Knowledge base activated for MCP queries." : "Knowledge base disabled.");
        }
        catch (Exception ex)
        {
            item.SetActiveSilently(!newState);
            _ui.ShowError("Toggle Failed", ex.Message);
        }
    }

    private async Task HandleExposeViaIpToggledAsync(KnowledgeBaseItemViewModel item, bool newState)
    {
        try
        {
            await _coordinator.SetExposeViaIpAsync(item.Id, newState);
            item.Model.ExposeViaIp = newState;

            var settings = await _coordinator.GetSettingsAsync();
            if (newState && string.IsNullOrWhiteSpace(settings.NetworkBindIp))
            {
                _ui.ShowWarning(
                    item.Name,
                    "Network IP sharing enabled, but no Network Adapter IP is selected in Settings yet.");
            }
            else
            {
                _ui.ShowInfo(
                    item.Name,
                    newState
                        ? $"Knowledge base is now reachable via network IP ({settings.NetworkBindIp})."
                        : "Knowledge base restricted to localhost only.");
            }
        }
        catch (Exception ex)
        {
            item.SetExposeViaIpSilently(!newState);
            _ui.ShowError("IP Share Toggle Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenNewKnowledgeBase() => RequestNewKnowledgeBase?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void AddMarkdown(KnowledgeBaseItemViewModel? item)
    {
        if (item is not null) RequestAddMarkdown?.Invoke(this, item);
    }

    [RelayCommand]
    private void EditKnowledgeBase(KnowledgeBaseItemViewModel? item)
    {
        if (item is not null) RequestEditKnowledgeBase?.Invoke(this, item);
    }

    [RelayCommand]
    private void DeleteKnowledgeBase(KnowledgeBaseItemViewModel? item)
    {
        if (item is not null) RequestDeleteKnowledgeBase?.Invoke(this, item);
    }

    [RelayCommand]
    private void SearchInKnowledgeBase(KnowledgeBaseItemViewModel? item)
    {
        if (item is not null) _ui.NavigateToSearch(item.Slug);
    }

    [RelayCommand]
    private async Task ClearChunksAsync(KnowledgeBaseItemViewModel? item)
    {
        if (item is null) return;
        var prompt = item.IsVectorized
            ? $"Are you sure you want to delete all vectorized chunks from '{item.Name}' ({item.DatabaseName})?\nThe database itself will be kept empty."
            : $"Are you sure you want to delete all stored Markdown documents from '{item.Name}'?\nThe knowledge base entry will be kept empty.";
        var confirm = MessageBox.Show(
            prompt,
            item.IsVectorized ? "Clear Knowledge Chunks" : "Clear Stored Documents",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            await _coordinator.ClearChunksAsync(item.Id);
            _ui.ShowSuccess("Cleared", item.IsVectorized
                ? $"All chunks removed from '{item.Name}'."
                : $"All stored documents removed from '{item.Name}'.");
        }
        catch (Exception ex)
        {
            _ui.ShowError("Clear Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void CopyMasterUrl()
    {
        Clipboard.SetText(MasterMcpUrl);
        _ui.ShowSuccess("Copied", $"Master MCP URL copied: {MasterMcpUrl}");
    }

    [RelayCommand]
    private void CopyPerKbUrl(KnowledgeBaseItemViewModel? item)
    {
        if (item is null) return;
        Clipboard.SetText(item.PerKbMcpUrl);
        _ui.ShowSuccess("Copied", $"Dedicated MCP URL copied: {item.PerKbMcpUrl}");
    }

    [RelayCommand]
    private void CopyNetworkPerKbUrl(KnowledgeBaseItemViewModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.NetworkPerKbMcpUrl)) return;
        Clipboard.SetText(item.NetworkPerKbMcpUrl);
        _ui.ShowSuccess("Copied", $"Network MCP URL copied: {item.NetworkPerKbMcpUrl}");
    }
}
