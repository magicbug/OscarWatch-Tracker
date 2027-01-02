using OscarWatch.Core.DxKeeper;
using OscarWatch.Core.Logbook;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.DxKeeper;

namespace OscarWatch.Tests;

public sealed class DxKeeperMessageTests
{
    [Fact]
    public void Log_wraps_the_adif_record_as_a_dxkeeper_directive()
    {
        var message = DxKeeperMessage.Log("<CALL:4>G0ABC<EOR>");

        Assert.StartsWith("<command:3>log<parameters:18>", message, StringComparison.Ordinal);
        Assert.Contains("<CALL:4>G0ABC<EOR>", message, StringComparison.Ordinal);
        Assert.DoesNotContain("check", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportRecordForDxKeeper_includes_satellite_fields()
    {
        var adif = AdifExporter.ExportRecordForDxKeeper(SampleLogbook(), SampleQso());

        Assert.Contains("<SAT_NAME:5>SO-50", adif, StringComparison.Ordinal);
        Assert.Contains("<PROP_MODE:3>SAT", adif, StringComparison.Ordinal);
        Assert.Contains("<SAT_MODE:3>V/U", adif, StringComparison.Ordinal);
        Assert.Contains("<GRIDSQUARE:4>IO91", adif, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportRecordForDxKeeper_splits_multi_grid_contacts()
    {
        var qso = SampleQso();
        qso = new QsoRecord
        {
            Call = qso.Call,
            GridSquare = "IO91,IO92",
            SatName = qso.SatName,
            Mode = qso.Mode,
            FreqHz = qso.FreqHz,
            FreqRxHz = qso.FreqRxHz,
            PropMode = "SAT",
            QsoUtc = qso.QsoUtc
        };

        var adif = AdifExporter.ExportRecordForDxKeeper(
            new QsoLogbook { MyCallsign = "MM9SQL", MyGridSquare = "IO77,IO87" },
            qso);

        Assert.Contains("<GRIDSQUARE:4>IO91", adif, StringComparison.Ordinal);
        Assert.Contains("<APP_DXKEEPER_GRID2:4>IO92", adif, StringComparison.Ordinal);
        Assert.Contains("<VUCC_GRIDS:9>IO91,IO92", adif, StringComparison.Ordinal);
        Assert.DoesNotContain("<GRIDSQUARE:9>IO91,IO92", adif, StringComparison.Ordinal);
        Assert.Contains("<MY_GRIDSQUARE:4>IO77", adif, StringComparison.Ordinal);
        Assert.DoesNotContain("<MY_GRIDSQUARE:9>IO77,IO87", adif, StringComparison.Ordinal);
    }

    [Fact]
    public void Ordinary_export_keeps_comma_separated_grids()
    {
        var adif = AdifExporter.ExportRecord(
            new QsoLogbook { MyCallsign = "MM9SQL", MyGridSquare = "IO77,IO87" },
            new QsoRecord
            {
                Call = "G0ABC",
                GridSquare = "IO91,IO92",
                QsoUtc = DateTime.UnixEpoch
            });

        Assert.Contains("<GRIDSQUARE:9>IO91,IO92", adif, StringComparison.Ordinal);
        Assert.DoesNotContain("APP_DXKEEPER_GRID2", adif, StringComparison.Ordinal);
    }

    internal static QsoLogbook SampleLogbook() => new() { Id = 1, MyCallsign = "MM9SQL", MyGridSquare = "IO86" };

    internal static QsoRecord SampleQso() => new()
    {
        Id = 1,
        LogbookId = 1,
        Call = "G0ABC",
        GridSquare = "IO91",
        Mode = "FM",
        SatName = "SO-50",
        FreqHz = 145_850_000,
        FreqRxHz = 436_795_000,
        PropMode = "SAT",
        QsoUtc = DateTime.UnixEpoch,
        DxKeeperForwardStatus = DxKeeperForwardStatus.Pending
    };
}

public sealed class DxKeeperForwardServiceTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"oscarwatch-dxkeeper-{Guid.NewGuid():N}.db");
    private readonly QsoLogbookRepository _repository;

    public DxKeeperForwardServiceTests()
    {
        _repository = new QsoLogbookRepository(_dbPath);
    }

    public void Dispose()
    {
        _repository.Dispose();
        try { File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public async Task Disabled_forwarding_sends_nothing()
    {
        var qso = await AddPendingQsoAsync();
        var client = new RecordingClient();
        using var service = new DxKeeperForwardService(_repository, client);
        service.ApplySettings(new DxKeeperSettings { Enabled = false });

        await service.QueueLoggedQsoAsync(qso.Id);
        await service.ProcessRetryQueueAsync();

        Assert.Empty(client.Sent);
        var loaded = await _repository.GetQsoByIdAsync(qso.Id);
        Assert.Equal(DxKeeperForwardStatus.Pending, loaded!.DxKeeperForwardStatus);
    }

    [Fact]
    public async Task Failed_send_stays_waiting_then_retry_marks_sent()
    {
        var qso = await AddPendingQsoAsync();
        var client = new RecordingClient { Fail = true };
        using var service = new DxKeeperForwardService(_repository, client);
        service.ApplySettings(new DxKeeperSettings { Enabled = true, Host = "127.0.0.1", Port = 52001 });

        await service.QueueLoggedQsoAsync(qso.Id);
        await WaitForAsync(async () =>
            (await _repository.GetQsoByIdAsync(qso.Id))?.DxKeeperForwardStatus == DxKeeperForwardStatus.Failed);

        Assert.Equal(1, service.WaitingCount);
        Assert.False(string.IsNullOrWhiteSpace(service.LastError));

        client.Fail = false;
        await service.RetryWaitingAsync();

        var loaded = await _repository.GetQsoByIdAsync(qso.Id);
        Assert.Equal(DxKeeperForwardStatus.Sent, loaded!.DxKeeperForwardStatus);
        Assert.Equal(0, service.WaitingCount);
        Assert.Contains(client.Sent, item => item.Contains("<command:3>log", StringComparison.Ordinal));
        Assert.DoesNotContain(client.Sent, item => item.Contains("<command:5>check", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Test_connects_without_sending_a_log_directive()
    {
        var client = new RecordingClient();
        using var service = new DxKeeperForwardService(_repository, client);

        var result = await service.TestConnectionAsync("127.0.0.1", 52001);

        Assert.True(result.Ok);
        Assert.Equal(1, client.ConnectCount);
        Assert.Empty(client.Sent);
    }

    private async Task<QsoRecord> AddPendingQsoAsync()
    {
        await _repository.InitializeAsync();
        var logbook = await _repository.CreateLogbookAsync(new QsoLogbookCreateRequest
        {
            Name = "DXKeeper",
            MyCallsign = "MM9SQL",
            MyGridSquare = "IO86"
        });
        return await _repository.AddQsoAsync(new QsoRecordCreateRequest
        {
            LogbookId = logbook.Id,
            QsoUtc = DateTime.UtcNow,
            Call = "G0ABC",
            GridSquare = "IO91,IO92",
            SatName = "SO-50",
            Mode = "FM",
            FreqHz = 145_850_000,
            FreqRxHz = 436_795_000,
            DxKeeperForwardStatus = DxKeeperForwardStatus.Pending
        });
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 40; i++)
        {
            if (await condition())
                return;
            await Task.Delay(25);
        }

        Assert.Fail("Timed out waiting for DXKeeper queue state.");
    }

    private sealed class RecordingClient : IDxKeeperTcpClient
    {
        public List<string> Sent { get; } = [];
        public int ConnectCount { get; private set; }
        public bool Fail { get; set; }

        public Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
        {
            ConnectCount++;
            if (Fail)
                throw new IOException("DXKeeper is not listening.");
            return Task.CompletedTask;
        }

        public Task SendAsync(string host, int port, string message, CancellationToken cancellationToken = default)
        {
            if (Fail)
                throw new IOException("DXKeeper is not listening.");
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}
