using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OscarWatch.Localization;
using OscarWatch.ViewModels;
using OscarWatch.Views;

namespace OscarWatch.Controls;

public partial class UpcomingPassesListControl : UserControl
{
    public static readonly StyledProperty<bool> ShowResizeGripProperty =
        AvaloniaProperty.Register<UpcomingPassesListControl, bool>(nameof(ShowResizeGrip));

    public static readonly StyledProperty<double?> FixedListHeightProperty =
        AvaloniaProperty.Register<UpcomingPassesListControl, double?>(nameof(FixedListHeight));

    public bool ShowResizeGrip
    {
        get => GetValue(ShowResizeGripProperty);
        set => SetValue(ShowResizeGripProperty, value);
    }

    public double? FixedListHeight
    {
        get => GetValue(FixedListHeightProperty);
        set => SetValue(FixedListHeightProperty, value);
    }

    /// <summary>Raised when the operator presses the docked-panel resize grip.</summary>
    public event EventHandler<PointerPressedEventArgs>? ResizeGripPressed;

    private static readonly TimeSpan PassListScrollResetIdle = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PassListScrollResetCheckInterval = TimeSpan.FromSeconds(30);
    private const double PassListTopEpsilon = 1.0;

    private ScrollViewer? _passListScrollViewer;
    private DispatcherTimer? _passListScrollResetTimer;
    private DateTime _passListLastUserScrollUtc = DateTime.MinValue;
    private bool _passListIsScrolledDown;
    private PassRowViewModel? _passListContextRow;

    public UpcomingPassesListControl()
    {
        InitializeComponent();
        PropertyChanged += OnControlPropertyChanged;
        PassesListBox.AddHandler(PointerPressedEvent, OnPassesListRightClickTunnel, RoutingStrategies.Tunnel);
        PassesListBox.ContainerPrepared += OnPassListContainerPrepared;
        PassesListBox.ContainerClearing += OnPassListContainerClearing;
        PassesListBox.AttachedToVisualTree += (_, _) =>
        {
            TryAttachPassListScrollViewer();
            if (_passListScrollResetTimer is { IsEnabled: false })
                _passListScrollResetTimer.Start();
        };
        DetachedFromVisualTree += OnDetachedFromVisualTree;

        _passListScrollResetTimer = new DispatcherTimer { Interval = PassListScrollResetCheckInterval };
        _passListScrollResetTimer.Tick += OnPassListScrollResetTick;
        _passListScrollResetTimer.Start();
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        ApplyChrome();
    }

