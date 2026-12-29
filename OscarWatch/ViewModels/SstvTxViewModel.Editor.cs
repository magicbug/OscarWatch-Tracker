using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Sstv.Tx;

namespace OscarWatch.ViewModels;

public sealed partial class SstvTxLayerItem(string id) : ObservableObject
{
    public string Id { get; } = id;

    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _kindGlyph = "";
    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _isLocked;

    public override string ToString() => Label;
}

/// <summary>Layer list and properties of the selected layer.</summary>
public sealed partial class SstvTxViewModel
{
    private static readonly string[] LayerProperties =
    [
        nameof(HasLayer), nameof(CanMoveLayer), nameof(IsTextLayer), nameof(IsImageLayer), nameof(HasFillOption),
        nameof(LayerX), nameof(LayerY), nameof(LayerWidth), nameof(LayerHeight), nameof(LayerRotation),
        nameof(LayerOpacity), nameof(LayerOpacityText), nameof(LayerVisible), nameof(LayerLocked), nameof(FillOn), nameof(FillColour),
        nameof(StrokeOn), nameof(StrokeColour), nameof(StrokeWidth), nameof(SelectedFit), nameof(LayerText),
        nameof(SelectedFont), nameof(FontSize), nameof(Bold), nameof(Italic), nameof(Shadow), nameof(SelectedAlign),
        nameof(BackgroundColour),
    ];

    private bool _syncing;
    private bool _editing;
    private string? _syncedId;
    private Color _lastFill = Colors.White;
    private Color _lastStroke = Colors.Black;
    private string _penColour = "#FFD60A";
    private double _penWidth = 0.015;

    public IReadOnlyList<SstvTxChoice<SstvTxTool>> ToolOptions { get; }
    public IReadOnlyList<SstvTxChoice<SstvTxFit>> FitOptions { get; }
    public IReadOnlyList<SstvTxChoice<SstvTxAlign>> AlignOptions { get; }
    public List<SstvTxChoice<string>> FontOptions { get; }
    public string MacroHint => string.Join(" ", SstvTxMacroContext.Macros);

