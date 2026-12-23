using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OscarWatch.Core.Models;
using OscarWatch.Rotator;

namespace OscarWatch.Tests;

[Collection(NetworkRadioCollection.Name)]
public sealed class RotCtlTcpRotatorTests
{
    [Fact]
    public void BuildSetPositionCommand_formats_invariant_two_decimals()
    {
        Assert.Equal("P 180.25 45.50\n", RotCtlCodec.BuildSetPositionCommand(180.25, 45.5));
        Assert.Equal("P 0.00 0.00\n", RotCtlCodec.BuildSetPositionCommand(0, 0));
        Assert.Equal("P 450.00 180.00\n", RotCtlCodec.BuildSetPositionCommand(450, 180));
    }

    [Fact]
    public void TryParsePosition_handles_standard_and_nul_padded_g5500_replies()
    {
        Assert.True(RotCtlCodec.TryParsePosition("180.000000\n45.000000\n", out var az1, out var el1));
        Assert.Equal(180.0, az1, precision: 6);
        Assert.Equal(45.0, el1, precision: 6);

        // Matches g5500-hamlib-adaptor-fork firmware/src/main.rs fixed [0u8; 15] buffer.
        Assert.True(RotCtlCodec.TryParsePosition("5.00\n0.00\n\0\0\0\0\0", out var az2, out var el2));
        Assert.Equal(5.0, az2, precision: 2);
        Assert.Equal(0.0, el2, precision: 2);

        // Extended labeled reply format.
        Assert.True(RotCtlCodec.TryParsePosition("Azimuth: 270.40\r\nElevation: 31.80\r\nRPRT 0\r\n", out var az3, out var el3));
        Assert.Equal(270.4, az3, precision: 2);
        Assert.Equal(31.8, el3, precision: 2);

        // Negative azimuths from standard rotctld.
        Assert.True(RotCtlCodec.TryParsePosition("-45.50\n12.30\n", out var az4, out var el4));
        Assert.Equal(-45.5, az4, precision: 2);
        Assert.Equal(12.3, el4, precision: 2);
    }

    [Fact]
    public void TryParsePosition_rejects_errors_and_invalid_replies()
    {
        Assert.False(RotCtlCodec.TryParsePosition("", out _, out _));
        Assert.False(RotCtlCodec.TryParsePosition("180.00\n", out _, out _));
        Assert.False(RotCtlCodec.TryParsePosition("RPRT -1\n", out _, out _));
        Assert.False(RotCtlCodec.TryParsePosition("RPRT 1\n", out _, out _));
        Assert.False(RotCtlCodec.TryParsePosition("NaN\n10.00\n", out _, out _));
        Assert.False(RotCtlCodec.TryParsePosition("garbage\nmore\n", out _, out _));
    }

    [Fact]
    public void Report_and_position_completeness_checks_detect_boundaries()
    {
        Assert.False(RotCtlCodec.HasCompleteReportReply("RPRT 0"));
        Assert.True(RotCtlCodec.HasCompleteReportReply("RPRT 0\n"));
        Assert.True(RotCtlCodec.HasCompleteReportReply("RPRT -5\r\n"));

        Assert.True(RotCtlCodec.IsReportSuccess("RPRT 0\n"));
        Assert.False(RotCtlCodec.IsReportSuccess("RPRT 1\n"));
        Assert.False(RotCtlCodec.IsReportSuccess("RPRT -1\n"));

        Assert.False(RotCtlCodec.HasCompletePositionReply("123.45\n"));
        Assert.False(RotCtlCodec.HasCompletePositionReply("123.45\n67.89"));
        Assert.True(RotCtlCodec.HasCompletePositionReply("123.45\n67.89\n"));
        Assert.True(RotCtlCodec.HasCompletePositionReply("RPRT 1\n"));

        // Labeled extended replies must wait for the terminating RPRT line.
        Assert.False(RotCtlCodec.HasCompletePositionReply("Azimuth: 180.00\nElevation: 45.00\n"));
        Assert.False(RotCtlCodec.HasCompletePositionReply("get_pos:\nAzimuth: 180.00\nElevation: 45.00\n"));
        Assert.True(RotCtlCodec.HasCompletePositionReply("Azimuth: 180.00\nElevation: 45.00\nRPRT 0\n"));
    }

