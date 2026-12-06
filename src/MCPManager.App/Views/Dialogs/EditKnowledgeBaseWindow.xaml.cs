using System.Windows;
using MCPManager.Core.Models;
using Wpf.Ui.Controls;

namespace MCPManager.App.Views.Dialogs;

public partial class EditKnowledgeBaseWindow : FluentWindow
{
    public string UpdatedName => NameBox.Text.Trim();
    public string UpdatedDescription => DescriptionBox.Text.Trim();

    public EditKnowledgeBaseWindow(KnowledgeBaseInfo kb)
    {
        InitializeComponent();
        NameBox.Text = kb.Name;
        DescriptionBox.Text = kb.Description;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            System.Windows.MessageBox.Show("Display name cannot be empty.", "Validation", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
