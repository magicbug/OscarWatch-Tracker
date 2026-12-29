using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OscarWatch.Core.Sstv.Tx;

public enum SstvTxLayerKind
{
    Image,
    Rectangle,
    Ellipse,
    Line,
    Freehand,
    Text,
}

public enum SstvTxFit
{
    /// <summary>Cover the box and crop what spills over.</summary>
    Fill,
    /// <summary>Show the whole picture, letterboxed.</summary>
    Fit,
    Stretch,
}

public enum SstvTxAlign
{
    Left,
    Centre,
    Right,
}

/// <summary>A point inside a layer's box, 0 to 1 on each axis.</summary>
public readonly record struct SstvTxPoint(double X, double Y);

/// <summary>
/// One layer of a transmit picture. Position and size are fractions of the canvas, and font
/// size and stroke widths are fractions of its height, so a layout follows any mode.
/// </summary>
public sealed class SstvTxLayer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public SstvTxLayerKind Kind { get; set; }
    public string Name { get; set; } = "";

    public double X { get; set; } = 0.25;
    public double Y { get; set; } = 0.25;
    public double Width { get; set; } = 0.5;
    public double Height { get; set; } = 0.5;
    /// <summary>Clockwise degrees about the centre of the box.</summary>
    public double Rotation { get; set; }
    public double Opacity { get; set; } = 1;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }

    /// <summary>Fill or text colour as #RRGGBB or #AARRGGBB. Empty for none.</summary>
    public string Fill { get; set; } = "#FFFFFF";
    /// <summary>Stroke or text outline colour. Empty for none.</summary>
    public string Stroke { get; set; } = "#000000";
    public double StrokeWidth { get; set; } = 0.01;

    public string? ImageId { get; set; }
    public SstvTxFit Fit { get; set; } = SstvTxFit.Fill;
    /// <summary>The OscarWatch logo. It keeps its proportions and is never treated as a photo.</summary>
    public bool IsLogo { get; set; }

    /// <summary>Line ends or freehand path, inside the box.</summary>
    public List<SstvTxPoint> Points { get; set; } = [];

    public string Text { get; set; } = "";
    public string FontFamily { get; set; } = "";
    public double FontSize { get; set; } = 0.12;
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public bool Shadow { get; set; }
    public SstvTxAlign Align { get; set; } = SstvTxAlign.Centre;

    public SstvTxLayer Clone()
    {
        var copy = (SstvTxLayer)MemberwiseClone();
        copy.Points = [.. Points];
        return copy;
    }

    public SstvTxLayer Duplicate()
    {
        var copy = Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        return copy;
    }
}

/// <summary>A transmit picture before it is drawn: a background and layers, bottom first.</summary>
public sealed class SstvTxDocument
{
    public const int CurrentVersion = 1;
    public const int MaxLayers = 200;
    public const int MaxPoints = 5000;
    public const int MaxTextLength = 500;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public int Version { get; set; } = CurrentVersion;
    public string Name { get; set; } = "";
    public string Background { get; set; } = "#102040";
    public List<SstvTxLayer> Layers { get; set; } = [];

    /// <summary>Encoded pictures used by image layers, keyed by content hash. The arrays are never changed.</summary>
    public Dictionary<string, byte[]> Images { get; set; } = [];

    public string AddImage(byte[] encoded)
    {
        var id = Convert.ToHexString(SHA256.HashData(encoded))[..24];
        Images[id] = encoded;
        return id;
    }

    public SstvTxLayer? Find(string? id) => id is null ? null : Layers.FirstOrDefault(l => l.Id == id);

    public SstvTxDocument Clone() => new()
    {
        Version = Version,
        Name = Name,
        Background = Background,
        Layers = Layers.Select(l => l.Clone()).ToList(),
        Images = new Dictionary<string, byte[]>(Images),
    };

    /// <summary>Move a layer up (positive) or down the stack. Returns false when it cannot move.</summary>
    public bool MoveLayer(string id, int delta)
    {
        var from = Layers.FindIndex(l => l.Id == id);
        if (from < 0)
            return false;
        var to = Math.Clamp(from + delta, 0, Layers.Count - 1);
        if (to == from)
            return false;
        var layer = Layers[from];
        Layers.RemoveAt(from);
        Layers.Insert(to, layer);
        return true;
    }

    public string ToJson()
    {
        var copy = Clone();
        var used = copy.Layers.Where(l => l.ImageId is not null).Select(l => l.ImageId!).ToHashSet();
        foreach (var key in copy.Images.Keys.Where(k => !used.Contains(k)).ToList())
            copy.Images.Remove(key);
        return JsonSerializer.Serialize(copy, Json);
    }

