using System.ComponentModel;
using System.Windows;
using MCPManager.App.Services;
using MCPManager.App.ViewModels;
using MCPManager.App.Views.Pages;
using MCPManager.Core.Services;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace MCPManager.App;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _vm;
    private readonly KnowledgeBaseCoordinator _coordinator;
    private bool _forceExit;

    public MainWindow(
        MainViewModel vm,
        KnowledgeBaseCoordinator coordinator,
        INavigationViewPageProvider pageProvider,
        ISnackbarService snackbarService,
        AppUiService uiService)
    {
        _vm = vm;
        _coordinator = coordinator;
        DataContext = vm;

        InitializeComponent();

        var iconSource = AppUiService.CreateAppIconSource();
        Icon = iconSource;
        AppNotifyIcon.Icon = iconSource;

        snackbarService.SetSnackbarPresenter(RootSnackbarPresenter);
        RootNavigation.SetPageProviderService(pageProvider);
        uiService.Attach(snackbarService, RootNavigation);

        Loaded += (_, _) =>
        {
            AppNotifyIcon.Register();
            RootNavigation.Navigate(typeof(KnowledgeBasesPage));
        };
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (!_forceExit)
        {
            var settings = await _coordinator.GetSettingsAsync();
            if (settings.MinimizeToTrayOnClose)
            {
                e.Cancel = true;
                Hide();
                return;
            }
        }

        AppNotifyIcon.Unregister();
        base.OnClosing(e);
    }

    private void RestoreWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
    }

    private void AppNotifyIcon_LeftDoubleClick(Wpf.Ui.Tray.Controls.NotifyIcon sender, RoutedEventArgs e) =>
        RestoreWindow();

    private void TrayOpen_Click(object sender, RoutedEventArgs e) =>
        RestoreWindow();

    private void TrayToggleMcp_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.ToggleMcpServerCommand.CanExecute(null))
        {
            _vm.ToggleMcpServerCommand.Execute(null);
        }
    }

    private void TrayExit_Click(object sender, RoutedEventArgs e)
    {
        _forceExit = true;
        Close();
        Application.Current.Shutdown();
    }
}
