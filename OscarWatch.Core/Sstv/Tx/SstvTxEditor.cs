namespace OscarWatch.Core.Sstv.Tx;

public enum SstvTxTool
{
    Select,
    Rectangle,
    Ellipse,
    Line,
    Freehand,
}

/// <summary>Editing state of the picture builder: selection, undo and pointer gestures in canvas pixels.</summary>
public sealed class SstvTxEditor(SstvTxDocument document)
{
    private enum Gesture { None, Move, Resize, Rotate, Draw }

    private readonly SstvTxUndoStack _undo = new();
    private Gesture _gesture;
    private SstvTxDocument? _before;
    private SstvTxLayer? _start;
    private (double X, double Y) _origin;
    private (int X, int Y) _corner;
    private readonly List<(double X, double Y)> _path = [];
    private bool _changed;
    private string? _coalesceKey;

    public SstvTxDocument Document { get; private set; } = document;
    public string? SelectedId { get; set; }
    public SstvTxLayer? Selected => Document.Find(SelectedId);
    public SstvTxTool Tool { get; set; }
    public double Width { get; set; } = 320;
    public double Height { get; set; } = 240;
    public bool CanUndo => _undo.CanUndo;
    public bool CanRedo => _undo.CanRedo;
    public bool IsDragging => _gesture != Gesture.None;

    /// <summary>Distance of the rotate handle above the box, in canvas pixels.</summary>
    public double HandleReach { get; set; } = 16;

    public string PenColour { get; set; } = "#FFD60A";
    public double PenWidth { get; set; } = 0.015;

    public event Action? Changed;

    /// <summary>Apply a change. Consecutive changes with the same <paramref name="coalesce"/> key undo as one.</summary>
    public void Edit(Action<SstvTxDocument> change, string? coalesce = null)
    {
        if (coalesce is null || coalesce != _coalesceKey)
            _undo.Push(Document);
        _coalesceKey = coalesce;
        change(Document);
        Changed?.Invoke();
    }

    public void EndCoalescing() => _coalesceKey = null;

    public void Replace(SstvTxDocument next)
    {
        SelectedId = null;
        Edit(_ => Document = next);
    }

    public void Undo() => Restore(_undo.Undo(Document));
    public void Redo() => Restore(_undo.Redo(Document));

    private void Restore(SstvTxDocument? doc)
    {
        if (doc is null)
            return;
        Document = doc;
        _coalesceKey = null;
        if (Selected is null)
            SelectedId = null;
        Changed?.Invoke();
    }

    public SstvTxLayer? Add(SstvTxLayer layer, bool atBottom = false)
    {
        if (Document.Layers.Count >= SstvTxDocument.MaxLayers)
            return null;
        Edit(d => d.Layers.Insert(atBottom ? 0 : d.Layers.Count, layer));
        SelectedId = layer.Id;
        return layer;
    }

    /// <summary>Fill the selected image layer or an empty photo slot, or else add a new image layer.</summary>
    public SstvTxLayer? PlaceImage(byte[] encoded, int imageWidth, int imageHeight, bool inset = false)
    {
        var target = inset ? null
            : Selected is { Kind: SstvTxLayerKind.Image, IsLogo: false } s ? s
            : Document.Layers.FirstOrDefault(l => l.Kind == SstvTxLayerKind.Image && l.ImageId is null);
        if (target is not null)
        {
            Edit(d => target.ImageId = d.AddImage(encoded));
            SelectedId = target.Id;
            return target;
        }

        if (Document.Layers.Count >= SstvTxDocument.MaxLayers)
            return null;
        var layer = new SstvTxLayer { Kind = SstvTxLayerKind.Image, X = 0, Y = 0, Width = 1, Height = 1, Stroke = "" };
        var hasBackground = Document.Layers.Any(l => l.Kind == SstvTxLayerKind.Image && !l.IsLogo);
        if (inset || hasBackground)
        {
            var aspect = (double)imageWidth / Math.Max(1, imageHeight);
            layer.Width = 0.35;
            layer.Height = Math.Clamp(0.35 * Width / aspect / Height, 0.1, 0.6);
            layer.X = 0.6;
            layer.Y = 0.3;
            layer.Stroke = "#FFFFFF";
        }

        Edit(d =>
        {
            layer.ImageId = d.AddImage(encoded);
            d.Layers.Insert(inset || hasBackground ? d.Layers.Count : 0, layer);
        });
        SelectedId = layer.Id;
        return layer;
    }

