using System.Windows;
using MCPManager.Core.Models;
using Wpf.Ui.Controls;

namespace MCPManager.App.Views.Dialogs;

public partial class DeleteKnowledgeBaseWindow : FluentWindow
{
    public bool DropSqlDatabase => _isVectorized && DropDatabaseCheckBox.IsChecked == true;
    private readonly bool _isVectorized;

    public DeleteKnowledgeBaseWindow(KnowledgeBaseInfo kb)
    {
        InitializeComponent();
        _isVectorized = kb.IsVectorized;

        if (kb.IsVectorized)
        {
            PromptText.Text = $"Are you sure you want to remove '{kb.Name}' (SQL Database: {kb.DatabaseName})?";
            DropDatabaseCheckBox.Content = $"Also DROP SQL Server 2026 database '{kb.DatabaseName}' permanently";
        }
        else
        {
            PromptText.Text = $"Are you sure you want to delete '{kb.Name}' and all of its stored Markdown documents from local SQLite?";
            DropDatabaseCheckBox.Visibility = Visibility.Collapsed;
            DropDatabaseHintText.Visibility = Visibility.Collapsed;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
