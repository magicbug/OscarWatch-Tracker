using OscarWatch.Core.Logbook;
using OscarWatch.Core.Models;
using OscarWatch.Core.N3fjp;
using OscarWatch.Core.Services;
using OscarWatch.N3fjp;

namespace OscarWatch.Tests;

public sealed class N3fjpMessageTests
{
    [Fact]
    public void AddAdifRecord_wraps_the_adif_and_ends_with_crlf()
    {
        var message = N3fjpMessage.AddAdifRecord("<CALL:4>G0ABC<EOR>");

        Assert.Equal("<CMD><ADDADIFRECORD><CALL:4>G0ABC<EOR></ADDADIFRECORD></CMD>\r\n", message);
    }

    [Fact]
    public void Program_query_ends_with_crlf()
    {
        Assert.Equal("<CMD><PROGRAM></CMD>\r\n", N3fjpMessage.Program());
    }

    [Fact]
    public void ExportRecord_includes_satellite_fields()
    {
        var adif = AdifExporter.ExportRecord(
            new QsoLogbook { MyCallsign = "MM9SQL", MyGridSquare = "IO86" },
            new QsoRecord
            {
                Call = "G0ABC",
                GridSquare = "IO91",
                Mode = "FM",
                SatName = "SO-50",
                FreqHz = 145_850_000,
                FreqRxHz = 436_795_000,
                PropMode = "SAT",
                QsoUtc = DateTime.UnixEpoch
            });

        Assert.Contains("<SAT_NAME:5>SO-50", adif, StringComparison.Ordinal);
        Assert.Contains("<PROP_MODE:3>SAT", adif, StringComparison.Ordinal);
        Assert.Contains("<SAT_MODE:3>V/U", adif, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportRecord_can_remap_satellite_names_for_lotw()
    {
        var adif = AdifExporter.ExportRecord(
            new QsoLogbook { MyCallsign = "MM9SQL", MyGridSquare = "IO86" },
            new QsoRecord
            {
                Call = "G0ABC",
                SatName = "ISS",
                PropMode = "SAT",
                QsoUtc = DateTime.UnixEpoch
            },
            lotwSatelliteNames: true);

        Assert.Contains("<SAT_NAME:5>ARISS", adif, StringComparison.Ordinal);
        Assert.DoesNotContain("<SAT_NAME:3>ISS", adif, StringComparison.Ordinal);
    }
}

public sealed class N3fjpApiParserTests
{
    [Fact]
    public void ExtractBlocks_reads_two_commands_from_one_buffer()
    {
        var blocks = N3fjpApiParser.ExtractBlocks(
            "<CMD><PROGRAMRESPONSE><PGM>AC Log</PGM><VER>7.0</VER><APIVER>2.2</APIVER></CMD>"
            + "<CMD><ADDADIFRECORDRESPONSE><VALUE>1</VALUE></CMD> leftover",
            out var remainder);

        Assert.Equal(2, blocks.Count);
        Assert.Equal("PROGRAMRESPONSE", blocks[0].CommandId);
        Assert.Equal("ADDADIFRECORDRESPONSE", blocks[1].CommandId);
        Assert.Equal(" leftover", remainder);
    }

    [Fact]
    public void TryReadProgram_reads_live_api_tags()
    {
        var blocks = N3fjpApiParser.ExtractBlocks(
            "<CMD><PROGRAMRESPONSE><PGM>N3FJP's Amateur Contact Log</PGM><VER>7.0.12</VER><APIVER>2.2</APIVER></CMD>",
            out _);

        Assert.True(N3fjpApiParser.TryReadProgram(blocks[0], out var info));
        Assert.Equal("N3FJP's Amateur Contact Log", info.Program);
        Assert.Equal("7.0.12", info.Version);
        Assert.Equal("2.2", info.ApiVersion);
        Assert.True(N3fjpApiParser.ApiSupportsAddAdifRecord(info.ApiVersion));
    }

    [Fact]
    public void AddAdifRecordSucceeded_rejects_cmd_not_found_and_zero_value()
    {
        var missing = N3fjpApiParser.ExtractBlocks("<CMD><CMD_NOT_FOUND></CMD>", out _)[0];
        Assert.False(N3fjpApiParser.AddAdifRecordSucceeded(missing, out var missingError));
        Assert.Contains("ADDADIFRECORD", missingError, StringComparison.Ordinal);

        var zero = N3fjpApiParser.ExtractBlocks("<CMD><ADDADIFRECORDRESPONSE><VALUE>0</VALUE></CMD>", out _)[0];
        Assert.False(N3fjpApiParser.AddAdifRecordSucceeded(zero, out _));

        var ok = N3fjpApiParser.ExtractBlocks("<CMD><ADDADIFRECORDRESPONSE><VALUE>1</VALUE></CMD>", out _)[0];
        Assert.True(N3fjpApiParser.AddAdifRecordSucceeded(ok, out _));
    }
}

public sealed class N3fjpForwardServiceTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"oscarwatch-n3fjp-{Guid.NewGuid():N}.db");
    private readonly QsoLogbookRepository _repository;