    private void OnControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ShowResizeGripProperty
            || e.Property == FixedListHeightProperty
            || e.Property == MaxHeightProperty)
            ApplyChrome();
    }

    private void ApplyChrome()
    {
        if (PassesResizeGrip is not null)
            PassesResizeGrip.IsVisible = ShowResizeGrip;

        if (PassesListBox is null)
            return;

        var listRow = RootGrid?.RowDefinitions.Count > 1 ? RootGrid.RowDefinitions[1] : null;

        if (FixedListHeight is double height && !double.IsNaN(height) && height > 0)
        {
            // Sidebar: fixed height, but never taller than the star row under Live / Sky plot.
            if (!double.IsNaN(MaxHeight) && !double.IsInfinity(MaxHeight) && MaxHeight > 0)
            {
                var grip = ShowResizeGrip ? 14 : 0;
                height = Math.Min(height, Math.Max(0, MaxHeight - grip));
            }

            PassesListBox.Height = height;
            PassesListBox.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            if (listRow is not null)
                listRow.Height = GridLength.Auto;
            ClearValue(HeightProperty);
            ClearValue(VerticalAlignmentProperty);
        }
        else
        {
            // Floating window: fill the host and scroll inside the list.
            PassesListBox.ClearValue(HeightProperty);
            PassesListBox.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
            if (listRow is not null)
                listRow.Height = new GridLength(1, GridUnitType.Star);
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        }
    }

    private void OnPassesResizePointerPressed(object? sender, PointerPressedEventArgs e) =>
        ResizeGripPressed?.Invoke(this, e);

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _passListScrollResetTimer?.Stop();
        DetachPassListScrollViewer();
    }

    private void TryAttachPassListScrollViewer()
    {
        if (_passListScrollViewer is not null)
            return;

        _passListScrollViewer = PassesListBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_passListScrollViewer is null)
            return;

        _passListScrollViewer.ScrollChanged += OnPassListScrollChanged;
        UpdatePassListScrollState(_passListScrollViewer.Offset.Y);
    }

    private void DetachPassListScrollViewer()
    {
        if (_passListScrollViewer is null)
            return;

        _passListScrollViewer.ScrollChanged -= OnPassListScrollChanged;
        _passListScrollViewer = null;
    }

    private void OnPassListScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer viewer)
            UpdatePassListScrollState(viewer.Offset.Y);
    }

    private void UpdatePassListScrollState(double offsetY)
    {
        _passListIsScrolledDown = offsetY > PassListTopEpsilon;
        if (_passListIsScrolledDown)
            _passListLastUserScrollUtc = DateTime.UtcNow;
        else
            _passListLastUserScrollUtc = DateTime.MinValue;
    }

    private void OnPassListScrollResetTick(object? sender, EventArgs e)
    {
        if (!_passListIsScrolledDown || _passListScrollViewer is null)
            return;

        if (_passListLastUserScrollUtc == DateTime.MinValue)
            return;

        if (DateTime.UtcNow - _passListLastUserScrollUtc < PassListScrollResetIdle)
            return;

        var offset = _passListScrollViewer.Offset;
        _passListScrollViewer.Offset = new Vector(offset.X, 0);
        _passListIsScrolledDown = false;
        _passListLastUserScrollUtc = DateTime.MinValue;
    }

    private static void OnPassListContainerClearing(object? sender, ContainerClearingEventArgs e)
    {
        if (e.Container is ListBoxItem item)
        {
            item.Classes.Remove("pass-day-header");
            item.IsEnabled = true;
            item.Focusable = true;
        }
    }

    private void OnPassesListRightClickTunnel(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(PassesListBox).Properties.IsRightButtonPressed)
            return;

        _passListContextRow = TryGetPassRowFromPointerSource(e.Source as Visual);
        e.Handled = _passListContextRow is not null;
    }

    private void OnPassesContextMenuOpening(object? sender, CancelEventArgs e)
    {
        _passListContextRow ??= PassesListBox.SelectedItem as PassRowViewModel;
        // Every item in this menu is for satellite passes, so a Moon row has no menu.
        if (_passListContextRow is null || _passListContextRow.IsCelestialBody)
        {
            _passListContextRow = null;
            e.Cancel = true;
            return;
        }

        if (SchedulePassMenuItem is not null)
        {
            var l = LocalizationService.Instance;
            SchedulePassMenuItem.Header = _passListContextRow.IsScheduled
                ? l.Get("Pass.Schedule.Remove")
                : l.Get("Pass.Schedule.Add");
        }

        if (PostHamsAtActivationMenuItem is not null && DataContext is MainViewModel vm)
            PostHamsAtActivationMenuItem.IsVisible = vm.HasHamsAtApiKey;
    }

    private async void OnPostHamsAtActivationClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var row = _passListContextRow ?? PassesListBox.SelectedItem as PassRowViewModel;
        if (row is null)
            return;

        await vm.PostHamsAtActivationAsync(row).ConfigureAwait(true);
        _passListContextRow = null;
    }

    private void OnOpenPassVisualizerClick(object? sender, RoutedEventArgs e) =>
        OpenPassVisualizerForContextPass();

    private void OnToggleSchedulePassClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var row = _passListContextRow ?? PassesListBox.SelectedItem as PassRowViewModel;
        if (row is null)
            return;

        vm.TogglePassScheduled(row);
        _passListContextRow = null;
    }

    private void OnPassScheduleToggleClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        if (sender is not Button { DataContext: PassRowViewModel row })
            return;

        e.Handled = true;
        vm.TogglePassScheduled(row);
    }

    private void OnPassAutoStarToggleClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        if (sender is not Button { DataContext: PassRowViewModel row })
            return;

        e.Handled = true;
        vm.ToggleAutoPassStar(row);
    }

    private static PassRowViewModel? TryGetPassRowFromPointerSource(Visual? source)
    {
        for (var node = source; node is not null; node = node.GetVisualParent() as Visual)
        {
            if (node is ListBoxItem item && item.DataContext is PassRowViewModel passRow)
                return passRow;
        }

        return null;
    }

    private void OpenPassVisualizerForContextPass()
    {
        if (DataContext is not MainViewModel vm)
            return;

        var row = _passListContextRow ?? PassesListBox.SelectedItem as PassRowViewModel;
        if (row is null)
            return;

        var visualizerVm = vm.CreatePassVisualizerViewModel(row);
        _passListContextRow = null;
        if (visualizerVm is null)
            return;

        var owner = TopLevel.GetTopLevel(this) as Window;
        var window = new PassVisualizerWindow { DataContext = visualizerVm };
        if (owner is null)
            window.Show();
        else
            window.Show(owner);
    }

    private static void OnPassListContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is not ListBoxItem item)
            return;

        var isHeader = item.DataContext is PassDayHeaderViewModel;
        item.IsEnabled = !isHeader;
        item.Focusable = !isHeader;

        if (isHeader)
            item.Classes.Add("pass-day-header");
        else
            item.Classes.Remove("pass-day-header");
    }
}
