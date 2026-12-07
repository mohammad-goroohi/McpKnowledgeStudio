using System.Windows;
using MCPManager.App.Services;
using MCPManager.App.ViewModels;
using MCPManager.App.Views.Pages;
using MCPManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;

namespace MCPManager.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var services = new ServiceCollection();

        // Core services
        services.AddSingleton<SqliteRegistryService>();
        services.AddSingleton<SqlServerVectorService>();
        services.AddSingleton<OnnxEmbeddingService>();
        services.AddSingleton<MarkdownChunker>();
        services.AddSingleton<KnowledgeBaseCoordinator>();
        services.AddSingleton<McpHostService>();

        // UI services
        services.AddSingleton<ISnackbarService, SnackbarService>();
        services.AddSingleton<AppUiService>();
        services.AddSingleton<INavigationViewPageProvider, DiNavigationPageProvider>();

        // ViewModels
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<KnowledgeBasesViewModel>();
        services.AddSingleton<SearchViewModel>();
        services.AddSingleton<McpActivityViewModel>();
        services.AddSingleton<SettingsViewModel>();

        // Pages & Window
        services.AddTransient<KnowledgeBasesPage>();
        services.AddTransient<SearchPage>();
        services.AddTransient<McpActivityPage>();
        services.AddTransient<SettingsPage>();
        services.AddSingleton<MainWindow>();

        _serviceProvider = services.BuildServiceProvider();

        var registry = _serviceProvider.GetRequiredService<SqliteRegistryService>();
        await registry.InitializeAsync();
        var settings = await registry.GetSettingsAsync();

        ApplicationThemeManager.Apply(settings.UseDarkTheme ? ApplicationTheme.Dark : ApplicationTheme.Light);

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        mainWindow.Show();

        if (settings.AutoStartMcpServer)
        {
            var mcpHost = _serviceProvider.GetRequiredService<McpHostService>();
            var ui = _serviceProvider.GetRequiredService<AppUiService>();
            try
            {
                await mcpHost.StartAsync(settings.McpPort, settings.NetworkBindIp);
            }
            catch (Exception ex)
            {
                ui.ShowError("MCP Auto-Start Failed", ex.Message);
            }
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_serviceProvider is not null)
        {
            var mcpHost = _serviceProvider.GetService<McpHostService>();
            if (mcpHost is not null)
            {
                await mcpHost.DisposeAsync();
            }

            var embedding = _serviceProvider.GetService<OnnxEmbeddingService>();
            embedding?.Dispose();

            await _serviceProvider.DisposeAsync();
        }

        base.OnExit(e);
    }

    private sealed class DiNavigationPageProvider(IServiceProvider provider) : INavigationViewPageProvider
    {
        public object? GetPage(Type pageType) => provider.GetService(pageType);
    }
}
