using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;
using OscarWatch.Localization;

namespace OscarWatch.Controls;

/// <summary>Daily outlook strip for the EME planner.</summary>
public sealed class EmePlannerHeatmapControl : ThemeAwareControl
{
    private readonly RenderResourceCache _cache = new();
    private readonly FormattedTextCache _textCache = new();

    public static readonly StyledProperty<IReadOnlyList<EmePlannerDayOutlook>?> DaysProperty =
        AvaloniaProperty.Register<EmePlannerHeatmapControl, IReadOnlyList<EmePlannerDayOutlook>?>(nameof(Days));

    public static readonly StyledProperty<DateTime> SelectedDayProperty =
        AvaloniaProperty.Register<EmePlannerHeatmapControl, DateTime>(nameof(SelectedDay));

    public event EventHandler<DateTime>? DaySelected;

    static EmePlannerHeatmapControl()
    {
        AffectsRender<EmePlannerHeatmapControl>(DaysProperty, SelectedDayProperty);
    }

    public EmePlannerHeatmapControl()
    {
        ClipToBounds = true;
        MinHeight = 56;
        PointerPressed += OnPointerPressed;
    }

    public IReadOnlyList<EmePlannerDayOutlook>? Days
    {
        get => GetValue(DaysProperty);
        set => SetValue(DaysProperty, value);
    }

    public DateTime SelectedDay
    {
        get => GetValue(SelectedDayProperty);
        set => SetValue(SelectedDayProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var days = Days;
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (days is null || days.Count == 0 || w <= 10 || h <= 20)
            return;

        var palette = UiPaletteResolver.Current;
        context.FillRectangle(_cache.GetBrush(palette.SkyPlotBackground), new Rect(0, 0, w, h), cornerRadius: 4f);

        var cellW = w / days.Count;
        var barTop = 4.0;
        var barH = Math.Max(28.0, h - 22.0);

        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            var x = i * cellW + 2;
            var cw = Math.Max(4, cellW - 4);
            var color = BandColor(day.Band, palette);
            var selected = day.DateUtc.Date == SelectedDay.Date;
            context.FillRectangle(_cache.GetBrush(color), new Rect(x, barTop, cw, barH), cornerRadius: 3f);
            if (selected)
            {
                context.DrawRectangle(
                    null,
                    _cache.GetPen(palette.SkyPlotBorder, 2),
                    new Rect(x, barTop, cw, barH),
                    radiusX: 3,
                    radiusY: 3);
            }

            if (day.Band != EmePlannerOutlookBand.None)
            {
                var scoreText = _textCache.Get(day.QualityScore.ToString(), 11, palette);
                context.DrawText(scoreText, new Point(x + (cw - scoreText.Width) * 0.5, barTop + 4));
            }

            if (day.PerigeeMarker)
            {
                var pg = _textCache.Get("Pg", 9, palette);
                context.DrawText(pg, new Point(x + 2, barTop + barH - pg.Height - 2));
            }
            else if (day.ApogeeMarker)
            {
                var ap = _textCache.Get("Ap", 9, palette);
                context.DrawText(ap, new Point(x + 2, barTop + barH - ap.Height - 2));
            }

            var dateLabel = _textCache.Get(day.DateUtc.ToString("d"), 9, palette);
            context.DrawText(dateLabel, new Point(x + (cw - dateLabel.Width) * 0.5, barTop + barH + 2));
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var days = Days;
        if (days is null || days.Count == 0 || Bounds.Width <= 0)
            return;
        var pos = e.GetPosition(this);
        var index = (int)(pos.X / (Bounds.Width / days.Count));
        if (index < 0 || index >= days.Count)
            return;
        var day = days[index].DateUtc.Date;
        SelectedDay = day;
        DaySelected?.Invoke(this, day);
        e.Handled = true;
    }

    private static Color BandColor(EmePlannerOutlookBand band, UiPalette palette) => band switch
    {
        EmePlannerOutlookBand.Good => Color.Parse("#3d9a5d"),
        EmePlannerOutlookBand.Fair => Color.Parse("#c9a227"),
        EmePlannerOutlookBand.Poor => Color.Parse("#d97917"),
        EmePlannerOutlookBand.Bad => Color.Parse("#c94c4c"),
        _ => palette.SkyPlotRing30
    };
}