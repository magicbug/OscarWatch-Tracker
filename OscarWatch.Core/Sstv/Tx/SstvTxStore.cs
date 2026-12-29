using System.Globalization;
using System.Text.Json;

namespace OscarWatch.Core.Sstv.Tx;

public enum SstvTxStarter
{
    CallsignBar,
    IssCaption,
    PhotoCallsign,
    Reply,
}

/// <summary>Layouts shipped with the application.</summary>
public static class SstvTxStarterTemplates
{
    public static SstvTxLayer CallsignStamp() => new()
    {
        Kind = SstvTxLayerKind.Text,
        Text = "{CALL} {GRID}",
        X = 0.04, Y = 0.78, Width = 0.92, Height = 0.18,
        FontSize = 0.12, Fill = "#FFFFFF", Stroke = "#000000", StrokeWidth = 0.012,
    };

    public static SstvTxDocument Create(SstvTxStarter starter) => starter switch
    {
        SstvTxStarter.IssCaption => new SstvTxDocument
        {
            Background = "#000814",
            Layers =
            [
                PhotoSlot(),
                Bar(0.0, 0.16, "#B0000000"),
                Text("CQ {SAT}", 0.01, 0.14, "#FFD60A"),
                Bar(0.80, 0.20, "#B0000000"),
                Text("{CALL}", 0.80, 0.13, "#FFFFFF"),
                Text("{GRID}  {DATE}  {UTC}", 0.92, 0.07, "#C8D8F0"),
            ],
        },
        SstvTxStarter.PhotoCallsign => new SstvTxDocument
        {
            Background = "#203040",
            Layers =
            [
                PhotoSlot(),
                Text("{CALL}", 0.03, 0.2, "#FFFFFF", shadow: true),
                Text("{GRID} via {SAT}", 0.82, 0.14, "#FFE066", shadow: true),
            ],
        },
        SstvTxStarter.Reply => new SstvTxDocument
        {
            Background = "#3A1020",
            Layers =
            [
                PhotoSlot(),
                Text("{TO}", 0.04, 0.2, "#FFFFFF", shadow: true),
                Text("{RSV}", 0.38, 0.22, "#7CFC9A", shadow: true),
                Text("de {CALL}", 0.78, 0.18, "#FFD60A", shadow: true),
            ],
        },
        _ => new SstvTxDocument
        {
            Background = "#102040",
            Layers =
            [
                PhotoSlot(),
                Text("CQ CQ", 0.06, 0.2, "#FFFFFF", shadow: true),
                Text("{SAT}", 0.40, 0.16, "#9AD1FF"),
                Bar(0.74, 0.26, "#D0000000"),
                Text("{CALL}", 0.75, 0.16, "#FFD60A"),
                Text("{GRID}  {UTC}", 0.90, 0.09, "#FFFFFF"),
            ],
        },
    };

    /// <summary>Carry the current background photo into an empty photo slot of <paramref name="next"/>.</summary>
    public static void CarryPhoto(SstvTxDocument current, SstvTxDocument next)
    {
        var photo = current.Layers.FirstOrDefault(l => l.Kind == SstvTxLayerKind.Image && !l.IsLogo && l.ImageId is not null);
        var slot = next.Layers.FirstOrDefault(l => l.Kind == SstvTxLayerKind.Image && l.ImageId is null);
        if (photo?.ImageId is { } id && slot is not null && current.Images.TryGetValue(id, out var data))
            slot.ImageId = next.AddImage(data);
    }

    /// <summary>Keep the logo where the operator put it when <paramref name="next"/> has none.</summary>
    public static void CarryLogo(SstvTxDocument current, SstvTxDocument next)
    {
        if (next.Layers.Any(l => l.IsLogo))
            return;
        foreach (var logo in current.Layers.Where(l => l.IsLogo))
        {
            if (logo.ImageId is not { } id || !current.Images.TryGetValue(id, out var data))
                continue;
            var copy = logo.Duplicate();
            copy.ImageId = next.AddImage(data);
            next.Layers.Add(copy);
        }
    }

    /// <summary>Swap the logo artwork saved in a layout for the current artwork.</summary>
    public static SstvTxDocument RefreshLogo(SstvTxDocument doc, Func<byte[]> logo)
    {
        foreach (var l in doc.Layers.Where(l => l.IsLogo))
            l.ImageId = doc.AddImage(logo());
        return doc;
    }

    /// <summary>An empty full-canvas image layer that the first loaded photo fills.</summary>
    private static SstvTxLayer PhotoSlot() => new()
    {
        Kind = SstvTxLayerKind.Image, X = 0, Y = 0, Width = 1, Height = 1, Stroke = "", Locked = true,
    };

    private static SstvTxLayer Bar(double y, double h, string fill) => new()
    {
        Kind = SstvTxLayerKind.Rectangle, X = 0, Y = y, Width = 1, Height = h, Fill = fill, Stroke = "",
    };

    private static SstvTxLayer Text(string text, double y, double h, string fill, bool shadow = false) => new()
    {
        Kind = SstvTxLayerKind.Text, Text = text, X = 0.04, Y = y, Width = 0.92, Height = h,
        FontSize = h * 0.8, Fill = fill, Stroke = "#000000", StrokeWidth = Math.Min(0.012, h * 0.06), Shadow = shadow,
    };
}

public sealed record SstvTxTemplateInfo(string Name, string Path);

