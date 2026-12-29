using Avalonia.Media;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Services;
using OscarWatch.Core.Sstv;
using OscarWatch.Core.Sstv.Tx;
using OscarWatch.Localization;
using OscarWatch.Sstv;
using OscarWatch.Tests.Hardware;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests.Sstv;

[Collection(SstvTransmitCollection.Name)]
public sealed class SstvTxViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ow-sstv-vm-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingRigController _rig = new();
    private readonly FakeSstvTxAudio _audio;
    private readonly FakeSstvTxHost _host;
    private readonly SettingsService _settings;
    private readonly SstvTxViewModel _vm;
    private TimeSpan? _left;
    private readonly OscarWatch.Services.QsoLogbookEntryBridge _logbook = new();

    public SstvTxViewModelTests()
    {
        Directory.CreateDirectory(_dir);
        _settings = new SettingsService(Path.Combine(_dir, "settings.json"));
        _settings.Current.GroundStation.Callsign = "MM9SQL";
        _settings.Current.Sstv.PttMethod = PttMethod.Cat;
        _settings.Current.Sstv.PttLeadMs = 0;
        _settings.Current.Sstv.PttTailMs = 0;
        _settings.Current.Sstv.TxMode = nameof(SstvModeId.MartinM4);
        _audio = new FakeSstvTxAudio(_rig);
        _host = new FakeSstvTxHost(_rig) { Settings = _settings.Current.Sstv };
        _vm = Create();
    }

    private SstvTxViewModel Create() =>
        new(_settings, LocalizationService.Instance, _host, new SstvTransmitService(_rig, _audio, _host), () => _dir, _ => _left, logbook: _logbook);

    [Fact]
    public void Log_qso_needs_a_callsign_and_opens_the_logbook_with_the_contact()
    {
        var opened = 0;
        _logbook.OpenLogbookRequested += (_, _) => opened++;
        Assert.False(_vm.LogQsoCommand.CanExecute(null));
        _vm.ToCallsign = "cq cq";
        Assert.False(_vm.LogQsoCommand.CanExecute(null));

        _vm.ToCallsign = " g4abc ";
        _vm.Report = "575";
        Assert.True(_vm.LogQsoCommand.CanExecute(null));
        _vm.LogQsoCommand.Execute(null);

        Assert.Equal(1, opened);
        Assert.Contains("G4ABC", _vm.StatusText);
        using var logbook = QsoLogbookCorrespondentLookupTests.CreateViewModel();
        _logbook.Attach(logbook);
        Assert.Equal("G4ABC", logbook.Call);
        Assert.Equal("575", logbook.RstSent);
        Assert.Equal("SSTV", logbook.StationMode);
        Assert.Equal(_vm.SelectedMode.Name, logbook.Comment);
    }

    public void Dispose()
    {
        _vm.Dispose();
        _settings.Dispose();
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void Preview_follows_the_mode_and_the_choice_is_saved()
    {
        _vm.SelectedMode = SstvModeTable.Pd120;
        Assert.Equal(640, _vm.Preview!.Width);
        Assert.Equal(496, _vm.Preview.Height);
        Assert.Equal("Pd120", _settings.Current.Sstv.TxMode);
        Assert.Contains("640×496", _vm.DurationText);
    }

    [Fact]
    public void Layers_are_listed_top_first_and_follow_edits()
    {
        var count = _vm.Layers.Count;
        _vm.AddTextCommand.Execute(null);
        Assert.Equal(count + 1, _vm.Layers.Count);
        Assert.Same(_vm.Layers[0], _vm.SelectedLayer);
        Assert.True(_vm.IsTextLayer);

        _vm.LayerText = "H";
        _vm.LayerText = "Hello";
        Assert.Equal("Hello", _vm.Layers[0].Label);
        _vm.UndoCommand.Execute(null);
        Assert.Equal("{CALL}", _vm.LayerText);
        _vm.RedoCommand.Execute(null);
        Assert.Equal("Hello", _vm.LayerText);

        var id = _vm.SelectedLayer!.Id;
        _vm.LayerDownCommand.Execute(null);
        Assert.Equal(id, _vm.Layers[1].Id);
        Assert.Equal(id, _vm.SelectedLayer!.Id);
        _vm.DuplicateLayerCommand.Execute(null);
        Assert.NotEqual(id, _vm.SelectedLayer!.Id);
        _vm.DeleteLayerCommand.Execute(null);
        Assert.False(_vm.HasLayer);
    }

    [Fact]
    public void Properties_edit_the_selected_layer()
    {
        _vm.AddShapeCommand.Execute(null);
        var l = _vm.Editor.Selected!;
        Assert.False(_vm.FillOn);
        _vm.FillOn = true;
        _vm.FillColour = Color.FromArgb(128, 255, 0, 0);
        Assert.Equal("#80FF0000", l.Fill);
        _vm.FillOn = false;
        Assert.Equal("", l.Fill);
        _vm.LayerX = 10;
        _vm.LayerRotation = 45;
        _vm.LayerOpacity = 50;
        Assert.Equal(0.1, l.X, 6);
        Assert.Equal(45, l.Rotation);
        Assert.Equal(0.5, l.Opacity, 6);
        _vm.LayerLocked = true;
        Assert.False(_vm.CanMoveLayer);
    }

    [Fact]
    public void Showing_rounded_values_is_not_an_edit()
    {
        _vm.SelectedLayer = _vm.Layers[0];
        _vm.LayerX = _vm.LayerX;
        _vm.FontSize = _vm.FontSize;
        _vm.StrokeWidth = _vm.StrokeWidth;
        _vm.FillColour = _vm.FillColour;
        _vm.BackgroundColour = _vm.BackgroundColour;
        Assert.False(_vm.Editor.CanUndo);
    }

    [Fact]
    public void Dragging_moves_resizes_rotates_and_draws()
    {
        _vm.NewLayoutCommand.Execute(null);
        _vm.AddShapeCommand.Execute(null);
        var ed = _vm.Editor;
        var (w, h) = (ed.Width, ed.Height);

        _vm.PointerDown(w / 2, h / 2, 4);
        _vm.PointerMove(w / 2 + w / 10, h / 2, false);
        _vm.PointerUp();
        Assert.Equal(0.35, ed.Selected!.X, 6);

        var c = ed.Corner(ed.Selected, 1, 1);
        _vm.PointerDown(c.X, c.Y, 4);
        _vm.PointerMove(c.X + w / 10, c.Y, false);
        _vm.PointerUp();
        Assert.Equal(0.6, ed.Selected.Width, 6);

        var r = ed.RotateHandle(ed.Selected);
        var centre = SstvTxGeometry.Centre(ed.Selected, w, h);
        _vm.PointerDown(r.X, r.Y, 4);
        _vm.PointerMove(centre.X + 50, centre.Y, false);
        _vm.PointerUp();
        Assert.Equal(90, ed.Selected.Rotation, 6);

        _vm.SelectedTool = _vm.ToolOptions.First(t => t.Value == SstvTxTool.Ellipse);
        _vm.PointerDown(10, 10, 4);
        _vm.PointerMove(80, 60, false);
        _vm.PointerUp();
        Assert.Equal(SstvTxLayerKind.Ellipse, ed.Selected!.Kind);
        Assert.Equal(SstvTxTool.Select, _vm.SelectedTool.Value);

        _vm.SelectedTool = _vm.ToolOptions.First(t => t.Value == SstvTxTool.Freehand);
        _vm.PointerDown(10, 10, 4);
        _vm.PointerMove(30, 40, false);
        _vm.PointerMove(60, 20, false);
        _vm.PointerUp();
        Assert.Equal(3, ed.Selected!.Points.Count);
        Assert.Equal(SstvTxTool.Freehand, _vm.SelectedTool.Value);
    }

    [Fact]
    public async Task Photos_fill_the_slot_and_survive_a_template_change()
    {
        var path = Path.Combine(_dir, "photo.png");
        SstvPngWriter.Save(new SstvImage(40, 30), path);
        await _vm.ImportImageAsync(path);
        var id = _vm.Editor.Document.Layers[0].ImageId;
        Assert.NotNull(id);

        _vm.SelectedTemplate = _vm.Templates.First(t => t.Starter == SstvTxStarter.Reply);
        _vm.LoadTemplateCommand.Execute(null);
        Assert.Equal(id, _vm.Editor.Document.Layers[0].ImageId);

        _vm.TemplateName = "Mine";
        _vm.SaveTemplateCommand.Execute(null);
        Assert.True(_vm.CanDeleteTemplate);
        _vm.DeleteTemplateCommand.Execute(null);
        Assert.DoesNotContain(_vm.Templates, t => t.Saved is not null);

        var bad = Path.Combine(_dir, "bad.png");
        File.WriteAllText(bad, "nope");
        _vm.StatusText = "";
        await _vm.ImportImageAsync(bad);
        Assert.NotEqual("", _vm.StatusText);
    }

    [Fact]
    public void Logo_can_be_placed_and_is_not_mistaken_for_a_photo()
    {
        _vm.NewLayoutCommand.Execute(null);
        var ed = _vm.Editor;
        _vm.AddLogoCommand.Execute(null);
        var logo = ed.Selected!;
        Assert.True(logo.IsLogo);
        Assert.Equal("OscarWatch", _vm.SelectedLayer!.Label);
        Assert.Equal(logo.Width * ed.Width, logo.Height * ed.Height, 6);
        Assert.Contains(_vm.Preview!.Rgb, b => b > 120);

        var c = ed.Corner(logo, -1, -1);
        _vm.PointerDown(c.X, c.Y, 4);
        _vm.PointerMove(c.X - 20, c.Y - 5, false);
        _vm.PointerUp();
        Assert.True(logo.Height > 0.33);
        Assert.Equal(logo.Width * ed.Width, logo.Height * ed.Height, 6);

        var id = logo.ImageId;
        ed.PlaceImage(SstvTxComposer.EncodePng(new SstvImage(8, 8)), 8, 8);
        Assert.Equal(id, logo.ImageId);
        Assert.Equal(1, ed.Document.Layers[0].Width);

        _vm.AddLogoCommand.Execute(null);
        Assert.Same(logo, ed.Selected);

        var x = logo.X;
        _vm.SelectedTemplate = _vm.Templates.First(t => t.Starter == SstvTxStarter.Reply);
        _vm.LoadTemplateCommand.Execute(null);
        var kept = SstvTxDocument.FromJson(ed.Document.ToJson()).Layers.Single(l => l.IsLogo);
        Assert.Equal(x, kept.X, 6);
        Assert.Equal(512, SstvTxComposer.ImportImage(SstvTxFonts.Logo).Width);

        var old = new SstvTxDocument();
        var stale = new SstvTxEditor(old).AddLogo(SstvTxComposer.EncodePng(new SstvImage(4, 4)))!;
        SstvTxStarterTemplates.RefreshLogo(old, () => SstvTxFonts.Logo);
        Assert.Equal(id, stale.ImageId);
    }

    [Fact]
    public async Task Sending_writes_history_that_can_be_reloaded()
    {
        _vm.ToCallsign = "G0ABC";
        await _vm.TransmitCommand.ExecuteAsync(null);
        var item = Assert.Single(_vm.History);
        Assert.Contains("G0ABC", item.Label);

        _vm.NewLayoutCommand.Execute(null);
        _vm.ToCallsign = "";
        _vm.SelectedMode = SstvModeTable.Robot36;
        _vm.SelectedHistory = item;
        _vm.LoadHistoryCommand.Execute(null);
        Assert.NotEmpty(_vm.Editor.Document.Layers);
        Assert.Equal("G0ABC", _vm.ToCallsign);
        Assert.Equal(SstvModeId.MartinM4, _vm.SelectedMode.Id);
    }

    [Fact]
    public async Task Closing_aborts_and_keeps_the_draft()
    {
        _vm.AddTextCommand.Execute(null);
        var count = _vm.Editor.Document.Layers.Count;
        _audio.Hang = true;
        var run = _vm.TransmitCommand.ExecuteAsync(null);
        await _audio.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(_vm.CanEdit);
        _vm.Tick();
        Assert.NotNull(_vm.SentFraction);
        _vm.Close();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(_vm.History);
        Assert.Null(_vm.SentFraction);

        using var again = Create();
        Assert.Equal(count, again.Editor.Document.Layers.Count);
    }

    [Fact]
    public async Task A_short_pass_needs_a_second_press()
    {
        _host.Station = FakeSstvTxHost.Ready with { NoradId = "1" };
        _left = TimeSpan.FromSeconds(5);
        await _vm.TransmitCommand.ExecuteAsync(null);
        Assert.NotEqual("", _vm.WarningText);
        Assert.Empty(_vm.History);
        await _vm.TransmitCommand.ExecuteAsync(null);
        Assert.Single(_vm.History);
    }

    [Fact]
    public async Task Full_duplex_shows_the_downlink()
    {
        _vm.SelectedDuplex = _vm.DuplexOptions.First(o => o.Value == SstvDuplexMode.Full);
        Assert.Equal(SstvDuplexMode.Full, _settings.Current.Sstv.Duplex);
        await _vm.TransmitCommand.ExecuteAsync(null);
        Assert.Equal(2, _vm.SideTab);
        var image = new SstvImage(4, 4);
        _vm.ShowDownlink(image, "rx");
        Assert.Same(image, _vm.LoopbackImage);
        Assert.Equal("rx", _vm.LoopbackText);
    }

    [Fact]
    public void A_closed_gate_disables_transmit()
    {
        _host.Station = FakeSstvTxHost.Ready with { ElevationDeg = -3 };
        _vm.RefreshGate();
        Assert.False(_vm.TransmitCommand.CanExecute(null));
        _vm.BlockBelowHorizon = false;
        Assert.True(_vm.TransmitCommand.CanExecute(null));
    }

    [Fact]
    public async Task Loopback_shows_the_decoded_picture()
    {
        await _vm.LoopbackCommand.ExecuteAsync(null);
        Assert.NotNull(_vm.LoopbackImage);
        Assert.Equal(2, _vm.SideTab);
    }

    [Fact]
    public void Every_enum_has_a_string()
    {
        var keys = Enum.GetNames<SstvTxBlock>().Skip(1).Select(n => "Sstv.Tx.Block." + n)
            .Concat(Enum.GetNames<SstvTxTool>().Select(n => "Sstv.Tx.Tool." + n))
            .Concat(Enum.GetNames<SstvTxFit>().Select(n => "Sstv.Tx.Fit." + n))
            .Concat(Enum.GetNames<SstvTxAlign>().Select(n => "Sstv.Tx.Align." + n))
            .Concat(Enum.GetNames<SstvTxStarter>().Select(n => "Sstv.Tx.Starter." + n))
            .Concat(new[] { "Image", "Text" }.Select(n => "Sstv.Tx.Kind." + n));
        Assert.All(keys, k => Assert.NotEqual(k, LocalizationService.Instance.Get(k)));
    }

    [Fact]
    public void New_ui_helpers_track_qso_visibility_guides_and_level()
    {
        _vm.TxLevel = 0.48;
        Assert.Equal("48%", _vm.TxLevelPercentText);

        Assert.False(_vm.ResetQsoCommand.CanExecute(null));
        _vm.ToCallsign = "G4ABC";
        _vm.Report = "575";
        Assert.True(_vm.ResetQsoCommand.CanExecute(null));
        _vm.ResetQsoCommand.Execute(null);
        Assert.Equal("", _vm.ToCallsign);
        Assert.Equal("595", _vm.Report);
        Assert.False(_vm.ResetQsoCommand.CanExecute(null));

        var item = _vm.Layers[0];
        Assert.NotEqual("", item.KindGlyph);
        Assert.True(item.IsVisible);
        _vm.ToggleLayerVisibilityCommand.Execute(item);
        Assert.False(item.IsVisible);
        _vm.ToggleLayerVisibilityCommand.Execute(item);
        Assert.True(item.IsVisible);

        var redrawn = false;
        _vm.CanvasChanged += () => redrawn = true;
        _vm.ShowGuides = true;
        Assert.True(redrawn);
    }
}
