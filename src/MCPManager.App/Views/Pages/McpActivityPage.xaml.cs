using System.Windows.Controls;
using MCPManager.App.ViewModels;

namespace MCPManager.App.Views.Pages;

public partial class McpActivityPage : Page
{
    public McpActivityPage(McpActivityViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}
