using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MCPManager.App.Services;
using MCPManager.Core.Models;
using MCPManager.Core.Services;
using MCPManager.Core.Utilities;
using Microsoft.Win32;
using Wpf.Ui.Appearance;

namespace MCPManager.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly SqlServerVectorService _sqlVector;
    private readonly OnnxEmbeddingService _embedding;
    private readonly McpHostService _mcpHost;
    private readonly AppUiService _ui;

    [ObservableProperty]
    private string _sqlServerHost = "localhost";

    [ObservableProperty]
    private string _sqlServerPortText = string.Empty;

    [ObservableProperty]
    private bool _useWindowsAuth = true;

    [ObservableProperty]
    private bool _useSqlLogin;

    [ObservableProperty]
    private string _sqlUsername = string.Empty;

    [ObservableProperty]
    private string _sqlPassword = string.Empty;

    [ObservableProperty]
    private bool _trustServerCertificate = true;

    public ObservableCollection<NetworkAdapterIpInfo> NetworkAdapters { get; } = [];

    [ObservableProperty]
    private NetworkAdapterIpInfo? _selectedNetworkAdapter;

    [ObservableProperty]
    private int _mcpPort = 5150;

    [ObservableProperty]
    private bool _autoStartMcpServer = true;

    [ObservableProperty]
    private bool _minimizeToTrayOnClose = true;

    [ObservableProperty]
    private int _defaultTopK = 5;

    [ObservableProperty]
    private string _customModelDirectory = string.Empty;

    [ObservableProperty]
    private bool _useDarkTheme = true;

    [ObservableProperty]
    private string _modelStatusInfo = string.Empty;

    [ObservableProperty]
    private string _connectionTestResult = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _modelDownloadProgress;

    public SettingsViewModel(
        KnowledgeBaseCoordinator coordinator,
        SqlServerVectorService sqlVector,
        OnnxEmbeddingService embedding,
        McpHostService mcpHost,
        AppUiService ui)
    {
        _coordinator = coordinator;
        _sqlVector = sqlVector;
        _embedding = embedding;
        _mcpHost = mcpHost;
        _ui = ui;

        _ = LoadAsync();
    }

    partial void OnUseWindowsAuthChanged(bool value)
    {
        if (value) UseSqlLogin = false;
    }

    partial void OnUseSqlLoginChanged(bool value)
    {
        if (value) UseWindowsAuth = false;
    }

    partial void OnUseDarkThemeChanged(bool value)
    {
        ApplicationThemeManager.Apply(value ? ApplicationTheme.Dark : ApplicationTheme.Light);
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var s = await _coordinator.GetSettingsAsync();
        SqlServerHost = s.SqlServerHost;
        SqlServerPortText = s.SqlServerPort?.ToString() ?? string.Empty;
        UseWindowsAuth = s.SqlAuthMode == SqlAuthMode.Windows;
        UseSqlLogin = s.SqlAuthMode == SqlAuthMode.SqlLogin;
        SqlUsername = s.SqlUsername;
        SqlPassword = s.SqlPassword;
        TrustServerCertificate = s.TrustServerCertificate;
        McpPort = s.McpPort;
        PopulateNetworkAdapters(s.NetworkBindIp);
        AutoStartMcpServer = s.AutoStartMcpServer;
        MinimizeToTrayOnClose = s.MinimizeToTrayOnClose;
        DefaultTopK = s.DefaultTopK;
        CustomModelDirectory = s.CustomModelDirectory;
        UseDarkTheme = s.UseDarkTheme;

        RefreshModelStatus();
    }

    private void RefreshModelStatus()
    {
        var info = _embedding.InspectModelFiles(CustomModelDirectory);
        ModelStatusInfo = info.Exists
            ? $"Ready at: {info.Directory} ({Path.GetFileName(info.OnnxPath)})"
            : $"Not present yet at: {info.Directory}";
    }

    private AppSettings BuildSettingsObject()
    {
        int? parsedPort = int.TryParse(SqlServerPortText.Trim(), out var p) && p > 0 ? p : null;

        return new AppSettings
        {
            SqlServerHost = SqlServerHost.Trim(),
            SqlServerPort = parsedPort,
            SqlAuthMode = UseSqlLogin ? SqlAuthMode.SqlLogin : SqlAuthMode.Windows,
            SqlUsername = SqlUsername.Trim(),
            SqlPassword = SqlPassword,
            TrustServerCertificate = TrustServerCertificate,
            McpPort = Math.Clamp(McpPort, 1024, 65535),
            NetworkBindIp = SelectedNetworkAdapter?.IpAddress ?? string.Empty,
            AutoStartMcpServer = AutoStartMcpServer,
            MinimizeToTrayOnClose = MinimizeToTrayOnClose,
            DefaultTopK = Math.Clamp(DefaultTopK, 1, 20),
            CustomModelDirectory = CustomModelDirectory.Trim(),
            UseDarkTheme = UseDarkTheme
        };
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        IsBusy = true;
        ConnectionTestResult = "Testing SQL Server connection...";
        try
        {
            var settings = BuildSettingsObject();
            var (success, message, supportsVector) = await _sqlVector.TestConnectionAsync(settings);
            ConnectionTestResult = message;

            if (success && supportsVector)
                _ui.ShowSuccess("SQL Server 2026 Connected", message);
            else if (success)
                _ui.ShowWarning("Connected (Vector Warning)", message);
            else
                _ui.ShowError("Connection Failed", message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        IsBusy = true;
        try
        {
            var prev = await _coordinator.GetSettingsAsync();
            var updated = BuildSettingsObject();
            await _coordinator.SaveSettingsAsync(updated);

            if (_mcpHost.IsRunning &&
                (prev.McpPort != updated.McpPort ||
                 !string.Equals(prev.NetworkBindIp, updated.NetworkBindIp, StringComparison.OrdinalIgnoreCase)))
            {
                await _mcpHost.StartAsync(updated.McpPort, updated.NetworkBindIp);
            }

            RefreshModelStatus();
            _ui.ShowSuccess("Settings Saved", "SQL Server, MCP, and model settings have been saved.");
        }
        catch (Exception ex)
        {
            _ui.ShowError("Save Failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DownloadOrLoadModelAsync()
    {
        IsBusy = true;
        ModelDownloadProgress = 0;
        try
        {
            var progress = new Progress<(string Status, double Progress)>(p =>
            {
                ModelStatusInfo = p.Status;
                ModelDownloadProgress = p.Progress * 100.0;
            });

            await _embedding.EnsureModelReadyAsync(CustomModelDirectory, progress);
            RefreshModelStatus();
            _ui.ShowSuccess("Model Ready", "Local multilingual ONNX model is ready for English & Persian.");
        }
        catch (Exception ex)
        {
            _ui.ShowError("Model Error", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void BrowseCustomModelFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select folder containing model.onnx (or model_quantized.onnx) and tokenizer.json"
        };

        if (dialog.ShowDialog() == true)
        {
            CustomModelDirectory = dialog.FolderName;
            RefreshModelStatus();
        }
    }

    [RelayCommand]
    private void RefreshNetworkAdapters()
    {
        var currentIp = SelectedNetworkAdapter?.IpAddress ?? string.Empty;
        PopulateNetworkAdapters(currentIp);
    }

    private void PopulateNetworkAdapters(string? selectedIp)
    {
        NetworkAdapters.Clear();
        var disabledOption = new NetworkAdapterIpInfo(string.Empty, "Localhost only (Network IP disabled)");
        NetworkAdapters.Add(disabledOption);

        foreach (var adapter in NetworkInterfaceHelper.GetAvailableIpv4Addresses())
        {
            NetworkAdapters.Add(adapter);
        }

        if (!string.IsNullOrWhiteSpace(selectedIp))
        {
            var match = NetworkAdapters.FirstOrDefault(a =>
                string.Equals(a.IpAddress, selectedIp.Trim(), StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                match = new NetworkAdapterIpInfo(selectedIp.Trim(), "Saved IP - currently offline");
                NetworkAdapters.Add(match);
            }

            SelectedNetworkAdapter = match;
        }
        else
        {
            SelectedNetworkAdapter = disabledOption;
        }
    }

    [RelayCommand]
    private void ResetDefaultModelFolder()
    {
        CustomModelDirectory = string.Empty;
        RefreshModelStatus();
    }
}
