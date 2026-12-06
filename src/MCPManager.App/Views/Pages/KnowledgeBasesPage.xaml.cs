using System.Windows;
using System.Windows.Controls;
using MCPManager.App.Services;
using MCPManager.App.ViewModels;
using MCPManager.App.Views.Dialogs;
using MCPManager.Core.Services;

namespace MCPManager.App.Views.Pages;

public partial class KnowledgeBasesPage : Page
{
    private readonly KnowledgeBasesViewModel _vm;
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly AppUiService _ui;

    public KnowledgeBasesPage(
        KnowledgeBasesViewModel vm,
        KnowledgeBaseCoordinator coordinator,
        AppUiService ui)
    {
        _vm = vm;
        _coordinator = coordinator;
        _ui = ui;
        DataContext = vm;
        InitializeComponent();

        _vm.RequestNewKnowledgeBase += OnRequestNewKnowledgeBase;
        _vm.RequestAddMarkdown += OnRequestAddMarkdown;
        _vm.RequestEditKnowledgeBase += OnRequestEditKnowledgeBase;
        _vm.RequestDeleteKnowledgeBase += OnRequestDeleteKnowledgeBase;
    }

    private void OnRequestNewKnowledgeBase(object? sender, EventArgs e)
    {
        var dialog = new NewKnowledgeBaseWindow(_coordinator)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() == true && dialog.CreatedKnowledgeBase is not null)
        {
            _ui.ShowSuccess(
                "Knowledge Base Created",
                $"'{dialog.CreatedKnowledgeBase.Name}' ready with {dialog.CreatedKnowledgeBase.ChunkCount} chunks.");
        }
    }

    private void OnRequestAddMarkdown(object? sender, KnowledgeBaseItemViewModel item)
    {
        var dialog = new AddMarkdownWindow(_coordinator, item.Model)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() == true)
        {
            _ui.ShowSuccess("Content Added", $"Added {dialog.AddedChunksCount} vectorized chunks to '{item.Name}'.");
        }
    }

    private async void OnRequestEditKnowledgeBase(object? sender, KnowledgeBaseItemViewModel item)
    {
        var dialog = new EditKnowledgeBaseWindow(item.Model)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                await _coordinator.UpdateMetadataAsync(item.Id, dialog.UpdatedName, dialog.UpdatedDescription);
                _ui.ShowSuccess("Updated", $"'{dialog.UpdatedName}' updated.");
            }
            catch (Exception ex)
            {
                _ui.ShowError("Update Failed", ex.Message);
            }
        }
    }

    private async void OnRequestDeleteKnowledgeBase(object? sender, KnowledgeBaseItemViewModel item)
    {
        var dialog = new DeleteKnowledgeBaseWindow(item.Model)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                await _coordinator.DeleteKnowledgeBaseAsync(item.Id, dialog.DropSqlDatabase);
                _ui.ShowSuccess(
                    "Deleted",
                    dialog.DropSqlDatabase
                        ? $"Deleted '{item.Name}' and dropped SQL Server database '{item.DatabaseName}'."
                        : $"Removed '{item.Name}' from registry.");
            }
            catch (Exception ex)
            {
                _ui.ShowError("Delete Failed", ex.Message);
            }
        }
    }
}
