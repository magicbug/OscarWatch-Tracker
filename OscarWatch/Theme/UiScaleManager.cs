using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using OscarWatch.Controls;
using OscarWatch.Core.Models;
using OscarWatch.Services;

namespace OscarWatch.Theme;

/// <summary>
/// Applies the Appearance UI scale to every window, including menus, dropdowns and tooltips.
/// </summary>
public static class UiScaleManager
{
    public const string HostClass = "oscarwatch-ui-scale";

    private static readonly AttachedProperty<WindowScaleState?> StateProperty =
        AvaloniaProperty.RegisterAttached<Window, WindowScaleState?>("UiScaleState", typeof(UiScaleManager));

    private static bool _installed;
    private static int _percent = UiScale.DefaultPercent;

    public static int CurrentPercent => _percent;

    public static double CurrentFactor => UiScale.ToFactor(_percent);

    public static void Install()
    {
        if (_installed)
            return;

        _installed = true;
        _percent = ReadPercentFromDisk();

        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => ApplyToWindow(window));
        Popup.ChildProperty.Changed.AddClassHandler<Popup>((popup, _) => ApplyToPopup(popup));
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, e) =>
        {
            if (e.NewValue is false)
                ApplyToPopup(popup);
        });
    }

    public static void Apply(int percent)
    {
        _percent = UiScale.ClampPercent(percent);
        ApplyToOpenWindows();
    }

    public static int ReadPercentFromDisk()
    {
        try
        {
            var path = AppLaunch.StartupSettingsPath;
            if (!File.Exists(path))
                return UiScale.DefaultPercent;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("uiScalePercent", out var value))
                return UiScale.DefaultPercent;

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var numeric))
                return UiScale.ClampPercent(numeric);
        }
        catch
        {
            // Fall back to the default scale.
        }

        return UiScale.DefaultPercent;
    }

    public static void ApplyToWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!CanApply(window))
            return;

        var state = window.GetValue(StateProperty);
        if (state is null)
        {
            state = WindowScaleState.Capture(window);
            window.SetValue(StateProperty, state);
        }

        WrapWindowContent(window);
        ApplyWindowMetrics(window, state);
        ApplyToExistingPopups(window);
    }

    private static void ApplyToOpenWindows()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        foreach (var window in desktop.Windows.ToArray())
            ApplyToWindow(window);
    }

    private static bool CanApply(Window window)
    {
        try
        {
            return window.IsVisible;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private static void WrapWindowContent(Window window)
    {
        if (window.Content is ZoomDecorator host && host.Classes.Contains(HostClass))
        {
            host.Zoom = CurrentFactor;
            return;
        }

        if (window.Content is not Control content)
            return;

        window.Content = null;
        window.Content = CreateHost(content);
    }

    private static void ApplyWindowMetrics(Window window, WindowScaleState state)
    {
        var factor = CurrentFactor;
        window.MinWidth = ScaleLength(state.MinWidth, factor);
        window.MinHeight = ScaleLength(state.MinHeight, factor);

        if (!double.IsPositiveInfinity(state.MaxWidth))
            window.MaxWidth = ScaleLength(state.MaxWidth, factor);
        if (!double.IsPositiveInfinity(state.MaxHeight))
            window.MaxHeight = ScaleLength(state.MaxHeight, factor);

        ClampToScreen(window);

        if (window.WindowState != WindowState.Normal)
            return;

        if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Height)
        {
            if (!double.IsNaN(window.Width) && window.Width < window.MinWidth)
                window.Width = window.MinWidth;
        }

        if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Width)
        {
            if (!double.IsNaN(window.Height) && window.Height < window.MinHeight)
                window.Height = window.MinHeight;
        }
    }

    private static void ClampToScreen(Window window)
    {
        Screens? screens;
        try
        {
            screens = window.Screens;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        var screen = default(Avalonia.Platform.Screen);
        try
        {
            screen = screens.ScreenFromWindow(window) ?? screens.Primary;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (screen is null)
            return;

        var scaling = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
        var maxWidth = screen.WorkingArea.Width / scaling;
        var maxHeight = screen.WorkingArea.Height / scaling;

        if (window.MinWidth > maxWidth)
            window.MinWidth = maxWidth;
        if (window.MinHeight > maxHeight)
            window.MinHeight = maxHeight;

        if (window.WindowState != WindowState.Normal)
            return;

        if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Height
            && !double.IsNaN(window.Width)
            && window.Width > maxWidth)
        {
            window.Width = maxWidth;
        }

        if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Width
            && !double.IsNaN(window.Height)
            && window.Height > maxHeight)
        {
            window.Height = maxHeight;
        }
    }

    private static void ApplyToPopup(Popup popup)
    {
        if (popup.Child is ZoomDecorator host && host.Classes.Contains(HostClass))
        {
            host.Zoom = CurrentFactor;
            return;
        }

        // Popup hosts take ownership of Child while open. Reparenting then crashes.
        if (popup.IsOpen || popup.Child is not Control child || child.Parent is not null)
            return;

        popup.Child = null;
        if (child.Parent is not null)
        {
            popup.Child = child;
            return;
        }

        popup.Child = CreateHost(child);
    }

    private static void ApplyToExistingPopups(Window window)
    {
        foreach (var popup in window.GetLogicalDescendants().OfType<Popup>())
            ApplyToPopup(popup);

        var overlay = OverlayLayer.GetOverlayLayer(window);
        if (overlay is null)
            return;

        foreach (var child in overlay.Children)
            ScaleOverlayChild(child);
    }

    private static void ScaleOverlayChild(Control child)
    {
        if (child is ZoomDecorator host && host.Classes.Contains(HostClass))
        {
            host.Zoom = CurrentFactor;
            return;
        }

        if (child is OverlayPopupHost overlayHost
            && overlayHost.Content is ZoomDecorator nested
            && nested.Classes.Contains(HostClass))
        {
            nested.Zoom = CurrentFactor;
        }
    }

    private static ZoomDecorator CreateHost(Control content) =>
        new()
        {
            Classes = { HostClass },
            Zoom = CurrentFactor,
            Child = content
        };

    private static double ScaleLength(double value, double factor)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
            return value;

        return value * factor;
    }

    private sealed class WindowScaleState
    {
        public required double MinWidth { get; init; }
        public required double MinHeight { get; init; }
        public required double MaxWidth { get; init; }
        public required double MaxHeight { get; init; }

        public static WindowScaleState Capture(Window window) =>
            new()
            {
                MinWidth = window.MinWidth,
                MinHeight = window.MinHeight,
                MaxWidth = window.MaxWidth,
                MaxHeight = window.MaxHeight
            };
    }
}