public sealed record SstvTxHistoryEntry
{
    public DateTime SentUtc { get; init; }
    public string Mode { get; init; } = "";
    public string Satellite { get; init; } = "";
    public string ToCallsign { get; init; } = "";
    public string Report { get; init; } = "";
    public string PicturePath { get; init; } = "";
    public string DocumentPath { get; init; } = "";
}

/// <summary>Templates and sent pictures, in subfolders of the SSTV folder.</summary>
public sealed class SstvTxStore(string root)
{
    public const long MaxFileBytes = 64L * 1024 * 1024;
    public const int MaxHistory = 200;

    public string TemplateFolder => Path.Combine(root, "templates");
    public string HistoryFolder => Path.Combine(root, "tx-history");

    public IReadOnlyList<SstvTxTemplateInfo> ListTemplates()
    {
        if (!Directory.Exists(TemplateFolder))
            return [];
        return Directory.EnumerateFiles(TemplateFolder, "*.json")
            .Select(p => new SstvTxTemplateInfo(Path.GetFileNameWithoutExtension(p), p))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public SstvTxTemplateInfo SaveTemplate(string name, SstvTxDocument doc)
    {
        var safe = SafeName(name);
        if (safe.Length == 0)
            throw new ArgumentException("A template needs a name.", nameof(name));
        var copy = doc.Clone();
        copy.Name = safe;
        var path = Path.Combine(TemplateFolder, safe + ".json");
        WriteAtomic(path, copy.ToJson());
        return new SstvTxTemplateInfo(safe, path);
    }

    public SstvTxDocument Load(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
            throw new InvalidDataException("The SSTV layout file is too large.");
        return SstvTxDocument.FromJson(File.ReadAllText(path));
    }

    private string DraftPath => Path.Combine(root, "tx-draft.json");

    /// <summary>Keep the layout on the canvas for the next session.</summary>
    public void SaveDraft(SstvTxDocument doc) => WriteAtomic(DraftPath, doc.ToJson());

    public SstvTxDocument? LoadDraft() => File.Exists(DraftPath) ? Load(DraftPath) : null;

    public void DeleteTemplate(SstvTxTemplateInfo template)
    {
        if (IsInside(template.Path, TemplateFolder))
            File.Delete(template.Path);
    }

    public SstvTxHistoryEntry AddHistory(SstvImage image, SstvTxDocument doc, SstvMode mode, SstvTxMacroContext macros)
    {
        Directory.CreateDirectory(HistoryFolder);
        var stem = SstvPaths.PictureStem(macros.Utc, mode, macros.Satellite);
        var unique = stem;
        for (var i = 2; File.Exists(Path.Combine(HistoryFolder, unique + ".png")); i++)
            unique = $"{stem}_{i}";

        var entry = new SstvTxHistoryEntry
        {
            SentUtc = macros.Utc,
            Mode = mode.Id.ToString(),
            Satellite = macros.Satellite,
            ToCallsign = macros.ToCallsign,
            Report = macros.Report,
            PicturePath = Path.Combine(HistoryFolder, unique + ".png"),
            DocumentPath = Path.Combine(HistoryFolder, unique + ".json"),
        };
        SstvPngWriter.Save(image, entry.PicturePath);
        WriteAtomic(entry.DocumentPath, doc.ToJson());
        WriteAtomic(Path.Combine(HistoryFolder, unique + ".meta"),
            JsonSerializer.Serialize(entry with { PicturePath = "", DocumentPath = "" }));

        foreach (var old in ListHistory().Skip(MaxHistory))
            DeleteHistory(old);
        return entry;
    }

    /// <summary>Sent pictures, newest first.</summary>
    public IReadOnlyList<SstvTxHistoryEntry> ListHistory()
    {
        if (!Directory.Exists(HistoryFolder))
            return [];
        var list = new List<SstvTxHistoryEntry>();
        foreach (var meta in Directory.EnumerateFiles(HistoryFolder, "*.meta"))
        {
            try
            {
                var entry = JsonSerializer.Deserialize<SstvTxHistoryEntry>(File.ReadAllText(meta));
                var doc = Path.ChangeExtension(meta, ".json");
                if (entry is null || !File.Exists(doc))
                    continue;
                list.Add(entry with { PicturePath = Path.ChangeExtension(meta, ".png"), DocumentPath = doc });
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // A damaged entry must not hide the rest.
            }
        }

        return list.OrderByDescending(e => e.SentUtc).ToList();
    }

    public void DeleteHistory(SstvTxHistoryEntry entry)
    {
        if (!IsInside(entry.DocumentPath, HistoryFolder))
            return;
        foreach (var ext in new[] { ".png", ".json", ".meta" })
            File.Delete(Path.ChangeExtension(entry.DocumentPath, ext));
    }

    internal static string SafeName(string? name)
    {
        const string bad = "<>:\"/\\|?*";
        var chars = (name ?? "").Trim()
            .Select(c => char.IsControl(c) || bad.Contains(c) ? '-' : c).Take(80).ToArray();
        var safe = new string(chars).Trim(' ', '.');
        var upper = safe.ToUpper(CultureInfo.InvariantCulture);
        if (upper is "CON" or "PRN" or "AUX" or "NUL" || (upper.Length == 4 && (upper.StartsWith("COM") || upper.StartsWith("LPT"))))
            safe = "_" + safe;
        return safe;
    }

    private static bool IsInside(string path, string folder) =>
        !string.IsNullOrEmpty(path)
        && string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);

    private static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}