    /// <summary>Add a square logo layer in a free corner, or select the one already there.</summary>
    public SstvTxLayer? AddLogo(byte[] encoded)
    {
        if (Document.Layers.FirstOrDefault(l => l.IsLogo) is { } existing)
        {
            if (!existing.Visible)
                Edit(_ => existing.Visible = true);
            SelectedId = existing.Id;
            return existing;
        }

        if (Document.Layers.Count >= SstvTxDocument.MaxLayers)
            return null;
        var h = 0.32;
        var w = h * Height / Width;
        var my = 0.03;
        var mx = my * Height / Width;
        // Start in the corner that covers the least text.
        double Covered((double X, double Y) p) => Document.Layers
            .Where(l => l.Visible && l.Kind == SstvTxLayerKind.Text)
            .Sum(l => Math.Max(0, Math.Min(p.X + w, l.X + l.Width) - Math.Max(p.X, l.X))
                * Math.Max(0, Math.Min(p.Y + h, l.Y + l.Height) - Math.Max(p.Y, l.Y)));
        var (right, bottom) = (1 - w - mx, 1 - h - my);
        var at = new[] { (X: right, Y: bottom), (X: right, Y: my), (X: mx, Y: bottom), (X: mx, Y: my) }.MinBy(Covered);
        var layer = new SstvTxLayer
        {
            Kind = SstvTxLayerKind.Image, IsLogo = true, Name = "OscarWatch", Fit = SstvTxFit.Fit, Stroke = "",
            Width = w, Height = h, X = at.X, Y = at.Y,
        };
        Edit(d =>
        {
            layer.ImageId = d.AddImage(encoded);
            d.Layers.Add(layer);
        });
        SelectedId = layer.Id;
        return layer;
    }

    public void DeleteSelected()
    {
        if (Selected is not { } l)
            return;
        SelectedId = null;
        Edit(d => d.Layers.Remove(l));
    }

    public void DuplicateSelected()
    {
        if (Selected is not { } l || Document.Layers.Count >= SstvTxDocument.MaxLayers)
            return;
        var copy = l.Duplicate();
        copy.X += 0.03;
        copy.Y += 0.03;
        copy.Locked = false;
        Edit(d => d.Layers.Insert(d.Layers.IndexOf(l) + 1, copy));
        SelectedId = copy.Id;
    }

    public void MoveSelected(int delta)
    {
        if (Selected is not { } l)
            return;
        var i = Document.Layers.IndexOf(l);
        if (Math.Clamp(i + delta, 0, Document.Layers.Count - 1) != i)
            Edit(d => d.MoveLayer(l.Id, delta));
    }

    public void Nudge(double dx, double dy)
    {
        if (Selected is not { Locked: false } l)
            return;
        var start = l.Clone();
        Edit(_ => SstvTxGeometry.Move(l, start, dx, dy, Width, Height), "nudge" + l.Id);
    }

    public (double X, double Y) Corner(SstvTxLayer l, int sx, int sy) =>
        SstvTxGeometry.ToCanvas(l, sx * l.Width * Width / 2, sy * l.Height * Height / 2, Width, Height);

    public (double X, double Y) RotateHandle(SstvTxLayer l) =>
        SstvTxGeometry.ToCanvas(l, 0, -l.Height * Height / 2 - HandleReach, Width, Height);

    public static readonly (int X, int Y)[] Corners = [(-1, -1), (1, -1), (1, 1), (-1, 1)];

    public void PointerDown(double x, double y, double tolerance)
    {
        PointerUp();
        _coalesceKey = null;
        _origin = (x, y);
        _changed = false;
        _before = Document.Clone();

        if (Tool != SstvTxTool.Select)
        {
            if (Document.Layers.Count >= SstvTxDocument.MaxLayers)
                return;
            var layer = NewShape(Tool);
            layer.Stroke = PenColour;
            layer.StrokeWidth = PenWidth;
            Document.Layers.Add(layer);
            SelectedId = layer.Id;
            _path.Clear();
            _path.Add((x, y));
            _gesture = Gesture.Draw;
            _changed = true;
            UpdateShape(layer, x, y);
            Changed?.Invoke();
            return;
        }

        bool Near((double X, double Y) p) => Math.Abs(p.X - x) <= tolerance && Math.Abs(p.Y - y) <= tolerance;

        if (Selected is { Locked: false, Visible: true } current)
        {
            if (Near(RotateHandle(current)))
            {
                Begin(Gesture.Rotate, current);
                return;
            }

            foreach (var c in Corners)
            {
                if (Near(Corner(current, c.X, c.Y)))
                {
                    _corner = c;
                    Begin(Gesture.Resize, current);
                    return;
                }
            }
        }

        var hit = SstvTxGeometry.HitTest(Document, x, y, Width, Height, tolerance / 2);
        SelectedId = hit?.Id;
        if (hit is not null)
            Begin(Gesture.Move, hit);
    }

