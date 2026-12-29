using OscarWatch.Core.Sstv;
using OscarWatch.Core.Sstv.Tx;
using OscarWatch.Sstv;
using SkiaSharp;

namespace OscarWatch.Tests.Sstv;

public sealed class SstvTxComposerTests : IDisposable
{
    internal static readonly SstvTxMacroContext Macros =
        new("mm9sql", "IO85", "RS-44", new DateTime(2026, 12, 29, 16, 5, 0, DateTimeKind.Utc), "g4abc", "595", "Robot 36");

    private readonly SstvTxComposer _composer = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ow-sstv-tx-" + Guid.NewGuid().ToString("N"));

    public SstvTxComposerTests() => Assert.Equal(2, SstvTxFonts.EnsureLoaded());

    public void Dispose()
    {
        _composer.Dispose();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static SstvTxDocument Doc(params SstvTxLayer[] layers) => new() { Background = "#000000", Layers = [.. layers] };

    private static SstvTxLayer Rect(string fill, double x = 0, double y = 0, double w = 1, double h = 1) =>
        new() { Kind = SstvTxLayerKind.Rectangle, Fill = fill, Stroke = "", X = x, Y = y, Width = w, Height = h };

    private SstvImage Draw(SstvTxDocument doc, int w = 200, int h = 100) => _composer.Compose(doc, w, h, Macros);

    private static void AssertColour((byte R, byte G, byte B) actual, int r, int g, int b, int tol = 3)
    {
        Assert.InRange(actual.R, r - tol, r + tol);
        Assert.InRange(actual.G, g - tol, g + tol);
        Assert.InRange(actual.B, b - tol, b + tol);
    }

    [Fact]
    public void Every_mode_gets_its_own_size()
    {
        var doc = SstvTxStarterTemplates.Create(SstvTxStarter.CallsignBar);
        foreach (var mode in SstvModeTable.All)
        {
            var image = _composer.Compose(doc, mode, Macros);
            Assert.Equal((mode.Width, mode.Height), (image.Width, image.Height));
        }
    }

    [Theory]
    [InlineData(SstvTxFit.Fill, 0, 50, 0, 255, 0)]
    [InlineData(SstvTxFit.Fit, 50, 2, 0, 0, 0)]
    [InlineData(SstvTxFit.Fit, 2, 50, 255, 0, 0)]
    [InlineData(SstvTxFit.Stretch, 2, 2, 255, 0, 0)]
    public void Photos_fit_their_box(SstvTxFit fit, int x, int y, int r, int g, int b)
    {
        // A wide photo: red ends and a green middle, placed in a square.
        var photo = new SstvImage(200, 100);
        for (var py = 0; py < 100; py++)
            for (var px = 0; px < 200; px++)
                if (px is >= 40 and < 160) photo.SetPixel(px, py, 0, 255, 0); else photo.SetPixel(px, py, 255, 0, 0);
        var doc = Doc();
        doc.Layers.Add(new SstvTxLayer { Kind = SstvTxLayerKind.Image, ImageId = doc.AddImage(SstvTxComposer.EncodePng(photo)), Fit = fit, X = 0, Y = 0, Width = 1, Height = 1, Stroke = "" });
        AssertColour(Draw(doc, 100, 100).GetPixel(x, y), r, g, b);
    }

    [Fact]
    public void Shrinking_fine_detail_averages_it()
    {
        var fine = new SstvImage(800, 800);
        for (var y = 0; y < 800; y++)
            for (var x = (y & 1); x < 800; x += 2)
                fine.SetPixel(x, y, 255, 255, 255);
        var doc = Doc();
        doc.Layers.Add(new SstvTxLayer { Kind = SstvTxLayerKind.Image, ImageId = doc.AddImage(SstvTxComposer.EncodePng(fine)), X = 0.103, Y = 0.103, Width = 0.5, Height = 0.5, Stroke = "" });
        var image = Draw(doc, 100, 100);
        for (var i = 15; i < 55; i++)
            Assert.InRange((int)image.GetPixel(i, i).R, 115, 140);
    }

    [Fact]
    public void Layers_stack_fade_and_hide()
    {
        var top = Rect("#0000FF");
        var doc = Doc(Rect("#FF0000"), top);
        AssertColour(Draw(doc).GetPixel(10, 10), 0, 0, 255);
        top.Opacity = 0.5;
        AssertColour(Draw(doc).GetPixel(10, 10), 128, 0, 128);
        top.Opacity = 1;
        top.Visible = false;
        AssertColour(Draw(doc).GetPixel(10, 10), 255, 0, 0);
        top.Visible = true;
        Assert.True(doc.MoveLayer(top.Id, -1));
        Assert.False(doc.MoveLayer(top.Id, -1));
        AssertColour(Draw(doc).GetPixel(10, 10), 255, 0, 0);
    }

    [Fact]
    public void Rotation_turns_about_the_centre()
    {
        var bar = Rect("#FFFFFF", 0.1, 0.45, 0.8, 0.1);
        bar.Rotation = 90;
        var image = Draw(Doc(bar), 100, 100);
        AssertColour(image.GetPixel(50, 20), 255, 255, 255);
        AssertColour(image.GetPixel(20, 50), 0, 0, 0);
    }

    [Fact]
    public void Shapes_and_strokes_are_drawn()
    {
        var ellipse = Rect("#00FF00");
        ellipse.Kind = SstvTxLayerKind.Ellipse;
        var image = Draw(Doc(ellipse), 100, 100);
        AssertColour(image.GetPixel(50, 50), 0, 255, 0);
        AssertColour(image.GetPixel(3, 3), 0, 0, 0);

        foreach (var kind in new[] { SstvTxLayerKind.Line, SstvTxLayerKind.Freehand })
        {
            var line = new SstvTxLayer { Kind = kind, Stroke = "#FFFFFF", StrokeWidth = 0.06 };
            SstvTxGeometry.SetPath(line, [(10, 50), (90, 50)], 100, 100);
            AssertColour(Draw(Doc(line), 100, 100).GetPixel(50, 50), 255, 255, 255);
        }
    }

    [Fact]
    public void Macros_expand()
    {
        Assert.Equal("MM9SQL IO85 RS-44 16:05Z 2026-12-29 G4ABC 595 Robot 36 {OTHER}",
            Macros.Expand("{CALL} {grid} {SAT} {UTC} {DATE} {TO} {RSV} {MODE} {OTHER}"));
        Assert.Equal("", Macros.Expand(null));
        Assert.Equal("{CALL}", (Macros with { Satellite = "{CALL}" }).Expand("{SAT}"));
    }

    [Fact]
    public void Macro_text_draws_the_same_as_typed_text()
    {
        var a = SstvTxStarterTemplates.CallsignStamp();
        var b = a.Clone();
        b.Text = "MM9SQL IO85";
        var image = Draw(Doc(a), 320, 240);
        Assert.Contains(image.Rgb, v => v > 200);
        Assert.Equal(image.Rgb, Draw(Doc(b), 320, 240).Rgb);
    }

    [Theory]
    [InlineData(SstvTxAlign.Left)]
    [InlineData(SstvTxAlign.Centre)]
    [InlineData(SstvTxAlign.Right)]
    public void Outlined_text_stays_inside_its_box(SstvTxAlign align)
    {
        var text = new SstvTxLayer
        {
            Kind = SstvTxLayerKind.Text, Text = "A VERY LONG LINE OF TEXT\nSECOND", X = 0.25, Y = 0.25, Width = 0.5, Height = 0.5,
            FontSize = 0.5, Fill = "#FFFFFF", Stroke = "#FF0000", StrokeWidth = 0.02, Shadow = true, Align = align, Italic = true,
        };
        var doc = Doc(text);
        doc.Background = "#0000FF";
        var image = Draw(doc, 320, 240);
        var inked = 0;
        var outlined = 0;
        for (var y = 0; y < 240; y++)
        {
            for (var x = 0; x < 320; x++)
            {
                var (r, g, b) = image.GetPixel(x, y);
                if (x is >= 80 and < 240 && y is >= 60 and < 180)
                {
                    if (g > 128) inked++;
                    if (r > 128 && g < 64) outlined++;
                }
                else
                {
                    Assert.Equal((0, 0, 255), (r, g, b));
                }
            }
        }

        Assert.True(inked > 100);
        Assert.True(outlined > 100);
    }

    [Fact]
    public void Unknown_fonts_and_scripts_do_not_fail()
    {
        var t = SstvTxStarterTemplates.CallsignStamp();
        t.FontFamily = "No Such Font";
        t.Text = "Привет 日本 ไทย";
        Draw(Doc(t));
    }

    [Fact]
    public void Every_starter_draws_and_round_trips()
    {
        foreach (var starter in Enum.GetValues<SstvTxStarter>())
        {
            var doc = SstvTxStarterTemplates.Create(starter);
            var copy = SstvTxDocument.FromJson(doc.ToJson());
            Assert.Equal(Draw(doc, 320, 240).Rgb, Draw(copy, 320, 240).Rgb);
        }
    }

    [Fact]
    public void Templates_save_load_and_delete()
    {
        var store = new SstvTxStore(_dir);
        Assert.Empty(store.ListTemplates());
        var doc = SstvTxStarterTemplates.Create(SstvTxStarter.PhotoCallsign);
        var photo = new SstvImage(8, 8);
        doc.Layers[0].ImageId = doc.AddImage(SstvTxComposer.EncodePng(photo));
        doc.AddImage([1, 2, 3]);
        doc.Layers[1].Rotation = 12.5;

        var info = store.SaveTemplate("My/CQ: card", doc);
        Assert.Equal("My-CQ- card", info.Name);
        Assert.Equal(info, Assert.Single(store.ListTemplates()));
        var loaded = store.Load(info.Path);
        Assert.Single(loaded.Images);
        Assert.Equal(12.5, loaded.Layers[1].Rotation);
        Assert.Equal(doc.Layers[1].Text, loaded.Layers[1].Text);

        store.DeleteTemplate(info);
        Assert.Empty(store.ListTemplates());
        Assert.Throws<ArgumentException>(() => store.SaveTemplate("  ", doc));
        Assert.Equal("_CON", SstvTxStore.SafeName("CON"));
    }

    [Fact]
    public void Damaged_or_hostile_layouts_are_handled()
    {
        Assert.Throws<InvalidDataException>(() => SstvTxDocument.FromJson("{nope"));
        Assert.Throws<InvalidDataException>(() => SstvTxDocument.FromJson("null"));
        Assert.Throws<InvalidDataException>(() => SstvTxDocument.FromJson("{\"version\":99}"));
        var doc = SstvTxDocument.FromJson("""
            {"background":null,"images":null,"layers":[null,{"id":"a","width":1e9,"opacity":7,"text":null,"points":null},{"id":"a","kind":"Image","imageId":"missing"}]}
            """);
        Assert.Equal(2, doc.Layers.Count);
        Assert.Equal(4, doc.Layers[0].Width);
        Assert.Equal(1, doc.Layers[0].Opacity);
        Assert.NotEqual(doc.Layers[0].Id, doc.Layers[1].Id);
        Draw(doc);
    }

    [Fact]
    public void History_is_written_and_reloaded()
    {
        var store = new SstvTxStore(_dir);
        var mode = SstvModeTable.Robot36;
        var doc = SstvTxStarterTemplates.Create(SstvTxStarter.Reply);
        var image = _composer.Compose(doc, mode, Macros);
        var first = store.AddHistory(image, doc, mode, Macros);
        var second = store.AddHistory(image, doc, mode, Macros);
        var later = store.AddHistory(image, doc, mode, Macros with { Utc = Macros.Utc.AddMinutes(1) });
        File.WriteAllText(Path.Combine(store.HistoryFolder, "broken.meta"), "???");

        Assert.NotEqual(first.PicturePath, second.PicturePath);
        Assert.True(File.Exists(first.PicturePath));
        var list = store.ListHistory();
        Assert.Equal(3, list.Count);
        Assert.Equal(later, list[0]);
        Assert.Equal(image.Rgb, _composer.Compose(store.Load(first.DocumentPath), mode, Macros).Rgb);

        store.DeleteHistory(first);
        Assert.Equal(2, store.ListHistory().Count);
    }

    [Fact]
    public void Undo_and_redo_restore_the_document()
    {
        var undo = new SstvTxUndoStack(2);
        var doc = Doc(Rect("#FF0000"));
        Assert.Null(undo.Undo(doc));
        undo.Push(doc);
        doc.Layers[0].Fill = "#00FF00";
        doc = undo.Undo(doc)!;
        Assert.Equal("#FF0000", doc.Layers[0].Fill);
        doc = undo.Redo(doc)!;
        Assert.Equal("#00FF00", doc.Layers[0].Fill);
        undo.Push(doc); undo.Push(doc); undo.Push(doc);
        doc = undo.Undo(doc)!;
        doc = undo.Undo(doc)!;
        Assert.False(undo.CanUndo);
        undo.Push(doc);
        Assert.False(undo.CanRedo);
    }

    [Fact]
    public void Geometry_hits_moves_resizes_and_rotates()
    {
        var bottom = Rect("#FFFFFF");
        var top = Rect("#FFFFFF", 0.25, 0.25, 0.5, 0.5);
        var doc = Doc(bottom, top);
        Assert.Same(top, SstvTxGeometry.HitTest(doc, 50, 50, 100, 100));
        top.Locked = true;
        Assert.Same(bottom, SstvTxGeometry.HitTest(doc, 50, 50, 100, 100));

        var start = top.Clone();
        SstvTxGeometry.Move(top, start, 10, -5, 100, 100);
        Assert.Equal(0.35, top.X, 6);
        Assert.Equal(0.20, top.Y, 6);

        SstvTxGeometry.Resize(top, start, 1, 1, 95, 85, 100, 100);
        Assert.Equal(0.25, top.X, 6);
        Assert.Equal(0.7, top.Width, 6);
        Assert.Equal(0.6, top.Height, 6);

        start.Rotation = 90;
        var anchor = SstvTxGeometry.ToCanvas(start, -25, -25, 100, 100);
        top = start.Clone();
        SstvTxGeometry.Resize(top, start, 1, 1, 10, 90, 100, 100);
        var moved = SstvTxGeometry.ToCanvas(top, -top.Width * 50, -top.Height * 50, 100, 100);
        Assert.Equal(anchor.X, moved.X, 6);
        Assert.Equal(anchor.Y, moved.Y, 6);

        Assert.Equal(90, SstvTxGeometry.RotationTowards(start, 90, 50, 100, 100), 6);
        Assert.Equal(-170, SstvTxGeometry.NormaliseAngle(190), 6);
    }

    [Fact]
    public void Import_shrinks_large_photos_and_refuses_rubbish()
    {
        using var bitmap = new SKBitmap(3200, 800);
        bitmap.Erase(SKColors.Red);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        var (encoded, w, h) = SstvTxComposer.ImportImage(data.ToArray());
        Assert.Equal((1600, 400), (w, h));
        Assert.NotEmpty(encoded);
        Assert.Throws<InvalidDataException>(() => SstvTxComposer.ImportImage([1, 2, 3, 4]));
    }
}