    /// <summary>Layers, top first.</summary>
    public ObservableCollection<SstvTxLayerItem> Layers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFreehandTool))]
    private SstvTxChoice<SstvTxTool> _selectedTool;
    [ObservableProperty] private SstvTxLayerItem? _selectedLayer;
    [ObservableProperty] private int _sideTab;

    public bool IsFreehandTool => SelectedTool?.Value == SstvTxTool.Freehand;

    private SstvTxLayer? L => Editor.Selected;

    public bool HasLayer => L is not null;
    public bool CanMoveLayer => L is { Locked: false };
    public bool IsTextLayer => L?.Kind == SstvTxLayerKind.Text;
    public bool IsImageLayer => L is { Kind: SstvTxLayerKind.Image, IsLogo: false };
    public bool HasFillOption => L?.Kind is SstvTxLayerKind.Rectangle or SstvTxLayerKind.Ellipse or SstvTxLayerKind.Text;

    public Color BackgroundColour
    {
        get => ToColour(Editor.Document.Background, Colors.Black);
        set
        {
            var opaque = Color.FromRgb(value.R, value.G, value.B);
            if (!CanEdit || opaque == BackgroundColour)
                return;
            _editing = true;
            try { Editor.Edit(d => d.Background = ToHex(opaque), "background"); }
            finally { _editing = false; }
        }
    }

    public double LayerX { get => Pct(L?.X); set => SetNum(l => l.X, (l, v) => l.X = v, value / 100, -2, 3); }
    public double LayerY { get => Pct(L?.Y); set => SetNum(l => l.Y, (l, v) => l.Y = v, value / 100, -2, 3); }
    public double LayerWidth { get => Pct(L?.Width); set => SetNum(l => l.Width, (l, v) => l.Width = v, value / 100, SstvTxGeometry.MinSize, 4); }
    public double LayerHeight { get => Pct(L?.Height); set => SetNum(l => l.Height, (l, v) => l.Height = v, value / 100, SstvTxGeometry.MinSize, 4); }
    public double LayerRotation { get => Math.Round(L?.Rotation ?? 0, 1); set => SetNum(l => l.Rotation, (l, v) => l.Rotation = SstvTxGeometry.NormaliseAngle(v), value, -360, 360, 0.05); }
    public double LayerOpacity { get => Pct(L?.Opacity ?? 1); set => SetNum(l => l.Opacity, (l, v) => l.Opacity = v, value / 100, 0, 1); }
    public string LayerOpacityText => $"{LayerOpacity:0}%";
    public double FontSize { get => Pct(L?.FontSize ?? 0.12); set => SetNum(l => l.FontSize, (l, v) => l.FontSize = v, value / 100, 0.02, 1); }

    public double StrokeWidth
    {
        get => Math.Round((L?.StrokeWidth ?? 0.01) * 100, 2);
        set => SetNum(l => l.StrokeWidth, (l, v) => { l.StrokeWidth = v; if (IsPen(l)) _penWidth = v; }, value / 100, 0.001, 0.1, 0.00005);
    }

    public bool LayerVisible { get => L?.Visible ?? true; set => Set(l => l.Visible, (l, v) => l.Visible = v, value); }
    public bool LayerLocked { get => L?.Locked ?? false; set => Set(l => l.Locked, (l, v) => l.Locked = v, value); }
    public bool Bold { get => L?.Bold ?? false; set => Set(l => l.Bold, (l, v) => l.Bold = v, value); }
    public bool Italic { get => L?.Italic ?? false; set => Set(l => l.Italic, (l, v) => l.Italic = v, value); }
    public bool Shadow { get => L?.Shadow ?? false; set => Set(l => l.Shadow, (l, v) => l.Shadow = v, value); }

    public string LayerText
    {
        get => L?.Text ?? "";
        set
        {
            value ??= "";
            if (value.Length > SstvTxDocument.MaxTextLength)
                value = value[..SstvTxDocument.MaxTextLength];
            Set(l => l.Text, (l, v) => l.Text = v, value, coalesce: true);
        }
    }

    public bool FillOn
    {
        get => SstvTxComposer.ParseColour(L?.Fill) is not null;
        set => Set(l => SstvTxComposer.ParseColour(l.Fill) is not null, (l, v) => l.Fill = v ? ToHex(_lastFill) : "", value);
    }

    public bool StrokeOn
    {
        get => SstvTxComposer.ParseColour(L?.Stroke) is not null;
        set => Set(l => SstvTxComposer.ParseColour(l.Stroke) is not null, (l, v) =>
        {
            l.Stroke = v ? ToHex(_lastStroke) : "";
            if (v && l.StrokeWidth <= 0) l.StrokeWidth = 0.01;
        }, value);
    }

    public Color FillColour
    {
        get => ToColour(L?.Fill, _lastFill);
        set
        {
            if (!FillOn) return;
            _lastFill = value;
            Set(l => ToColour(l.Fill, value), (l, v) => l.Fill = ToHex(v), value, coalesce: true);
        }
    }

    public Color StrokeColour
    {
        get => ToColour(L?.Stroke, _lastStroke);
        set
        {
            if (!StrokeOn) return;
            _lastStroke = value;
            Set(l => ToColour(l.Stroke, value), (l, v) => { l.Stroke = ToHex(v); if (IsPen(l)) _penColour = l.Stroke; }, value, coalesce: true);
        }
    }

    public SstvTxChoice<SstvTxFit>? SelectedFit
    {
        get => FitOptions.FirstOrDefault(o => o.Value == L?.Fit);
        set { if (value is not null) Set(l => l.Fit, (l, v) => l.Fit = v, value.Value); }
    }

    public SstvTxChoice<SstvTxAlign>? SelectedAlign
    {
        get => AlignOptions.FirstOrDefault(o => o.Value == L?.Align);
        set { if (value is not null) Set(l => l.Align, (l, v) => l.Align = v, value.Value); }
    }

    public SstvTxChoice<string>? SelectedFont
    {
        get => FontOptions.FirstOrDefault(o => string.Equals(o.Value, L?.FontFamily ?? "", StringComparison.OrdinalIgnoreCase)) ?? FontOptions[0];
        set
        {
            if (value is not null && value != SelectedFont)
                Set(l => l.FontFamily, (l, v) => l.FontFamily = v, value.Value);
        }
    }

    private static bool IsPen(SstvTxLayer l) => l.Kind is not (SstvTxLayerKind.Text or SstvTxLayerKind.Image);
    private static double Pct(double? v) => Math.Round((v ?? 0) * 100, 1);

    private void SetNum(Func<SstvTxLayer, double> get, Action<SstvTxLayer, double> set, double value, double min, double max,
        double epsilon = 0.0005, [CallerMemberName] string name = "")
    {
        if (L is not { } l || !double.IsFinite(value))
            return;
        value = Math.Clamp(value, min, max);
        // Controls round what they show; that must not count as an edit.
        if (Math.Abs(get(l) - value) > epsilon)
            Set(get, set, value, coalesce: true, name);
    }

    private void Set<T>(Func<SstvTxLayer, T> get, Action<SstvTxLayer, T> set, T value, bool coalesce = false, [CallerMemberName] string name = "")
    {
        if (_syncing || !CanEdit || L is not { } l || EqualityComparer<T>.Default.Equals(get(l), value))
            return;
        _editing = true;
        try { Editor.Edit(_ => set(l, value), coalesce ? name + l.Id : null); }
        finally { _editing = false; }
        if (!coalesce)
            SyncProperties();
    }

    private static Color ToColour(string? hex, Color fallback) =>
        SstvTxComposer.ParseColour(hex) is { } c ? Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue) : fallback;

    private static string ToHex(Color c) =>
        c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    partial void OnSelectedToolChanged(SstvTxChoice<SstvTxTool> value)
    {
        if (value is not null)
            Editor.Tool = value.Value;
        CanvasChanged?.Invoke();
    }

    partial void OnSelectedLayerChanged(SstvTxLayerItem? value)
    {
        if (_syncing)
            return;
        Editor.SelectedId = value?.Id;
        SyncEditor();
        CanvasChanged?.Invoke();
    }

    public void PointerDown(double x, double y, double tolerance)
    {
        if (!CanEdit)
            return;
        Editor.PenColour = _penColour;
        Editor.PenWidth = _penWidth;
        Editor.PointerDown(x, y, tolerance);
        SyncEditor();
        CanvasChanged?.Invoke();
    }

    public void PointerMove(double x, double y, bool snap)
    {
        if (CanEdit)
            Editor.PointerMove(x, y, snap);
    }

    public void PointerUp() => Editor.PointerUp();

    private void OnEdited()
    {
        _dirty = true;
        if (Editor.IsDragging)
        {
            SyncProperties();
        }
        else
        {
            SyncEditor(properties: !_editing);
        }

        Render();
    }

    private void SyncProperties()
    {
        if (_syncedId != Editor.SelectedId)
        {
            _syncedId = Editor.SelectedId;
            Editor.EndCoalescing();
        }

        _lastFill = ToColour(L?.Fill, Colors.White);
        _lastStroke = ToColour(L?.Stroke, Colors.Black);
        _syncing = true;
        try
        {
            foreach (var p in LayerProperties)
                OnPropertyChanged(p);
        }
        finally { _syncing = false; }
    }

    private void SyncEditor(bool properties = true)
    {
        var layers = Editor.Document.Layers;
        _syncing = true;
        try
        {
            var same = layers.Count == Layers.Count;
            for (var i = 0; same && i < layers.Count; i++)
                same = Layers[i].Id == layers[layers.Count - 1 - i].Id;
            if (!same)
            {
                Layers.Clear();
                for (var i = layers.Count - 1; i >= 0; i--)
                    Layers.Add(new SstvTxLayerItem(layers[i].Id));
            }

            for (var i = 0; i < layers.Count; i++)
            {
                var src = layers[layers.Count - 1 - i];
                Layers[i].Label = LayerLabel(src);
                Layers[i].KindGlyph = LayerKindGlyph(src);
                Layers[i].IsVisible = src.Visible;
                Layers[i].IsLocked = src.Locked;
            }
            SelectedLayer = Layers.FirstOrDefault(i => i.Id == Editor.SelectedId);
        }
        finally { _syncing = false; }

        if (SelectedTool?.Value != Editor.Tool)
            SelectedTool = ToolOptions.First(o => o.Value == Editor.Tool);
        if (properties)
            SyncProperties();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        DeleteLayerCommand.NotifyCanExecuteChanged();
        DuplicateLayerCommand.NotifyCanExecuteChanged();
        LayerUpCommand.NotifyCanExecuteChanged();
        LayerDownCommand.NotifyCanExecuteChanged();
    }

    private static string LayerKindGlyph(SstvTxLayer l) => l.Kind switch
    {
        SstvTxLayerKind.Text => "T",
        SstvTxLayerKind.Image when l.IsLogo => "★",
        SstvTxLayerKind.Image => "▣",
        SstvTxLayerKind.Rectangle => "▭",
        SstvTxLayerKind.Ellipse => "◯",
        SstvTxLayerKind.Line => "╱",
        SstvTxLayerKind.Freehand => "✎",
        _ => "•",
    };

    [RelayCommand]
    private void ToggleLayerVisibility(SstvTxLayerItem? item)
    {
        if (!CanEdit || item is null)
            return;
        var target = Editor.Document.Layers.FirstOrDefault(l => l.Id == item.Id);
        if (target is null)
            return;
        Editor.Edit(_ => target.Visible = !target.Visible);
    }

    private string LayerLabel(SstvTxLayer l)
    {
        var label = l.Kind switch
        {
            SstvTxLayerKind.Text when !string.IsNullOrWhiteSpace(l.Text) => l.Text.ReplaceLineEndings(" "),
            SstvTxLayerKind.Image when l.IsLogo => "OscarWatch",
            SstvTxLayerKind.Image when l.ImageId is null => _l.Get("Sstv.Tx.EmptyPhoto"),
            SstvTxLayerKind.Image or SstvTxLayerKind.Text => _l.Get($"Sstv.Tx.Kind.{l.Kind}"),
            _ => _l.Get($"Sstv.Tx.Tool.{l.Kind}"),
        };
        if (!l.Visible) label += $" ({_l.Get("Sstv.Tx.Hidden")})";
        if (l.Locked) label += $" ({_l.Get("Sstv.Tx.Locked")})";
        return label;
    }

    private bool CanUndo() => Editor.CanUndo;
    private bool CanRedo() => Editor.CanRedo;
    private bool LayerSelected() => L is not null;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() { if (CanEdit) Editor.Undo(); }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() { if (CanEdit) Editor.Redo(); }

    [RelayCommand(CanExecute = nameof(LayerSelected))]
    private void DeleteLayer() { if (CanEdit) Editor.DeleteSelected(); }

    [RelayCommand(CanExecute = nameof(LayerSelected))]
    private void DuplicateLayer() { if (CanEdit) { Editor.DuplicateSelected(); SyncEditor(); CanvasChanged?.Invoke(); } }

    [RelayCommand(CanExecute = nameof(LayerSelected))]
    private void LayerUp() { if (CanEdit) Editor.MoveSelected(1); }

    [RelayCommand(CanExecute = nameof(LayerSelected))]
    private void LayerDown() { if (CanEdit) Editor.MoveSelected(-1); }

    [RelayCommand]
    private void AddText() => AddLayer(new SstvTxLayer
    {
        Kind = SstvTxLayerKind.Text, Text = "{CALL}", X = 0.1, Y = 0.4, Width = 0.8, Height = 0.2,
        FontSize = 0.14, Fill = "#FFFFFF", Stroke = "#000000", StrokeWidth = 0.012,
    });

    [RelayCommand]
    private void AddStamp() => AddLayer(SstvTxStarterTemplates.CallsignStamp());

    [RelayCommand]
    private void AddLogo()
    {
        if (!CanEdit)
            return;
        Editor.Tool = SstvTxTool.Select;
        Try("add logo", () => Editor.AddLogo(Sstv.SstvTxFonts.Logo));
        SideTab = 0;
        SyncEditor();
        CanvasChanged?.Invoke();
    }

    /// <summary>Add the chosen shape without dragging, for keyboard use.</summary>
    [RelayCommand]
    private void AddShape()
    {
        var tool = Editor.Tool == SstvTxTool.Select || Editor.Tool == SstvTxTool.Freehand ? SstvTxTool.Rectangle : Editor.Tool;
        AddSpecificShape(tool);
    }

    [RelayCommand]
    private void AddSpecificShape(SstvTxTool tool)
    {
        if (!CanEdit)
            return;
        if (tool == SstvTxTool.Freehand)
        {
            SelectedTool = ToolOptions.First(o => o.Value == SstvTxTool.Freehand);
            return;
        }

        if (tool == SstvTxTool.Select)
        {
            SelectedTool = ToolOptions.First(o => o.Value == SstvTxTool.Select);
            return;
        }

        var shape = SstvTxEditor.NewShape(tool);
        shape.Stroke = _penColour;
        shape.StrokeWidth = _penWidth;
        AddLayer(shape);
    }

    [RelayCommand]
    private void ExitFreehand()
    {
        SelectedTool = ToolOptions.First(o => o.Value == SstvTxTool.Select);
    }

    [RelayCommand]
    private void NewLayout()
    {
        if (CanEdit)
            Editor.Replace(new SstvTxDocument());
    }

    private void AddLayer(SstvTxLayer layer)
    {
        if (!CanEdit)
            return;
        Editor.Tool = SstvTxTool.Select;
        Editor.Add(layer);
        SideTab = 0;
        SyncEditor();
        CanvasChanged?.Invoke();
    }

    public void Nudge(double dx, double dy)
    {
        if (CanEdit)
            Editor.Nudge(dx, dy);
    }
}
