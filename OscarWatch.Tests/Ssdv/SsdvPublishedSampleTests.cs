using OscarWatch.Core.Ssdv;
using OscarWatch.Ssdv;

namespace OscarWatch.Tests.Ssdv;

/// <summary>
/// Decodes the public sstv.org.uk SSDV recordings when <c>SSDV_SAMPLE_DIR</c> points at a download.
/// CI does not have those files, so the test returns without asserting.
/// </summary>
public sealed class SsdvPublishedSampleTests
{
    [Fact]
    public void Ax25_sample_wavs_match_the_published_jpegs()
    {
        var dir = Environment.GetEnvironmentVariable("SSDV_SAMPLE_DIR");
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return;

        AssertMatchesJpeg(dir, "samples_protocols_ssdv-normal_sample.wav", "samples_protocols_ssdv-normal_decoded.jpg");
        AssertMatchesJpeg(dir, "samples_protocols_ssdv-nofec_sample.wav", "samples_protocols_ssdv-nofec_decoded.jpg");
    }

    private static void AssertMatchesJpeg(string dir, string wavName, string jpegName)
    {
        var wav = Path.Combine(dir, wavName);
        var jpeg = Path.Combine(dir, jpegName);
        Assert.True(File.Exists(wav), wav);
        Assert.True(File.Exists(jpeg), jpeg);

        var tempDir = Path.Combine(Path.GetTempPath(), $"ow-ssdv-sample-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(audio);
            SsdvSessionSnapshot? last = null;
            receiver.SessionUpdated += snapshot => last = snapshot;
            var settings = new SsdvSettings { OutputFolder = tempDir, AutoSaveImages = true, SaveRawPackets = false };
            var updates = receiver.DecodeWavFile(wav, SsdvProfileId.Io86Il2p1200, settings);
            Assert.True(updates > 0, wavName);
            Assert.NotNull(last);
            Assert.True(last!.Stats.HasEoi);
            Assert.Equal(File.ReadAllBytes(jpeg), last.JpegBytes);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }
}
