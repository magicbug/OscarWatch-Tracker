using Avalonia.Controls;
using OscarWatch.Core.Models;

namespace OscarWatch.Views;

internal static class QsoLogbookHistoryGridLayout
{
    private static double HeaderMinWidth(string key) => key switch
    {
        QsoLogbookHistoryColumns.DateTime => 136,
        QsoLogbookHistoryColumns.Call => 80,
        QsoLogbookHistoryColumns.Country => 100,
        QsoLogbookHistoryColumns.Grid => 80,
        QsoLogbookHistoryColumns.Satellite => 84,
        QsoLogbookHistoryColumns.Mode => 78,
        QsoLogbookHistoryColumns.RstSent => 58,
        QsoLogbookHistoryColumns.RstRcvd => 58,
        QsoLogbookHistoryColumns.Cloudlog => 72,
        _ => QsoLogbookHistoryColumns.MinimumPixelWidth
    };

    public static void Apply(DataGrid grid, QsoLogbookSettings? settings)
    {
        var columns = grid.Columns;
        for (var i = 0; i < QsoLogbookHistoryColumns.All.Count && i < columns.Count; i++)
        {
            var key = QsoLogbookHistoryColumns.All[i];
            var column = columns[i];
            var minWidth = HeaderMinWidth(key);
            column.MinWidth = minWidth;
            if (QsoLogbookHistoryColumns.TryGetSavedPixelWidth(settings, key, out var pixels))
                column.Width = new DataGridLength(Math.Max(pixels, minWidth));
            else if (QsoLogbookHistoryColumns.UsesStarWidthByDefault(key))
                column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
            else
                column.Width = new DataGridLength(Math.Max(QsoLogbookHistoryColumns.DefaultPixelWidth(key), minWidth));
        }
    }

    public static void Capture(DataGrid grid, QsoLogbookSettings settings)
    {
        settings.HistoryColumnWidthsPx ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        settings.HistoryColumnWidthsPx.Clear();

        var columns = grid.Columns;
        for (var i = 0; i < QsoLogbookHistoryColumns.All.Count && i < columns.Count; i++)
        {
            var key = QsoLogbookHistoryColumns.All[i];
        var width = columns[i].Width;
        if (width.UnitType == DataGridLengthUnitType.Star)
        {
            if (!QsoLogbookHistoryColumns.UsesStarWidthByDefault(key))
                settings.HistoryColumnWidthsPx[key] = QsoLogbookHistoryColumns.DefaultPixelWidth(key);
            continue;
        }

        settings.HistoryColumnWidthsPx[key] = Math.Max(
            QsoLogbookHistoryColumns.MinimumPixelWidth,
            (int)Math.Round(width.Value));
        }
    }
}
