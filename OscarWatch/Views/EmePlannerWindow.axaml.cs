using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Services;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class EmePlannerWindow : Window
{
    private bool _heightLocked;
    private bool _restoredPosition;

    public EmePlannerWindow()
    {
        InitializeComponent();
        RestoreBounds();
        Opened += OnOpened;
        Closing += (_, _) => PersistBounds();
        Closed += (_, _) => PersistBounds();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        CapToWorkArea();
        if (_restoredPosition)
        {
            Position = DetachedWindowBounds.ClampToVisibleArea(
                this,
                Position,
                (int)MinWidth,
                (int)MinHeight);
        }

        Dispatcher.UIThread.Post(LockFittedHeight, DispatcherPriority.Loaded);
    }

    private void RestoreBounds()
    {
        if (App.Services.GetService<ISettingsService>() is not { } settings)
            return;

        var eme = settings.Current.Eme;
        if (eme.WindowWidth is int w && eme.WindowHeight is int h && w >= MinWidth && h >= MinHeight)
        {
            Width = w;
            Height = h;
            SizeToContent = SizeToContent.Manual;
        }

        if (eme.WindowX is not int x || eme.WindowY is not int y)
            return;

        _restoredPosition = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(x, y);
    }

    private void PersistBounds()
    {
        if (WindowState != WindowState.Normal)
            return;
        if (App.Services.GetService<ISettingsService>() is not { } settings)
            return;
        if (double.IsNaN(Width) || double.IsNaN(Height) || Width < MinWidth || Height < MinHeight)
            return;

        var eme = settings.Current.Eme;
        eme.WindowWidth = (int)Math.Round(Width);
        eme.WindowHeight = (int)Math.Round(Height);
        eme.WindowX = Position.X;
        eme.WindowY = Position.Y;
        settings.RequestSave();
    }

    /// <summary>
    /// The first layout uses <see cref="SizeToContent"/> so the window matches the planner.
    /// After that the height is a normal window size: dragging the frame keeps the new height,
    /// and the chart, map and window list take any extra space.
    /// </summary>
    private void LockFittedHeight()
    {
        if (_heightLocked)
            return;

        if (double.IsNaN(Height) || Height < MinHeight)
        {
            LayoutUpdated += OnLayoutUpdated;
            return;
        }

        _heightLocked = true;
        LayoutUpdated -= OnLayoutUpdated;
        var fitted = Height;
        var cap = MaxHeight;
        SizeToContent = SizeToContent.Manual;
        Height = double.IsFinite(cap) && cap > 0 ? Math.Min(fitted, cap) : fitted;
        PlannerBody.ClearValue(HeightProperty);
        PlannerBody.MinHeight = 360;
        RootLayout.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => LockFittedHeight();

    private void CapToWorkArea()
    {
        var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
        if (screen is null)
            return;

        var scale = RenderScaling;
        if (scale < 0.5 || !double.IsFinite(scale))
            scale = 1;

        var available = screen.WorkingArea.Height / scale - 8;
        if (available > MinHeight)
            MaxHeight = available;
    }

    private EmePlannerViewModel Vm => (EmePlannerViewModel)DataContext!;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnChartSampleHovered(object? sender, EmePlannerElevationSample sample) =>
        Vm.OnElevationSampleHovered(sample);

    private async void OnExportAllClick(object? sender, RoutedEventArgs e) =>
        await Vm.ExportAllWindowsIcsAsync(this);

    private void OnAlertClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EmePlannerWindowRow row })
            Vm.ToggleWindowAlert(row);
    }

    private async void OnExportSkedClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EmePlannerWindowRow row })
            await Vm.ExportWindowIcsAsync(this, row);
    }
}