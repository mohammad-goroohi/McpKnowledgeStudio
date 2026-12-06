using System.Windows;
using MCPManager.Core.Models;
using Wpf.Ui.Controls;

namespace MCPManager.App.Views.Dialogs;

public partial class DeleteKnowledgeBaseWindow : FluentWindow
{
    public bool DropSqlDatabase => DropDatabaseCheckBox.IsChecked == true;

    public DeleteKnowledgeBaseWindow(KnowledgeBaseInfo kb)
    {
        InitializeComponent();
        PromptText.Text = $"Are you sure you want to remove '{kb.Name}' (SQL Database: {kb.DatabaseName})?";
        DropDatabaseCheckBox.Content = $"Also DROP SQL Server 2026 database '{kb.DatabaseName}' permanently";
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
