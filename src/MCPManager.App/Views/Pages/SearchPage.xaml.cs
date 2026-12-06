using System.Windows.Controls;
using System.Windows.Input;
using MCPManager.App.ViewModels;

namespace MCPManager.App.Views.Pages;

public partial class SearchPage : Page
{
    private readonly SearchViewModel _vm;

    public SearchPage(SearchViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    private void QueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm.SearchCommand.CanExecute(null))
        {
            _vm.SearchCommand.Execute(null);
        }
    }
}