    /// <summary>Read a saved document. Throws <see cref="InvalidDataException"/> when it cannot be used.</summary>
    public static SstvTxDocument FromJson(string json)
    {
        SstvTxDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<SstvTxDocument>(json, Json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The SSTV layout could not be read.", ex);
        }

        if (doc is null)
            throw new InvalidDataException("The SSTV layout is empty.");
        if (doc.Version > CurrentVersion)
            throw new InvalidDataException($"SSTV layout version {doc.Version} is newer than this application.");
        doc.Sanitise();
        return doc;
    }

    private void Sanitise()
    {
        Name ??= "";
        Background ??= "#000000";
        Images = (Images ?? []).Where(p => p.Value is { Length: > 0 }).ToDictionary(p => p.Key, p => p.Value);
        Layers = (Layers ?? []).Where(l => l is not null).Take(MaxLayers).ToList();
        var ids = new HashSet<string>();
        foreach (var l in Layers)
        {
            if (string.IsNullOrEmpty(l.Id) || !ids.Add(l.Id))
            {
                l.Id = Guid.NewGuid().ToString("N");
                ids.Add(l.Id);
            }

            l.Name ??= "";
            l.Fill ??= "";
            l.Stroke ??= "";
            l.FontFamily ??= "";
            l.Text ??= "";
            if (l.Text.Length > MaxTextLength)
                l.Text = l.Text[..MaxTextLength];
            l.X = Math.Clamp(l.X, -2, 3);
            l.Y = Math.Clamp(l.Y, -2, 3);
            l.Width = Math.Clamp(l.Width, 0.005, 4);
            l.Height = Math.Clamp(l.Height, 0.005, 4);
            l.Rotation = SstvTxGeometry.NormaliseAngle(l.Rotation);
            l.Opacity = Math.Clamp(l.Opacity, 0, 1);
            l.StrokeWidth = Math.Clamp(l.StrokeWidth, 0, 0.2);
            l.FontSize = Math.Clamp(l.FontSize, 0.02, 1);
            l.Points = (l.Points ?? []).Take(MaxPoints)
                .Select(p => new SstvTxPoint(Math.Clamp(p.X, 0, 1), Math.Clamp(p.Y, 0, 1))).ToList();
        }
    }
}

/// <summary>Values filled into text macros when the picture is drawn.</summary>
public sealed record SstvTxMacroContext(
    string Callsign = "",
    string Grid = "",
    string Satellite = "",
    DateTime Utc = default,
    string ToCallsign = "",
    string Report = "",
    string ModeName = "")
{
    public static readonly IReadOnlyList<string> Macros = ["{CALL}", "{GRID}", "{SAT}", "{UTC}", "{DATE}", "{TO}", "{RSV}", "{MODE}"];

    private static readonly Regex Pattern = new(@"\{([A-Za-z]+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Replace known macros in one pass. Unknown macros are left as typed.</summary>
    public string Expand(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        return Pattern.Replace(text, m => m.Groups[1].Value.ToUpperInvariant() switch
        {
            "CALL" => Callsign.Trim().ToUpperInvariant(),
            "GRID" => Grid.Trim(),
            "SAT" => Satellite.Trim(),
            "UTC" => Utc.ToString("HH:mm'Z'", CultureInfo.InvariantCulture),
            "DATE" => Utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "TO" => ToCallsign.Trim().ToUpperInvariant(),
            "RSV" => Report.Trim(),
            "MODE" => ModeName,
            _ => m.Value,
        });
    }
}

/// <summary>Undo and redo for a document, kept as snapshots.</summary>
public sealed class SstvTxUndoStack(int limit = 100)
{
    private readonly List<SstvTxDocument> _undo = [];
    private readonly Stack<SstvTxDocument> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Remember the document as it was before a change.</summary>
    public void Push(SstvTxDocument before)
    {
        _undo.Add(before.Clone());
        if (_undo.Count > limit)
            _undo.RemoveAt(0);
        _redo.Clear();
    }

    public SstvTxDocument? Undo(SstvTxDocument current)
    {
        if (_undo.Count == 0)
            return null;
        _redo.Push(current.Clone());
        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        return previous;
    }

    public SstvTxDocument? Redo(SstvTxDocument current)
    {
        if (!_redo.TryPop(out var next))
            return null;
        _undo.Add(current.Clone());
        return next;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
