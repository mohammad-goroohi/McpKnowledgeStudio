using System.IO;
using System.Windows;
using System.Windows.Media;
using MCPManager.Core.Models;
using MCPManager.Core.Services;
using MCPManager.Core.Utilities;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace MCPManager.App.Views.Dialogs;

public partial class NewKnowledgeBaseWindow : FluentWindow
{
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly List<string> _selectedPaths = [];
    private CancellationTokenSource? _cts;

    public KnowledgeBaseInfo? CreatedKnowledgeBase { get; private set; }

    public NewKnowledgeBaseWindow(KnowledgeBaseCoordinator coordinator)
    {
        _coordinator = coordinator;
        InitializeComponent();
        UpdateVectorizeUiState();
    }

    private void VectorizeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        UpdateVectorizeUiState();
    }

    private void UpdateVectorizeUiState()
    {
        if (DatabaseNamePanel is null || StorageNoteText is null || CreateButton is null)
        {
            return;
        }

        bool isVectorized = VectorizeCheckBox.IsChecked == true;
        DatabaseNamePanel.Visibility = isVectorized ? Visibility.Visible : Visibility.Collapsed;
        CreateButton.Content = isVectorized ? "Create & Vectorize" : "Create";
        StorageNoteText.Text = isVectorized
            ? "Note: Only descriptive text chunks and 384-dim embeddings are stored in SQL Server 2026. File names and paths are not saved."
            : "Note: Full Markdown (.md) contents will be stored directly in the local SQLite database without vectorization.";

        UpdateFilesSummary();
    }

    private void DatabaseNameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var (valid, err) = SqlIdentifierHelper.ValidateDatabaseName(DatabaseNameBox.Text);
        if (string.IsNullOrWhiteSpace(DatabaseNameBox.Text))
        {
            DbValidationText.Text = "Enter the exact SQL Server 2026 database name to create or reuse.";
            DbValidationText.ClearValue(ForegroundProperty);
        }
        else if (valid)
        {
            DbValidationText.Text = "Valid SQL Server database identifier.";
            DbValidationText.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
        }
        else
        {
            DbValidationText.Text = err;
            DbValidationText.Foreground = new SolidColorBrush(Color.FromRgb(239, 68, 68));
        }
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Markdown Files (*.md;*.markdown)|*.md;*.markdown|All Files (*.*)|*.*",
            Multiselect = true,
            Title = "Select Markdown Files"
        };

        if (dialog.ShowDialog() == true)
        {
            AddFilePaths(dialog.FileNames);
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Folder Containing Markdown (.md) Files"
        };

        if (dialog.ShowDialog() == true)
        {
            var files = Directory.EnumerateFiles(dialog.FolderName, "*.md", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(dialog.FolderName, "*.markdown", SearchOption.AllDirectories));
            AddFilePaths(files);
        }
    }

    private void ClearFiles_Click(object sender, RoutedEventArgs e)
    {
        _selectedPaths.Clear();
        UpdateFilesSummary();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;

        var discovered = new List<string>();
        foreach (var path in dropped)
        {
            if (Directory.Exists(path))
            {
                discovered.AddRange(Directory.EnumerateFiles(path, "*.md", SearchOption.AllDirectories));
                discovered.AddRange(Directory.EnumerateFiles(path, "*.markdown", SearchOption.AllDirectories));
            }
            else if (File.Exists(path) && IsMarkdownExtension(path))
            {
                discovered.Add(path);
            }
        }

        AddFilePaths(discovered);
    }

    private static bool IsMarkdownExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
    }

    private void AddFilePaths(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!_selectedPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                _selectedPaths.Add(path);
            }
        }
        UpdateFilesSummary();
    }

    private void UpdateFilesSummary()
    {
        if (SelectedFilesSummaryText is null) return;

        if (_selectedPaths.Count == 0)
        {
            SelectedFilesSummaryText.Text = "No Markdown files selected yet. You can also drag and drop .md files or folders here.";
            return;
        }

        long totalBytes = _selectedPaths.Sum(p => File.Exists(p) ? new FileInfo(p).Length : 0);
        var modeText = VectorizeCheckBox.IsChecked == true
            ? "staged for vectorization"
            : "staged for local SQLite storage";
        SelectedFilesSummaryText.Text = $"{_selectedPaths.Count} Markdown file(s) {modeText} ({totalBytes / 1024.0:F1} KB total).";
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;

        var displayName = DisplayNameBox.Text.Trim();
        var isVectorized = VectorizeCheckBox.IsChecked == true;
        var dbName = isVectorized ? DatabaseNameBox.Text.Trim() : string.Empty;
        var description = DescriptionBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(displayName))
        {
            ErrorText.Text = "Display name is required.";
            return;
        }

        if (isVectorized)
        {
            var (validDb, dbErr) = SqlIdentifierHelper.ValidateDatabaseName(dbName);
            if (!validDb)
            {
                ErrorText.Text = dbErr ?? "Invalid database name.";
                return;
            }
        }

        if (_selectedPaths.Count == 0)
        {
            ErrorText.Text = "Please select at least one .md file to ingest.";
            return;
        }

        SetBusyState(true);
        _cts = new CancellationTokenSource();

        try
        {
            var contents = new List<string>(_selectedPaths.Count);
            foreach (var path in _selectedPaths)
            {
                contents.Add(await File.ReadAllTextAsync(path, _cts.Token));
            }

            var progress = new Progress<(string Status, double Progress)>(p =>
            {
                ProgressStatusText.Text = p.Status;
                ProgressBar.Value = Math.Clamp(p.Progress * 100.0, 0, 100);
            });

            CreatedKnowledgeBase = await _coordinator.CreateKnowledgeBaseAsync(
                displayName,
                dbName,
                description,
                contents,
                IsActiveCheckBox.IsChecked == true,
                progress,
                _cts.Token,
                ExposeViaIpCheckBox.IsChecked == true,
                isVectorized);

            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            ErrorText.Text = "Operation cancelled.";
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetBusyState(false);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            return;
        }

        DialogResult = false;
        Close();
    }

    private void SetBusyState(bool busy)
    {
        DisplayNameBox.IsEnabled = !busy;
        VectorizeCheckBox.IsEnabled = !busy;
        DatabaseNameBox.IsEnabled = !busy;
        DescriptionBox.IsEnabled = !busy;
        IsActiveCheckBox.IsEnabled = !busy;
        ExposeViaIpCheckBox.IsEnabled = !busy;
        CreateButton.IsEnabled = !busy;
        ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Content = busy ? "Stop" : "Cancel";
    }
}
