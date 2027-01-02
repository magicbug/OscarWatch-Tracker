using OscarWatch.Core.Models;
using OscarWatch.Rotator;

namespace OscarWatch.Tests;

public sealed class ProsistelRotatorTests
{
    [Fact]
    public void Open_disables_cpm_on_both_combo_axes()
    {
        var port = new ProsistelRecordingTransport();
        using var driver = new ProsistelRotator(port, ProsistelProtocol.ComboAzEl, stopOnDispose: false);

        driver.Open();

        Assert.Equal(new[] { "\u0002AS\r", "\u0002BS\r" }, port.Written);
    }

    [Fact]
    public void Open_disables_cpm_on_cbox_elevation_unit_E()
    {
        var port = new ProsistelRecordingTransport();
        using var driver = new ProsistelRotator(port, ProsistelProtocol.CboxAzEl, stopOnDispose: false);

        driver.Open();

        Assert.Equal(new[] { "\u0002AS\r", "\u0002ES\r" }, port.Written);
    }

    [Fact]
    public void SetPosition_sends_combo_tenths_sequentially()
    {
        var port = new ProsistelRecordingTransport();
        using var driver = OpenCombo(port);
        var settings = ComboSettings();

        driver.SetPosition(180.0, 45.5, settings);

        Assert.Contains("\u0002AG1800\r", port.Written);
        Assert.Contains("\u0002BG455\r", port.Written);
        Assert.True(port.Written.IndexOf("\u0002AG1800\r") < port.Written.IndexOf("\u0002BG455\r"));
    }

    [Fact]
    public void SetPosition_sends_cbox_whole_degrees()
    {
        var port = new ProsistelRecordingTransport();
        using var driver = new ProsistelRotator(port, ProsistelProtocol.CboxAzEl, stopOnDispose: false);
        driver.Open();

        driver.SetPosition(180.4, 12.6, new RotatorSettings
        {
            Type = RotatorType.Prosistel,
            ProsistelProtocol = ProsistelProtocol.CboxAzEl,
            AzimuthRange = RotatorAzimuthRange.Deg360,
            ElevationRange = RotatorElevationRange.Deg90
        });

        Assert.Contains("\u0002AG180\r", port.Written);
        Assert.Contains("\u0002EG13\r", port.Written);
    }

    [Fact]
    public void Stop_sends_soft_stop_angles()
    {
        var port = new ProsistelRecordingTransport();
        using var driver = OpenCombo(port);

        driver.Stop();

        Assert.Contains("\u0002AG9777\r", port.Written);
        Assert.Contains("\u0002BG9777\r", port.Written);
    }

    [Fact]
    public void GetPosition_reads_combo_tenths()
    {
        var port = new ProsistelRecordingTransport
        {
            AzimuthTenths = 1800,
            ElevationTenths = 455
        };
        using var driver = OpenCombo(port);

        var (az, el) = driver.GetPositionDegrees();

        Assert.Equal(180.0, az);
        Assert.Equal(45.5, el);
        Assert.Contains("\u0002A?\r", port.Written);
        Assert.Contains("\u0002B?\r", port.Written);
    }

    [Fact]
    public void SetPosition_skips_leftover_cpm_frames_before_goto_ack()
    {
        var port = new ProsistelRecordingTransport { PrefixCpmFrame = true };
        using var driver = OpenCombo(port);

        driver.SetPosition(90.0, 10.0, ComboSettings());

        Assert.Contains("\u0002AG900\r", port.Written);
        Assert.Contains("\u0002BG100\r", port.Written);
    }

    [Fact]
    public void Probe_open_does_not_stop_on_dispose()
    {
        var port = new ProsistelRecordingTransport();
        var driver = new ProsistelRotator(port, ProsistelProtocol.ComboAzEl, stopOnDispose: false);
        driver.Open();
        driver.Dispose();

        Assert.DoesNotContain("\u0002AG9777\r", port.Written);
        Assert.True(port.IsDisposed);
    }

    [Fact]
    public void Factory_creates_prosistel_driver()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.Prosistel,
            Port = "COM3",
            BaudRate = 9600,
            ProsistelProtocol = ProsistelProtocol.ComboAzEl
        };

        using var driver = RotatorDriverFactory.Create(settings);
        Assert.IsType<ProsistelRotator>(driver);
    }

    private static ProsistelRotator OpenCombo(ProsistelRecordingTransport port)
    {
        var driver = new ProsistelRotator(port, ProsistelProtocol.ComboAzEl, stopOnDispose: false);
        driver.Open();
        return driver;
    }

    private static RotatorSettings ComboSettings() => new()
    {
        Type = RotatorType.Prosistel,
        ProsistelProtocol = ProsistelProtocol.ComboAzEl,
        AzimuthRange = RotatorAzimuthRange.Deg360,
        ElevationRange = RotatorElevationRange.Deg90
    };
}

internal sealed class ProsistelRecordingTransport : IRotatorSerialTransport
{
    private readonly Queue<string> _replies = new();

    public List<string> Written { get; } = [];
    public int AzimuthTenths { get; set; } = 0;
    public int ElevationTenths { get; set; } = 0;
    public bool PrefixCpmFrame { get; set; }
    public bool IsDisposed { get; private set; }
    public bool IsOpen { get; private set; }
    public bool DtrEnable { get; set; }
    public bool RtsEnable { get; set; }

    public void Open() => IsOpen = true;

    public void Write(string text)
    {
        Written.Add(text);
        EnqueueReply(text);
    }

    public void Write(byte[] buffer, int offset, int count) =>
        Write(System.Text.Encoding.ASCII.GetString(buffer, offset, count));

    public void DiscardInBuffer()
    {
    }

    public void DiscardOutBuffer()
    {
    }

    public string ReadLine() => _replies.Count > 0 ? _replies.Dequeue() : throw new TimeoutException();

    public string ReadExisting() => _replies.Count > 0 ? _replies.Dequeue() : "";

    public int Read(byte[] buffer, int offset, int count) => 0;

    public void Dispose()
    {
        IsOpen = false;
        IsDisposed = true;
    }

    private void EnqueueReply(string command)
    {
        var body = command.Trim('\x02', '\r');
        if (body.Length < 2)
            return;

        var unit = body[0];
        var cmd = body[1];
        if (PrefixCpmFrame && cmd is 'G' or 'S')
            _replies.Enqueue($"\u0002{unit},?,000,B");

        var reply = cmd switch
        {
            'S' => $"\u0002{unit},S,R",
            'G' => $"\u0002{unit},G,R",
            '?' => $"\u0002{unit},?,{(unit == 'A' ? AzimuthTenths : ElevationTenths)},R",
            _ => $"\u0002{unit},{cmd},E"
        };
        _replies.Enqueue(reply);
    }
}
