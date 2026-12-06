using System.Windows;
using System.Windows.Controls;
using MCPManager.App.ViewModels;

namespace MCPManager.App.Views.Pages;

public partial class SettingsPage : Page
{
    private readonly SettingsViewModel _vm;
    private bool _syncing;

    public SettingsPage(SettingsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();

        Loaded += (_, _) => SyncPasswordToBox();
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.SqlPassword) && !_syncing)
            {
                SyncPasswordToBox();
            }
        };
    }

    private void SyncPasswordToBox()
    {
        _syncing = true;
        if (SqlPasswordBox.Password != _vm.SqlPassword)
        {
            SqlPasswordBox.Password = _vm.SqlPassword;
        }
        _syncing = false;
    }

    private void SqlPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        _vm.SqlPassword = SqlPasswordBox.Password;
        _syncing = false;
    }
}
