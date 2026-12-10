using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MCPManager.App.Services;
using MCPManager.Core.Models;
using MCPManager.Core.Services;

namespace MCPManager.App.ViewModels;

public sealed record SearchScopeOption(string Key, string DisplayName, bool IsAll)
{
    public override string ToString() => DisplayName;
}

public sealed partial class SearchViewModel : ObservableObject
{
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly AppUiService _ui;

    public ObservableCollection<SearchScopeOption> ScopeOptions { get; } = [];
    public ObservableCollection<SearchResult> Results { get; } = [];

    [ObservableProperty]
    private SearchScopeOption? _selectedScope;

    [ObservableProperty]
    private string _queryText = string.Empty;

    [ObservableProperty]
    private int _topK = 5;

    [ObservableProperty]
    private bool _isSearching;

    [ObservableProperty]
    private string _statusMessage = "Enter a question (English or Persian) to test semantic vector search in SQL Server 2026.";

    private string? _pendingScopeSlug;

    public SearchViewModel(KnowledgeBaseCoordinator coordinator, AppUiService ui)
    {
        _coordinator = coordinator;
        _ui = ui;

        _coordinator.KnowledgeBasesChanged += (_, _) => Application.Current.Dispatcher.Invoke(() => _ = LoadScopesAsync());
        _ui.SearchKbRequested += (_, slug) =>
        {
            _pendingScopeSlug = slug;
            SelectScopeBySlug(slug);
        };

        _ = LoadScopesAsync();
    }

    public async Task LoadScopesAsync()
    {
        var previousKey = _pendingScopeSlug ?? SelectedScope?.Key;
        _pendingScopeSlug = null;

        var settings = await _coordinator.GetSettingsAsync();
        TopK = Math.Clamp(settings.DefaultTopK, 1, 20);

        var kbs = await _coordinator.GetKnowledgeBasesAsync(activeOnly: false);

        ScopeOptions.Clear();
        ScopeOptions.Add(new SearchScopeOption("__all__", "All Active Knowledge Bases", true));
        foreach (var kb in kbs)
        {
            var tag = kb.IsActive ? string.Empty : " [Disabled]";
            var sourceLabel = kb.IsVectorized ? kb.DatabaseName : "SQLite";
            ScopeOptions.Add(new SearchScopeOption(kb.Slug, $"{kb.Name} ({sourceLabel}){tag}", false));
        }

        SelectedScope = ScopeOptions.FirstOrDefault(o => o.Key == previousKey) ?? ScopeOptions.FirstOrDefault();
    }

    private void SelectScopeBySlug(string slug)
    {
        var match = ScopeOptions.FirstOrDefault(o => o.Key.Equals(slug, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            SelectedScope = match;
        }
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        var allKbs = await _coordinator.GetKnowledgeBasesAsync(activeOnly: false);
        var selectedKb = SelectedScope is not null && !SelectedScope.IsAll
            ? allKbs.FirstOrDefault(k => k.Slug.Equals(SelectedScope.Key, StringComparison.OrdinalIgnoreCase))
            : null;

        if ((selectedKb is null || selectedKb.IsVectorized) && string.IsNullOrWhiteSpace(QueryText))
        {
            _ui.ShowWarning("Empty Query", "Please type a search query first.");
            return;
        }

        IsSearching = true;
        Results.Clear();
        StatusMessage = selectedKb is { IsVectorized: false }
            ? "Loading full Markdown documents from local SQLite..."
            : "Generating query embedding & searching SQL Server 2026...";

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            List<SearchResult> hits;

            if (SelectedScope is null || SelectedScope.IsAll)
            {
                hits = await _coordinator.SearchAllActiveAsync(QueryText.Trim(), TopK);
            }
            else
            {
                hits = await _coordinator.SearchKnowledgeBaseAsync(
                    SelectedScope.Key,
                    QueryText.Trim(),
                    TopK,
                    requireActive: false);
            }

            sw.Stop();
            foreach (var hit in hits)
            {
                Results.Add(hit);
            }

            StatusMessage = hits.Count == 0
                ? $"No matches found ({sw.ElapsedMilliseconds} ms)."
                : $"Found {hits.Count} result(s) in {sw.ElapsedMilliseconds} ms.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Search failed: {ex.Message}";
            _ui.ShowError("Search Error", ex.Message);
        }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand]
    private void CopyResult(SearchResult? result)
    {
        if (result is null) return;
        Clipboard.SetText(result.Content);
        _ui.ShowSuccess("Copied", "Chunk content copied to clipboard.");
    }
}
