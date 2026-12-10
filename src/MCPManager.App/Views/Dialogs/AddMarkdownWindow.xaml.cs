using System.IO;
using System.Windows;
using MCPManager.Core.Models;
using MCPManager.Core.Services;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace MCPManager.App.Views.Dialogs;

public partial class AddMarkdownWindow : FluentWindow
{
    private readonly KnowledgeBaseCoordinator _coordinator;
    private readonly KnowledgeBaseInfo _kb;
    private readonly List<string> _selectedPaths = [];
    private CancellationTokenSource? _cts;

    public int AddedChunksCount { get; private set; }

    public AddMarkdownWindow(KnowledgeBaseCoordinator coordinator, KnowledgeBaseInfo kb)
    {
        _coordinator = coordinator;
        _kb = kb;
        InitializeComponent();
        TargetKbText.Text = kb.IsVectorized
            ? $"Target: {kb.Name} (SQL DB: {kb.DatabaseName})"
            : $"Target: {kb.Name} (Local SQLite - Full .md)";
        IngestButton.Content = kb.IsVectorized ? "Vectorize & Append" : "Save to SQLite";
        UpdateSummary();
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Markdown Files (*.md;*.markdown)|*.md;*.markdown|All Files (*.*)|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog() == true) AddPaths(dialog.FileNames);
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select Folder with Markdown Files" };
        if (dialog.ShowDialog() == true)
        {
            AddPaths(Directory.EnumerateFiles(dialog.FolderName, "*.md", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(dialog.FolderName, "*.markdown", SearchOption.AllDirectories)));
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _selectedPaths.Clear();
        UpdateSummary();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;
        var list = new List<string>();
        foreach (var p in dropped)
        {
            if (Directory.Exists(p))
            {
                list.AddRange(Directory.EnumerateFiles(p, "*.md", SearchOption.AllDirectories));
                list.AddRange(Directory.EnumerateFiles(p, "*.markdown", SearchOption.AllDirectories));
            }
            else if (File.Exists(p) && (p.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(p);
            }
        }
        AddPaths(list);
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (!_selectedPaths.Contains(p, StringComparer.OrdinalIgnoreCase))
            {
                _selectedPaths.Add(p);
            }
        }
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_selectedPaths.Count == 0)
        {
            SummaryText.Text = _kb.IsVectorized
                ? "Select or drop .md files/folders to append descriptive vectors into this Knowledge Base."
                : "Select or drop .md files/folders to store their full contents in local SQLite.";
            return;
        }

        SummaryText.Text = _kb.IsVectorized
            ? $"{_selectedPaths.Count} Markdown file(s) ready to vectorize and append."
            : $"{_selectedPaths.Count} Markdown file(s) ready to save into local SQLite.";
    }

    private async void Ingest_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (_selectedPaths.Count == 0)
        {
            ErrorText.Text = "Select at least one Markdown file.";
            return;
        }

        IngestButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        CancelButton.Content = "Stop";
        _cts = new CancellationTokenSource();

        try
        {
            var contents = new List<string>(_selectedPaths.Count);
            foreach (var p in _selectedPaths)
            {
                contents.Add(await File.ReadAllTextAsync(p, _cts.Token));
            }

            var progress = new Progress<(string Status, double Progress)>(p =>
            {
                ProgressStatusText.Text = p.Status;
                ProgressBar.Value = Math.Clamp(p.Progress * 100.0, 0, 100);
            });

            AddedChunksCount = await _coordinator.AppendMarkdownContentAsync(_kb.Id, contents, progress, _cts.Token);
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            ErrorText.Text = "Cancelled.";
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IngestButton.IsEnabled = true;
            ProgressPanel.Visibility = Visibility.Collapsed;
            CancelButton.Content = "Cancel";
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
}
