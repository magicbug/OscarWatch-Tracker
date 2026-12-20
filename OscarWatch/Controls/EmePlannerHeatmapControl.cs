using System.Globalization;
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
    private static readonly Color InkColor = Color.Parse("#14202b");
    private static readonly Color GoodBandColor = Color.Parse("#3d9a5d");
    private static readonly Color FairBandColor = Color.Parse("#c9a227");
    private static readonly Color PoorBandColor = Color.Parse("#d97917");
    private static readonly Color BadBandColor = Color.Parse("#c94c4c");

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
        var barH = Math.Max(24.0, h - 26.0);
        var ink = InkColor;

        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            var x = i * cellW + 1;
            var cw = Math.Max(3, cellW - 2);
            var color = BandColor(day.Band, palette);
            var selected = day.DateUtc.Date == SelectedDay.Date;
            context.FillRectangle(_cache.GetBrush(color), new Rect(x, barTop, cw, barH), cornerRadius: 3f);
            if (selected)
            {
                context.DrawRectangle(
                    null,
                    _cache.GetPen(Colors.White, 2),
                    new Rect(x, barTop, cw, barH),
                    radiusX: 3,
                    radiusY: 3);
            }

            var hasMarker = day.PerigeeMarker || day.ApogeeMarker;
            if (day.Band != EmePlannerOutlookBand.None)
            {
                var scoreText = _textCache.Get(day.QualityScore.ToString(CultureInfo.CurrentCulture), 12, ink);
                if (scoreText.Width <= cw - 1)
                {
                    var scoreY = hasMarker
                        ? barTop + 3
                        : barTop + (barH - scoreText.Height) * 0.5;
                    context.DrawText(scoreText, new Point(x + (cw - scoreText.Width) * 0.5, scoreY));
                }
            }

            if (hasMarker && cw >= 16)
            {
                var mark = _textCache.Get(day.PerigeeMarker ? "Pg" : "Ap", 9, ink);
                if (mark.Width <= cw - 1)
                    context.DrawText(mark, new Point(x + (cw - mark.Width) * 0.5, barTop + barH - mark.Height - 2));
            }

            var dateText = DateCaption(day.DateUtc, cellW, i);
            if (dateText.Length == 0)
                continue;
            var dateLabel = _textCache.Get(dateText, 10, palette);
            if (dateLabel.Width > cellW + 2 && cellW < 46)
                continue;
            context.DrawText(dateLabel, new Point(x + (cw - dateLabel.Width) * 0.5, barTop + barH + 3));
        }
    }

    private static string DateCaption(DateTime utc, double cellW, int index)
    {
        if (cellW >= 46)
            return utc.ToString("d MMM", CultureInfo.CurrentCulture);
        if (cellW >= 16)
            return utc.Day.ToString(CultureInfo.CurrentCulture);

        var step = (int)Math.Ceiling(18.0 / Math.Max(6, cellW));
        if (index % step != 0 && utc.Day != 1)
            return "";
        return utc.Day.ToString(CultureInfo.CurrentCulture);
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
        EmePlannerOutlookBand.Good => GoodBandColor,
        EmePlannerOutlookBand.Fair => FairBandColor,
        EmePlannerOutlookBand.Poor => PoorBandColor,
        EmePlannerOutlookBand.Bad => BadBandColor,
        _ => palette.SkyPlotRing30
    };
}