using OscarWatch.Core.Dxcc;
using OscarWatch.Core.HamQth;
using OscarWatch.Core.Models;
using OscarWatch.Core.Qrz;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public class QsoLogbookCorrespondentLookupTests
{
    [Fact]
    public async Task New_contact_replaces_name_and_grid_from_the_latest_qso()
    {
        var repo = new FakeLogbookRepository();
        repo.LatestByCall["G0ABC"] = Qso("G0ABC", "Bob", "IO91");
        using var vm = CreateViewModel(repo);
        await SelectLogbookAsync(vm);

        vm.Name = "Alice";
        vm.Grid = "JO62";
        vm.Comment = "keep me";
        vm.Call = "G0ABC";

        Assert.Equal("Bob", vm.Name);
        Assert.Equal("IO91", vm.Grid);
        Assert.Equal("keep me", vm.Comment);
    }

    [Fact]
    public async Task New_contact_clears_name_and_grid_when_the_callsign_is_cleared()
    {
        using var vm = CreateViewModel(new FakeLogbookRepository());
        await SelectLogbookAsync(vm);

        vm.Name = "Alice";
        vm.Grid = "JO62";
        vm.Comment = "keep me";
        vm.Call = "G0";

        Assert.Equal("", vm.Name);
        Assert.Equal("", vm.Grid);
        Assert.Equal("keep me", vm.Comment);
    }

    [Fact]
    public async Task New_contact_clears_name_and_grid_when_lookup_finds_nothing()
    {
        using var vm = CreateViewModel(new FakeLogbookRepository());
        await SelectLogbookAsync(vm);

        vm.Name = "Alice";
        vm.Grid = "JO62";
        vm.Comment = "keep me";
        vm.Call = "M0XYZ";

        Assert.Equal("", vm.Name);
        Assert.Equal("", vm.Grid);
        Assert.Equal("keep me", vm.Comment);
    }

    [Fact]
    public async Task Editing_a_qso_keeps_the_saved_name_and_grid()
    {
        var saved = Qso("G0ABC", "Alice", "JO62", comment: "note");
        var repo = new FakeLogbookRepository();
        repo.LatestByCall["G0ABC"] = saved;
        repo.LatestByCall["M0XYZ"] = Qso("M0XYZ", "Bob", "IO91");
        using var vm = CreateViewModel(repo);
        await SelectLogbookAsync(vm);

        vm.SelectedQso = QsoRowViewModel.From(saved, use24Hour: true, LocalizationService.Instance);
        vm.BeginEditSelectedQsoCommand.Execute(null);
        vm.Call = "M0XYZ";

        Assert.Equal("Alice", vm.Name);
        Assert.Equal("JO62", vm.Grid);
        Assert.Equal("note", vm.Comment);
    }

    [Fact]
    public async Task Editing_a_qso_saves_the_utc_date_time_and_mode()
    {
        var saved = new QsoRecord
        {
            Id = 7,
            LogbookId = 1,
            Call = "G0ABC",
            GridSquare = "JO62",
            QsoUtc = new DateTime(2026, 10, 23, 8, 15, 42, 123, DateTimeKind.Utc),
            Mode = "FM",
            ModeRx = "FM",
            SatName = "SO-50",
            CreatedUtc = DateTime.UtcNow
        };
        var repo = new FakeLogbookRepository();
        using var vm = CreateViewModel(repo);
        await SelectLogbookAsync(vm);

        vm.SelectedQso = QsoRowViewModel.From(saved, use24Hour: true, LocalizationService.Instance);
        vm.BeginEditSelectedQsoCommand.Execute(null);
        vm.EditQsoDate = new DateTimeOffset(2026, 10, 22, 0, 0, 0, TimeSpan.FromHours(1));
        vm.EditQsoTime = new TimeSpan(19, 4, 5);
        vm.EditMode = "usb/lsb";

        await vm.CommitQsoCommand.ExecuteAsync(null);

        Assert.NotNull(repo.LastUpdate);
        Assert.Equal(new DateTime(2026, 10, 22, 19, 4, 5, DateTimeKind.Utc), repo.LastUpdate.QsoUtc);
        Assert.Equal("USB", repo.LastUpdate.Mode);
        Assert.Equal("LSB", repo.LastUpdate.ModeRx);
        Assert.Equal("SO-50", repo.LastUpdate.SatName);
        Assert.False(vm.IsEditingQso);
    }

    [Fact]
    public async Task Editing_a_qso_keeps_modes_and_subsecond_time_when_those_fields_are_unchanged()
    {
        var qsoUtc = new DateTime(2026, 10, 23, 8, 15, 42, 123, DateTimeKind.Utc);
        var saved = new QsoRecord
        {
            Id = 8,
            LogbookId = 1,
            Call = "G0ABC",
            GridSquare = "JO62",
            QsoUtc = qsoUtc,
            Mode = "USB",
            ModeRx = "LSB",
            CreatedUtc = DateTime.UtcNow
        };
        var repo = new FakeLogbookRepository();
        using var vm = CreateViewModel(repo);
        await SelectLogbookAsync(vm);

        vm.SelectedQso = QsoRowViewModel.From(saved, use24Hour: true, LocalizationService.Instance);
        vm.BeginEditSelectedQsoCommand.Execute(null);
        vm.Comment = "corrected";

        await vm.CommitQsoCommand.ExecuteAsync(null);

        Assert.NotNull(repo.LastUpdate);
        Assert.Equal(qsoUtc, repo.LastUpdate.QsoUtc);
        Assert.Equal("USB", repo.LastUpdate.Mode);
        Assert.Equal("LSB", repo.LastUpdate.ModeRx);
        Assert.Equal("corrected", repo.LastUpdate.Comment);
    }

    [Fact]
    public async Task Decoded_call_runs_the_lookup_and_a_decoded_locator_replaces_its_grid()
    {
        var repo = new FakeLogbookRepository();
        repo.LatestByCall["G4ABC"] = Qso("G4ABC", "Bob", "IO91");
        using var vm = CreateViewModel(repo);
        await SelectLogbookAsync(vm);
        vm.RstSent = "579";

        Assert.True(vm.FillFromDecode("g4abc", null));
        Assert.Equal("G4ABC", vm.Call);
        Assert.Equal("Bob", vm.Name);
        Assert.Equal("IO91", vm.Grid);

        Assert.True(vm.FillFromDecode(null, "IO85"));
        Assert.Equal("IO85", vm.Grid);
        Assert.Equal("G4ABC", vm.Call);
        Assert.Equal("579", vm.RstSent);
    }

    [Fact]
    public async Task Decoded_locator_before_the_call_survives_the_call_lookup()
    {
        var repo = new FakeLogbookRepository();
        repo.LatestByCall["G4ABC"] = Qso("G4ABC", "Bob", "IO91");
        using var vm = CreateViewModel(repo);
        await SelectLogbookAsync(vm);

        vm.FillFromDecode(null, "IO85");
        vm.FillFromDecode("M0XYZ", null);
        Assert.Equal("IO85", vm.Grid);

        using var vm2 = CreateViewModel(repo);
        await SelectLogbookAsync(vm2);
        vm2.FillFromDecode(null, "IO85");
        vm2.FillFromDecode("G4ABC", null);
        Assert.Equal("IO85", vm2.Grid);
        Assert.Equal("Bob", vm2.Name);
    }

    [Fact]
    public async Task Decoded_locator_does_not_carry_over_to_another_call()
    {
        using var vm = CreateViewModel(new FakeLogbookRepository());
        await SelectLogbookAsync(vm);

        vm.FillFromDecode("G4ABC", null);
        vm.FillFromDecode(null, "IO85");
        vm.FillFromDecode("M0XYZ", null);

        Assert.Equal("M0XYZ", vm.Call);
        Assert.Equal("", vm.Grid);
    }

    [Fact]
    public async Task Typing_a_grid_releases_the_decoded_locator()
    {
        using var vm = CreateViewModel(new FakeLogbookRepository());
        await SelectLogbookAsync(vm);

        vm.FillFromDecode(null, "IO85");
        vm.Grid = "JO62";
        vm.FillFromDecode("M0XYZ", null);

        Assert.Equal("", vm.Grid);
    }

    [Fact]
    public async Task Decoded_fill_is_refused_while_editing_a_saved_qso()
    {
        var saved = Qso("G0ABC", "Alice", "JO62");
        using var vm = CreateViewModel(new FakeLogbookRepository());
        await SelectLogbookAsync(vm);
        vm.SelectedQso = QsoRowViewModel.From(saved, use24Hour: true, LocalizationService.Instance);
        vm.BeginEditSelectedQsoCommand.Execute(null);

        Assert.False(vm.FillFromDecode("M0XYZ", "IO85"));
        Assert.Equal("G0ABC", vm.Call);
        Assert.Equal("JO62", vm.Grid);
    }

    [Fact]
    public async Task Entry_bridge_holds_a_fill_until_the_logbook_opens()
    {
        var bridge = new OscarWatch.Services.QsoLogbookEntryBridge();
        var openRequests = 0;
        bridge.OpenLogbookRequested += (_, _) => openRequests++;

        Assert.Equal(OscarWatch.Services.QsoLogbookFillResult.OpeningLogbook, bridge.Fill("M0XYZ", null));
        Assert.Equal(OscarWatch.Services.QsoLogbookFillResult.OpeningLogbook, bridge.Fill(null, "IO85"));
        Assert.Equal(2, openRequests);

        using var vm = CreateViewModel(new FakeLogbookRepository());
        await SelectLogbookAsync(vm);
        bridge.Attach(vm);
        Assert.Equal("M0XYZ", vm.Call);
        Assert.Equal("IO85", vm.Grid);

        Assert.Equal(OscarWatch.Services.QsoLogbookFillResult.Filled, bridge.Fill("G4ABC", null));
        Assert.Equal("G4ABC", vm.Call);

        bridge.Detach(vm);
        Assert.Equal(OscarWatch.Services.QsoLogbookFillResult.OpeningLogbook, bridge.Fill("G4XYZ", null));
        Assert.Equal("G4ABC", vm.Call);
    }

    [Theory]
    [InlineData("LSB", "USB", "SSB", "59")]
    [InlineData("FM", "FM", "FM", "59")]
    [InlineData("USB", "USB", "FT4", "+00")]
    public async Task Sstv_draft_is_logged_as_adif_sstv_for_that_entry_only(string up, string down, string type, string normalReport)
    {
        var repo = new FakeLogbookRepository();
        var tracker = new FakeTracker(new LiveTrackerSnapshot("RS-44", up, down, 145_965_000, 435_640_000, "2m", "70cm", type));
        using var vm = CreateViewModel(repo, tracker: tracker);
        await SelectLogbookAsync(vm);
        var bridge = new OscarWatch.Services.QsoLogbookEntryBridge();
        bridge.Attach(vm);

        var draft = new OscarWatch.Services.SstvQsoDraft("g4abc", "575", "Robot 36");
        Assert.Equal(OscarWatch.Services.QsoLogbookFillResult.Filled, bridge.FillSstv(draft));
        Assert.Null(repo.LastAdd);
        Assert.Equal("SSTV", vm.StationMode);
        Assert.Equal("595", vm.RstRcvd);
        Assert.Contains("595", vm.RstOptions);

        vm.RstRcvd = "555";
        bridge.FillSstv(draft);
        Assert.Equal("555", vm.RstRcvd);

        await vm.CommitQsoCommand.ExecuteAsync(null);
        var added = repo.LastAdd!;
        Assert.Equal("SSTV", added.Mode);
        Assert.Equal("SSTV", added.ModeRx);
        Assert.Equal("575", added.RstSent);
        Assert.Equal("555", added.RstRcvd);
        Assert.Equal("Robot 36", added.Comment);
        Assert.Equal("RS-44", added.SatName);
        Assert.Equal(145_965_000, added.FreqHz);

        var adif = OscarWatch.Core.Logbook.AdifExporter.ExportRecord(new QsoLogbook { Id = 1, Name = "Main" }, new QsoRecord
        {
            Call = added.Call, QsoUtc = added.QsoUtc, Mode = added.Mode, ModeRx = added.ModeRx,
            RstSent = added.RstSent, Comment = added.Comment, SatName = added.SatName,
        });
        Assert.Contains("<MODE:4>SSTV", adif);
        Assert.DoesNotContain("SUBMODE", adif);
        Assert.Contains("<RST_SENT:3>575", adif);
        Assert.Contains("<COMMENT:8>Robot 36", adif);
        Assert.Equal("SSTV", OscarWatch.Core.Logbook.AdifModeHelper.ToOperatingMode("SSTV", "ROBOT36"));

        Assert.NotEqual("SSTV", vm.StationMode);
        Assert.Equal(normalReport, vm.RstSent);
        vm.Call = "M0XYZ";
        await vm.CommitQsoCommand.ExecuteAsync(null);
        Assert.Equal(up, repo.LastAdd!.Mode);
    }

    [Fact]
    public async Task Sstv_draft_respects_edits_and_is_dropped_for_another_decoded_call()
    {
        using var vm = CreateViewModel(new FakeLogbookRepository());
        await SelectLogbookAsync(vm);
        var bridge = new OscarWatch.Services.QsoLogbookEntryBridge();
        bridge.Attach(vm);
        var draft = new OscarWatch.Services.SstvQsoDraft("G4ABC", "595", "Robot 36");

        bridge.FillSstv(draft);
        bridge.Fill("M0XYZ", null);
        Assert.NotEqual("SSTV", vm.StationMode);
        Assert.Equal("", vm.Comment);

        vm.SelectedQso = QsoRowViewModel.From(Qso("G0ABC", "Alice", "JO62"), use24Hour: true, LocalizationService.Instance);
        vm.BeginEditSelectedQsoCommand.Execute(null);
        Assert.Equal(OscarWatch.Services.QsoLogbookFillResult.BusyEditing, bridge.FillSstv(draft));
        Assert.Equal("G0ABC", vm.Call);
    }

    [Fact]
    public async Task Manual_utc_entry_logs_custom_timestamp_keeps_manual_mode_and_skips_auto_status_report()
    {
        var repo = new FakeLogbookRepository();
        var udp = new RecordingWsjtxUdp();
        var status = new RecordingSatelliteStatus();
        var settings = new FakeSettings();
        settings.Current.WsjtxUdp.Enabled = true;
        settings.Current.SatelliteStatus.Enabled = true;
        settings.Current.SatelliteStatus.AutoReportOnQso = true;
        settings.Current.SatelliteStatus.ApiToken = "token";

        var tracker = new FakeTracker(new LiveTrackerSnapshot(
            SatelliteName: "SO-50",
            Mode: "FM",
            ModeRx: "FM",
            UplinkHz: 145_850_000,
            DownlinkHz: 436_795_000,
            Band: "2m",
            BandRx: "70cm",
            ModeType: "FM",
            ElevationDeg: 25));

        using var vm = CreateViewModel(repo, settings, tracker, udp, status);
        await SelectLogbookAsync(vm);
        vm.StationAvailable = true;

        Assert.True(vm.ShowLiveUtcClock);
        Assert.False(vm.ShowManualQsoTimeInputs);

        vm.UseManualQsoTime = true;
        Assert.False(vm.ShowLiveUtcClock);
        Assert.True(vm.ShowManualQsoTimeInputs);
        Assert.False(vm.ManualQsoDateIsInvalid);
        Assert.False(vm.ManualQsoTimeIsInvalid);

        vm.Call = "JG3QYJ";
        vm.ManualQsoDateText = "bad-date";
        Assert.True(vm.ManualQsoDateIsInvalid);
        Assert.False(vm.CommitQsoCommand.CanExecute(null));

        vm.ManualQsoDateText = "2026-12-28";
        vm.ManualQsoTimeText = "09:15:30";
        Assert.False(vm.ManualQsoDateIsInvalid);
        Assert.False(vm.ManualQsoTimeIsInvalid);
        Assert.True(vm.CommitQsoCommand.CanExecute(null));

        await vm.CommitQsoCommand.ExecuteAsync(null);

        Assert.NotNull(repo.LastAdd);
        Assert.Equal(new DateTime(2026, 12, 28, 9, 15, 30, DateTimeKind.Utc), repo.LastAdd.QsoUtc);
        Assert.Single(udp.Published);
        Assert.Equal("JG3QYJ", udp.Published[0].Call);
        Assert.Equal(0, status.SubmitCount);

        // Keeps manual mode and entered date/time ready for the next retrospective QSO.
        Assert.True(vm.UseManualQsoTime);
        Assert.Equal("2026-12-28", vm.ManualQsoDateText);
        Assert.Equal("09:15:30", vm.ManualQsoTimeText);
    }

    [Fact]
    public async Task Manual_add_queues_dxkeeper_when_forwarding_is_on()
    {
        var repo = new FakeLogbookRepository();
        var dxKeeper = new RecordingDxKeeper();
        var settings = new FakeSettings();
        settings.Current.DxKeeper.Enabled = true;
        var tracker = new FakeTracker(new LiveTrackerSnapshot(
            SatelliteName: "SO-50",
            Mode: "FM",
            ModeRx: "FM",
            UplinkHz: 145_850_000,
            DownlinkHz: 436_795_000,
            Band: "2m",
            BandRx: "70cm",
            ModeType: "FM",
            ElevationDeg: 25));

        using var vm = CreateViewModel(repo, settings, tracker, dxKeeper: dxKeeper);
        await SelectLogbookAsync(vm);
        vm.StationAvailable = true;
        vm.Call = "G0ABC";
        await vm.CommitQsoCommand.ExecuteAsync(null);

        Assert.NotNull(repo.LastAdd);
        Assert.Equal(DxKeeperForwardStatus.Pending, repo.LastAdd!.DxKeeperForwardStatus);
        Assert.Equal([100L], dxKeeper.Queued);
    }

    [Fact]
    public async Task Manual_add_does_not_queue_dxkeeper_when_forwarding_is_off()
    {
        var repo = new FakeLogbookRepository();
        var dxKeeper = new RecordingDxKeeper();
        var settings = new FakeSettings();
        settings.Current.DxKeeper.Enabled = false;
        var tracker = new FakeTracker(new LiveTrackerSnapshot(
            SatelliteName: "SO-50",
            Mode: "FM",
            ModeRx: "FM",
            UplinkHz: 145_850_000,
            DownlinkHz: 436_795_000,
            Band: "2m",
            BandRx: "70cm",
            ModeType: "FM",
            ElevationDeg: 25));

        using var vm = CreateViewModel(repo, settings, tracker, dxKeeper: dxKeeper);
        await SelectLogbookAsync(vm);
        vm.StationAvailable = true;
        vm.Call = "G0ABC";
        await vm.CommitQsoCommand.ExecuteAsync(null);

        Assert.NotNull(repo.LastAdd);
        Assert.Equal(DxKeeperForwardStatus.None, repo.LastAdd!.DxKeeperForwardStatus);
        Assert.Empty(dxKeeper.Queued);
    }

    [Fact]
    public async Task Manual_add_queues_n3fjp_when_forwarding_is_on()
    {
        var repo = new FakeLogbookRepository();
        var n3fjp = new RecordingN3fjp();
        var settings = new FakeSettings();
        settings.Current.N3fjp.Enabled = true;
        var tracker = new FakeTracker(new LiveTrackerSnapshot(
            SatelliteName: "SO-50",
            Mode: "FM",
            ModeRx: "FM",
            UplinkHz: 145_850_000,
            DownlinkHz: 436_795_000,
            Band: "2m",
            BandRx: "70cm",
            ModeType: "FM",
            ElevationDeg: 25));

        using var vm = CreateViewModel(repo, settings, tracker, n3fjp: n3fjp);
        await SelectLogbookAsync(vm);
        vm.StationAvailable = true;
        vm.Call = "G0ABC";
        await vm.CommitQsoCommand.ExecuteAsync(null);

        Assert.NotNull(repo.LastAdd);
        Assert.Equal(N3fjpForwardStatus.Pending, repo.LastAdd!.N3fjpForwardStatus);
        Assert.Equal([100L], n3fjp.Queued);
    }

    [Fact]
    public async Task Manual_add_does_not_queue_n3fjp_when_forwarding_is_off()
    {
        var repo = new FakeLogbookRepository();
        var n3fjp = new RecordingN3fjp();
        var settings = new FakeSettings();
        settings.Current.N3fjp.Enabled = false;
        var tracker = new FakeTracker(new LiveTrackerSnapshot(
            SatelliteName: "SO-50",
            Mode: "FM",
            ModeRx: "FM",
            UplinkHz: 145_850_000,
            DownlinkHz: 436_795_000,
            Band: "2m",
            BandRx: "70cm",
            ModeType: "FM",
            ElevationDeg: 25));

        using var vm = CreateViewModel(repo, settings, tracker, n3fjp: n3fjp);
        await SelectLogbookAsync(vm);
        vm.StationAvailable = true;
        vm.Call = "G0ABC";
        await vm.CommitQsoCommand.ExecuteAsync(null);

        Assert.NotNull(repo.LastAdd);
        Assert.Equal(N3fjpForwardStatus.None, repo.LastAdd!.N3fjpForwardStatus);
        Assert.Empty(n3fjp.Queued);
    }

    [Fact]
    public async Task ResendSelectedQsosViaUdp_sends_single_and_multi_selected_rows_in_chronological_order()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var udp = new RecordingWsjtxUdp();
        var settings = new FakeSettings();
        settings.Current.WsjtxUdp.Enabled = false;

        using var vm = CreateViewModel(new FakeLogbookRepository(), settings, wsjtxUdp: udp);
        await SelectLogbookAsync(vm);

        var later = QsoRowViewModel.From(
            new QsoRecord
            {
                Id = 2,
                LogbookId = 1,
                Call = "G2BBB",
                QsoUtc = new DateTime(2026, 12, 28, 11, 0, 0, DateTimeKind.Utc),
                SatName = "SO-50",
                Mode = "FM",
                ModeRx = "FM",
                CreatedUtc = DateTime.UtcNow
            },
            use24Hour: true,
            LocalizationService.Instance);
        var earlier = QsoRowViewModel.From(
            new QsoRecord
            {
                Id = 1,
                LogbookId = 1,
                Call = "JG3QYJ",
                QsoUtc = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc),
                SatName = "SO-50",
                Mode = "FM",
                ModeRx = "FM",
                CreatedUtc = DateTime.UtcNow
            },
            use24Hour: true,
            LocalizationService.Instance);

        vm.SelectedQso = earlier;
        Assert.False(vm.IsUdpEnabled);
        Assert.False(vm.ResendSelectedQsosViaUdpCommand.CanExecute(null));

        vm.IsUdpEnabled = true;
        Assert.True(vm.ResendSelectedQsosViaUdpCommand.CanExecute(null));

        vm.ResendSelectedQsosViaUdpCommand.Execute(null);
        Assert.Single(udp.Published);
        Assert.Equal("JG3QYJ", udp.Published[0].Call);
        Assert.Equal("Resent JG3QYJ via UDP.", vm.StatusText);

        udp.Published.Clear();
        vm.SetSelectedQsos([later, earlier]);
        Assert.True(vm.ResendSelectedQsosViaUdpCommand.CanExecute(null));

        vm.ResendSelectedQsosViaUdpCommand.Execute(null);
        Assert.Equal(["JG3QYJ", "G2BBB"], udp.Published.Select(r => r.Call).ToArray());
        Assert.Equal("Resent 2 QSOs via UDP.", vm.StatusText);
    }

    private static QsoLogbookViewModel CreateViewModel(FakeLogbookRepository repo) =>
        CreateViewModel((IQsoLogbookRepository)repo);

    internal static QsoLogbookViewModel CreateViewModel(
        IQsoLogbookRepository? repo = null,
        ISettingsService? settingsService = null,
        ILiveTrackerSnapshotProvider? tracker = null,
        IWsjtxUdpBroadcastService? wsjtxUdp = null,
        ISatelliteStatusReportService? satelliteStatus = null,
        IDxKeeperForwardService? dxKeeper = null,
        IN3fjpForwardService? n3fjp = null)
    {
        var repository = repo ?? new FakeLogbookRepository();
        var settings = settingsService ?? new FakeSettings();
        return new(
            repository,
            new ActiveLogbookService(repository, settings),
            tracker ?? new FakeTracker(),
            settings,
            new FakeCloudlogUpload(),
            new FakeSatelliteLink(),
            wsjtxUdp ?? new NoOpWsjtxUdp(),
            dxKeeper ?? new NoOpDxKeeperForward(),
            n3fjp ?? new NoOpN3fjpForward(),
            satelliteStatus ?? new FakeSatelliteStatus(),
            new FakeDxcc(),
            new FakeQrz(),
            new FakeHamQth(),
            LocalizationService.Instance);
    }

    private static async Task SelectLogbookAsync(QsoLogbookViewModel vm)
    {
        vm.SelectedLogbook = new QsoLogbook { Id = 1, Name = "Main" };
        await Task.Delay(50);
    }

    private static QsoRecord Qso(string call, string name, string grid, string comment = "") => new()
    {
        Id = 1,
        LogbookId = 1,
        Call = call,
        Name = name,
        GridSquare = grid,
        Comment = comment,
        QsoUtc = DateTime.UtcNow,
        CreatedUtc = DateTime.UtcNow
    };

    private sealed class FakeLogbookRepository : IQsoLogbookRepository
    {
        public Dictionary<string, QsoRecord> LatestByCall { get; } = new(StringComparer.OrdinalIgnoreCase);

        public event Action<long>? QsosChanged { add { } remove { } }
        public string DatabasePath => "";

        public Task<QsoRecord?> FindLatestQsoForCallAsync(
            long logbookId, string call, CancellationToken cancellationToken = default) =>
            Task.FromResult(LatestByCall.TryGetValue(call, out var qso) ? qso : null);

        public Task<IReadOnlyList<QsoRecord>> ListQsosAsync(
            long logbookId, DateTime? fromUtcInclusive = null, DateTime? toUtcExclusive = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);

        public Task<IReadOnlyList<QsoRecord>> SearchQsosByCallAsync(
            long logbookId, string callPrefix, int limit = 50, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);

        public Task<IReadOnlyList<QsoRecord>> ListQsosMissingDxccAsync(
            long logbookId, int limit = 500, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<QsoLogbook>> ListLogbooksAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoLogbook>>([]);
        public Task<QsoLogbook> GetOrCreateLogbookAsync(QsoLogbookCreateRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<QsoLogbook> CreateLogbookAsync(QsoLogbookCreateRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<QsoLogbook> UpdateLogbookAsync(QsoLogbookUpdateRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task DeleteLogbookAsync(long logbookId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<int> CountQsosAsync(long logbookId, DateTime? fromUtcInclusive = null, DateTime? toUtcExclusive = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
        public Task<QsoRecord?> FindLatestQsoForDxccAsync(long logbookId, int dxcc, CancellationToken cancellationToken = default) =>
            Task.FromResult<QsoRecord?>(null);
        public QsoRecordCreateRequest? LastAdd { get; private set; }

        public Task<QsoRecord> AddQsoAsync(QsoRecordCreateRequest request, CancellationToken cancellationToken = default)
        {
            LastAdd = request;
            return Task.FromResult(new QsoRecord
            {
                Id = 100,
                LogbookId = request.LogbookId,
                QsoUtc = request.QsoUtc,
                Call = request.Call,
                RstSent = request.RstSent,
                RstRcvd = request.RstRcvd,
                GridSquare = request.GridSquare,
                Name = request.Name,
                Comment = request.Comment,
                SatName = request.SatName,
                Mode = request.Mode,
                ModeRx = request.ModeRx,
                FreqHz = request.FreqHz,
                FreqRxHz = request.FreqRxHz,
                Band = request.Band,
                BandRx = request.BandRx,
                PropMode = request.PropMode,
                CreatedUtc = DateTime.UtcNow
            });
        }
        public Task<IReadOnlyList<QsoRecord>> AddQsosBatchAsync(
            IReadOnlyList<QsoRecordCreateRequest> requests,
            bool preserveBlankPropMode = false,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlySet<string>> ListQsoDuplicateKeysAsync(
            long logbookId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));
        public QsoRecordUpdateRequest? LastUpdate { get; private set; }

        public Task<QsoRecord> UpdateQsoAsync(QsoRecordUpdateRequest request, CancellationToken cancellationToken = default)
        {
            LastUpdate = request;
            return Task.FromResult(new QsoRecord
            {
                Id = request.Id,
                LogbookId = 1,
                QsoUtc = request.QsoUtc,
                Call = request.Call,
                GridSquare = request.GridSquare,
                Name = request.Name,
                Comment = request.Comment,
                SatName = request.SatName,
                Mode = request.Mode,
                ModeRx = request.ModeRx,
                CreatedUtc = DateTime.UtcNow
            });
        }
        public Task DeleteQsoAsync(long qsoId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<QsoLogbook?> GetLogbookByIdAsync(long logbookId, CancellationToken cancellationToken = default) =>
            Task.FromResult<QsoLogbook?>(null);
        public Task<QsoRecord?> GetQsoByIdAsync(long qsoId, CancellationToken cancellationToken = default) =>
            Task.FromResult<QsoRecord?>(null);
        public Task<QsoLogbook> UpdateLogbookCloudlogSettingsAsync(QsoLogbookCloudlogSettingsRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task UpdateQsoCloudlogUploadStateAsync(long qsoId, CloudlogUploadStatus status, int attempts, string? lastError, DateTime? sentUtc, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<IReadOnlyList<QsoRecord>> ListQsosPendingCloudlogUploadAsync(int limit = 25, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);
        public Task<IReadOnlyList<QsoRecord>> ListQsosNotSentToCloudlogAsync(long logbookId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);
        public Task ResetFailedCloudlogUploadsAsync(long logbookId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task UpdateQsoDxKeeperForwardStateAsync(long qsoId, DxKeeperForwardStatus status, int attempts, string? lastError, DateTime? sentUtc, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<IReadOnlyList<QsoRecord>> ListQsosWaitingForDxKeeperAsync(int limit = 25, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);
        public Task<int> CountQsosWaitingForDxKeeperAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
        public Task ResetFailedDxKeeperForwardsAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task UpdateQsoN3fjpForwardStateAsync(long qsoId, N3fjpForwardStatus status, int attempts, string? lastError, DateTime? sentUtc, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<IReadOnlyList<QsoRecord>> ListQsosWaitingForN3fjpAsync(int limit = 25, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);
        public Task<int> CountQsosWaitingForN3fjpAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
        public Task ResetFailedN3fjpForwardsAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<(IReadOnlySet<string> Calls, IReadOnlySet<string> GridFields)> LoadWorkedCallAndGridFieldsAsync(
            long? logbookId = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<(IReadOnlySet<string>, IReadOnlySet<string>)>(
                (new HashSet<string>(), new HashSet<string>()));
        public Task<IReadOnlySet<string>> LoadWorkedCallsForSatelliteModeAsync(
            string satelliteName,
            string mode,
            long? logbookId = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyList<string>> ListRecentNonStandardCallsAsync(int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string SettingsPath => "";
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SerializeCurrent() => "";
        public Task ReplaceAndSaveAsync(AppSettings imported, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Load() { }
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void RequestSave() { }
        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void SyncGridFromLatLon() { }
        public void SyncLatLonFromGrid() { }
        public void EnsureSavedStations() { }
        public void ApplyActiveStation() { }
        public void SyncActiveStationFromGroundStation() { }
    }

    private sealed class FakeTracker(LiveTrackerSnapshot? snapshot = null) : ILiveTrackerSnapshotProvider
    {
        public string? FocusedNoradId => null;
        public LiveTrackerSnapshot GetCurrent() => snapshot ?? LiveTrackerSnapshot.Empty;
    }

    private sealed class RecordingDxKeeper : IDxKeeperForwardService
    {
        public List<long> Queued { get; } = [];
        public event Action? QueueChanged { add { } remove { } }
        public int WaitingCount => 0;
        public string LastError => "";
        public void ApplySettings(DxKeeperSettings settings) { }
        public Task QueueLoggedQsoAsync(long qsoId, CancellationToken cancellationToken = default)
        {
            Queued.Add(qsoId);
            return Task.CompletedTask;
        }
        public Task ProcessRetryQueueAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RetryWaitingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<QsoRecord>> ListWaitingQsosAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);
        public Task<DxKeeperConnectionTestResult> TestConnectionAsync(string host, int port, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DxKeeperConnectionTestResult(true, null));
        public Task StopAsync() => Task.CompletedTask;
    }

    private sealed class RecordingN3fjp : IN3fjpForwardService
    {
        public List<long> Queued { get; } = [];
        public event Action? QueueChanged { add { } remove { } }
        public int WaitingCount => 0;
        public string LastError => "";
        public void ApplySettings(N3fjpSettings settings) { }
        public Task QueueLoggedQsoAsync(long qsoId, CancellationToken cancellationToken = default)
        {
            Queued.Add(qsoId);
            return Task.CompletedTask;
        }
        public Task ProcessRetryQueueAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RetryWaitingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<QsoRecord>> ListWaitingQsosAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QsoRecord>>([]);
        public Task<N3fjpConnectionTestResult> TestConnectionAsync(string host, int port, CancellationToken cancellationToken = default) =>
            Task.FromResult(new N3fjpConnectionTestResult(true, null, null));
        public Task StopAsync() => Task.CompletedTask;
    }

    private sealed class RecordingWsjtxUdp : IWsjtxUdpBroadcastService
    {
        public List<QsoRecord> Published { get; } = [];
        public void ApplySettings(WsjtxUdpSettings settings) { }
        public void PublishLoggedQso(QsoRecord record, QsoLogbook logbook) => Published.Add(record);
        public Task StopAsync() => Task.CompletedTask;
    }

    private sealed class RecordingSatelliteStatus : ISatelliteStatusReportService
    {
        public int SubmitCount { get; private set; }
        public Task<SatelliteStatusTokenTestResult> TestTokenAsync(SatelliteStatusSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SatelliteStatusTokenTestResult(true, "", 200));
        public Task<SatelliteStatusReportResult> SubmitReportAsync(SatelliteStatusSettings settings, SatelliteStatusReportRequest request, CancellationToken cancellationToken = default)
        {
            SubmitCount++;
            return Task.FromResult(new SatelliteStatusReportResult(true, true, "", 200));
        }
        public Task<SatelliteStatusFetchResult> FetchCommunityAsync(SatelliteStatusSettings settings, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeCloudlogUpload : ICloudlogQsoUploadService
    {
        public event Action<long>? UploadStateChanged { add { } remove { } }
        public Task QueueUploadIfEnabledAsync(long qsoId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ReuploadQsoAsync(long qsoId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ProcessRetryQueueAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ResetFailedUploadsForRetryAsync(long logbookId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<CloudlogBulkUploadResult> SendAllToCloudlogAsync(
            long logbookId,
            IProgress<(int Done, int Total)>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(CloudlogBulkUploadResult.Blocked(CloudlogBulkUploadOutcome.NotConfigured));
    }

    private sealed class FakeSatelliteLink : ISatelliteLinkBroadcastService
    {
        public event Action? StateChanged { add { } remove { } }
        public bool IsListening => false;
        public int ClientCount => 0;
        public string? LastError => null;
        public void ApplySettings(SatelliteLinkSettings settings) { }
        public void Publish(
            SatelliteTrackState? track,
            RigTrackingContext? context,
            bool force = false,
            OscarWatch.Core.Eme.EmeFrame? emeFrame = null,
            PassInfo? moonWindow = null) { }
        public void PublishQso(QsoRecord record, QsoLogbook logbook, SatelliteLinkQsoEventKind kind, string? noradId = null) { }
        public void PublishPassAlert(PassInfo pass, DateTime utcNow) { }
        public Task<bool> TestBindAsync(SatelliteLinkSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
        public Task StopAsync() => Task.CompletedTask;
    }

    private sealed class FakeSatelliteStatus : ISatelliteStatusReportService
    {
        public Task<SatelliteStatusTokenTestResult> TestTokenAsync(SatelliteStatusSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SatelliteStatusTokenTestResult(true, "", 200));
        public Task<SatelliteStatusReportResult> SubmitReportAsync(SatelliteStatusSettings settings, SatelliteStatusReportRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SatelliteStatusReportResult(true, true, "", 200));
        public Task<SatelliteStatusFetchResult> FetchCommunityAsync(SatelliteStatusSettings settings, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeDxcc : IDxccLookupService
    {
        public string ActiveCountryFilePath => "";
        public DateTime? CountryFileLastWriteUtc => null;
        public bool TryResolve(string? callsign, out DxccMatch match)
        {
            match = default;
            return false;
        }
        public void EnsureLoaded() { }
        public void Reload() { }
        public Task<DxccCountryFileUpdateResult> UpdateCountryFileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DxccCountryFileUpdateResult());
    }

    private sealed class FakeQrz : IQrzCallbookService
    {
        public bool CanLookup(QrzSettings? settings) => false;
        public Task<QrzConnectionTestResult> TestConnectionAsync(QrzSettings settings, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<QrzCallbookEntry?> LookupAsync(QrzSettings settings, string callsign, CancellationToken cancellationToken = default) =>
            Task.FromResult<QrzCallbookEntry?>(null);
    }

    private sealed class FakeHamQth : IHamQthCallbookService
    {
        public bool CanLookup(HamQthSettings? settings) => false;
        public Task<HamQthConnectionTestResult> TestConnectionAsync(HamQthSettings settings, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<QrzCallbookEntry?> LookupAsync(HamQthSettings settings, string callsign, CancellationToken cancellationToken = default) =>
            Task.FromResult<QrzCallbookEntry?>(null);
    }
}
