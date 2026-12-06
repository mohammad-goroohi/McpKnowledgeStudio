using CommunityToolkit.Mvvm.ComponentModel;
using MCPManager.Core.Models;

namespace MCPManager.App.ViewModels;

public sealed partial class KnowledgeBaseItemViewModel : ObservableObject
{
    private readonly Func<KnowledgeBaseItemViewModel, bool, Task> _onActiveToggled;
    private bool _suppressToggleCallback;

    public KnowledgeBaseInfo Model { get; }

    public long Id => Model.Id;
    public string Name => Model.Name;
    public string Slug => Model.Slug;
    public string DatabaseName => Model.DatabaseName;
    public string Description => string.IsNullOrWhiteSpace(Model.Description) ? "No description provided." : Model.Description;
    public int ChunkCount => Model.ChunkCount;
    public string CreatedAtText => Model.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    [ObservableProperty]
    private string _perKbMcpUrl;

    [ObservableProperty]
    private bool _isActive;

    public KnowledgeBaseItemViewModel(
        KnowledgeBaseInfo model,
        int mcpPort,
        Func<KnowledgeBaseItemViewModel, bool, Task> onActiveToggled)
    {
        Model = model;
        _onActiveToggled = onActiveToggled;
        _perKbMcpUrl = model.GetPerKbMcpUrl(mcpPort);

        _suppressToggleCallback = true;
        _isActive = model.IsActive;
        _suppressToggleCallback = false;
    }

    partial void OnIsActiveChanged(bool value)
    {
        if (_suppressToggleCallback) return;
        _ = _onActiveToggled(this, value);
    }

    public void SetActiveSilently(bool active)
    {
        _suppressToggleCallback = true;
        IsActive = active;
        Model.IsActive = active;
        _suppressToggleCallback = false;
    }

    public void UpdatePort(int mcpPort) => PerKbMcpUrl = Model.GetPerKbMcpUrl(mcpPort);
}
