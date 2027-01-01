using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;
using OscarWatch.Core.Terminal;
using OscarWatch.Localization;
using OscarWatch.Terminal;

namespace OscarWatch.Controls;

public class WorldMapControl : ThemeAwareControl
{
    private const double WrapEdgeMarginPx = 60;
    /// <summary>Cap decoded map size — full-res Blue Marble can exceed 100 MB in memory.</summary>
    private const int MapDecodeMaxWidth = 2048;

    public static readonly StyledProperty<IReadOnlyList<SatelliteTrackState>?> TrackStatesProperty =
        AvaloniaProperty.Register<WorldMapControl, IReadOnlyList<SatelliteTrackState>?>(
            nameof(TrackStates));

    public static readonly StyledProperty<GroundStation?> GroundStationProperty =
        AvaloniaProperty.Register<WorldMapControl, GroundStation?>(nameof(GroundStation));

    public static readonly StyledProperty<string?> FocusedNoradIdProperty =
        AvaloniaProperty.Register<WorldMapControl, string?>(nameof(FocusedNoradId));

    public static readonly StyledProperty<bool> ShowFootprintMotionArrowsProperty =
        AvaloniaProperty.Register<WorldMapControl, bool>(nameof(ShowFootprintMotionArrows), true);

    public static readonly StyledProperty<int> FootprintFillOpacityPercentProperty =
        AvaloniaProperty.Register<WorldMapControl, int>(
            nameof(FootprintFillOpacityPercent), FootprintAppearance.DefaultFillOpacityPercent);

    public static readonly StyledProperty<int> FootprintRingOpacityPercentProperty =
        AvaloniaProperty.Register<WorldMapControl, int>(
            nameof(FootprintRingOpacityPercent), FootprintAppearance.DefaultRingOpacityPercent);

    public static readonly StyledProperty<bool> FootprintUseCustomOutlineColourProperty =
        AvaloniaProperty.Register<WorldMapControl, bool>(nameof(FootprintUseCustomOutlineColour));

    public static readonly StyledProperty<string?> FootprintOutlineColourProperty =
        AvaloniaProperty.Register<WorldMapControl, string?>(
            nameof(FootprintOutlineColour), FootprintAppearance.DefaultOutlineColour);

    public static readonly StyledProperty<GeoCoordinate?> RemoteStationProperty =
        AvaloniaProperty.Register<WorldMapControl, GeoCoordinate?>(nameof(RemoteStation));

    public static readonly StyledProperty<bool> SoloFocusedSatelliteProperty =
        AvaloniaProperty.Register<WorldMapControl, bool>(nameof(SoloFocusedSatellite));

    public static readonly StyledProperty<bool> ShowGreylineOverlayProperty =
        AvaloniaProperty.Register<WorldMapControl, bool>(nameof(ShowGreylineOverlay));

    public static readonly StyledProperty<bool> ShowMoonOverlayProperty =
        AvaloniaProperty.Register<WorldMapControl, bool>(nameof(ShowMoonOverlay));

    public static readonly StyledProperty<bool> IsMoonFocusedProperty =
        AvaloniaProperty.Register<WorldMapControl, bool>(nameof(IsMoonFocused));

    public static readonly StyledProperty<GeoCoordinate?> MoonDxStationProperty =
        AvaloniaProperty.Register<WorldMapControl, GeoCoordinate?>(nameof(MoonDxStation));

    public static readonly StyledProperty<string?> MoonDxLabelProperty =
        AvaloniaProperty.Register<WorldMapControl, string?>(nameof(MoonDxLabel));

    public static readonly StyledProperty<bool> ShowMultiTrackOverlayProperty =
        AvaloniaProperty.Register<WorldMapControl, bool>(nameof(ShowMultiTrackOverlay), true);

    public static readonly StyledProperty<DateTime> MapDisplayUtcProperty =
        AvaloniaProperty.Register<WorldMapControl, DateTime>(
            nameof(MapDisplayUtc),
            defaultValue: DateTime.UtcNow);

    public static readonly StyledProperty<double> MapCentreLongitudeProperty =
        AvaloniaProperty.Register<WorldMapControl, double>(nameof(MapCentreLongitude));

    public static readonly StyledProperty<IReadOnlyList<MapStationMarker>?> StationMarkersProperty =
        AvaloniaProperty.Register<WorldMapControl, IReadOnlyList<MapStationMarker>?>(nameof(StationMarkers));

    /// <summary>Mouse wheel zoom, drag to pan and the zoom keys. Off for the main map.</summary>
    public static readonly StyledProperty<bool> IsZoomEnabledProperty =
        AvaloniaProperty.Register<WorldMapControl, bool>(nameof(IsZoomEnabled));

    public static readonly StyledProperty<MapBasemapStyle> MapBasemapStyleProperty =
        AvaloniaProperty.Register<WorldMapControl, MapBasemapStyle>(nameof(MapBasemapStyle));

    public const double MaxZoom = 16;
    private const double WheelZoomStep = 1.25;
    private const double ButtonZoomStep = 2;
    private const double DragThresholdPx = 4;
    private const double KeyPanFraction = 0.2;

    private double _zoom = 1;
    private double? _viewCentreLon;
    private double _viewCentreLat;
    private Point? _dragStart;
    private Point _dragLast;
    private bool _dragging;

    private const double StationLabelFontSize = 11;
    private const double StationHitRadiusPx = 16;
    private const double StationSymbolSize = 26;
    private readonly FormattedTextCache _stationLabelCache = new();

    /// <summary>Raised with the callsign when a heard-station marker is clicked.</summary>
    public event EventHandler<string>? StationMarkerClicked;

    /// <summary>Raised when the sublunar Moon marker or its label is clicked on the map.</summary>
    public event EventHandler? MoonMarkerClicked;

    /// <summary>Raised after the zoom level or the visible area changes.</summary>
    public event EventHandler? ViewChanged;

    public bool IsZoomEnabled
    {
        get => GetValue(IsZoomEnabledProperty);
        set => SetValue(IsZoomEnabledProperty, value);
    }

    public MapBasemapStyle MapBasemapStyle
    {
        get => GetValue(MapBasemapStyleProperty);
        set => SetValue(MapBasemapStyleProperty, value);
    }

    public double ZoomLevel => _zoom;

    public bool CanZoomIn => IsZoomEnabled && _zoom < MaxZoom;

    public bool CanZoomOut => IsZoomEnabled && _zoom > 1;

    public bool IsViewChanged => _zoom > 1 || _viewCentreLon is not null;

    private double EffectiveCentreLongitude => _viewCentreLon ?? MapCentreLongitude;

    /// <summary>
    /// The world is drawn at <c>zoom</c> times the control size; the offsets say which part of it is visible.
    /// Horizontal panning moves the centre longitude instead, so the map still wraps.
    /// </summary>
    private (double W, double H, double OffsetX, double OffsetY) Viewport(double w, double h)
    {
        var z = IsZoomEnabled ? _zoom : 1;
        var vw = w * z;
        var vh = h * z;
        var offsetY = Math.Clamp(vh * (90 - _viewCentreLat) / 180 - h / 2, 0, Math.Max(0, vh - h));
        return (vw, vh, (vw - w) / 2, offsetY);
    }

    private (Point Pos, double W, double H) ToVirtual(Point pos)
    {
        var (vw, vh, ox, oy) = Viewport(Bounds.Width, Bounds.Height);
        return (new Point(pos.X + ox, pos.Y + oy), vw, vh);
    }

    public void ZoomIn() => ZoomAroundCentre(ButtonZoomStep);

    public void ZoomOut() => ZoomAroundCentre(1 / ButtonZoomStep);

    /// <summary>Back to the whole world, centred on <see cref="MapCentreLongitude"/>.</summary>
    public void ResetView()
    {
        _zoom = 1;
        _viewCentreLon = null;
        _viewCentreLat = 0;
        OnViewChanged();
    }

    private void ZoomAroundCentre(double factor)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (!IsZoomEnabled || w <= 0 || h <= 0)
            return;

        // The first zoom in from the whole world goes to the home station rather than the equator.
        if (_zoom <= 1 && factor > 1 && GroundStation is { } gs)
        {
            _zoom = Math.Min(MaxZoom, factor);
            _viewCentreLon = NormaliseLongitude(gs.LongitudeDeg);
            _viewCentreLat = ClampViewLatitude(gs.LatitudeDeg);
            OnViewChanged();
            return;
        }

