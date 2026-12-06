using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace MCPManager.App.Services;

/// <summary>
/// Provides UI-level snackbar feedback, page navigation, and programmatic tray icon rendering.
/// </summary>
public sealed class AppUiService
{
    private ISnackbarService? _snackbarService;
    private INavigationView? _navigationView;

    public event EventHandler<string>? SearchKbRequested;

    public void Attach(ISnackbarService snackbarService, INavigationView navigationView)
    {
        _snackbarService = snackbarService;
        _navigationView = navigationView;
    }

    public void ShowSuccess(string title, string message) =>
        Show(title, message, ControlAppearance.Success, SymbolRegular.CheckmarkCircle24);

    public void ShowWarning(string title, string message) =>
        Show(title, message, ControlAppearance.Caution, SymbolRegular.Warning24);

    public void ShowError(string title, string message) =>
        Show(title, message, ControlAppearance.Danger, SymbolRegular.ErrorCircle24);

    public void ShowInfo(string title, string message) =>
        Show(title, message, ControlAppearance.Info, SymbolRegular.Info24);

    public void NavigateToSearch(string kbSlug)
    {
        SearchKbRequested?.Invoke(this, kbSlug);
        _navigationView?.Navigate(typeof(Views.Pages.SearchPage));
    }

    private void Show(string title, string message, ControlAppearance appearance, SymbolRegular icon)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            _snackbarService?.Show(
                title,
                message,
                appearance,
                new SymbolIcon(icon),
                TimeSpan.FromSeconds(4));
        });
    }

    /// <summary>
    /// Creates a crisp programmatic icon for the window and Windows System Tray.
    /// </summary>
    public static ImageSource CreateAppIconSource()
    {
        const int size = 32;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bgBrush = new LinearGradientBrush(
                Color.FromRgb(0, 120, 212),
                Color.FromRgb(16, 185, 129),
                45);
            dc.DrawRoundedRectangle(bgBrush, null, new Rect(1, 1, size - 2, size - 2), 7, 7);

            var pen = new Pen(Brushes.White, 2.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            // Simple vector network motif
            var p1 = new Point(9, 10);
            var p2 = new Point(23, 10);
            var p3 = new Point(16, 22);
            dc.DrawLine(pen, p1, p2);
            dc.DrawLine(pen, p1, p3);
            dc.DrawLine(pen, p2, p3);

            dc.DrawEllipse(Brushes.White, null, p1, 2.8, 2.8);
            dc.DrawEllipse(Brushes.White, null, p2, 2.8, 2.8);
            dc.DrawEllipse(Brushes.White, null, p3, 2.8, 2.8);
        }

        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }
}