    public N3fjpForwardServiceTests()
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
        using var service = new N3fjpForwardService(_repository, client);
        service.ApplySettings(new N3fjpSettings { Enabled = false });

        await service.QueueLoggedQsoAsync(qso.Id);
        await service.ProcessRetryQueueAsync();

        Assert.Empty(client.Sent);
        var loaded = await _repository.GetQsoByIdAsync(qso.Id);
        Assert.Equal(N3fjpForwardStatus.Pending, loaded!.N3fjpForwardStatus);
    }

    [Fact]
    public async Task Failed_send_stays_waiting_then_retry_marks_sent()
    {
        var qso = await AddPendingQsoAsync();
        var client = new RecordingClient { Fail = true };
        using var service = new N3fjpForwardService(_repository, client);
        service.ApplySettings(new N3fjpSettings { Enabled = true, Host = "127.0.0.1", Port = 1100 });

        await service.QueueLoggedQsoAsync(qso.Id);
        await WaitForAsync(async () =>
            (await _repository.GetQsoByIdAsync(qso.Id))?.N3fjpForwardStatus == N3fjpForwardStatus.Failed);

        Assert.Equal(1, service.WaitingCount);
        Assert.False(string.IsNullOrWhiteSpace(service.LastError));

        client.Fail = false;
        await service.RetryWaitingAsync();

        var loaded = await _repository.GetQsoByIdAsync(qso.Id);
        Assert.Equal(N3fjpForwardStatus.Sent, loaded!.N3fjpForwardStatus);
        Assert.Equal(0, service.WaitingCount);
        Assert.Contains(client.Sent, item => item.Contains("<ADDADIFRECORD>", StringComparison.Ordinal));
        Assert.Contains(client.Sent, item => item.Contains("<SAT_NAME:5>SO-50", StringComparison.Ordinal));
        Assert.DoesNotContain(client.Sent, item => item.Contains("<ACTION>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Test_queries_program_without_adding_a_qso()
    {
        var client = new RecordingClient();
        using var service = new N3fjpForwardService(_repository, client);

        var result = await service.TestConnectionAsync("127.0.0.1", 1100);

        Assert.True(result.Ok);
        Assert.Equal("2.2", result.Program?.ApiVersion);
        Assert.Contains(client.Sent, item => item.Contains("<PROGRAM>", StringComparison.Ordinal));
        Assert.DoesNotContain(client.Sent, item => item.Contains("<ADDADIFRECORD>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Test_fails_when_the_api_is_too_old()
    {
        var client = new RecordingClient { ApiVersion = "1.9" };
        using var service = new N3fjpForwardService(_repository, client);

        var result = await service.TestConnectionAsync("127.0.0.1", 1100);

        Assert.False(result.Ok);
        Assert.Contains("7.0.5", result.ErrorMessage, StringComparison.Ordinal);
    }

    private async Task<QsoRecord> AddPendingQsoAsync()
    {
        await _repository.InitializeAsync();
        var logbook = await _repository.CreateLogbookAsync(new QsoLogbookCreateRequest
        {
            Name = "N3FJP",
            MyCallsign = "MM9SQL",
            MyGridSquare = "IO86"
        });
        return await _repository.AddQsoAsync(new QsoRecordCreateRequest
        {
            LogbookId = logbook.Id,
            QsoUtc = DateTime.UtcNow,
            Call = "G0ABC",
            GridSquare = "IO91",
            SatName = "SO-50",
            Mode = "FM",
            FreqHz = 145_850_000,
            FreqRxHz = 436_795_000,
            N3fjpForwardStatus = N3fjpForwardStatus.Pending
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

        Assert.Fail("Timed out waiting for N3FJP queue state.");
    }

    private sealed class RecordingClient : IN3fjpTcpClient
    {
        public List<string> Sent { get; } = [];
        public bool Fail { get; set; }
        public string ApiVersion { get; set; } = "2.2";

        public Task<string> SendAsync(string host, int port, string command, CancellationToken cancellationToken = default)
        {
            if (Fail)
                throw new IOException("N3FJP is not listening.");

            Sent.Add(command);
            if (command.Contains("<PROGRAM>", StringComparison.Ordinal))
            {
                return Task.FromResult(
                    "<CMD><PROGRAMRESPONSE><PGM>N3FJP's Amateur Contact Log</PGM><VER>7.0.12</VER><APIVER>"
                    + ApiVersion
                    + "</APIVER></CMD>");
            }

            return Task.FromResult("<CMD><ADDADIFRECORDRESPONSE><VALUE>1</VALUE></CMD>");
        }
    }
}