        ZoomAt(new Point(w / 2, h / 2), factor);
    }

    /// <summary>Zooms by <paramref name="factor"/> keeping the place under <paramref name="pos"/> still.</summary>
    private void ZoomAt(Point pos, double factor)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (!IsZoomEnabled || w <= 0 || h <= 0)
            return;

        var newZoom = Math.Clamp(_zoom * factor, 1, MaxZoom);
        if (Math.Abs(newZoom - _zoom) < 1e-6)
            return;
        if (newZoom <= 1.0001)
        {
            ResetView();
            return;
        }

        var (vw, vh, ox, oy) = Viewport(w, h);
        var (lat, lon) = PixelToGeo(pos.X + ox, pos.Y + oy, vw, vh, EffectiveCentreLongitude);
        _zoom = newZoom;
        _viewCentreLon = NormaliseLongitude(lon - (pos.X - w / 2) / (w * _zoom) * 360);
        _viewCentreLat = ClampViewLatitude(lat + (pos.Y - h / 2) / (h * _zoom) * 180);
        OnViewChanged();
    }

    private void PanByPixels(double dx, double dy)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (!IsZoomEnabled || w <= 0 || h <= 0)
            return;

        _viewCentreLon = NormaliseLongitude(EffectiveCentreLongitude - dx / (w * _zoom) * 360);
        _viewCentreLat = ClampViewLatitude(_viewCentreLat + dy / (h * _zoom) * 180);
        OnViewChanged();
    }

    /// <summary>Keeps the visible area inside the map top and bottom.</summary>
    private double ClampViewLatitude(double lat)
    {
        var half = 90 / _zoom;
        return Math.Clamp(lat, -90 + half, 90 - half);
    }

    private static double NormaliseLongitude(double lon)
    {
        lon %= 360;
        if (lon >= 180)
            lon -= 360;
        else if (lon < -180)
            lon += 360;
        return lon;
    }

    private void OnViewChanged()
    {
        _lastRenderedSubpoints.Clear();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private static readonly object SharedMapLock = new();
    private static readonly Dictionary<MapBasemapStyle, Bitmap> SharedMapBitmaps = new();

    private Bitmap? _mapBitmap;
    private MapBasemapStyle _loadedMapStyle;
    private bool _mapLoadFailed;
    private FormattedText? _missingMapText;
    private Color _missingMapTextColor;
    private INotifyCollectionChanged? _trackStatesSource;
    private Size _lastLayoutInvalidationSize;
    private readonly Dictionary<string, (double X, double Y)> _lastRenderedSubpoints = new();
    private long _lastGreylineUtcMinuteTicks = long.MinValue;
    private GreylineGeometryCacheEntry? _greylineGeometryCache;
    private long _lastMoonUtcMinuteTicks = long.MinValue;
    private long _cachedMoonGeometryMinuteTicks = long.MinValue;
    private MoonMapGeometry? _cachedMoonGeometry;
    private MoonFootprintCacheEntry? _moonFootprintCache;
    private readonly FormattedTextCache _moonLabelCache = new();

    private Color _cachedTwilightBaseColor;
    private int _cachedTwilightBandCount;
    private ImmutableArray<SolidColorBrush> _twilightBrushes = ImmutableArray<SolidColorBrush>.Empty;

    private LabelOrderBuffer _labelOrderBuffer = new(64);
    private readonly RenderResourceCache _renderCache = new();
    private readonly FormattedTextCache _labelCache = new();
    private readonly Dictionary<string, FootprintGeometryEntry> _footprintGeometryCache = new();
    private readonly Dictionary<GroundTrackCacheKey, GroundTrackSplitEntry> _groundTrackSplitCache = new();
    
    // Reusable buffers for cache key iteration to avoid ToArray() allocations every render frame
    private string[] _footprintCacheKeysBuffer = new string[32];
    private GroundTrackCacheKey[] _groundTrackCacheKeysBuffer = new GroundTrackCacheKey[32];

    public WorldMapControl()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    static WorldMapControl()
    {
        // TrackStates and MapDisplayUtc are handled in OnPropertyChanged with movement /
        // greyline-minute throttling so the live 4 Hz / 1 Hz path does not force full paints.
        AffectsRender<WorldMapControl>(
            GroundStationProperty,
            FocusedNoradIdProperty,
            ShowFootprintMotionArrowsProperty,
            FootprintFillOpacityPercentProperty,
            FootprintRingOpacityPercentProperty,
            FootprintUseCustomOutlineColourProperty,
            FootprintOutlineColourProperty,
            RemoteStationProperty,
            SoloFocusedSatelliteProperty,
            ShowGreylineOverlayProperty,
            ShowMoonOverlayProperty,
            IsMoonFocusedProperty,
            MoonDxStationProperty,
            MoonDxLabelProperty,
            ShowMultiTrackOverlayProperty,
            MapCentreLongitudeProperty,
            StationMarkersProperty,
            MapBasemapStyleProperty);
    }

    /// <summary>Heard Terminal stations to plot (pass map). Null or empty draws nothing.</summary>
    public IReadOnlyList<MapStationMarker>? StationMarkers
    {
        get => GetValue(StationMarkersProperty);
        set => SetValue(StationMarkersProperty, value);
    }

    public bool ShowFootprintMotionArrows
    {
        get => GetValue(ShowFootprintMotionArrowsProperty);
        set => SetValue(ShowFootprintMotionArrowsProperty, value);
    }

    public int FootprintFillOpacityPercent
    {
        get => GetValue(FootprintFillOpacityPercentProperty);
        set => SetValue(FootprintFillOpacityPercentProperty, value);
    }

    public int FootprintRingOpacityPercent
    {
        get => GetValue(FootprintRingOpacityPercentProperty);
        set => SetValue(FootprintRingOpacityPercentProperty, value);
    }

    public bool FootprintUseCustomOutlineColour
    {
        get => GetValue(FootprintUseCustomOutlineColourProperty);
        set => SetValue(FootprintUseCustomOutlineColourProperty, value);
    }

    public string? FootprintOutlineColour
    {
        get => GetValue(FootprintOutlineColourProperty);
        set => SetValue(FootprintOutlineColourProperty, value);
    }

    private const double HitRadiusPx = 16;

    public IReadOnlyList<SatelliteTrackState>? TrackStates
    {
        get => GetValue(TrackStatesProperty);
        set => SetValue(TrackStatesProperty, value);
    }

    public GroundStation? GroundStation
    {
        get => GetValue(GroundStationProperty);
        set => SetValue(GroundStationProperty, value);
    }

    public string? FocusedNoradId
    {
        get => GetValue(FocusedNoradIdProperty);
        set => SetValue(FocusedNoradIdProperty, value);
    }

    public GeoCoordinate? RemoteStation
    {
        get => GetValue(RemoteStationProperty);
        set => SetValue(RemoteStationProperty, value);
    }

    public bool SoloFocusedSatellite
    {
        get => GetValue(SoloFocusedSatelliteProperty);
        set => SetValue(SoloFocusedSatelliteProperty, value);
    }

    public bool ShowGreylineOverlay
    {
        get => GetValue(ShowGreylineOverlayProperty);
        set => SetValue(ShowGreylineOverlayProperty, value);
    }

    public bool ShowMoonOverlay
    {
        get => GetValue(ShowMoonOverlayProperty);
        set => SetValue(ShowMoonOverlayProperty, value);
    }

    public bool IsMoonFocused
    {
        get => GetValue(IsMoonFocusedProperty);
        set => SetValue(IsMoonFocusedProperty, value);
    }

    public GeoCoordinate? MoonDxStation
    {
        get => GetValue(MoonDxStationProperty);
        set => SetValue(MoonDxStationProperty, value);
    }

    public string? MoonDxLabel
    {
        get => GetValue(MoonDxLabelProperty);
        set => SetValue(MoonDxLabelProperty, value);
    }

    public bool ShowMultiTrackOverlay
    {
        get => GetValue(ShowMultiTrackOverlayProperty);
        set => SetValue(ShowMultiTrackOverlayProperty, value);
    }

    public DateTime MapDisplayUtc
    {
        get => GetValue(MapDisplayUtcProperty);
        set => SetValue(MapDisplayUtcProperty, value);
    }

    /// <summary>Longitude at mid-map (0 = Greenwich). Seam stays at the viewport edges.</summary>
    public double MapCentreLongitude
    {
        get => GetValue(MapCentreLongitudeProperty);
        set => SetValue(MapCentreLongitudeProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LayoutUpdated += OnLayoutUpdatedForRender;
        if (Application.Current is not null)
            Application.Current.ActualThemeVariantChanged += OnThemeChangedClearCache;
        Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdatedForRender;
        if (Application.Current is not null)
            Application.Current.ActualThemeVariantChanged -= OnThemeChangedClearCache;
        UnsubscribeTrackStatesSource();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TrackStatesProperty)
        {
            BindTrackStatesSource(change.NewValue);
            if (ShouldRenderForTrackStates())
                InvalidateVisual();
        }
        else if (change.Property == MapDisplayUtcProperty)
        {
            if (ShouldRenderForMapDisplayUtc())
                InvalidateVisual();
        }
        else if (change.Property == MapCentreLongitudeProperty)
        {
            _footprintGeometryCache.Clear();
            _groundTrackSplitCache.Clear();
            _greylineGeometryCache = null;
            _moonFootprintCache = null;
            _lastRenderedSubpoints.Clear();
        }
        else if (change.Property == StationMarkersProperty)
        {
            if (StationMarkers is not { Count: > 0 } || _stationLabelCache.Count > 128)
                _stationLabelCache.Clear();
        }
        else if (change.Property == IsZoomEnabledProperty && !change.GetNewValue<bool>())
        {
            ResetView();
        }
        else if (change.Property == MapBasemapStyleProperty)
        {
            _mapBitmap = null;
            _mapLoadFailed = false;
            _missingMapText = null;
        }
        else if (change.Property == ShowMoonOverlayProperty && !change.GetNewValue<bool>())
        {
            if (StationMarkers is not { Count: > 0 })
                ToolTip.SetTip(this, null);
        }

        if (change.Property == TrackStatesProperty || change.Property == FocusedNoradIdProperty)
            TrackingPlotAccessibility.UpdateName(
                this,
                LocalizationService.Instance.Get("Main.WorldMap"),
                TrackStates,
                FocusedNoradId);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            _lastRenderedSubpoints.Clear();
            InvalidateVisual();
        }
    }

    private void BindTrackStatesSource(object? value)
    {
        UnsubscribeTrackStatesSource();
        _trackStatesSource = value as INotifyCollectionChanged;
        if (_trackStatesSource is not null)
            _trackStatesSource.CollectionChanged += OnTrackStatesSourceChanged;
        // Do not clear render/label caches here: LiveStates is a new array every 250 ms and
        // brushes/FormattedText remain valid across snapshot identity changes.
    }

    private void UnsubscribeTrackStatesSource()
    {
        if (_trackStatesSource is null)
            return;

        _trackStatesSource.CollectionChanged -= OnTrackStatesSourceChanged;
        _trackStatesSource = null;
    }

    private void OnTrackStatesSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (ShouldRenderForTrackStates())
            InvalidateVisual();
    }

    private void OnThemeChangedClearCache(object? sender, EventArgs e)
    {
        _renderCache.Clear();
        _labelCache.Clear();
        _stationLabelCache.Clear();
        _moonLabelCache.Clear();
        _missingMapText = null;
        _lastRenderedSubpoints.Clear();
        _lastGreylineUtcMinuteTicks = long.MinValue;
        _lastMoonUtcMinuteTicks = long.MinValue;
    }

    private void OnLayoutUpdatedForRender(object? sender, EventArgs e)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0)
            return;

        if (Math.Abs(w - _lastLayoutInvalidationSize.Width) < 0.5
            && Math.Abs(h - _lastLayoutInvalidationSize.Height) < 0.5)
            return;

        _lastLayoutInvalidationSize = new Size(w, h);
        _lastRenderedSubpoints.Clear();
        InvalidateVisual();
    }

    private bool ShouldRenderForTrackStates()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return true;

        var (w, h, _, _) = Viewport(Bounds.Width, Bounds.Height);
        return HasMovedBeyondThreshold(
            TrackStates,
            _lastRenderedSubpoints,
            w,
            h,
            EffectiveCentreLongitude);
    }

    private bool ShouldRenderForMapDisplayUtc()
    {
        if (!ShowGreylineOverlay && !ShowMoonOverlay)
            return false;

        var minuteTicks = FloorToUtcMinuteTicks(MapDisplayUtc);
        if (ShowGreylineOverlay && minuteTicks != _lastGreylineUtcMinuteTicks)
            return true;

        return ShowMoonOverlay && minuteTicks != _lastMoonUtcMinuteTicks;
    }

    /// <summary>
    /// Returns true when any satellite subpoint moved ≥ 1 px, a satellite appeared/disappeared,
    /// or the previous cache was empty and states are non-empty.
    /// </summary>
    internal static bool HasMovedBeyondThreshold(
        IReadOnlyList<SatelliteTrackState>? states,
        Dictionary<string, (double X, double Y)> previousPositions,
        double width,
        double height,
        double centreLongitudeDeg,
        double thresholdPxSquared = 1.0)
    {
        if (states is null || states.Count == 0)
            return previousPositions.Count > 0;

        if (width <= 0 || height <= 0)
            return true;

        var count = 0;
        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            var (x, y) = EquirectangularProjection.GeoToPixel(
                state.Subpoint.LatitudeDeg,
                state.Subpoint.LongitudeDeg,
                width,
                height,
                centreLongitudeDeg);
            count++;

            if (previousPositions.TryGetValue(state.NoradId, out var prev))
            {
                var dx = x - prev.X;
                var dy = y - prev.Y;
                if (dx * dx + dy * dy >= thresholdPxSquared)
                    return true;
            }
            else
            {
                return true;
            }
        }

        return previousPositions.Count != count;
    }

    internal static long FloorToUtcMinuteTicks(DateTime utc)
    {
        var floored = new DateTime(
            utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, DateTimeKind.Utc);
        return floored.Ticks;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pos = e.GetPosition(this);
        var (vp, vw, vh) = ToVirtual(pos);
        if (HitTestStation(vp, vw, vh) is { } station)
        {
            StationMarkerClicked?.Invoke(this, station.Call);
            return;
        }

        // A satellite under the Moon keeps its click, so the Moon only takes clicks that no satellite claims.
        var hit = HitTestSatellite(vp, vw, vh);
        if (hit is not null)
        {
            FocusedNoradId = hit;
        }
        else if (HitTestMoon(vp, vw, vh))
        {
            MoonMarkerClicked?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (IsZoomEnabled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragStart = pos;
            _dragLast = pos;
            _dragging = false;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        if (_dragStart is { } start)
        {
            if (!_dragging && (Math.Abs(pos.X - start.X) > DragThresholdPx || Math.Abs(pos.Y - start.Y) > DragThresholdPx))
            {
                _dragging = true;
                e.Pointer.Capture(this);
                Cursor = new Cursor(StandardCursorType.SizeAll);
                ToolTip.SetTip(this, null);
            }

            if (_dragging)
            {
                PanByPixels(pos.X - _dragLast.X, pos.Y - _dragLast.Y);
                _dragLast = pos;
                return;
            }
        }

        var hasStations = StationMarkers is { Count: > 0 };
        if (!hasStations && !ShowMoonOverlay)
            return;
        var (vp, vw, vh) = ToVirtual(pos);
        var station = hasStations ? HitTestStation(vp, vw, vh) : null;
        string? tip = station?.ToolTipText;
        if (tip is null && ShowMoonOverlay && HitTestMoon(vp, vw, vh))
            tip = LocalizationService.Instance.Get("Map.Moon.MarkerToolTip");
        if (!Equals(ToolTip.GetTip(this), tip))
            ToolTip.SetTip(this, tip);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging)
            e.Pointer.Capture(null);
        EndDrag();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!IsZoomEnabled || e.Delta.Y == 0)
            return;
        ZoomAt(e.GetPosition(this), Math.Pow(WheelZoomStep, e.Delta.Y));
        e.Handled = true;
    }

    private void EndDrag()
    {
        if (_dragging)
            Cursor = new Cursor(StandardCursorType.Hand);
        _dragStart = null;
        _dragging = false;
    }

    /// <summary>+ and − zoom, 0 shows the whole world, Shift with the arrow keys pans.</summary>
    private bool HandleZoomKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                ZoomIn();
                return true;
            case Key.OemMinus or Key.Subtract:
                ZoomOut();
                return true;
            case Key.D0 or Key.NumPad0:
                ResetView();
                return true;
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            return false;

        var stepX = Bounds.Width * KeyPanFraction;
        var stepY = Bounds.Height * KeyPanFraction;
        switch (e.Key)
        {
            case Key.Left:
                PanByPixels(stepX, 0);
                return true;
            case Key.Right:
                PanByPixels(-stepX, 0);
                return true;
            case Key.Up:
                PanByPixels(0, stepY);
                return true;
            case Key.Down:
                PanByPixels(0, -stepY);
                return true;
            default:
                return false;
        }
    }

    private MapStationMarker? HitTestStation(Point pos, double w, double h)
    {
        var markers = StationMarkers;
        if (markers is not { Count: > 0 } || w <= 0 || h <= 0)
            return null;

        MapStationMarker? best = null;
        var bestDist = double.MaxValue;
        foreach (var m in markers)
        {
            var (mx, my) = EquirectangularProjection.GeoToPixel(m.Latitude, m.Longitude, w, h, EffectiveCentreLongitude);
            foreach (var xOffset in GetSubpointWrapOffsets(mx, w))
            {
                var dx = pos.X - (mx + xOffset);
                var dy = pos.Y - my;
                var dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist <= StationHitRadiusPx && dist < bestDist)
                {
                    bestDist = dist;
                    best = m;
                }
            }
        }

        return best;
    }

    private void DrawStationMarkers(DrawingContext context, double w, double h, double centreLon, UiPalette palette)
    {
        var markers = StationMarkers;
        if (markers is not { Count: > 0 })
            return;

        // Oldest first so the most recently heard stations end up on top.
        for (var i = markers.Count - 1; i >= 0; i--)
        {
            var m = markers[i];
            var (mx, my) = EquirectangularProjection.GeoToPixel(m.Latitude, m.Longitude, w, h, centreLon);
            foreach (var xOffset in GetSubpointWrapOffsets(mx, w))
            {
                var x = mx + xOffset;
                var drewSymbol = m.SymbolTable is { } table && m.SymbolCode is { } code
                    && AprsSymbolAtlas.Draw(context, table, code, x, my, StationSymbolSize, m.IsFaded);
                if (!drewSymbol)
                    PlotMarkerDrawing.DrawHeardStationMarker(context, x, my, m.IsFaded, _renderCache);
                else if (m.IsFaded)
                {
                    context.DrawEllipse(
                        null,
                        _renderCache.GetDashedPen(Colors.White, 1.5),
                        new Rect(x - StationSymbolSize / 2, my - StationSymbolSize / 2, StationSymbolSize, StationSymbolSize));
                }
            }
        }

        _stationLabelCache.GetLabelBrush(palette);
        var background = _stationLabelCache.GetBackgroundBrush(palette);
        for (var i = markers.Count - 1; i >= 0; i--)
        {
            var m = markers[i];
            var text = _stationLabelCache.Get(m.Call, StationLabelFontSize, palette);
            var (mx, my) = EquirectangularProjection.GeoToPixel(m.Latitude, m.Longitude, w, h, centreLon);
            foreach (var xOffset in GetSubpointWrapOffsets(mx, w))
            {
                var labelGap = m.SymbolTable is not null && m.SymbolCode is not null ? 16 : 8;
                var bg = new Rect(mx + xOffset + labelGap, my - text.Height / 2 - 2, text.Width + 8, text.Height + 4);
                context.FillRectangle(background, bg);
                context.DrawText(text, new Point(bg.X + 4, bg.Y + 2));
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (IsZoomEnabled && HandleZoomKey(e))
        {
            e.Handled = true;
            return;
        }

        if (TrackStates is not { Count: > 0 })
            return;

        if (e.Key is Key.Enter or Key.Space)
        {
            FocusedNoradId ??= TrackStates[0].NoradId;
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Left or Key.Up)
        {
            FocusedNoradId = TrackingPlotAccessibility.CycleFocusedNoradId(
                TrackStates, FocusedNoradId, -1);
            e.Handled = true;
        }
        else if (e.Key is Key.Right or Key.Down)
        {
            FocusedNoradId = TrackingPlotAccessibility.CycleFocusedNoradId(
                TrackStates, FocusedNoradId, 1);
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var (vw, vh, ox, oy) = Viewport(bounds.Width, bounds.Height);
        using (context.PushClip(new Rect(bounds.Size)))
        using (context.PushTransform(Matrix.CreateTranslation(-ox, -oy)))
        {
            RenderMapContent(context, vw, vh, EffectiveCentreLongitude);
        }
    }

    private void RenderMapContent(DrawingContext context, double w, double h, double centreLon)
    {
        var palette = UiPaletteResolver.Current;
        EnsureMapLoaded();

        if (_mapBitmap is not null)
        {
            DrawBasemap(context, _mapBitmap, w, h, centreLon);
        }
        else
        {
            context.FillRectangle(_renderCache.GetBrush(palette.MapFallbackBackground), new Rect(0, 0, w, h));
            if (_missingMapText is null || _missingMapTextColor != palette.MapLabelForeground)
            {
                _missingMapTextColor = palette.MapLabelForeground;
                _missingMapText = new FormattedText(
                    $"{MapBasemapAssets.FileNameFor(MapBasemapStyle)} not found in Assets/Maps",
                    System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Inter"),
                    14,
                    _renderCache.GetBrush(palette.MapLabelForeground));
            }

            context.DrawText(_missingMapText, new Point(12, 12));
        }

        // Layer order: base map → greyline → Moon footprint → tracks/footprints/markers → labels.
        if (ShowGreylineOverlay)
            DrawGreylineOverlay(context, MapDisplayUtc, w, h, palette, centreLon);

        var moonGeometry = ShowMoonOverlay ? GetCachedMoonGeometry(MapDisplayUtc) : null;
        if (moonGeometry is not null)
            DrawMoonFootprint(context, moonGeometry, w, h, centreLon, palette);

        if (GroundStation is { } gs)
        {
            var (gx, gy) = EquirectangularProjection.GeoToPixel(
                gs.LatitudeDeg, gs.LongitudeDeg, w, h, centreLon);
            DrawGroundStationDot(context, gx, gy, palette);
        }

        if (RemoteStation is { } remote)
        {
            var (rx, ry) = EquirectangularProjection.GeoToPixel(
                remote.LatitudeDeg, remote.LongitudeDeg, w, h, centreLon);
            foreach (var xOffset in GetSubpointWrapOffsets(rx, w))
                PlotMarkerDrawing.DrawRemoteStationMarker(context, rx + xOffset, ry, _renderCache);
        }

        if (ShowMoonOverlay && MoonDxStation is { HasFinitePosition: true } moonDx)
        {
            var (dxX, dxY) = EquirectangularProjection.GeoToPixel(
                moonDx.LatitudeDeg, moonDx.LongitudeDeg, w, h, centreLon);
            foreach (var xOffset in GetSubpointWrapOffsets(dxX, w))
                PlotMarkerDrawing.DrawRemoteStationMarker(context, dxX + xOffset, dxY, _renderCache);
        }

        var states = TrackStates;
        if (states is null)
        {
            if (moonGeometry is not null)
            {
                DrawMoonMarker(context, moonGeometry, w, h, centreLon, palette);
                DrawMoonLabel(context, moonGeometry, w, h, centreLon, palette);
            }

            if (ShowMoonOverlay && MoonDxStation is { HasFinitePosition: true } moonDxOnly)
                DrawMoonDxLabel(context, moonDxOnly, w, h, centreLon, palette);

            DrawStationMarkers(context, w, h, centreLon, palette);
            _lastRenderedSubpoints.Clear();
            if (ShowGreylineOverlay)
                _lastGreylineUtcMinuteTicks = FloorToUtcMinuteTicks(MapDisplayUtc);
            if (ShowMoonOverlay)
                _lastMoonUtcMinuteTicks = FloorToUtcMinuteTicks(MapDisplayUtc);
            return;
        }

        // Evict stale footprint cache entries
        if (_footprintGeometryCache.Count > 0)
        {
            // Use reusable buffer instead of allocating new array every render frame
            var keyCount = _footprintGeometryCache.Count;
            if (_footprintCacheKeysBuffer.Length < keyCount)
                Array.Resize(ref _footprintCacheKeysBuffer, Math.Max(keyCount, _footprintCacheKeysBuffer.Length * 2));
            
            _footprintGeometryCache.Keys.CopyTo(_footprintCacheKeysBuffer, 0);
            
            for (var ki = 0; ki < keyCount; ki++)
            {
                var key = _footprintCacheKeysBuffer[ki];
                var found = false;
                for (var i = 0; i < states.Count; i++)
                {
                    if (states[i].NoradId == key)
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                    _footprintGeometryCache.Remove(key);
            }
            
            // Clear unused buffer slots to avoid retaining stale key references
            for (var ki = keyCount; ki < _footprintCacheKeysBuffer.Length; ki++)
                _footprintCacheKeysBuffer[ki] = null!;
        }

        // Evict stale ground track split cache entries
        if (_groundTrackSplitCache.Count > 0)
        {
            // Use reusable buffer instead of allocating new array every render frame
            var keyCount = _groundTrackSplitCache.Count;
            if (_groundTrackCacheKeysBuffer.Length < keyCount)
                Array.Resize(ref _groundTrackCacheKeysBuffer, Math.Max(keyCount, _groundTrackCacheKeysBuffer.Length * 2));
            
            _groundTrackSplitCache.Keys.CopyTo(_groundTrackCacheKeysBuffer, 0);
            
            for (var ki = 0; ki < keyCount; ki++)
            {
                var key = _groundTrackCacheKeysBuffer[ki];
                var found = false;
                for (var i = 0; i < states.Count; i++)
                {
                    if (states[i].NoradId == key.NoradId)
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                    _groundTrackSplitCache.Remove(key);
            }
            
            // Clear unused buffer slots to avoid retaining stale key references
            for (var ki = keyCount; ki < _groundTrackCacheKeysBuffer.Length; ki++)
                _groundTrackCacheKeysBuffer[ki] = default;
        }

        // Pass 1: tracks, footprints, and subpoints (no labels yet).
        // Sub-pass 1a: Next-orbit ground track for focused satellite (faded, behind current track)
        if (ShowMultiTrackOverlay)
        {
            for (var i = 0; i < states.Count; i++)
            {
                var state = states[i];
                if (state.NoradId != FocusedNoradId)
                    continue;
                if (state.NextOrbitGroundTrack.Count < 2)
                    continue;

                DrawCachedGroundTrack(
                    context,
                    new GroundTrackCacheKey(state.NoradId, IsNextOrbit: true),
                    state.NextOrbitGroundTrack,
                    w,
                    h,
                    centreLon,
                    palette.MapNextOrbitGroundTrackStroke,
                    1);
            }
        }

        // Sub-pass 1b: Focused ground track (on top), footprints, and subpoints.
        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            if (!TrackingPlotAccessibility.IsPlotSatelliteVisible(SoloFocusedSatellite, FocusedNoradId, state.NoradId))
                continue;

            if (!state.Subpoint.HasFinitePosition)
                continue;

            try
            {
                var color = PlotColors.ForIndex(state.PaletteIndex);
                var isFocused = state.NoradId == FocusedNoradId;

                if (isFocused)
                {
                    DrawCachedGroundTrack(
                        context,
                        new GroundTrackCacheKey(state.NoradId, IsNextOrbit: false),
                        state.GroundTrack,
                        w,
                        h,
                        centreLon,
                        palette.MapGroundTrackStroke,
                        2,
                        palette.MapGroundTrackOutline);
                }

                var (sx, sy) = EquirectangularProjection.GeoToPixel(
                    state.Subpoint.LatitudeDeg, state.Subpoint.LongitudeDeg, w, h, centreLon);

                if (state.Footprint.Count >= 3)
                {
                    var fill = FootprintFillColour(color, FootprintFillOpacityPercent);
                    var stroke = FootprintStrokeColour(
                        color,
                        FootprintRingOpacityPercent,
                        FootprintUseCustomOutlineColour,
                        FootprintOutlineColour);
                    DrawFootprint(
                        context,
                        state.NoradId,
                        state.Footprint,
                        state.Subpoint,
                        state.FootprintRadiusDeg,
                        w,
                        h,
                        centreLon,
                        fill,
                        stroke,
                        2);

                    var heading = MotionArrowHeadingDeg(state);
                    if (heading is { } headingDeg)
                    {
                        foreach (var xOffset in GetSubpointWrapOffsets(sx, w))
                        {
                            PlotMarkerDrawing.DrawFootprintMotionArrow(
                                context,
                                state.Subpoint,
                                headingDeg,
                                state.FootprintRadiusDeg,
                                sx + xOffset,
                                sy,
                                w,
                                h,
                                centreLon,
                                color,
                                isFocused,
                                _renderCache);
                        }
                    }
                }

                foreach (var xOffset in GetSubpointWrapOffsets(sx, w))
                {
                    PlotMarkerDrawing.DrawSatelliteMarker(
                        context, sx + xOffset, sy, color, isFocused, _renderCache);
                }
            }
            catch (Exception)
            {
                // One unusable satellite must not discard the map frame.
            }
        }

        if (moonGeometry is not null)
            DrawMoonMarker(context, moonGeometry, w, h, centreLon, palette);

        DrawStationMarkers(context, w, h, centreLon, palette);

        // Pass 2: labels on top (Moon label, then non-focused satellites, then focused last).
        // Use the same subpoint projection and map-wrap copies as the markers in pass 1.
        if (moonGeometry is not null)
            DrawMoonLabel(context, moonGeometry, w, h, centreLon, palette);

        if (ShowMoonOverlay && MoonDxStation is { HasFinitePosition: true } moonDxPass2)
            DrawMoonDxLabel(context, moonDxPass2, w, h, centreLon, palette);

        _labelOrderBuffer.Build(states, FocusedNoradId, SoloFocusedSatellite);

        foreach (var i in _labelOrderBuffer.Indices)
        {
            if ((uint)i >= (uint)states.Count)
                continue;

            var state = states[i];
            if (!state.Subpoint.HasFinitePosition)
                continue;

            try
            {
                var isFocused = string.Equals(state.NoradId, FocusedNoradId, StringComparison.Ordinal);
                var (sx, sy) = EquirectangularProjection.GeoToPixel(
                    state.Subpoint.LatitudeDeg, state.Subpoint.LongitudeDeg, w, h, centreLon);
                var labelBelow = IsNorthboundHeadingDeg(MotionArrowHeadingDeg(state));

                foreach (var xOffset in GetSubpointWrapOffsets(sx, w))
                {
                    DrawSatelliteLabel(
                        context,
                        state.Name,
                        sx + xOffset,
                        sy,
                        palette,
                        isFocused ? 12 : 11,
                        labelBelow);
                }
            }
            catch (Exception)
            {
                // One unusable satellite must not discard the map frame.
            }
        }

        _labelCache.Evict(states);

        // Update subpoint cache after a full paint so the 1 px throttle can skip quiet ticks.
        _lastRenderedSubpoints.Clear();
        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            var (sx, sy) = EquirectangularProjection.GeoToPixel(
                state.Subpoint.LatitudeDeg, state.Subpoint.LongitudeDeg, w, h, centreLon);
            _lastRenderedSubpoints[state.NoradId] = (sx, sy);
        }

        if (ShowGreylineOverlay)
            _lastGreylineUtcMinuteTicks = FloorToUtcMinuteTicks(MapDisplayUtc);
        if (ShowMoonOverlay)
            _lastMoonUtcMinuteTicks = FloorToUtcMinuteTicks(MapDisplayUtc);
    }

    private string? HitTestSatellite(Point pos, double w, double h)
    {
        var states = TrackStates;
        if (states is null || w <= 0 || h <= 0)
            return null;

        var centreLon = EffectiveCentreLongitude;
        var palette = UiPaletteResolver.Current;

        // Labels are painted on top, and the focused label is painted last.
        var focusedLabel = HitTestLabel(states, pos, w, h, centreLon, palette, focusedOnly: true);
        if (focusedLabel is not null)
            return focusedLabel;

        var label = HitTestLabel(states, pos, w, h, centreLon, palette, focusedOnly: false);
        if (label is not null)
            return label;

        var marker = HitTestMarker(states, pos, w, h, centreLon);
        if (marker is not null)
            return marker;

        var (clickLat, clickLon) = PixelToGeo(pos.X, pos.Y, w, h, centreLon);
        var footprintHits = new List<(string NoradId, double RadiusDeg, double AngularDistanceDeg)>();
        foreach (var state in states)
        {
            if (!TrackingPlotAccessibility.IsPlotSatelliteVisible(SoloFocusedSatellite, FocusedNoradId, state.NoradId))
                continue;

            if (state.Footprint.Count < 3)
                continue;

            var radiusDeg = state.FootprintRadiusDeg > 0
                ? state.FootprintRadiusDeg
                : FootprintGeometry.EstimateRingRadiusDeg(state.Subpoint, state.Footprint);
            if (radiusDeg <= 0)
                continue;

            var angular = SphericalGeo.AngularDistanceDeg(
                clickLat,
                clickLon,
                state.Subpoint.LatitudeDeg,
                state.Subpoint.LongitudeDeg);
            footprintHits.Add((state.NoradId, radiusDeg, angular));
        }

        return ChooseSmallestFootprintHit(footprintHits);
    }

    private string? HitTestLabel(
        IReadOnlyList<SatelliteTrackState> states,
        Point pos,
        double w,
        double h,
        double centreLon,
        UiPalette palette,
        bool focusedOnly)
    {
        string? bestId = null;
        var bestDist = double.MaxValue;

        foreach (var state in states)
        {
            var isFocused = string.Equals(state.NoradId, FocusedNoradId, StringComparison.Ordinal);
            if (focusedOnly)
            {
                if (!isFocused)
                    continue;
            }
            else if (isFocused)
            {
                continue;
            }

            if (!TrackingPlotAccessibility.IsPlotSatelliteVisible(SoloFocusedSatellite, FocusedNoradId, state.NoradId))
                continue;

            if (string.IsNullOrEmpty(state.Name))
                continue;

            var text = _labelCache.Get(state.Name, isFocused ? 12 : 11, palette);
            var (sx, sy) = EquirectangularProjection.GeoToPixel(
                state.Subpoint.LatitudeDeg, state.Subpoint.LongitudeDeg, w, h, centreLon);
            var labelBelow = IsNorthboundHeadingDeg(MotionArrowHeadingDeg(state));

            foreach (var xOffset in GetSubpointWrapOffsets(sx, w))
            {
                var bounds = SatelliteLabelBounds(sx + xOffset, sy, text.Width, text.Height, labelBelow);
                if (!bounds.Contains(pos))
                    continue;

                var dx = pos.X - bounds.Center.X;
                var dy = pos.Y - bounds.Center.Y;
                var dist = dx * dx + dy * dy;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestId = state.NoradId;
                }
            }
        }

        return bestId;
    }

    private string? HitTestMarker(
        IReadOnlyList<SatelliteTrackState> states,
        Point pos,
        double w,
        double h,
        double centreLon)
    {
        string? bestId = null;
        var bestDist = double.MaxValue;

        foreach (var state in states)
        {
            if (!TrackingPlotAccessibility.IsPlotSatelliteVisible(SoloFocusedSatellite, FocusedNoradId, state.NoradId))
                continue;

            var (sx, sy) = EquirectangularProjection.GeoToPixel(
                state.Subpoint.LatitudeDeg, state.Subpoint.LongitudeDeg, w, h, centreLon);

            foreach (var xOffset in GetSubpointWrapOffsets(sx, w))
            {
                var dx = sx + xOffset;
                if (dx < -WrapEdgeMarginPx || dx > w + WrapEdgeMarginPx)
                    continue;

                var dist = Math.Sqrt(Math.Pow(pos.X - dx, 2) + Math.Pow(pos.Y - sy, 2));
                if (dist <= HitRadiusPx && dist < bestDist)
                {
                    bestDist = dist;
                    bestId = state.NoradId;
                }
            }
        }

        return bestId;
    }

    /// <summary>
    /// Heading used for the footprint motion arrow, or null when no arrow is drawn for this
    /// satellite. Shared by the arrow, the label placement and label hit-testing so they agree.
    /// </summary>
    private double? MotionArrowHeadingDeg(SatelliteTrackState state)
    {
        if (!ShowFootprintMotionArrows || state.Footprint.Count < 3)
            return null;

        return state.MotionHeadingDeg
            ?? GroundTrackHeading.EstimateHeadingDeg(state.Subpoint, state.GroundTrack);
    }

    /// <summary>
    /// True when a heading points into the top half of the screen (any northward component), so a
    /// name drawn above the subpoint would cover the motion arrow and should go below instead.
    /// Expects a heading in [0, 360) degrees clockwise from north, as produced by
    /// <see cref="SphericalGeo.InitialBearingDeg"/>.
    /// </summary>
    internal static bool IsNorthboundHeadingDeg(double? headingDeg) =>
        headingDeg is { } heading && (heading < 90.0 || heading > 270.0);

    /// <summary>
    /// Screen rectangle of the name drawn at a subpoint, including its padding. The label sits
    /// above the subpoint, or below it when <paramref name="below"/> is set (northbound satellites).
    /// </summary>
    internal static Rect SatelliteLabelBounds(
        double anchorX, double anchorY, double textWidth, double textHeight, bool below = false)
    {
        var tx = anchorX - textWidth / 2;
        var ty = below ? anchorY + 8 : anchorY - textHeight - 8;
        return new Rect(tx - 4, ty - 2, textWidth + 8, textHeight + 4);
    }

    internal static (double LatitudeDeg, double LongitudeDeg) PixelToGeo(
        double x,
        double y,
        double width,
        double height,
        double centerLongitudeDeg)
    {
        var lon = x / width * 360.0 - 180.0 + centerLongitudeDeg;
        var lat = 90.0 - y / height * 180.0;
        return (Math.Clamp(lat, -90, 90), lon);
    }

    /// <summary>
    /// When several footprints contain the click, the smallest one is the satellite the operator aimed at.
    /// </summary>
    internal static string? ChooseSmallestFootprintHit(
        IReadOnlyList<(string NoradId, double RadiusDeg, double AngularDistanceDeg)> hits)
    {
        string? bestId = null;
        var bestRadius = double.MaxValue;
        var bestDist = double.MaxValue;

        foreach (var hit in hits)
        {
            if (hit.RadiusDeg <= 0 || hit.AngularDistanceDeg > hit.RadiusDeg)
                continue;

            var closerRadius = hit.RadiusDeg < bestRadius - 1e-6;
            var sameRadiusCloser = Math.Abs(hit.RadiusDeg - bestRadius) <= 1e-6
                && hit.AngularDistanceDeg < bestDist;
            if (!closerRadius && !sameRadiusCloser)
                continue;

            bestId = hit.NoradId;
            bestRadius = hit.RadiusDeg;
            bestDist = hit.AngularDistanceDeg;
        }

        return bestId;
    }

    private void EnsureMapLoaded()
    {
        var style = MapBasemapAssets.Normalise(MapBasemapStyle);
        if (_mapBitmap is not null && _loadedMapStyle == style && !_mapLoadFailed)
            return;

        lock (SharedMapLock)
        {
            if (SharedMapBitmaps.TryGetValue(style, out var shared))
            {
                _mapBitmap = shared;
                _loadedMapStyle = style;
                _mapLoadFailed = false;
                return;
            }

            try
            {
                var uri = new Uri(MapBasemapAssets.UriFor(style));
                using var stream = AssetLoader.Open(uri);
                var bitmap = Bitmap.DecodeToWidth(stream, MapDecodeMaxWidth);
                SharedMapBitmaps[style] = bitmap;
                _mapBitmap = bitmap;
                _loadedMapStyle = style;
                _mapLoadFailed = false;
            }
            catch
            {
                // map asset missing or headless test environment without AssetLoader
                _mapBitmap = null;
                _mapLoadFailed = true;
            }
        }
    }

    /// <summary>
    /// Draws the equirectangular basemap, optionally scrolled so
    /// <paramref name="centerLongitudeDeg"/> sits at mid-width.
    /// Uses a source-split (not two full overlapping copies) so the wrap join
    /// does not leave a hairline vertical seam.
    /// </summary>
    private static void DrawBasemap(
        DrawingContext context,
        Bitmap mapBitmap,
        double w,
        double h,
        double centerLongitudeDeg)
    {
        var srcW = (double)mapBitmap.PixelSize.Width;
        var srcH = (double)mapBitmap.PixelSize.Height;
        var fullSrc = new Rect(0, 0, srcW, srcH);
        var offset = EquirectangularProjection.BasemapScrollOffsetPx(centerLongitudeDeg, w);

        if (offset <= 0.5 || offset >= w - 0.5)
        {
            context.DrawImage(mapBitmap, fullSrc, new Rect(0, 0, w, h));
            return;
        }

        // Snap the join to whole destination pixels; left + right widths must equal w.
        var rightDestW = Math.Clamp(Math.Round(offset), 1, w - 1);
        var leftDestW = w - rightDestW;
        var splitSrcX = rightDestW / w * srcW;

        // Left of viewport: source from centre seam → right edge of image
        context.DrawImage(
            mapBitmap,
            new Rect(splitSrcX, 0, srcW - splitSrcX, srcH),
            new Rect(0, 0, leftDestW, h));
        // Right of viewport: source from left edge → centre seam
        context.DrawImage(
            mapBitmap,
            new Rect(0, 0, splitSrcX, srcH),
            new Rect(leftDestW, 0, rightDestW, h));
    }

    /// <summary>
    /// Footprints are projected in a local plane at the subpoint; duplicate when the subpoint
    /// or projected ring reaches the map edge, but not for polar caps that already span the width.
    /// </summary>
    internal static WrapOffsetBuffer GetFootprintWrapOffsets(
        GeoCoordinate subpoint,
        IReadOnlyList<GeoCoordinate> footprintRing,
        IReadOnlyList<(double X, double Y)> pixels,
        double footprintRadiusDeg,
        double w,
        double h,
        double centerLongitudeDeg)
    {
        var offsets = new WrapOffsetBuffer();
        var minX = double.MaxValue;
        var maxX = double.MinValue;
        for (var i = 0; i < pixels.Count; i++)
        {
            var x = pixels[i].X;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
        }

        var span = maxX - minX;
        var isPolarCap = FootprintGeometry.ContainsNorthPole(subpoint, footprintRadiusDeg)
            || FootprintGeometry.ContainsSouthPole(subpoint, footprintRadiusDeg);

        if (isPolarCap || span > w * 0.75)
        {
            offsets.Add(0);
            return offsets;
        }

        offsets.Add(0);

        var (sx, _) = EquirectangularProjection.GeoToPixel(
            subpoint.LatitudeDeg, subpoint.LongitudeDeg, w, h, centerLongitudeDeg);
        foreach (var offset in GetSubpointWrapOffsets(sx, w))
            offsets.AddUnique(offset);

        var allowPixelWrap = span < w * 0.85
            || EquirectangularProjection.CrossesAntimeridian(footprintRing);

        if (allowPixelWrap)
        {
            if (minX < WrapEdgeMarginPx)
                offsets.AddUnique(w);
            if (maxX > w - WrapEdgeMarginPx)
                offsets.AddUnique(-w);
        }

        return offsets;
    }

    /// <summary>
    /// Subpoints and labels use a single lon→x projection; near the map edges duplicate them
    /// with the same ±width offsets as footprints so they stay aligned with the visible wrap.
    /// </summary>
    internal static WrapOffsetBuffer GetSubpointWrapOffsets(double sx, double w)
    {
        var offsets = new WrapOffsetBuffer();
        offsets.Add(0);

        if (sx < WrapEdgeMarginPx)
            offsets.Add(w);

        if (sx > w - WrapEdgeMarginPx)
            offsets.Add(-w);

        return offsets;
    }

    internal static Color FootprintFillColour(Color satellite, int fillOpacityPercent)
    {
        var (a, r, g, b) = FootprintAppearance.FillColour(
            satellite.R, satellite.G, satellite.B, fillOpacityPercent);
        return Color.FromArgb(a, r, g, b);
    }

    internal static Color FootprintStrokeColour(
        Color satellite,
        int ringOpacityPercent,
        bool useCustomOutlineColour,
        string? customOutlineColour)
    {
        var (a, r, g, b) = FootprintAppearance.RingColour(
            satellite.R,
            satellite.G,
            satellite.B,
            ringOpacityPercent,
            useCustomOutlineColour,
            customOutlineColour);
        return Color.FromArgb(a, r, g, b);
    }

    /// <summary>
    /// Draw the visibility footprint as a geographic ring (equirectangular), with a dedicated
    /// polar-cap shape when the footprint includes a pole.
    /// </summary>
    private void DrawFootprint(
        DrawingContext context,
        string noradId,
        IReadOnlyList<GeoCoordinate> footprint,
        GeoCoordinate subpoint,
        double footprintRadiusDeg,
        double w,
        double h,
        double centerLongitudeDeg,
        Color fillColor,
        Color strokeColor,
        double strokeWidth)
    {
        if (footprint.Count < 3 || !subpoint.HasFinitePosition)
            return;

        if (w <= 0 || h <= 0)
            return;

        var radiusDeg = footprintRadiusDeg > 0
            ? footprintRadiusDeg
            : FootprintGeometry.EstimateRingRadiusDeg(subpoint, footprint);

        var fillBrush = _renderCache.GetBrush(fillColor);
        var pen = _renderCache.GetPen(strokeColor, strokeWidth);

        // Check footprint geometry cache
        if (_footprintGeometryCache.TryGetValue(noradId, out var entry)
            && ReferenceEquals(entry.SourceFootprint, footprint)
            && entry.Width == w
            && entry.Height == h
            && entry.CenterLongitudeDeg == centerLongitudeDeg)
        {
            // Cache hit: reuse cached geometries
            for (var i = 0; i < entry.CachedGeometries.Count; i++)
            {
                var (geometry, xOffset) = entry.CachedGeometries[i];
                context.DrawGeometry(fillBrush, pen, geometry);
            }

            return;
        }

        // Cache miss: compute pixels and build geometry
        var pixels = FootprintGeometry.ProjectRingToMap(
            subpoint, footprint, radiusDeg, w, h, centerLongitudeDeg);
        if (pixels.Count < 3 || !AllFinite(pixels))
            return;

        var newEntry = new FootprintGeometryEntry
        {
            SourceFootprint = footprint,
            Width = w,
            Height = h,
            CenterLongitudeDeg = centerLongitudeDeg
        };
        newEntry.CachedGeometries.Clear();

        foreach (var xOffset in GetFootprintWrapOffsets(
                     subpoint, footprint, pixels, radiusDeg, w, h, centerLongitudeDeg))
        {
            var geometry = BuildFootprintGeometry(pixels, xOffset);
            newEntry.CachedGeometries.Add((geometry, xOffset));
            context.DrawGeometry(fillBrush, pen, geometry);
        }

        _footprintGeometryCache[noradId] = newEntry;
    }

    private static bool AllFinite(IReadOnlyList<(double X, double Y)> pixels)
    {
        for (var i = 0; i < pixels.Count; i++)
        {
            if (!double.IsFinite(pixels[i].X) || !double.IsFinite(pixels[i].Y))
                return false;
        }

        return true;
    }

    private static StreamGeometry BuildFootprintGeometry(
        IReadOnlyList<(double X, double Y)> pixels,
        double xOffset)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.SetFillRule(FillRule.NonZero);
            var first = pixels[0];
            g.BeginFigure(new Point(first.X + xOffset, first.Y), true);
            for (var i = 1; i < pixels.Count; i++)
            {
                var p = pixels[i];
                g.LineTo(new Point(p.X + xOffset, p.Y));
            }

            g.EndFigure(true);
        }

        return geometry;
    }

    private const double GreylineTwilightFadePx = 28.0;
    private const int GreylineTwilightBands = 5;

    private void DrawGreylineOverlay(
        DrawingContext context,
        DateTime mapUtc,
        double w,
        double h,
        UiPalette palette,
        double centerLongitudeDeg)
    {
        if (w <= 0 || h <= 0)
            return;

        var utc = mapUtc.Kind == DateTimeKind.Utc
            ? mapUtc
            : DateTime.SpecifyKind(mapUtc, DateTimeKind.Utc);
        var minuteTicks = FloorToUtcMinuteTicks(utc);

        var entry = GetOrBuildGreylineGeometry(minuteTicks, w, h, centerLongitudeDeg);
        var fillBrush = _renderCache.GetBrush(palette.GreylineNightFill);

        if (entry.FullNightHalf)
        {
            var y0 = entry.NightTowardSouth ? h * 0.5 : 0;
            var y1 = entry.NightTowardSouth ? h : h * 0.5;
            context.FillRectangle(fillBrush, new Rect(0, y0, w, y1 - y0));
            return;
        }

        if (entry.NightBodyGeometry is not null)
            context.DrawGeometry(fillBrush, null, entry.NightBodyGeometry);

        var twilightBrushes = GetTwilightBrushes(fillBrush, GreylineTwilightBands);
        var bandCount = Math.Min(entry.TwilightBandGeometries.Length, twilightBrushes.Length);
        for (var band = 0; band < bandCount; band++)
        {
            var bandGeometry = entry.TwilightBandGeometries[band];
            if (bandGeometry is not null)
                context.DrawGeometry(twilightBrushes[band], null, bandGeometry);
        }

        if (entry.TerminatorLineGeometry is not null)
        {
            var terminatorPen = _renderCache.GetPen(palette.GreylineTerminatorStroke, 1.0);
            context.DrawGeometry(null, terminatorPen, entry.TerminatorLineGeometry);
        }
    }

    private GreylineGeometryCacheEntry GetOrBuildGreylineGeometry(
        long utcMinuteTicks,
        double w,
        double h,
        double centerLongitudeDeg)
    {
        if (_greylineGeometryCache is { } cached
            && cached.UtcMinuteTicks == utcMinuteTicks
            && cached.Width == w
            && cached.Height == h
            && cached.CenterLongitudeDeg == centerLongitudeDeg)
        {
            return cached;
        }

        var geometry = DayNightTerminator.GetGeometry(new DateTime(utcMinuteTicks, DateTimeKind.Utc));
        var entry = BuildGreylineGeometry(geometry, utcMinuteTicks, w, h, centerLongitudeDeg);
        _greylineGeometryCache = entry;
        return entry;
    }

    /// <summary>
    /// Builds cached vector geometries (1 night body polygon + 5 twilight ribbons + 1 terminator curve)
    /// sampled left-to-right across [0, w]. Monotonic X sampling eliminates antimeridian seams for any
    /// <paramref name="centerLongitudeDeg"/> and reduces per-frame greyline rendering to ≤7 draw calls.
    /// </summary>
    internal static (double[] Xs, double[] YTerms) SampleGreylineTerminator(
        DayNightGeometry geometry,
        double w,
        double h,
        double centerLongitudeDeg)
    {
        var sampleCount = Math.Max(2, (int)Math.Ceiling(360.0 / DayNightTerminator.LongitudeStepDeg) + 1);
        var xs = new double[sampleCount];
        var yTerms = new double[sampleCount];

        for (var i = 0; i < sampleCount; i++)
        {
            var x = i == sampleCount - 1 ? w : w * i / (sampleCount - 1);
            var lon = NormaliseLongitude(centerLongitudeDeg - 180.0 + (x / w) * 360.0);
            var termLat = InterpolateTerminatorLatitude(geometry.Terminator, lon);
            var (_, yTerm) = EquirectangularProjection.GeoToPixel(termLat, lon, w, h, centerLongitudeDeg);
            xs[i] = x;
            yTerms[i] = yTerm;
        }

        return (xs, yTerms);
    }

    internal static GreylineGeometryCacheEntry BuildGreylineGeometry(
        DayNightGeometry geometry,
        long utcMinuteTicks,
        double w,
        double h,
        double centerLongitudeDeg)
    {
        if (geometry.FullNightHalf)
        {
            return new GreylineGeometryCacheEntry
            {
                UtcMinuteTicks = utcMinuteTicks,
                Width = w,
                Height = h,
                CenterLongitudeDeg = centerLongitudeDeg,
                FullNightHalf = true,
                NightTowardSouth = geometry.NightTowardSouth
            };
        }

        if (geometry.Terminator.Count < 2 || w <= 0 || h <= 0)
        {
            return new GreylineGeometryCacheEntry
            {
                UtcMinuteTicks = utcMinuteTicks,
                Width = w,
                Height = h,
                CenterLongitudeDeg = centerLongitudeDeg,
                NightTowardSouth = geometry.NightTowardSouth
            };
        }

        var (xs, yTerms) = SampleGreylineTerminator(geometry, w, h, centerLongitudeDeg);
        var sampleCount = xs.Length;

        StreamGeometry? nightBody = null;
        if (geometry.NightTowardSouth)
        {
            var hasBody = false;
            for (var i = 0; i < sampleCount; i++)
            {
                if (yTerms[i] + GreylineTwilightFadePx < h - 0.5)
                {
                    hasBody = true;
                    break;
                }
            }

            if (hasBody)
            {
                nightBody = new StreamGeometry();
                using var g = nightBody.Open();
                g.BeginFigure(new Point(0, h), isFilled: true);
                for (var i = 0; i < sampleCount; i++)
                    g.LineTo(new Point(xs[i], Math.Clamp(yTerms[i] + GreylineTwilightFadePx, 0, h)));
                g.LineTo(new Point(w, h));
                g.EndFigure(isClosed: true);
            }
        }
        else
        {
            var hasBody = false;
            for (var i = 0; i < sampleCount; i++)
            {
                if (yTerms[i] - GreylineTwilightFadePx > 0.5)
                {
                    hasBody = true;
                    break;
                }
            }

            if (hasBody)
            {
                nightBody = new StreamGeometry();
                using var g = nightBody.Open();
                g.BeginFigure(new Point(0, 0), isFilled: true);
                for (var i = 0; i < sampleCount; i++)
                    g.LineTo(new Point(xs[i], Math.Clamp(yTerms[i] - GreylineTwilightFadePx, 0, h)));
                g.LineTo(new Point(w, 0));
                g.EndFigure(isClosed: true);
            }
        }

        var bandGeometries = new StreamGeometry?[GreylineTwilightBands];
        var bandHeight = GreylineTwilightFadePx / GreylineTwilightBands;
        for (var band = 0; band < GreylineTwilightBands; band++)
        {
            var offsetTop = geometry.NightTowardSouth
                ? band * bandHeight
                : -(band + 1) * bandHeight;
            var offsetBot = geometry.NightTowardSouth
                ? (band + 1) * bandHeight
                : -band * bandHeight;

            var hasBand = false;
            for (var i = 0; i < sampleCount; i++)
            {
                var y0 = Math.Clamp(yTerms[i] + offsetTop, 0, h);
                var y1 = Math.Clamp(yTerms[i] + offsetBot, 0, h);
                if (y1 - y0 >= 0.5)
                {
                    hasBand = true;
                    break;
                }
            }

            if (!hasBand)
                continue;

            var bandGeo = new StreamGeometry();
            using (var g = bandGeo.Open())
            {
                g.BeginFigure(new Point(xs[0], Math.Clamp(yTerms[0] + offsetTop, 0, h)), isFilled: true);
                for (var i = 1; i < sampleCount; i++)
                    g.LineTo(new Point(xs[i], Math.Clamp(yTerms[i] + offsetTop, 0, h)));
                for (var i = sampleCount - 1; i >= 0; i--)
                    g.LineTo(new Point(xs[i], Math.Clamp(yTerms[i] + offsetBot, 0, h)));
                g.EndFigure(isClosed: true);
            }

            bandGeometries[band] = bandGeo;
        }

        StreamGeometry? terminatorLine = null;
        if (geometry.DrawTerminatorLine)
        {
            terminatorLine = new StreamGeometry();
            using var g = terminatorLine.Open();
            g.BeginFigure(new Point(xs[0], yTerms[0]), isFilled: false);
            for (var i = 1; i < sampleCount; i++)
                g.LineTo(new Point(xs[i], yTerms[i]));
            g.EndFigure(isClosed: false);
        }

        return new GreylineGeometryCacheEntry
        {
            UtcMinuteTicks = utcMinuteTicks,
            Width = w,
            Height = h,
            CenterLongitudeDeg = centerLongitudeDeg,
            FullNightHalf = false,
            NightTowardSouth = geometry.NightTowardSouth,
            NightBodyGeometry = nightBody,
            TwilightBandGeometries = bandGeometries,
            TerminatorLineGeometry = terminatorLine
        };
    }

    private ImmutableArray<SolidColorBrush> GetTwilightBrushes(SolidColorBrush baseBrush, int twilightBands)
    {
        if (_twilightBrushes.Length == twilightBands
            && _cachedTwilightBaseColor == baseBrush.Color
            && _cachedTwilightBandCount == twilightBands)
            return _twilightBrushes;

        var brushes = new SolidColorBrush[twilightBands];
        for (var band = 0; band < twilightBands; band++)
        {
            var t = (band + 0.5) / twilightBands;
            var alpha = (byte)(baseBrush.Color.A * (0.15 + 0.35 * t));
            brushes[band] = new SolidColorBrush(
                Color.FromArgb(alpha,
                    baseBrush.Color.R,
                    baseBrush.Color.G,
                    baseBrush.Color.B));
        }

        _cachedTwilightBaseColor = baseBrush.Color;
        _cachedTwilightBandCount = twilightBands;
        _twilightBrushes = ImmutableArray.Create(brushes);
        return _twilightBrushes;
    }

    private static double InterpolateTerminatorLatitude(
        IReadOnlyList<GeoCoordinate> terminator,
        double longitudeDeg)
    {
        if (terminator.Count == 0)
            return 0;

        var lo = 0;
        var hi = terminator.Count - 1;

        // Early-out: outside the stored longitude range.
        if (longitudeDeg <= terminator[lo].LongitudeDeg)
            return terminator[lo].LatitudeDeg;
        if (longitudeDeg >= terminator[hi].LongitudeDeg)
            return terminator[hi].LatitudeDeg;

        // Binary search for bracketing pair.
        while (hi - lo > 1)
        {
            var mid = (lo + hi) >> 1;
            if (terminator[mid].LongitudeDeg <= longitudeDeg)
                lo = mid;
            else
                hi = mid;
        }

        var before = terminator[lo];
        var after = terminator[hi];
        if (Math.Abs(after.LongitudeDeg - before.LongitudeDeg) < 0.01)
            return before.LatitudeDeg;

        var t = (longitudeDeg - before.LongitudeDeg)
              / (after.LongitudeDeg - before.LongitudeDeg);
        return before.LatitudeDeg + t * (after.LatitudeDeg - before.LatitudeDeg);
    }

    private void DrawCachedGroundTrack(
        DrawingContext context,
        GroundTrackCacheKey key,
        IReadOnlyList<GeoCoordinate> track,
        double w,
        double h,
        double centerLongitudeDeg,
        Color color,
        double thickness,
        Color? outlineColor = null)
    {
        if (track.Count < 2)
            return;

        var geometry = GetOrComputeGroundTrackGeometry(key, track, w, h, centerLongitudeDeg);
        if (geometry is null)
            return;

        if (outlineColor is { } outline)
        {
            var outlinePen = _renderCache.GetPen(outline, thickness + 2);
            context.DrawGeometry(null, outlinePen, geometry);
        }

        var strokePen = _renderCache.GetPen(color, thickness);
        context.DrawGeometry(null, strokePen, geometry);
    }

    /// <summary>
    /// Computes the inclusive range of integer world-width multiples <c>k</c> such that
    /// <c>[minX + k*w, maxX + k*w]</c> overlaps <c>[-WrapEdgeMarginPx, w + WrapEdgeMarginPx]</c>.
    /// Unwrapped ground tracks starting in <c>[180°, 360°)</c> can extend past <c>2*w</c> and
    /// therefore require <c>k = -2</c> in addition to <c>-1</c>.
    /// </summary>
    internal static (int MinWrap, int MaxWrap) GetGroundTrackChainWrapRange(
        IReadOnlyList<(double X, double Y)> chain,
        double w)
    {
        if (chain.Count == 0 || w <= 0)
            return (1, 0);

        var minX = double.MaxValue;
        var maxX = double.MinValue;
        for (var i = 0; i < chain.Count; i++)
        {
            var x = chain[i].X;
            if (!double.IsFinite(x))
                continue;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
        }

        if (minX > maxX)
            return (1, 0);

        var kMin = (int)Math.Floor((-WrapEdgeMarginPx - maxX) / w) + 1;
        var kMax = (int)Math.Ceiling((w + WrapEdgeMarginPx - minX) / w) - 1;
        return (kMin, kMax);
    }

    /// <summary>
    /// Returns the wrap offsets at which a ground-track chain has visible segments.
    /// Since ProjectGroundTrackForDraw uses unwrapped longitude (and propagators may emit
    /// longitudes in [0, 360)), the chain's X extent may span beyond [0, 2*w].
    /// </summary>
    internal static WrapOffsetBuffer GetGroundTrackChainWrapOffsets(
        IReadOnlyList<(double X, double Y)> chain,
        double w)
    {
        var offsets = new WrapOffsetBuffer();
        var (kMin, kMax) = GetGroundTrackChainWrapRange(chain, w);
        if (kMin > kMax)
            return offsets;

        // Emit 0 first when in range for stable ordering, then remaining wrap multiples.
        if (kMin <= 0 && kMax >= 0)
            offsets.Add(0.0);

        for (var k = kMax; k >= kMin && offsets.Count < 3; k--)
        {
            if (k != 0)
                offsets.Add(k * w);
        }

        return offsets;
    }

    /// <summary>
    /// Picks one horizontal wrap for a ground-track chain. Avoids duplicate edge stubs from
    /// drawing the same chain at 0 and ±width.
    /// </summary>
    internal static double? SelectGroundTrackWrapOffset(
        IReadOnlyList<(double X, double Y)> chain,
        double w)
    {
        if (chain.Count < 2)
            return null;

        var minVisibleSpanPx = Math.Max(WrapEdgeMarginPx * 2, w * 0.08);
        double? bestOffset = null;
        var bestVisibleSpan = 0.0;

        for (var k = 0; k < 3; k++)
        {
            var offset = k switch { 0 => 0.0, 1 => w, _ => -w };
            var visibleSpan = VisibleHorizontalSpan(chain, offset, w);
            if (visibleSpan < minVisibleSpanPx)
                continue;

            if (visibleSpan > bestVisibleSpan)
            {
                bestVisibleSpan = visibleSpan;
                bestOffset = offset;
            }
        }

        return bestOffset ?? 0.0;
    }

    private static double VisibleHorizontalSpan(
        IReadOnlyList<(double X, double Y)> chain,
        double xOffset,
        double w)
    {
        var minX = double.MaxValue;
        var maxX = double.MinValue;
        for (var i = 0; i < chain.Count; i++)
        {
            var x = chain[i].X + xOffset;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
        }

        var left = Math.Max(0, minX);
        var right = Math.Min(w, maxX);
        return Math.Max(0, right - left);
    }

    internal static StreamGeometry? BuildGroundTrackGeometry(
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> splitResult,
        double w)
    {
        StreamGeometry? geometry = null;
        StreamGeometryContext? g = null;

        try
        {
            for (var c = 0; c < splitResult.Count; c++)
            {
                var chain = splitResult[c];
                if (chain.Count < 2)
                    continue;

                var (kMin, kMax) = GetGroundTrackChainWrapRange(chain, w);
                for (var k = kMin; k <= kMax; k++)
                {
                    var xOffset = k * w;
                    var inFigure = false;
                    for (var i = 0; i < chain.Count - 1; i++)
                    {
                        var p0 = chain[i];
                        var p1 = chain[i + 1];

                        var x0 = p0.X + xOffset;
                        var x1 = p1.X + xOffset;
                        var outOfView = (x0 < -WrapEdgeMarginPx && x1 < -WrapEdgeMarginPx)
                            || (x0 > w + WrapEdgeMarginPx && x1 > w + WrapEdgeMarginPx);
                        var finite = double.IsFinite(x0) && double.IsFinite(p0.Y)
                            && double.IsFinite(x1) && double.IsFinite(p1.Y);

                        if (outOfView || !finite)
                        {
                            if (inFigure)
                            {
                                g!.EndFigure(isClosed: false);
                                inFigure = false;
                            }

                            continue;
                        }

                        if (!inFigure)
                        {
                            if (geometry is null)
                            {
                                geometry = new StreamGeometry();
                                g = geometry.Open();
                            }

                            g!.BeginFigure(new Point(x0, p0.Y), isFilled: false);
                            inFigure = true;
                        }

                        g!.LineTo(new Point(x1, p1.Y));
                    }

                    if (inFigure)
                        g!.EndFigure(isClosed: false);
                }
            }
        }
        finally
        {
            g?.Dispose();
        }

        return geometry;
    }

    private StreamGeometry? GetOrComputeGroundTrackGeometry(
        GroundTrackCacheKey key,
        IReadOnlyList<GeoCoordinate> track,
        double w,
        double h,
        double centerLongitudeDeg)
    {
        if (_groundTrackSplitCache.TryGetValue(key, out var entry)
            && ReferenceEquals(entry.SourceTrack, track)
            && entry.Width == w
            && entry.Height == h
            && entry.CenterLongitudeDeg == centerLongitudeDeg)
        {
            return entry.Geometry;
        }

        var splitResult = EquirectangularProjection.ProjectGroundTrackForDraw(
            track, w, h, centerLongitudeDeg);
        var geometry = BuildGroundTrackGeometry(splitResult, w);

        _groundTrackSplitCache[key] = new GroundTrackSplitEntry
        {
            SourceTrack = track,
            Width = w,
            Height = h,
            CenterLongitudeDeg = centerLongitudeDeg,
            Geometry = geometry
        };

        return geometry;
    }

    private void DrawGroundStationDot(DrawingContext context, double x, double y, UiPalette palette)
    {
        PlotMarkerDrawing.DrawGroundStationMarker(context, x, y, palette, _renderCache);
    }

    private void DrawSatelliteLabel(
        DrawingContext context,
        string name,
        double x,
        double y,
        UiPalette palette,
        double fontSize = 12,
        bool below = false)
    {
        var text = _labelCache.Get(name, fontSize, palette);
        var bg = SatelliteLabelBounds(x, y, text.Width, text.Height, below);
        context.FillRectangle(_labelCache.GetBackgroundBrush(palette), bg);
        context.DrawText(text, new Point(bg.X + 4, bg.Y + 2));
    }

    private MoonMapGeometry? GetCachedMoonGeometry(DateTime mapUtc)
    {
        var utc = mapUtc.Kind == DateTimeKind.Utc ? mapUtc : DateTime.SpecifyKind(mapUtc, DateTimeKind.Utc);
        var minuteTicks = FloorToUtcMinuteTicks(utc);
        if (_cachedMoonGeometryMinuteTicks == minuteTicks && _cachedMoonGeometry is not null)
            return _cachedMoonGeometry;

        var computed = MoonMapGeometry.At(new DateTime(minuteTicks, DateTimeKind.Utc));
        _cachedMoonGeometryMinuteTicks = minuteTicks;
        _cachedMoonGeometry = computed;
        return computed;
    }

    private bool HitTestMoon(Point pos, double w, double h)
    {
        if (!ShowMoonOverlay || w <= 0 || h <= 0)
            return false;

        var moon = GetCachedMoonGeometry(MapDisplayUtc);
        if (moon is null)
            return false;

        var centreLon = EffectiveCentreLongitude;
        var (mx, my) = EquirectangularProjection.GeoToPixel(
            moon.Subpoint.LatitudeDeg, moon.Subpoint.LongitudeDeg, w, h, centreLon);

        var palette = UiPaletteResolver.Current;
        var label = LocalizationService.Instance.Get("Body.Moon");
        var text = _moonLabelCache.Get(label, 11, palette);

        foreach (var xOffset in GetSubpointWrapOffsets(mx, w))
        {
            var x = mx + xOffset;
            var dx = pos.X - x;
            var dy = pos.Y - my;
            if (dx * dx + dy * dy <= HitRadiusPx * HitRadiusPx)
                return true;

            var bg = SatelliteLabelBounds(x, my, text.Width, text.Height, below: false);
            if (bg.Contains(pos))
                return true;
        }

        return false;
    }

    private void DrawMoonFootprint(
        DrawingContext context,
        MoonMapGeometry moon,
        double w,
        double h,
        double centerLongitudeDeg,
        UiPalette palette)
    {
        if (moon.Footprint.Count < 3 || !moon.Subpoint.HasFinitePosition || w <= 0 || h <= 0)
            return;

        var fillColor = palette.MoonFootprintFill.A > 0
            ? palette.MoonFootprintFill
            : Color.FromArgb(34, 176, 204, 236);
        var strokeColor = palette.MoonFootprintStroke.A > 0
            ? palette.MoonFootprintStroke
            : Color.FromArgb(205, 198, 216, 238);

        var fillBrush = _renderCache.GetBrush(fillColor);
        var dashedPen = _renderCache.GetDashedPen(strokeColor, 1.5);

        if (_moonFootprintCache is { } cached
            && ReferenceEquals(cached.SourceFootprint, moon.Footprint)
            && cached.Width == w
            && cached.Height == h
            && cached.CenterLongitudeDeg == centerLongitudeDeg)
        {
            for (var i = 0; i < cached.CachedGeometries.Count; i++)
            {
                var (fillGeometry, outlineGeometry) = cached.CachedGeometries[i];
                context.DrawGeometry(fillBrush, null, fillGeometry);
                context.DrawGeometry(null, dashedPen, outlineGeometry);
            }

            return;
        }

        var pixels = FootprintGeometry.ProjectRingToMap(
            moon.Subpoint, moon.Footprint, moon.HorizonRadiusDeg, w, h, centerLongitudeDeg);
        if (pixels.Count < 3 || !AllFinite(pixels))
            return;

        var isPolarCap = FootprintGeometry.ContainsNorthPole(moon.Subpoint, moon.HorizonRadiusDeg)
            || FootprintGeometry.ContainsSouthPole(moon.Subpoint, moon.HorizonRadiusDeg);

        var newEntry = new MoonFootprintCacheEntry
        {
            SourceFootprint = moon.Footprint,
            Width = w,
            Height = h,
            CenterLongitudeDeg = centerLongitudeDeg
        };

        foreach (var xOffset in GetFootprintWrapOffsets(
                     moon.Subpoint, moon.Footprint, pixels, moon.HorizonRadiusDeg, w, h, centerLongitudeDeg))
        {
            var fillGeometry = BuildFootprintGeometry(pixels, xOffset);
            var outlineGeometry = isPolarCap
                ? BuildPolarCapBoundaryGeometry(pixels, xOffset)
                : fillGeometry;
            newEntry.CachedGeometries.Add((fillGeometry, outlineGeometry));
            context.DrawGeometry(fillBrush, null, fillGeometry);
            context.DrawGeometry(null, dashedPen, outlineGeometry);
        }

        _moonFootprintCache = newEntry;
    }

    private static StreamGeometry BuildPolarCapBoundaryGeometry(
        IReadOnlyList<(double X, double Y)> pixels,
        double xOffset)
    {
        // ProjectPolarCap layout: [0]=(0, rimY), [1]=(0, leftEdgeY), [2..^2]=horizon curve,
        // [^2]=(mapWidth, rightEdgeY), [^1]=(mapWidth, rimY). Stroke only [1..^2] so no dashed
        // lines appear along the pole or viewport side borders.
        var geometry = new StreamGeometry();
        if (pixels.Count < 4)
            return geometry;

        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(pixels[1].X + xOffset, pixels[1].Y), isFilled: false);
            for (var i = 2; i < pixels.Count - 1; i++)
            {
                var p = pixels[i];
                g.LineTo(new Point(p.X + xOffset, p.Y));
            }

            g.EndFigure(isClosed: false);
        }

        return geometry;
    }

    private void DrawMoonMarker(
        DrawingContext context,
        MoonMapGeometry moon,
        double w,
        double h,
        double centreLon,
        UiPalette palette)
    {
        var (mx, my) = EquirectangularProjection.GeoToPixel(
            moon.Subpoint.LatitudeDeg, moon.Subpoint.LongitudeDeg, w, h, centreLon);
        var focused = IsMoonFocused;
        foreach (var xOffset in GetSubpointWrapOffsets(mx, w))
            PlotMarkerDrawing.DrawMoonMarker(context, mx + xOffset, my, palette, _renderCache, focused);
    }

    private void DrawMoonLabel(
        DrawingContext context,
        MoonMapGeometry moon,
        double w,
        double h,
        double centreLon,
        UiPalette palette)
    {
        var label = LocalizationService.Instance.Get("Body.Moon");
        var text = _moonLabelCache.Get(label, IsMoonFocused ? 12 : 11, palette);
        var (mx, my) = EquirectangularProjection.GeoToPixel(
            moon.Subpoint.LatitudeDeg, moon.Subpoint.LongitudeDeg, w, h, centreLon);
        var bgBrush = _moonLabelCache.GetBackgroundBrush(palette);
        foreach (var xOffset in GetSubpointWrapOffsets(mx, w))
        {
            var bg = SatelliteLabelBounds(mx + xOffset, my, text.Width, text.Height, below: false);
            context.FillRectangle(bgBrush, bg);
            context.DrawText(text, new Point(bg.X + 4, bg.Y + 2));
        }
    }

    private void DrawMoonDxLabel(
        DrawingContext context,
        GeoCoordinate dx,
        double w,
        double h,
        double centreLon,
        UiPalette palette)
    {
        var label = MoonDxLabel;
        if (string.IsNullOrWhiteSpace(label))
            return;

        var text = _moonLabelCache.Get(label, 11, palette);
        var (dxX, dxY) = EquirectangularProjection.GeoToPixel(
            dx.LatitudeDeg, dx.LongitudeDeg, w, h, centreLon);
        var bgBrush = _moonLabelCache.GetBackgroundBrush(palette);
        foreach (var xOffset in GetSubpointWrapOffsets(dxX, w))
        {
            var bg = SatelliteLabelBounds(dxX + xOffset, dxY, text.Width, text.Height, below: true);
            context.FillRectangle(bgBrush, bg);
            context.DrawText(text, new Point(bg.X + 4, bg.Y + 2));
        }
    }

    internal readonly record struct GroundTrackCacheKey(string NoradId, bool IsNextOrbit);

    internal sealed class GreylineGeometryCacheEntry
    {
        public long UtcMinuteTicks;
        public double Width;
        public double Height;
        public double CenterLongitudeDeg;
        public bool FullNightHalf;
        public bool NightTowardSouth;
        public StreamGeometry? NightBodyGeometry;
        public StreamGeometry?[] TwilightBandGeometries = [];
        public StreamGeometry? TerminatorLineGeometry;
    }

    private sealed class MoonFootprintCacheEntry
    {
        public IReadOnlyList<GeoCoordinate> SourceFootprint = [];
        public double Width;
        public double Height;
        public double CenterLongitudeDeg;
        public List<(StreamGeometry FillGeometry, StreamGeometry OutlineGeometry)> CachedGeometries = new();
    }

    private sealed class FootprintGeometryEntry
    {
        public IReadOnlyList<GeoCoordinate> SourceFootprint = [];
        public double Width;
        public double Height;
        public double CenterLongitudeDeg;
        public List<(StreamGeometry Geometry, double XOffset)> CachedGeometries = new();
    }

    private sealed class GroundTrackSplitEntry
    {
        public IReadOnlyList<GeoCoordinate> SourceTrack = [];
        public double Width;
        public double Height;
        public double CenterLongitudeDeg;
        public StreamGeometry? Geometry;
    }
}
