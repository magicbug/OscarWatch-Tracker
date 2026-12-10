using System.Text;
using OscarWatch.Core.Models;
using OscarWatch.Core.Recording;

namespace OscarWatch.Tests.Recording;

public sealed class PassRecordingSidecarTests
{
    [Fact]
    public void Round_trips_sidecar_beside_audio_path()
    {
        var dir = CreateTempDir();
        try
        {
            var wav = Path.Combine(dir, "io-117-26-03-10-14-32.wav");
            File.WriteAllBytes(wav, [0]);
            var sidecar = new PassRecordingSidecar
            {
                NoradId = "56207",
                SatelliteName = "IO-117",
                FirstSampleUtc = new DateTime(2026, 3, 10, 14, 32, 5, DateTimeKind.Utc),
                LastSampleUtc = new DateTime(2026, 3, 10, 14, 45, 0, DateTimeKind.Utc),
                SampleRate = 48000,
                Channels = 1,
                StartElevationDeg = 5,
                StopElevationDeg = 3,
                PredictedAosUtc = new DateTime(2026, 3, 10, 14, 30, 0, DateTimeKind.Utc),
                PredictedLosUtc = new DateTime(2026, 3, 10, 14, 46, 0, DateTimeKind.Utc),
                Events =
                [
                    new PassRecordingTransmitterEvent
                    {
                        Utc = new DateTime(2026, 3, 10, 14, 33, 0, DateTimeKind.Utc),
                        ModeType = "FM",
                        UplinkKHz = 145850,
                        DownlinkKHz = 145950,
                        UplinkMode = "FM",
                        DownlinkMode = "FM"
                    }
                ]
            };

            PassRecordingSidecarStore.Write(wav, sidecar);
            var path = PassRecordingSidecarStore.GetPathForAudio(wav);
            Assert.Equal(Path.Combine(dir, "io-117-26-03-10-14-32.oscarwatch.json"), path);
            Assert.True(File.Exists(path));

            var loaded = PassRecordingSidecarStore.TryRead(wav);
            Assert.NotNull(loaded);
            Assert.Equal("56207", loaded!.NoradId);
            Assert.Equal("IO-117", loaded.SatelliteName);
            Assert.Equal(48000, loaded.SampleRate);
            Assert.Single(loaded.Events);
            Assert.Equal("FM", loaded.Events[0].ModeType);
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public void Sidecar_stem_stays_beside_mp3_after_conversion()
    {
        var dir = CreateTempDir();
        try
        {
            var wav = Path.Combine(dir, "ao-91-26-03-10-12-00.wav");
            var mp3 = Path.Combine(dir, "ao-91-26-03-10-12-00.mp3");
            File.WriteAllBytes(wav, [0]);
            PassRecordingSidecarStore.Write(wav, new PassRecordingSidecar
            {
                SatelliteName = "AO-91",
                FirstSampleUtc = DateTime.UtcNow
            });

            // Conversion deletes the WAV; the sidecar stem is unchanged beside the MP3.
            File.WriteAllBytes(mp3, [1]);
            File.Delete(wav);

            var loaded = PassRecordingSidecarStore.TryRead(mp3);
            Assert.NotNull(loaded);
            Assert.Equal("AO-91", loaded!.SatelliteName);
            Assert.Equal(
                Path.Combine(dir, "ao-91-26-03-10-12-00.oscarwatch.json"),
                PassRecordingSidecarStore.GetPathForAudio(mp3));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public void MoveBeside_renames_sidecar_when_stem_changes()
    {
        var dir = CreateTempDir();
        try
        {
            var from = Path.Combine(dir, "old-name.wav");
            var to = Path.Combine(dir, "new-name.mp3");
            File.WriteAllBytes(from, [0]);
            PassRecordingSidecarStore.Write(from, new PassRecordingSidecar { SatelliteName = "X" });
            PassRecordingSidecarStore.MoveBeside(from, to);
            Assert.False(File.Exists(PassRecordingSidecarStore.GetPathForAudio(from)));
            Assert.True(File.Exists(PassRecordingSidecarStore.GetPathForAudio(to)));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "oscarwatch-sidecar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Temp cleanup.
        }
    }
}

public sealed class PassRecordingTimeAlignmentTests
{
    [Fact]
    public void Sidecar_window_uses_first_and_last_sample()
    {
        var sidecar = new PassRecordingSidecar
        {
            FirstSampleUtc = new DateTime(2026, 1, 1, 12, 0, 5, DateTimeKind.Utc),
            LastSampleUtc = new DateTime(2026, 1, 1, 12, 10, 5, DateTimeKind.Utc)
        };

        var window = PassRecordingTimeAlignment.Resolve(sidecar, null, TimeSpan.FromMinutes(10));
        Assert.True(window.HasSidecar);
        Assert.False(window.AlignmentApproximate);
        Assert.Equal(sidecar.FirstSampleUtc, window.FromUtcInclusive);
        Assert.Equal(sidecar.LastSampleUtc, window.ToUtcExclusive);
    }

    [Fact]
    public void Legacy_file_name_window_starts_at_stamp_minute()
    {
        var stamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var window = PassRecordingTimeAlignment.Resolve(
            null,
            stamp.AddSeconds(45),
            TimeSpan.FromMinutes(8));

        Assert.False(window.HasSidecar);
        Assert.True(window.AlignmentApproximate);
        Assert.Equal(stamp, window.FromUtcInclusive);
        Assert.Equal(stamp.AddMinutes(8), window.ToUtcExclusive);
    }

    [Fact]
    public void Parses_recording_file_name_stamp()
    {
        Assert.True(PassRecordingFileNameParser.TryParse(
            "io-117-26-03-10-14-32.wav",
            out var name,
            out var utc));
        Assert.Equal("IO-117", name);
        Assert.Equal(new DateTime(2026, 3, 10, 14, 32, 0, DateTimeKind.Utc), utc);
    }

    [Theory]
    [InlineData("rs-44", "RS-44")]
    [InlineData("rs 44", "RS-44")]
    [InlineData("iss", "ISS")]
    [InlineData("SO-50", "SO-50")]
    public void Formats_satellite_display_names(string input, string expected) =>
        Assert.Equal(expected, PassRecordingFileNameParser.FormatSatelliteDisplayName(input));
}

public sealed class PassRecordingWavInfoTests
{
    [Fact]
    public void Reads_duration_when_data_chunk_size_is_zero()
    {
        var path = Path.Combine(Path.GetTempPath(), "oscarwatch-wav-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            WritePcm16Wav(path, sampleRate: 44100, channels: 1, frames: 44100, dataSizeField: 0);
            var info = PassRecordingWavInfoReader.Read(path);
            Assert.Equal(44100, info.SampleRate);
            Assert.Equal(1, info.Channels);
            Assert.Equal(44100, info.FrameCount);
            Assert.Equal(1.0, info.Duration.TotalSeconds, 3);

            var peaks = PassRecordingWavInfoReader.BuildPeaks(path, columnCount: 16);
            Assert.Equal(16, peaks.Length);
        }
        finally
        {
            try { File.Delete(path); } catch { /* temp */ }
        }
    }

    [Fact]
    public void Reads_normal_wav_header()
    {
        var path = Path.Combine(Path.GetTempPath(), "oscarwatch-wav-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            WritePcm16Wav(path, sampleRate: 48000, channels: 2, frames: 4800, dataSizeField: null);
            var info = PassRecordingWavInfoReader.Read(path);
            Assert.Equal(48000, info.SampleRate);
            Assert.Equal(2, info.Channels);
            Assert.Equal(4800, info.FrameCount);
            Assert.Equal(0.1, info.Duration.TotalSeconds, 3);
        }
        finally
        {
            try { File.Delete(path); } catch { /* temp */ }
        }
    }

    private static void WritePcm16Wav(
        string path,
        int sampleRate,
        short channels,
        int frames,
        uint? dataSizeField)
    {
        var dataBytes = frames * channels * 2;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataBytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSizeField ?? (uint)dataBytes);
        var pcm = new byte[dataBytes];
        for (var i = 0; i < frames; i++)
        {
            var sample = (short)(i % 2 == 0 ? 1000 : -1000);
            for (var c = 0; c < channels; c++)
            {
                var offset = (i * channels + c) * 2;
                pcm[offset] = (byte)(sample & 0xff);
                pcm[offset + 1] = (byte)((sample >> 8) & 0xff);
            }
        }

        writer.Write(pcm);
    }
}

public sealed class PassRecordingOutputWarningTests
{
    [Fact]
    public void Warns_when_playback_matches_recording_input()
    {
        Assert.True(PassRecordingOutputWarning.ShouldWarn(
            "USB Audio CODEC",
            "USB Audio CODEC",
            []));
    }

    [Fact]
    public void Warns_when_playback_matches_transmit_device()
    {
        Assert.True(PassRecordingOutputWarning.ShouldWarn(
            "CABLE Input (VB-Audio Virtual Cable)",
            "Microphone",
            ["CABLE Input (VB-Audio Virtual Cable)"]));
    }

    [Fact]
    public void Does_not_warn_for_unrelated_speakers()
    {
        Assert.False(PassRecordingOutputWarning.ShouldWarn(
            "Speakers (Realtek)",
            "USB Audio CODEC",
            ["CABLE Input"]));
    }
}

public sealed class FfmpegWavDecoderArgumentTests
{
    [Fact]
    public void BuildArguments_decodes_to_pcm16_wav()
    {
        var args = FfmpegWavDecoder.BuildArguments(@"C:\in.mp3", @"C:\out.wav");
        Assert.Contains("-i", args);
        Assert.Contains(@"C:\in.mp3", args);
        Assert.Contains("pcm_s16le", args);
        Assert.Contains(@"C:\out.wav", args);
    }
}

public sealed class PassRecordingMarkerBuilderTests
{
    [Fact]
    public void Places_qso_and_predicted_aos_from_sidecar()
    {
        var first = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var sidecar = new PassRecordingSidecar
        {
            SatelliteName = "IO-117",
            FirstSampleUtc = first,
            LastSampleUtc = first.AddMinutes(10),
            PredictedAosUtc = first.AddMinutes(-2),
            PredictedLosUtc = first.AddMinutes(9),
            Events =
            [
                new PassRecordingTransmitterEvent
                {
                    Utc = first.AddMinutes(3),
                    ModeType = "FM Voice",
                    DownlinkKHz = 145950,
                    UplinkMode = "FM",
                    DownlinkMode = "FM"
                }
            ]
        };
        var window = PassRecordingTimeAlignment.Resolve(sidecar, null, TimeSpan.FromMinutes(10));
        var qsos = new[]
        {
            new QsoRecord
            {
                Call = "RS0ISS",
                SatName = "IO-117",
                QsoUtc = first.AddMinutes(4),
                Mode = "FM",
                FreqRxHz = 145_950_000
            }
        };

        var markers = PassRecordingMarkerBuilder.Build(window, sidecar, qsos, "IO-117");
        Assert.Contains(markers, m => m.Kind == PassRecordingMarkerKind.PredictedAos && m.BeforeRecording);
        Assert.Contains(markers, m => m.Kind == PassRecordingMarkerKind.PredictedLos);
        Assert.Contains(markers, m => m.Kind == PassRecordingMarkerKind.Transmitter);
        Assert.Contains(markers, m => m.Kind == PassRecordingMarkerKind.Qso && m.Title == "RS0ISS");
    }
}