    private void Begin(Gesture g, SstvTxLayer l)
    {
        _gesture = g;
        _start = l.Clone();
    }

    public void PointerMove(double x, double y, bool snap = false)
    {
        if (_gesture == Gesture.None || Selected is not { } l)
            return;
        if (!_changed && Math.Abs(x - _origin.X) + Math.Abs(y - _origin.Y) < 1)
            return;
        _changed = true;
        switch (_gesture)
        {
            case Gesture.Move:
                SstvTxGeometry.Move(l, _start!, x - _origin.X, y - _origin.Y, Width, Height);
                break;
            case Gesture.Resize:
                if (l.IsLogo)
                    SstvTxGeometry.ResizeKeepingAspect(l, _start!, _corner.X, _corner.Y, x, y, Width, Height);
                else
                    SstvTxGeometry.Resize(l, _start!, _corner.X, _corner.Y, x, y, Width, Height);
                break;
            case Gesture.Rotate:
                l.Rotation = SstvTxGeometry.RotationTowards(l, x, y, Width, Height, snap);
                break;
            case Gesture.Draw:
                UpdateShape(l, Math.Clamp(x, 0, Width), Math.Clamp(y, 0, Height));
                break;
        }

        Changed?.Invoke();
    }

    public void PointerUp()
    {
        if (_gesture == Gesture.None)
            return;
        if (_gesture == Gesture.Draw && Tool != SstvTxTool.Freehand)
            Tool = SstvTxTool.Select;
        _gesture = Gesture.None;
        if (_changed && _before is not null)
            _undo.Push(_before);
        _before = null;
        _start = null;
        Changed?.Invoke();
    }

    public static SstvTxLayer NewShape(SstvTxTool tool)
    {
        var kind = tool switch
        {
            SstvTxTool.Ellipse => SstvTxLayerKind.Ellipse,
            SstvTxTool.Line => SstvTxLayerKind.Line,
            SstvTxTool.Freehand => SstvTxLayerKind.Freehand,
            _ => SstvTxLayerKind.Rectangle,
        };
        var layer = new SstvTxLayer { Kind = kind, Fill = "", Stroke = "#FFD60A", StrokeWidth = 0.015 };
        if (kind == SstvTxLayerKind.Line)
            layer.Points = [new(0, 1), new(1, 0)];
        return layer;
    }

    private void UpdateShape(SstvTxLayer l, double x, double y)
    {
        var tiny = Math.Abs(x - _origin.X) < Width * 0.02 && Math.Abs(y - _origin.Y) < Height * 0.02;
        switch (l.Kind)
        {
            case SstvTxLayerKind.Freehand:
                var last = _path[^1];
                if (Math.Abs(x - last.X) + Math.Abs(y - last.Y) >= 1.5 && _path.Count < SstvTxDocument.MaxPoints)
                    _path.Add((x, y));
                SstvTxGeometry.SetPath(l, _path, Width, Height);
                break;
            case SstvTxLayerKind.Line:
                SstvTxGeometry.SetPath(l, [_origin, tiny ? (_origin.X + Width * 0.2, _origin.Y) : (x, y)], Width, Height);
                break;
            default:
                if (tiny)
                {
                    // A click without a drag still leaves a usable shape.
                    l.Width = 0.3;
                    l.Height = 0.2;
                    l.X = _origin.X / Width - 0.15;
                    l.Y = _origin.Y / Height - 0.1;
                }
                else
                {
                    l.X = Math.Min(x, _origin.X) / Width;
                    l.Y = Math.Min(y, _origin.Y) / Height;
                    l.Width = Math.Max(SstvTxGeometry.MinSize, Math.Abs(x - _origin.X) / Width);
                    l.Height = Math.Max(SstvTxGeometry.MinSize, Math.Abs(y - _origin.Y) / Height);
                }
                break;
        }
    }
}