    [Fact]
    public void Factory_creates_RotCtlTcpRotator()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = 0
        };

        using var driver = RotatorDriverFactory.Create(settings);
        Assert.IsType<RotCtlTcpRotator>(driver);
    }

    [Fact]
    public void RotCtlTcpRotator_drives_g5500_nul_padded_protocol_and_sends_quit_on_dispose()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: true);
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port,
            AzimuthRange = RotatorAzimuthRange.Deg450,
            ElevationRange = RotatorElevationRange.Deg180
        };

        using (var rotator = new RotCtlTcpRotator("127.0.0.1", server.Port))
        {
            rotator.Open();

            // First poll returns short values padded with trailing 0x00 bytes to 15 bytes.
            server.SetCurrentPosition(5.0, 0.0);
            var (az0, el0) = rotator.GetPosition();
            Assert.Equal(5, az0);
            Assert.Equal(0, el0);

            // Subsequent SetPosition must not be corrupted by trailing NUL bytes from previous GetPos.
            rotator.SetPosition(500.0, 210.0, settings);
            Assert.Equal(450.0, server.LastCommandedAzimuth, precision: 2);
            Assert.Equal(180.0, server.LastCommandedElevation, precision: 2);

            rotator.SetPosition(215.4, 62.6, settings);
            Assert.Equal(215.4, server.LastCommandedAzimuth, precision: 2);
            Assert.Equal(62.6, server.LastCommandedElevation, precision: 2);

            var (az1, el1) = rotator.GetPosition();
            Assert.Equal(215, az1);
            Assert.Equal(63, el1);

            rotator.Stop();
            Assert.True(server.StopCount >= 1);
        }

        Assert.True(server.WaitForQuit(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void RotCtlTcpRotator_reconnects_once_after_idle_peer_disconnect()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: true);
        server.SetCurrentPosition(120.0, 30.0);
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port,
            AzimuthRange = RotatorAzimuthRange.Deg450,
            ElevationRange = RotatorElevationRange.Deg180
        };

        using var rotator = new RotCtlTcpRotator("127.0.0.1", server.Port);
        rotator.Open();

        var (az1, el1) = rotator.GetPosition();
        Assert.Equal(120, az1);
        Assert.Equal(30, el1);

        // Simulate g5500-hamlib-adaptor's 60 s idle socket close.
        server.DropCurrentClient();

        // Next SetPosition + GetPosition should transparently reconnect once and succeed.
        rotator.SetPosition(310.0, 45.0, settings);
        var (az2, el2) = rotator.GetPosition();
        Assert.Equal(310, az2);
        Assert.Equal(45, el2);
        Assert.True(server.AcceptedConnections >= 2);
    }

    [Fact]
    public void RotCtlTcpRotator_returns_null_position_immediately_on_error_report()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false)
        {
            FailGetPosWithError = true
        };

        using var rotator = new RotCtlTcpRotator("127.0.0.1", server.Port, commandTimeoutMs: 2000);
        rotator.Open();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (az, el) = rotator.GetPosition();
        sw.Stop();

        Assert.Null(az);
        Assert.Null(el);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Expected fast error reply, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void RotCtlTcpRotator_consumes_split_rprt_trailer_on_labeled_position_reply()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false)
        {
            UseLabeledGetPosWithDelayedRprt = true,
            FailSetPosWithError = true
        };
        server.SetCurrentPosition(225.0, 42.0);
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port,
            AzimuthRange = RotatorAzimuthRange.Deg450,
            ElevationRange = RotatorElevationRange.Deg180
        };

        using var rotator = new RotCtlTcpRotator("127.0.0.1", server.Port, commandTimeoutMs: 2000);
        rotator.Open();

        var (az, el) = rotator.GetPosition();
        Assert.Equal(225, az);
        Assert.Equal(42, el);

        // If GetPosition had not consumed the delayed "RPRT 0\n", SetPosition would misread it
        // as success instead of receiving the server's "RPRT 1\n" rejection.
        Assert.Throws<InvalidOperationException>(() => rotator.SetPosition(100.0, 20.0, settings));
    }

    [Fact]
    public void RotCtlTcpRotator_throws_when_set_position_or_stop_is_rejected()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false)
        {
            FailSetPosWithError = true,
            FailStopWithError = true
        };
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port
        };

        using var rotator = new RotCtlTcpRotator("127.0.0.1", server.Port);
        rotator.Open();

        Assert.Throws<InvalidOperationException>(() => rotator.SetPosition(90.0, 30.0, settings));
        Assert.Throws<InvalidOperationException>(() => rotator.Stop());
    }

    [Fact]
    public void RotatorNetworkConnectionTester_reports_position_no_position_and_failure()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: true);
        server.SetCurrentPosition(142.4, 28.6);
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port
        };

        var ok = RotatorNetworkConnectionTester.Test(settings);
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedWithPosition, ok.Outcome);
        Assert.Equal(142, ok.AzimuthDeg);
        Assert.Equal(29, ok.ElevationDeg);
        Assert.Equal(0, server.StopCount);
        Assert.True(server.WaitForQuit(TimeSpan.FromSeconds(2)));

        server.FailGetPosWithError = true;
        server.GetPosErrorCode = -1;
        var rejected = RotatorNetworkConnectionTester.Test(settings);
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedPositionFailed, rejected.Outcome);
        Assert.Contains("RPRT -1", rejected.ErrorMessage, StringComparison.Ordinal);

        server.FailGetPosWithError = false;
        server.IgnoreGetPos = true;
        var noPos = RotatorNetworkConnectionTester.Test(
            settings,
            s => new RotCtlTcpRotator(s.NetworkHost, s.NetworkPort, commandTimeoutMs: 250, stopOnDispose: false));
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedNoPosition, noPos.Outcome);
        server.IgnoreGetPos = false;

        // Unreachable port fails cleanly.
        int closedPort;
        using (var tempListener = new TcpListener(IPAddress.Loopback, 0))
        {
            tempListener.Start();
            closedPort = ((IPEndPoint)tempListener.LocalEndpoint).Port;
        }

        var failed = RotatorNetworkConnectionTester.Test(new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = closedPort
        });
        Assert.Equal(RotatorConnectionTestOutcome.Failed, failed.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(failed.ErrorMessage));

        // Azimuth-only GS-232 over TCP reports Az without requiring El.
        var azOnly = RotatorNetworkConnectionTester.Test(
            new RotatorSettings
            {
                Type = RotatorType.YaesuGs232,
                TransportKind = RotatorTransportKind.Tcp,
                NetworkHost = "127.0.0.1",
                NetworkPort = 4001,
                AzimuthOnly = true
            },
            _ => new FakeAzOnlyDriver(215));
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedWithPosition, azOnly.Outcome);
        Assert.Equal(215, azOnly.AzimuthDeg);
        Assert.Null(azOnly.ElevationDeg);
    }

    [Fact]
    public void RotCtlTcpRotator_control_session_sends_stop_before_quit_on_dispose()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: true);
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port
        };

        using (var rotator = new RotCtlTcpRotator("127.0.0.1", server.Port))
        {
            rotator.Open();
            rotator.SetPosition(180.0, 45.0, settings);
            Assert.Equal(0, server.StopCount);
        }

        Assert.True(server.WaitForQuit(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, server.StopCount);
        var commands = server.Commands.ToArray();
        var stopIndex = Array.LastIndexOf(commands, "S");
        var quitIndex = Array.LastIndexOf(commands, "q");
        Assert.True(stopIndex >= 0 && quitIndex > stopIndex, $"Expected S before q, got: [{string.Join(", ", commands)}]");
    }

    [Fact]
    public void Probe_drivers_do_not_send_stop_during_open_or_dispose()
    {
        // GS-232 probe: only queries C2, never sends S on Dispose.
        var gs232Transport = new RecordingSerialTransport(["+0180+0045"]);
        using (var gs232 = new Gs232Rotator(gs232Transport, stopOnDispose: false))
        {
            gs232.Open();
            var (az, el) = gs232.GetPosition();
            Assert.Equal(180, az);
            Assert.Equal(45, el);
        }
        Assert.DoesNotContain(gs232Transport.Writes, w => w.StartsWith("S", StringComparison.Ordinal));

        // EasyComm probe: only queries AZ/EL, never sends SA SE on Dispose.
        var easyTransport = new RecordingSerialTransport(["AZ120.0", "EL35.0"]);
        using (var easy = new EasyCommRotator(easyTransport, stopOnDispose: false))
        {
            easy.Open();
            var (az, el) = easy.GetPosition();
            Assert.Equal(120, az);
            Assert.Equal(35, el);
        }
        Assert.DoesNotContain(easyTransport.Writes, w => w.Contains("SA", StringComparison.Ordinal));

        // SPID MD-01 probe: Open() and Dispose() must not transmit the 0x0F stop command byte.
        var spidStatusFrame = new byte[] { 0x57, 0x05, 0x04, 0x00, 0x00, 0x02, 0x04, 0x00, 0x05, 0x00, 0x02, 0x20 };
        var spidTransport = new RecordingSerialTransport([], binaryReply: spidStatusFrame);
        using (var spid = new SpidRotator(spidTransport, expectSetPositionResponse: true, stopOnOpen: false, stopOnDispose: false))
        {
            spid.Open();
            var (az, el) = spid.GetPosition();
            Assert.NotNull(az);
            Assert.NotNull(el);
        }
        Assert.DoesNotContain(spidTransport.BinaryWrites, frame => frame.Length >= 12 && frame[11] == 0x0F);
    }

    [Fact]
    public void RotatorController_TryProbeNetworkConnection_reuses_active_session()
    {
        var created = 0;
        var stopCalls = 0;
        var standaloneCalls = 0;
        using var controller = new RotatorController(driverFactory: _ =>
        {
            Interlocked.Increment(ref created);
            return new CountingFakeDriver(185, 42, () => Interlocked.Increment(ref stopCalls));
        });

        var activeSettings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.SpidMd01,
            NetworkHost = "192.168.1.50",
            NetworkPort = 23
        };

        // Connect the active controller worker once.
        controller.Update(activeSettings, null);
        controller.Update(activeSettings, null);
        // Wait for worker to establish the connection.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && !controller.GetPositionStatus().IsConnected)
            Thread.Sleep(20);

        Assert.True(controller.GetPositionStatus().IsConnected);
        Assert.Equal(1, Volatile.Read(ref created));

        // Probing the same endpoint must reuse the live driver without creating a second session or stopping.
        var sameResult = controller.TryProbeNetworkConnection(
            new RotatorSettings
            {
                Type = RotatorType.SpidMd01,
                NetworkHost = " 192.168.1.50 ",
                NetworkPort = 23
            },
            _ =>
            {
                Interlocked.Increment(ref standaloneCalls);
                return new RotatorConnectionTestResult(RotatorConnectionTestOutcome.Failed, null, null, "unexpected standalone");
            });
        Assert.NotNull(sameResult);
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedWithPosition, sameResult.Value.Outcome);
        Assert.Equal(185, sameResult.Value.AzimuthDeg);
        Assert.Equal(42, sameResult.Value.ElevationDeg);
        Assert.Equal(1, Volatile.Read(ref created));
        Assert.Equal(0, Volatile.Read(ref stopCalls));
        Assert.Equal(0, Volatile.Read(ref standaloneCalls));

        // Probing the same occupied host:port with a different Type must fail rather than invoke standalone probe
        // (which would otherwise open a competing TCP connection).
        var mismatchedType = controller.TryProbeNetworkConnection(
            new RotatorSettings
            {
                Type = RotatorType.YaesuGs232,
                TransportKind = RotatorTransportKind.Tcp,
                NetworkHost = "192.168.1.50",
                NetworkPort = 23
            },
            _ =>
            {
                Interlocked.Increment(ref standaloneCalls);
                return new RotatorConnectionTestResult(RotatorConnectionTestOutcome.Failed, null, null, "unexpected standalone");
            });
        Assert.NotNull(mismatchedType);
        Assert.Equal(RotatorConnectionTestOutcome.Failed, mismatchedType.Value.Outcome);
        Assert.Equal(1, Volatile.Read(ref created));
        Assert.Equal(0, Volatile.Read(ref standaloneCalls));

        // Probing a different endpoint runs the standalone probe callback.
        var otherResult = controller.TryProbeNetworkConnection(
            new RotatorSettings
            {
                Type = RotatorType.SpidMd01,
                NetworkHost = "192.168.1.99",
                NetworkPort = 23
            },
            _ =>
            {
                Interlocked.Increment(ref standaloneCalls);
                return new RotatorConnectionTestResult(RotatorConnectionTestOutcome.ConnectedWithPosition, 90, 15, null);
            });
        Assert.NotNull(otherResult);
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedWithPosition, otherResult.Value.Outcome);
        Assert.Equal(90, otherResult.Value.AzimuthDeg);
        Assert.Equal(15, otherResult.Value.ElevationDeg);
        Assert.Equal(1, Volatile.Read(ref standaloneCalls));
    }

    [Fact]
    public async Task Gs232_and_EasyComm_tcp_probes_throw_on_peer_eof_instead_of_swallowing()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // Accept and immediately close the socket after a brief moment so ReadLine hits clean EOF.
        var acceptTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var serverClient = await listener.AcceptTcpClientAsync();
                serverClient.Close();
            }
        });

        using (var gsTransport = new TcpRotatorTransport("127.0.0.1", port, 300, 300, "\r"))
        using (var gs = new Gs232Rotator(gsTransport, azimuthOnly: true, commandGapMs: 0, sleep: _ => { }, stopOnDispose: false))
        {
            gs.Open();
            var gsEx = Record.Exception(() => gs.ProbePosition());
            Assert.NotNull(gsEx);
            Assert.True(gsEx is IOException or SocketException, $"Unexpected exception type: {gsEx.GetType().Name}");
            Assert.False(gsTransport.IsOpen);
        }

        using (var ecTransport = new TcpRotatorTransport("127.0.0.1", port, 300, 300, "\n"))
        using (var ec = new EasyCommRotator(ecTransport, stopOnDispose: false))
        {
            ec.Open();
            var ecEx = Record.Exception(() => ec.ProbePosition());
            Assert.NotNull(ecEx);
            Assert.True(ecEx is IOException or SocketException, $"Unexpected exception type: {ecEx.GetType().Name}");
            Assert.False(ecTransport.IsOpen);
        }

        await acceptTask.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void ProbePosition_bypasses_polling_caches_to_detect_disconnected_transports()
    {
        // GS-232: initial poll times out -> _positionFeedback = false; subsequent GetPosition skips I/O,
        // but ProbePosition must still check live transport health and throw when disconnected.
        var gsTransport = new RecordingSerialTransport([]);
        using (var gs = new Gs232Rotator(gsTransport, commandGapMs: 0, sleep: _ => { }))
        {
            gs.Open();
            Assert.Equal((null, null), gs.GetPosition());
            gsTransport.Dispose();
            Assert.Equal((null, null), gs.GetPosition());
            Assert.Throws<IOException>(() => gs.ProbePosition());
        }

        // EasyComm: same behavior after _positionFeedback = false.
        var ecTransport = new RecordingSerialTransport([]);
        using (var ec = new EasyCommRotator(ecTransport))
        {
            ec.Open();
            Assert.Equal((null, null), ec.GetPosition());
            ecTransport.Dispose();
            Assert.Equal((null, null), ec.GetPosition());
            Assert.Throws<IOException>(() => ec.ProbePosition());
        }

        // SPID: within StatusCacheMs, GetPosition returns cached value, but ProbePosition checks live transport.
        var spidStatusFrame = new byte[] { 0x57, 0x05, 0x04, 0x00, 0x00, 0x02, 0x04, 0x00, 0x05, 0x00, 0x02, 0x20 };
        var spidTransport = new RecordingSerialTransport([], binaryReply: spidStatusFrame);
        using (var spid = new SpidRotator(spidTransport, expectSetPositionResponse: true, clockMs: () => 1000, stopOnOpen: false, stopOnDispose: false))
        {
            spid.Open();
            var (az, el) = spid.GetPosition();
            Assert.NotNull(az);
            Assert.NotNull(el);
            spidTransport.Dispose();
            Assert.Equal((az, el), spid.GetPosition());
            Assert.Throws<IOException>(() => spid.ProbePosition());
        }
    }

    [Fact]
    public async Task RotatorController_TryProbeNetworkConnection_returns_failed_timeout_when_worker_is_busy()
    {
        using var releaseWorker = new ManualResetEventSlim(false);
        using var workerBlocked = new ManualResetEventSlim(false);
        var blockNext = 0;

        using var controller = new RotatorController(driverFactory: _ =>
            new BlockingFakeDriver(
                onGetPosition: () =>
                {
                    if (Volatile.Read(ref blockNext) != 0)
                    {
                        workerBlocked.Set();
                        releaseWorker.Wait(TimeSpan.FromSeconds(5));
                    }
                    return (180, 45);
                }));
        controller.ActiveProbeWaitTimeout = TimeSpan.FromMilliseconds(150);

        var settings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.SpidMd01,
            NetworkHost = "192.168.1.60",
            NetworkPort = 23
        };

        controller.UpdateSynchronously(settings, null);
        Assert.True(controller.GetPositionStatus().IsConnected);

        // Block the worker on its next synchronous poll.
        Interlocked.Exchange(ref blockNext, 1);
        var blockerTask = Task.Run(() => controller.UpdateSynchronously(settings, null));
        Assert.True(workerBlocked.Wait(TimeSpan.FromSeconds(2)));

        try
        {
            var timedOut = controller.TryProbeNetworkConnection(
                settings,
                _ => throw new InvalidOperationException("Standalone probe must not run on timeout"));
            Assert.NotNull(timedOut);
            Assert.Equal(RotatorConnectionTestOutcome.Failed, timedOut.Value.Outcome);
            Assert.False(string.IsNullOrWhiteSpace(timedOut.Value.ErrorMessage));
        }
        finally
        {
            Interlocked.Exchange(ref blockNext, 0);
            releaseWorker.Set();
            await blockerTask.WaitAsync(TimeSpan.FromSeconds(2));
        }

        // Verify the worker thread survived the late probe completion without throwing
        // ObjectDisposedException and continues processing subsequent commands.
        controller.ActiveProbeWaitTimeout = TimeSpan.FromSeconds(2);
        var afterRecovery = controller.TryProbeNetworkConnection(
            settings,
            _ => throw new InvalidOperationException("Standalone probe must not run when active"));
        Assert.NotNull(afterRecovery);
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedWithPosition, afterRecovery.Value.Outcome);
        Assert.Equal(180, afterRecovery.Value.AzimuthDeg);
        Assert.Equal(45, afterRecovery.Value.ElevationDeg);
    }

    [Fact]
    public void Spid_active_probe_timeout_returns_no_position_without_tearing_down_or_stopping_session()
    {
        // First status frame succeeds on Open() variant detection; subsequent probe reads time out.
        var spidStatusFrame = new byte[] { 0x57, 0x05, 0x04, 0x00, 0x00, 0x02, 0x04, 0x00, 0x05, 0x00, 0x02, 0x20 };
        var transport = new RecordingSerialTransport([], binaryReply: spidStatusFrame);

        using var controller = new RotatorController(driverFactory: _ =>
            new SpidRotator(transport, expectSetPositionResponse: true, clockMs: () => 1000, stopOnOpen: false, stopOnDispose: true));

        var settings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.SpidMd01,
            NetworkHost = "192.168.1.70",
            NetworkPort = 23
        };

        controller.UpdateSynchronously(settings, null);
        Assert.True(controller.GetPositionStatus().IsConnected);
        Assert.DoesNotContain(transport.BinaryWrites, frame => frame.Length >= 12 && frame[11] == 0x0F);

        // ProbePosition exhausts its 3 status query retries with timeouts -> must return ConnectedNoPosition
        // and keep the active session alive (no TearDownRotator / no 0x0F Stop frame sent).
        var result = controller.TryProbeNetworkConnection(
            settings,
            _ => throw new InvalidOperationException("Standalone probe must not run when active"));

        Assert.NotNull(result);
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedNoPosition, result.Value.Outcome);
        Assert.True(controller.GetPositionStatus().IsConnected);
        Assert.True(transport.IsOpen);
        Assert.DoesNotContain(transport.BinaryWrites, frame => frame.Length >= 12 && frame[11] == 0x0F);
    }

    [Fact]
    public async Task Spid_tcp_probe_throws_and_tears_down_active_session_on_peer_eof()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var spidStatusFrame = new byte[] { 0x57, 0x05, 0x04, 0x00, 0x00, 0x02, 0x04, 0x00, 0x05, 0x00, 0x02, 0x20 };
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buf = new byte[64];
            // Answer Open() variant detection status query, then immediately close peer socket.
            var read = await stream.ReadAsync(buf);
            if (read > 0)
            {
                await stream.WriteAsync(spidStatusFrame);
                await stream.FlushAsync();
            }
            client.Close();
        });

        using var controller = new RotatorController(driverFactory: _ =>
            new SpidRotator(
                new TcpRotatorTransport("127.0.0.1", port, 300, 300, "\n"),
                expectSetPositionResponse: true,
                clockMs: () => 1000,
                stopOnOpen: false,
                stopOnDispose: false));

        var settings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.SpidMd01,
            NetworkHost = "127.0.0.1",
            NetworkPort = port
        };

        controller.UpdateSynchronously(settings, null);
        Assert.True(controller.GetPositionStatus().IsConnected);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
        listener.Stop();

        // Give loopback FIN a moment to arrive, then probe: must report Failed and tear down a
        // dead session. The worker may already have torn down after EOF; a standalone probe
        // against the stopped listener must still fail.
        await Task.Delay(30);
        var result = controller.TryProbeNetworkConnection(
            settings,
            s => RotatorNetworkConnectionTester.Test(
                s,
                x => new SpidRotator(
                    new TcpRotatorTransport(x.NetworkHost, x.NetworkPort, 300, 300, "\n"),
                    expectSetPositionResponse: true,
                    clockMs: () => 1000,
                    stopOnOpen: false,
                    stopOnDispose: false)));

        Assert.NotNull(result);
        Assert.Equal(RotatorConnectionTestOutcome.Failed, result.Value.Outcome);
        Assert.False(controller.GetPositionStatus().IsConnected);
    }

    [Fact]
    public async Task Urc_probe_reports_failed_on_peer_eof_and_no_position_on_timeout()
    {
        // 1) Peer closes connection immediately -> standalone probe fails; peer closes after
        // initial connect/poll -> active probe fails and tears down the dead session.
        using (var eofListener = new TcpListener(IPAddress.Loopback, 0))
        {
            eofListener.Start();
            var eofPort = ((IPEndPoint)eofListener.LocalEndpoint).Port;
            using var closeActivePeer = new ManualResetEventSlim(false);
            var eofAccept = Task.Run(async () =>
            {
                // Connection 1 (standalone probe): accept and immediately close -> EOF.
                using (var standaloneClient = await eofListener.AcceptTcpClientAsync())
                {
                    standaloneClient.Close();
                }

                // Connection 2 (active controller session): answer initial POLL, then close on signal.
                using (var activeClient = await eofListener.AcceptTcpClientAsync())
                {
                    var stream = activeClient.GetStream();
                    var buf = new byte[256];
                    var read = await stream.ReadAsync(buf);
                    if (read > 0)
                    {
                        var reply = Encoding.UTF8.GetBytes("{\"AZ\":120,\"EL\":30}\n");
                        await stream.WriteAsync(reply);
                        await stream.FlushAsync();
                    }

                    closeActivePeer.Wait(TimeSpan.FromSeconds(5));
                    activeClient.Close();
                }
            });

            var eofSettings = new RotatorSettings
            {
                Enabled = true,
                Type = RotatorType.UrcTcp,
                NetworkHost = "127.0.0.1",
                NetworkPort = eofPort
            };

            try
            {
                var standalone = RotatorNetworkConnectionTester.Test(
                    eofSettings,
                    s => new UrcTcpRotator(s.NetworkHost, s.NetworkPort, commandTimeoutMs: 250));
                Assert.Equal(RotatorConnectionTestOutcome.Failed, standalone.Outcome);

                using var controller = new RotatorController(driverFactory: s =>
                    new UrcTcpRotator(s.NetworkHost, s.NetworkPort, commandTimeoutMs: 250));
                controller.UpdateSynchronously(eofSettings, null);
                Assert.True(controller.GetPositionStatus().IsConnected);

                closeActivePeer.Set();
                await eofAccept.WaitAsync(TimeSpan.FromSeconds(3));
                eofListener.Stop();
                // FIN may already have caused the worker to tear down. Probe the active
                // session when it is still installed; otherwise a standalone probe against
                // the stopped listener must still report Failed.
                await Task.Delay(30);

                var active = controller.TryProbeNetworkConnection(
                    eofSettings,
                    s => RotatorNetworkConnectionTester.Test(
                        s,
                        x => new UrcTcpRotator(x.NetworkHost, x.NetworkPort, commandTimeoutMs: 250)));
                Assert.NotNull(active);
                Assert.Equal(RotatorConnectionTestOutcome.Failed, active.Value.Outcome);
                Assert.False(controller.GetPositionStatus().IsConnected);
            }
            finally
            {
                closeActivePeer.Set();
                await eofAccept.WaitAsync(TimeSpan.FromSeconds(3));
            }
        }

        // 2) Peer accepts connection and stays open silently -> probe times out and returns ConnectedNoPosition
        // without tearing down the active URC session.
        using (var silentListener = new TcpListener(IPAddress.Loopback, 0))
        {
            silentListener.Start();
            var silentPort = ((IPEndPoint)silentListener.LocalEndpoint).Port;
            using var releasePeer = new ManualResetEventSlim(false);
            var silentAccept = Task.Run(async () =>
            {
                using var client = await silentListener.AcceptTcpClientAsync();
                releasePeer.Wait(TimeSpan.FromSeconds(5));
            });

            var silentSettings = new RotatorSettings
            {
                Enabled = true,
                Type = RotatorType.UrcTcp,
                NetworkHost = "127.0.0.1",
                NetworkPort = silentPort
            };

            try
            {
                using var controller = new RotatorController(driverFactory: s =>
                    new UrcTcpRotator(s.NetworkHost, s.NetworkPort, commandTimeoutMs: 200));
                controller.UpdateSynchronously(silentSettings, null);
                Assert.True(controller.GetPositionStatus().IsConnected);

                var activeTimeout = controller.TryProbeNetworkConnection(
                    silentSettings,
                    _ => throw new InvalidOperationException("Standalone probe must not run when active"));
                Assert.NotNull(activeTimeout);
                Assert.Equal(RotatorConnectionTestOutcome.ConnectedNoPosition, activeTimeout.Value.Outcome);
                Assert.True(controller.GetPositionStatus().IsConnected);
            }
            finally
            {
                releasePeer.Set();
                await silentAccept.WaitAsync(TimeSpan.FromSeconds(3));
            }
        }
    }

    [Fact]
    public async Task RotatorController_standalone_probe_reserves_endpoint_against_concurrent_worker_connect()
    {
        var connectAttempts = 0;
        using var controller = new RotatorController(driverFactory: _ =>
        {
            Interlocked.Increment(ref connectAttempts);
            return new CountingFakeDriver(180, 45, () => { });
        });

        var disabledSettings = new RotatorSettings
        {
            Enabled = false,
            Type = RotatorType.SpidMd01,
            NetworkHost = "192.168.1.80",
            NetworkPort = 23
        };
        var enabledSettings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.SpidMd01,
            NetworkHost = "192.168.1.80",
            NetworkPort = 23
        };

        // Start the worker while disconnected.
        controller.UpdateSynchronously(disabledSettings, null);
        Assert.False(controller.GetPositionStatus().IsConnected);
        Assert.Equal(0, Volatile.Read(ref connectAttempts));

        using var probeStarted = new ManualResetEventSlim(false);
        using var allowProbeFinish = new ManualResetEventSlim(false);

        var probeTask = Task.Run(() => controller.TryProbeNetworkConnection(
            enabledSettings,
            _ =>
            {
                probeStarted.Set();
                allowProbeFinish.Wait(TimeSpan.FromSeconds(5));
                return new RotatorConnectionTestResult(RotatorConnectionTestOutcome.ConnectedWithPosition, 123, 45, null);
            }));

        Assert.True(probeStarted.Wait(TimeSpan.FromSeconds(2)));

        try
        {
            // While the standalone probe owns the endpoint reservation, the worker must NOT connect to it.
            controller.UpdateSynchronously(enabledSettings, null);
            Assert.False(controller.GetPositionStatus().IsConnected);
            Assert.Equal(0, Volatile.Read(ref connectAttempts));
        }
        finally
        {
            allowProbeFinish.Set();
        }

        var probeResult = await probeTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.NotNull(probeResult);
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedWithPosition, probeResult.Value.Outcome);
        Assert.Equal(123, probeResult.Value.AzimuthDeg);
        Assert.Equal(45, probeResult.Value.ElevationDeg);

        // Once the standalone probe finishes and releases its reservation, the worker connects cleanly.
        controller.UpdateSynchronously(enabledSettings, null);
        Assert.True(controller.GetPositionStatus().IsConnected);
        Assert.Equal(1, Volatile.Read(ref connectAttempts));
    }

    private sealed class BlockingFakeDriver(Func<(int?, int?)> onGetPosition) : IRotatorDriver
    {
        public void Open() { }
        public void SetPosition(double azimuthDeg, double elevationDeg, RotatorSettings settings) { }
        public void Stop() { }
        public (int? Azimuth, int? Elevation) GetPosition() => onGetPosition();
        public void Dispose() { }
    }

    private sealed class CountingFakeDriver(int az, int el, Action onStop) : IRotatorDriver
    {
        public void Open() { }
        public void SetPosition(double azimuthDeg, double elevationDeg, RotatorSettings settings) { }
        public void Stop() => onStop();
        public (int? Azimuth, int? Elevation) GetPosition() => (az, el);
        public void Dispose() { }
    }

    private sealed class RecordingSerialTransport(IEnumerable<string> lineReplies, byte[]? binaryReply = null) : IRotatorSerialTransport
    {
        private readonly Queue<string> _lines = new(lineReplies);
        private int _binaryOffset;

        public bool IsOpen { get; private set; }
        public bool DtrEnable { get; set; }
        public bool RtsEnable { get; set; }
        public List<string> Writes { get; } = [];
        public List<byte[]> BinaryWrites { get; } = [];

        public void Open() => IsOpen = true;
        public void Write(string text) => Writes.Add(text);
        public void Write(byte[] buffer, int offset, int count) => BinaryWrites.Add(buffer.AsSpan(offset, count).ToArray());
        public void DiscardInBuffer() { }
        public void DiscardOutBuffer() { }
        public string ReadLine() => _lines.Count > 0 ? _lines.Dequeue() : throw new TimeoutException();
        public string ReadExisting() => _lines.Count > 0 ? _lines.Dequeue() : "";

        public int Read(byte[] buffer, int offset, int count)
        {
            if (binaryReply is null || _binaryOffset >= binaryReply.Length)
                throw new TimeoutException();
            var toCopy = Math.Min(count, binaryReply.Length - _binaryOffset);
            Array.Copy(binaryReply, _binaryOffset, buffer, offset, toCopy);
            _binaryOffset += toCopy;
            return toCopy;
        }

        public void Dispose() => IsOpen = false;
    }

    private sealed class FakeAzOnlyDriver(int az) : IRotatorDriver
    {
        public void Open() { }
        public void SetPosition(double azimuthDeg, double elevationDeg, RotatorSettings settings) { }
        public void Stop() { }
        public (int? Azimuth, int? Elevation) GetPosition() => (az, null);
        public void Dispose() { }
    }

    /// <summary>
    /// Minimal loopback rotctld stub server that can emulate both standard Hamlib rotctld
    /// and g5500-hamlib-adaptor-fork's 15-byte NUL-padded GetPos replies and idle disconnects.
    /// </summary>
    private sealed class RotCtlTcpStubServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly bool _padGetPosTo15BytesWithNuls;
        private readonly Task _acceptLoop;
        private readonly ManualResetEventSlim _quitReceived = new(false);
        private readonly object _stateGate = new();
        private TcpClient? _activeClient;
        private double _az;
        private double _el;
        private int _acceptedConnections;
        private int _stopCount;

        public RotCtlTcpStubServer(bool padGetPosTo15BytesWithNuls)
        {
            _padGetPosTo15BytesWithNuls = padGetPosTo15BytesWithNuls;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public bool FailGetPosWithError { get; set; }
        public int GetPosErrorCode { get; set; } = 1;
        public bool IgnoreGetPos { get; set; }
        public bool FailSetPosWithError { get; set; }
        public bool FailStopWithError { get; set; }
        public bool DropAfterAcceptingMoveOnce { get; set; }
        public bool UpdatePositionOnDroppedMove { get; set; } = true;
        public bool UseLabeledGetPosWithDelayedRprt { get; set; }
        public int AcceptedConnections => Volatile.Read(ref _acceptedConnections);
        public int StopCount => Volatile.Read(ref _stopCount);
        public double LastCommandedAzimuth { get { lock (_stateGate) return _az; } }
        public double LastCommandedElevation { get { lock (_stateGate) return _el; } }
        public ConcurrentQueue<string> Commands { get; } = new();

        public void SetCurrentPosition(double az, double el)
        {
            lock (_stateGate)
            {
                _az = az;
                _el = el;
            }
        }

        public void DropCurrentClient()
        {
            TcpClient? client;
            lock (_stateGate)
                client = _activeClient;

            try { client?.Close(); } catch { /* ignore */ }
            // Give the TCP FIN a moment to propagate on loopback.
            Thread.Sleep(50);
        }

        public bool WaitForQuit(TimeSpan timeout) => _quitReceived.Wait(timeout);

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    break;
                }

                Interlocked.Increment(ref _acceptedConnections);
                lock (_stateGate)
                    _activeClient = client;

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var buffer = new byte[512];
                var pending = new StringBuilder();
                while (!_cts.IsCancellationRequested)
                {
                    int read;
                    try
                    {
                        read = await stream.ReadAsync(buffer, _cts.Token);
                    }
                    catch
                    {
                        break;
                    }

                    if (read <= 0)
                        break;

                    pending.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    var shouldClose = false;
                    while (true)
                    {
                        var pendingText = pending.ToString();
                        var newlineIndex = pendingText.IndexOf('\n');
                        if (newlineIndex < 0)
                            break;

                        var rawLine = pendingText[..newlineIndex];
                        pending.Remove(0, newlineIndex + 1);
                        var text = rawLine.Trim();
                        if (text.Length == 0)
                            continue;

                        Commands.Enqueue(text);

                        if (text is "q" or "\\quit")
                        {
                            _quitReceived.Set();
                            shouldClose = true;
                            break;
                        }

                        byte[] replyBytes;
                        byte[]? delayedTrailer = null;
                        if (text is "p" or "\\get_pos")
                        {
                            if (IgnoreGetPos)
                                continue;

                            if (FailGetPosWithError)
                            {
                                replyBytes = Encoding.ASCII.GetBytes($"RPRT {GetPosErrorCode}\n");
                            }
                            else
                            {
                                double az, el;
                                lock (_stateGate)
                                {
                                    az = _az;
                                    el = _el;
                                }

                                if (UseLabeledGetPosWithDelayedRprt)
                                {
                                    var body = string.Create(
                                        CultureInfo.InvariantCulture,
                                        $"Azimuth: {az:F2}\nElevation: {el:F2}\n");
                                    replyBytes = Encoding.ASCII.GetBytes(body);
                                    delayedTrailer = Encoding.ASCII.GetBytes("RPRT 0\n");
                                }
                                else
                                {
                                    var formatted = string.Create(CultureInfo.InvariantCulture, $"{az:F2}\n{el:F2}\n");
                                    if (_padGetPosTo15BytesWithNuls)
                                    {
                                        var padded = new byte[15];
                                        Encoding.ASCII.GetBytes(formatted, padded);
                                        replyBytes = padded;
                                    }
                                    else
                                    {
                                        replyBytes = Encoding.ASCII.GetBytes(formatted);
                                    }
                                }
                            }
                        }
                        else if (text.StartsWith("P ", StringComparison.Ordinal))
                        {
                            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (!FailSetPosWithError
                                && parts.Length >= 3
                                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var az)
                                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var el))
                            {
                                if (DropAfterAcceptingMoveOnce)
                                {
                                    DropAfterAcceptingMoveOnce = false;
                                    if (UpdatePositionOnDroppedMove)
                                        SetCurrentPosition(az, el);
                                    shouldClose = true;
                                    break;
                                }

                                SetCurrentPosition(az, el);
                                replyBytes = Encoding.ASCII.GetBytes("RPRT 0\n");
                            }
                            else
                            {
                                replyBytes = Encoding.ASCII.GetBytes("RPRT 1\n");
                            }
                        }
                        else if (text is "S" or "\\stop")
                        {
                            Interlocked.Increment(ref _stopCount);
                            replyBytes = Encoding.ASCII.GetBytes(FailStopWithError ? "RPRT 1\n" : "RPRT 0\n");
                        }
                        else
                        {
                            replyBytes = Encoding.ASCII.GetBytes("RPRT 1\n");
                        }

                        try
                        {
                            await stream.WriteAsync(replyBytes, _cts.Token);
                            await stream.FlushAsync(_cts.Token);
                            if (delayedTrailer is not null)
                            {
                                await Task.Delay(30, _cts.Token);
                                await stream.WriteAsync(delayedTrailer, _cts.Token);
                                await stream.FlushAsync(_cts.Token);
                            }
                        }
                        catch
                        {
                            shouldClose = true;
                            break;
                        }
                    }

                    if (shouldClose)
                        break;
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { /* ignore */ }
            DropCurrentClient();
            try { _acceptLoop.Wait(500); } catch { /* ignore */ }
            _cts.Dispose();
            _quitReceived.Dispose();
        }
    }

    [Fact]
    public void RotatorController_stop_holds_tracking_even_when_hardware_rejects_stop()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false)
        {
            FailStopWithError = true
        };
        server.SetCurrentPosition(30.0, 10.0);

        var settings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port,
            TrackStartElevationDeg = -3,
            MovementThresholdDeg = 1.0,
            AzimuthRange = RotatorAzimuthRange.Deg450,
            ElevationRange = RotatorElevationRange.Deg180
        };

        using var controller = new RotatorController(driverFactory: s =>
            new RotCtlTcpRotator(s.NetworkHost, s.NetworkPort, commandTimeoutMs: 3000, stopOnDispose: false));

        var initialTarget = BuildTrackTarget("25544", 30.0, 10.0);
        controller.UpdateSynchronously(settings, initialTarget);
        var movesBeforeStop = server.Commands.Count(c => c.StartsWith("P ", StringComparison.Ordinal));
        Assert.Equal(1, movesBeforeStop);

        // Hardware rejects S with RPRT 1: local hold must still take effect and report unconfirmed stop.
        controller.Stop(settings);
        controller.DrainCommandQueueForTests();
        var statusAfterStop = controller.GetPositionStatus();
        Assert.Equal(RotatorConnectionKind.ConnectFailed, statusAfterStop.ConnectionKind);
        Assert.Contains("not confirmed", statusAfterStop.ConnectionDetail, StringComparison.OrdinalIgnoreCase);

        // Next tracking tick with a new target must NOT send a new P until ResumeTracking is called.
        var nextTarget = BuildTrackTarget("25544", 60.0, 0.0);
        controller.UpdateSynchronously(settings, nextTarget);
        Assert.Equal(movesBeforeStop, server.Commands.Count(c => c.StartsWith("P ", StringComparison.Ordinal)));

        // Explicit ResumeTracking releases the hold and resumes sending P.
        controller.ResumeTracking(settings);
        controller.UpdateSynchronously(settings, nextTarget);
        Assert.True(server.Commands.Count(c => c.StartsWith("P ", StringComparison.Ordinal)) > movesBeforeStop);
        Assert.Equal(RotatorConnectionKind.Connected, controller.GetPositionStatus().ConnectionKind);
    }

    [Fact]
    public void RotatorController_fractional_rotctld_feedback_within_threshold_does_not_repeat_move()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false);
        server.SetCurrentPosition(40.0, 0.9);

        var settings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port,
            TrackStartElevationDeg = -3,
            MovementThresholdDeg = 1.0,
            AzimuthRange = RotatorAzimuthRange.Deg450,
            ElevationRange = RotatorElevationRange.Deg180
        };

        using var controller = new RotatorController(driverFactory: s =>
            new RotCtlTcpRotator(s.NetworkHost, s.NetworkPort, commandTimeoutMs: 500, stopOnDispose: false));

        var target = BuildTrackTarget("25544", 40.0, 0.0);
        controller.UpdateSynchronously(settings, target);
        Assert.Equal(1, server.Commands.Count(c => c.StartsWith("P ", StringComparison.Ordinal)));

        // Controller reports 40.0 / 0.90 (within 1.0 deg tolerance of 40.0 / 0.0).
        // Next tracking tick must NOT resend P 40.00 0.00.
        server.SetCurrentPosition(40.0, 0.9);
        controller.UpdateSynchronously(settings, target);
        Assert.Equal(1, server.Commands.Count(c => c.StartsWith("P ", StringComparison.Ordinal)));
    }

    [Fact]
    public void RotatorController_rotctld_450_north_stop_tracks_across_360_and_reports_overlap_without_wrapping()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false);
        server.SetCurrentPosition(350.0, 20.0);

        var settings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port,
            TrackStartElevationDeg = -3,
            MovementThresholdDeg = 1.0,
            AzimuthRange = RotatorAzimuthRange.Deg450,
            AzimuthEndStopDeg = 0,
            SmartAzimuth450 = true,
            ElevationRange = RotatorElevationRange.Deg180
        };

        using var controller = new RotatorController(driverFactory: s =>
            new RotCtlTcpRotator(s.NetworkHost, s.NetworkPort, commandTimeoutMs: 500, stopOnDispose: false));

        controller.UpdateSynchronously(settings, BuildTrackTarget("25544", 350.0, 20.0));
        controller.UpdateSynchronously(settings, BuildTrackTarget("25544", 15.0, 25.0));

        // Smart 450° with north (0°) end stop must command 375.00° (360 + 15) across north into overlap.
        Assert.Contains(server.Commands, c => c == "P 375.00 25.00");
        Assert.Equal(375.0, server.LastCommandedAzimuth, precision: 2);

        // Position reported above 360° must stay above 360° without wrapping to 15°.
        server.SetCurrentPosition(375.4, 25.0);
        controller.UpdateSynchronously(settings, BuildTrackTarget("25544", 15.0, 25.0));
        var pos = controller.GetPositionStatus();
        Assert.Equal(375, pos.AzimuthDeg);
        Assert.Equal(25, pos.ElevationDeg);
    }

    [Fact]
    public void RotCtlTcpRotator_does_not_resend_move_when_peer_drops_connection_before_ack()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            AzimuthRange = RotatorAzimuthRange.Deg450,
            ElevationRange = RotatorElevationRange.Deg180,
            MovementThresholdDeg = 1.0
        };

        // Case 1: Peer accepts P 185.00 45.00, moves to 185/45, and closes before sending RPRT 0.
        // SetPosition must reconnect and poll p, confirm arrival, and NOT send P a second time.
        using (var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false)
        {
            DropAfterAcceptingMoveOnce = true,
            UpdatePositionOnDroppedMove = true
        })
        {
            server.SetCurrentPosition(10.0, 10.0);
            using var rotator = new RotCtlTcpRotator("127.0.0.1", server.Port, commandTimeoutMs: 500, stopOnDispose: false);
            rotator.Open();

            rotator.SetPosition(185.0, 45.0, settings);
            Assert.Equal(1, server.Commands.Count(c => c.StartsWith("P ", StringComparison.Ordinal)));
            Assert.Contains(server.Commands, c => c == "p");
        }

        // Case 2: Peer accepts P 185.00 45.00 and closes before moving or replying.
        // SetPosition must poll p and throw without blindly resending P or sending Stop.
        using (var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false)
        {
            DropAfterAcceptingMoveOnce = true,
            UpdatePositionOnDroppedMove = false
        })
        {
            server.SetCurrentPosition(10.0, 10.0);
            using var rotator = new RotCtlTcpRotator("127.0.0.1", server.Port, commandTimeoutMs: 500, stopOnDispose: false);
            rotator.Open();

            Assert.ThrowsAny<IOException>(() => rotator.SetPosition(185.0, 45.0, settings));
            Assert.Equal(1, server.Commands.Count(c => c.StartsWith("P ", StringComparison.Ordinal)));
            Assert.Equal(0, server.StopCount);
        }
    }

    [Fact]
    public void Active_rotctld_probe_reports_position_rejected_without_tearing_down_session()
    {
        using var server = new RotCtlTcpStubServer(padGetPosTo15BytesWithNuls: false);
        server.SetCurrentPosition(90.0, 15.0);

        var settings = new RotatorSettings
        {
            Enabled = true,
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "127.0.0.1",
            NetworkPort = server.Port
        };

        using var controller = new RotatorController(driverFactory: s =>
            new RotCtlTcpRotator(s.NetworkHost, s.NetworkPort, commandTimeoutMs: 500, stopOnDispose: false));

        controller.UpdateSynchronously(settings, null);
        Assert.True(controller.GetPositionStatus().IsConnected);

        server.FailGetPosWithError = true;
        server.GetPosErrorCode = -11;
        var result = controller.TryProbeNetworkConnection(
            settings,
            _ => throw new InvalidOperationException("Standalone probe must not run when active"));

        Assert.NotNull(result);
        Assert.Equal(RotatorConnectionTestOutcome.ConnectedPositionFailed, result.Value.Outcome);
        Assert.Contains("RPRT -11", result.Value.ErrorMessage, StringComparison.Ordinal);
        Assert.True(controller.GetPositionStatus().IsConnected);
        Assert.Equal(0, server.StopCount);
    }

    private static SatelliteTrackState BuildTrackTarget(string noradId, double azDeg, double elDeg) => new()
    {
        NoradId = noradId,
        Name = "ISS",
        LookAngles = new LookAngles(azDeg, elDeg, 1000.0, 0.0),
        Subpoint = new GeoCoordinate(0, 0)
    };
}
