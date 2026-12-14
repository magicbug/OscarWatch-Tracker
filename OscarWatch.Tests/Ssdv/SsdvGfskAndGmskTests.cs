using System.Buffers.Binary;
using OscarWatch.Core.Ssdv;
using OscarWatch.Core.Ssdv.Framing;
using OscarWatch.Core.Ssdv.Modem;
using OscarWatch.Core.Terminal;
using OscarWatch.Core.Terminal.Modem;
using OscarWatch.Ssdv;

namespace OscarWatch.Tests.Ssdv;

public sealed class SsdvGfskAndGmskTests
{
    private static readonly byte[] ColorFecSsdv = Convert.FromBase64String(
        "VWYGEC0cKgAAAwIAAAAA5u1sfmxjnGf81tWln909ATjpVlbIxgFRhun4VtWNkDaq/fkjjvmrr4fS5GHxXvuPYxL20x5Xfbn+lWbS25X5eo9avajPa2Sq11KNwBPlj7x/AfTr0rDXxDdS3YitYVij5CM3zNx+nT6/WsYYGrOHuyt8v+HMpurWxPNFaOx0PnW1lD5lxKsa5wAep+g6nrXNnXt26Oxi6ZHmuP5D8uv5UrK7S7mdnLdWY5JP1PsKpNaAYZRhuh+la0cLTw95ylz+W3+Z1YvD0o8rm7tX9IRRC68fUYJzaLiKZKrtkgod3QRM00aGsnSyKGumSFODaFBtAlVmBhAtHCoAAQMCAAEAAz+5PPp9s/lyO8kg4KRAEj69vw61i3muXzObS3Agt16bTlznB5bjv6AcVPHbJF8+VPbGabJaIZ2fcBjBwD6Cqp4DDRerTNq1KlhoKUfj7+RQhszJyVOR7VdXTjbJ9oRGLr0BHBzx/WtLT7dZd5Bx075rRki3QMmF+XAz+NTUjCMuXmsTLEqVJ1Hvrb1MSFZZRlkH4A1qW2mRyDEhKn0ziobi7tdLXbPINxG4IOWP4fh16VBda5cM5a1iWNG+UMwy3Xr6dO2D9azdOcPfpO/Q+I0O7xffwayA88WTKiAD60hGh79bTvcbjwjB3r63OWFS9BFVZgYQLRwqAAIDAgT////rsc2FVbF35lot2z8tPoOMKWqfWGXW+2ThgpewnW5zPJmajwjVBusUUbKHYA2eY+wJyn+4RTbbxMHidxB9zlOcefpvaLVmy3QxEmfA7f5DTOkqXxgllrskoUJXcF0uM/xZWk/Ilcar1BFyRyDNXiOsyYo/eAX2m4SBojfQPY4TXDm6Lyh1Jos08dIngK2+Awyp6h/Y5VZ75GECFzAd7vO8GRoPiFWGa5TRMgfgjR7jbIlK/zjFtltEQWL3kP1O0xz5eu/oNeZL9LGS50BtNFk7YjZJG7WOK8hjMh/ucHJXKzHiN9QTud/iqGpJc29hIGrL");

    private static readonly byte[] ColorFecRefJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDABAMDA4MChAODg4SEhAUGCgaGBYWGDIkJh4oOjQ+PDo0ODhASFxOQERYRjg4UG5SWGBiaGhoPk5yenBkeFxmaGT/2wBDARISEhYWFjAaGjBkQjhCZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGT/wAARCAAgADADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDm7Wx+bGOcZ/zW1aWf3T0BOOlWVsjGAVGG6fhW1Y2QNqr9+SOO+auvh9LkYfFe+49jEvbTHld9uf6VZtLblfl6j1q9qM9rZKrXUo3AE+WPvH8B9OvSsNfEN1LdiK1hWKPkIzfM3H6dPr9axhgas4e7K3y/4cym6tbE80Vo7HQ+dbWUPmXEqxrnAB6n6Dqetc2de3bo7GLpkea4/kPy6/lSsrtLuZ2ct1Zjkk/U+wqk1oBhlGG6H6VrRwtPD3nKXP5bf5nVi8PSjyubu1f0Oinn0+2fy5HeSQcFIgCR9e34daxbzXL5nNpbgQW69Npy5zg8tx39AOKnjtki+fKntjNNktEM7PuAxg4B9BRTwGGi9WmaVqVLDQUo/H38ihDZmTkqcj2q6unG2T7QiMXXoCODnj+taWn26y7yDjp3zWjJFugZML8uBn8ampGEZcvNYmWJUqTqPfW3qYkKyyjLIPwBrUttMjkGJCVPpnFQ3F3a6Wu2eQbiNwQcsfw/Dr0qC61y4Zy1rEsaN8oZhluvX06dsH61m6c4e/Sd/XY5sKq2LvzLRbtn/9k=");

    [Fact]
    public void Geoscan_pn9_matches_ti_cc1101_vector_and_is_self_inverse()
    {
        var zeros = new byte[12];
        GeoscanDeframer.ApplyPn9(zeros);

        // TI CC1101 / CC1125 PN9 keystream starts with 0xFF, 0xE1, 0x1D, 0x9A.
        Assert.Equal(0xFF, zeros[0]);
        Assert.Equal(0xE1, zeros[1]);
        Assert.Equal(0x1D, zeros[2]);
        Assert.Equal(0x9A, zeros[3]);

        // Verify self-inverse across both cached (<= 256) and uncached (> 256) paths.
        var longData = new byte[300];
        for (var i = 0; i < longData.Length; i++)
            longData[i] = (byte)((i * 37 + 11) & 0xFF);

        var copy = (byte[])longData.Clone();
        GeoscanDeframer.ApplyPn9(copy);
        Assert.NotEqual(longData, copy);
        GeoscanDeframer.ApplyPn9(copy);
        Assert.Equal(longData, copy);
    }

    [Fact]
    public void Geoscan_crc16_cc11xx_validates_and_detects_bit_flip()
    {
        var payload = new byte[64];
        for (var i = 0; i < payload.Length; i++)
            payload[i] = (byte)(i ^ 0x5A);

        var frame = new byte[66];
        payload.CopyTo(frame, 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(64, 2), GeoscanDeframer.ComputeCrc16Cc11xx(payload));

        Assert.True(GeoscanDeframer.VerifyCrc16Cc11xx(frame));

        frame[17] ^= 0x04;
        Assert.False(GeoscanDeframer.VerifyCrc16Cc11xx(frame));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GeoscanDeframer_reassembles_v2_and_v1_jpegs_including_inverted_polarity_and_sync_error(bool inverted)
    {
        // --- Geoscan v2 (74-byte frames, 54-byte chunks, marker 0x6F6B6F31) ---
        var wireV2 = new List<byte>();
        for (var offset = 0; offset < ColorFecRefJpeg.Length; offset += 54)
        {
            var len = Math.Min(54, ColorFecRefJpeg.Length - offset);
            var payload = GeoscanDeframer.BuildV2ImagePayload(
                satNum: 0x0C, // Geoscan-2
                fileNum: 7,
                offset: (uint)offset,
                ColorFecRefJpeg.AsSpan(offset, len));
            var frame = GeoscanDeframer.EncodeFrame(payload, preambleBytes: 6);
            if (offset == 0)
                frame[6] ^= 0x01; // inject 1-bit sync error
            wireV2.AddRange(frame);
        }

        var deframerV2 = new GeoscanDeframer();
        SsdvRawJpegFrame? latestV2 = null;
        foreach (var b in wireV2)
        {
            for (var bit = 7; bit >= 0; bit--)
            {
                var rx = ((b >> bit) & 1) ^ (inverted ? 1 : 0);
                deframerV2.PushBit(rx, frame => latestV2 = frame);
            }
        }

        Assert.NotNull(latestV2);
        Assert.Equal("GEOSCAN-2", latestV2!.SourceId);
        Assert.Equal((byte)7, latestV2.ImageId);
        Assert.True(latestV2.HasEoi);
        Assert.Equal(ColorFecRefJpeg, latestV2.JpegBytes);
        Assert.True(deframerV2.ValidFramesCount >= 15);

        // --- Geoscan v1 (66-byte frames, 56-byte chunks, 0x0901 / 0x0905) ---
        var wireV1 = new List<byte>();
        for (var offset = 0; offset < ColorFecRefJpeg.Length; offset += 56)
        {
            var len = Math.Min(56, ColorFecRefJpeg.Length - offset);
            var mtype = offset == 0 ? (ushort)0x0901 : (ushort)0x0905;
            var payload = GeoscanDeframer.BuildV1ImagePayload(
                satNum: 0x01,
                messageType: mtype,
                offset: (uint)(0x1000 + offset), // non-zero base offset to verify SOI rebasing
                ColorFecRefJpeg.AsSpan(offset, len));
            wireV1.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 6));
        }

        var deframerV1 = new GeoscanDeframer();
        SsdvRawJpegFrame? latestV1 = null;
        foreach (var b in wireV1)
        {
            for (var bit = 7; bit >= 0; bit--)
            {
                var rx = ((b >> bit) & 1) ^ (inverted ? 1 : 0);
                deframerV1.PushBit(rx, frame => latestV1 = frame);
            }
        }

        Assert.NotNull(latestV1);
        Assert.True(latestV1!.HasEoi);
        Assert.Equal(ColorFecRefJpeg, latestV1.JpegBytes);
    }

    [Fact]
    public void GeoscanGfsk9600Pipeline_decodes_48khz_mono_and_complex_iq_loopback()
    {
        var wire = new List<byte>();
        // Leading clock-sync preamble so the 9k6 PLL settles before the first sync word.
        wire.AddRange(Enumerable.Repeat((byte)0xAA, 32));
        for (var offset = 0; offset < ColorFecRefJpeg.Length; offset += 54)
        {
            var len = Math.Min(54, ColorFecRefJpeg.Length - offset);
            var payload = GeoscanDeframer.BuildV2ImagePayload(
                satNum: 0x09, // 239Alferov
                fileNum: 3,
                offset: (uint)offset,
                ColorFecRefJpeg.AsSpan(offset, len));
            wire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
        }

        wire.AddRange(Enumerable.Repeat((byte)0xAA, 16));
        var baseband = GeoscanGfsk9600Pipeline.ModulateBaseband9600(wire.ToArray(), sampleRate: 48000);

        // 1) Mono 48 kHz discriminator audio loopback.
        var monoPipeline = SsdvPipelineFactory.Create(SsdvProfileId.GeoscanGfsk9600);
        Assert.NotNull(monoPipeline);
        SsdvRawJpegFrame? monoJpeg = null;
        FeedInChunks(baseband, 2048, chunk => monoPipeline!.ProcessMono(chunk, 48000, _ => { }, jpg => monoJpeg = jpg));
        Assert.NotNull(monoJpeg);
        Assert.True(monoJpeg!.HasEoi);
        Assert.Equal(ColorFecRefJpeg, monoJpeg.JpegBytes);

        // 2) Stereo complex I/Q 48 kHz FM loopback with +1200 Hz carrier offset.
        var iq = FmIqFrontEnd9600.ModulateComplexFm(baseband, sampleRate: 48000, deviationHz: 4800.0, carrierOffsetHz: 1200.0);
        var iqPipeline = new GeoscanGfsk9600Pipeline();
        SsdvRawJpegFrame? iqJpeg = null;
        FeedInChunks(iq, 4096, chunk => iqPipeline.ProcessComplexIq(chunk, 48000, _ => { }, jpg => iqJpeg = jpg));
        Assert.NotNull(iqJpeg);
        Assert.True(iqJpeg!.HasEoi);
        Assert.Equal(ColorFecRefJpeg, iqJpeg.JpegBytes);
        Assert.True(iqPipeline.IsLocked);
    }

    [Fact]
    public void HadesGmsk9600Pipeline_decodes_ax25_hades_and_raw_ssdv_over_9k6_audio_and_iq()
    {
        var pkt0 = ColorFecSsdv[..256];
        var pkt1 = ColorFecSsdv[256..512];
        var pkt2 = ColorFecSsdv[512..768];

        // --- Path A: 9k6 G3RUH AX.25 UI frame carrying SSDV packet ---
        var ax25Frame = new Ax25Frame(
            new Ax25Address("CQ", 0),
            new Ax25Address("DP0EMZ", 0),
            [],
            Ax25Frame.UiControl,
            Ax25Frame.NoLayer3Pid,
            pkt0);
        var hdlcBits = HdlcEncoder.EncodeBits([ax25Frame.Encode()], preambleFlags: 40, tailFlags: 12);
        var nrziBits = HdlcEncoder.ApplyNrzi(hdlcBits);
        var scrambledBits = G3ruhScrambler.ScrambleBits(nrziBits);
        var ax25Audio = G3ruhModulator.Modulate(scrambledBits, sampleRate: 48000, amplitude: 0.75);
        var ax25WithTail = new float[ax25Audio.Length + 2400];
        ax25Audio.CopyTo(ax25WithTail, 0);

        var pipelineA = SsdvPipelineFactory.Create(SsdvProfileId.HadesGmsk9600);
        Assert.NotNull(pipelineA);
        var decodedA = new List<SsdvPacket>();
        FeedInChunks(ax25WithTail, 2048, chunk => pipelineA!.ProcessMono(chunk, 48000, p => decodedA.Add(p)));
        Assert.Single(decodedA);
        Assert.Equal(pkt0, decodedA[0].RawBytes);

        // Also verify AX.25 path through complex I/Q FM discriminator.
        var ax25Iq = FmIqFrontEnd9600.ModulateComplexFm(ax25WithTail, sampleRate: 48000, deviationHz: 4800.0, carrierOffsetHz: -900.0);
        var pipelineIq = new HadesGmsk9600Pipeline();
        var decodedIq = new List<SsdvPacket>();
        FeedInChunks(ax25Iq, 4096, chunk => pipelineIq.ProcessComplexIq(chunk, 48000, p => decodedIq.Add(p)));
        Assert.Single(decodedIq);
        Assert.Equal(pkt0, decodedIq[0].RawBytes);

        // --- Path B: 9k6 HADES 0xBF35 framed SSDV packet ---
        var hadesWire = new List<byte>();
        hadesWire.AddRange(Enumerable.Repeat((byte)0xAA, 32));
        hadesWire.AddRange(HadesSsdvDeframer.EncodeHadesSsdvFrame(pkt1, trainingBytes: 16));
        hadesWire.AddRange(Enumerable.Repeat((byte)0xAA, 16));
        var hadesAudio = GeoscanGfsk9600Pipeline.ModulateBaseband9600(hadesWire.ToArray(), sampleRate: 48000);

        var pipelineB = new HadesGmsk9600Pipeline();
        var decodedB = new List<SsdvPacket>();
        FeedInChunks(hadesAudio, 2048, chunk => pipelineB.ProcessMono(chunk, 48000, p => decodedB.Add(p)));
        Assert.Single(decodedB);
        Assert.Equal((ushort)1, decodedB[0].Header.PacketId);
        Assert.Equal(pkt1[15..220], decodedB[0].RawBytes[15..220]);

        // --- Path C: 9k6 raw standard 0x55 0x66 SSDV packet (inverted discriminator polarity) ---
        var rawWire = new List<byte>();
        rawWire.AddRange(Enumerable.Repeat((byte)0xAA, 32));
        rawWire.AddRange(pkt2);
        rawWire.AddRange(Enumerable.Repeat((byte)0xAA, 16));
        var rawAudio = GeoscanGfsk9600Pipeline.ModulateBaseband9600(rawWire.ToArray(), sampleRate: 48000);
        for (var i = 0; i < rawAudio.Length; i++)
            rawAudio[i] = -rawAudio[i]; // inverted polarity

        var pipelineC = new HadesGmsk9600Pipeline();
        var decodedC = new List<SsdvPacket>();
        FeedInChunks(rawAudio, 2048, chunk => pipelineC.ProcessMono(chunk, 48000, p => decodedC.Add(p)));
        Assert.Single(decodedC);
        Assert.Equal(pkt2, decodedC[0].RawBytes);
    }

    [Fact]
    public void SsdvReceiverService_DecodeWavFile_decodes_geoscan_wav_and_saves_jpeg()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"oscarwatch-geoscan-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var wire = new List<byte>();
            wire.AddRange(Enumerable.Repeat((byte)0xAA, 32));
            for (var offset = 0; offset < ColorFecRefJpeg.Length; offset += 54)
            {
                var len = Math.Min(54, ColorFecRefJpeg.Length - offset);
                var payload = GeoscanDeframer.BuildV2ImagePayload(0x0E, 1, (uint)offset, ColorFecRefJpeg.AsSpan(offset, len));
                wire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
            }

            wire.AddRange(Enumerable.Repeat((byte)0xAA, 16));
            var baseband = GeoscanGfsk9600Pipeline.ModulateBaseband9600(wire.ToArray(), sampleRate: 48000);

            var wavPath = Path.Combine(tempDir, "geoscan_v2.wav");
            WriteMonoPcm16Wav(wavPath, baseband, 48000);

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(audio);
            receiver.SatelliteNameProvider = () => "Geoscan-4";

            SsdvSessionSnapshot? lastSnapshot = null;
            receiver.SessionUpdated += s => lastSnapshot = s;

            var settings = new SsdvSettings
            {
                OutputFolder = tempDir,
                AutoSaveImages = true,
                SaveRawPackets = false
            };

            var updates = receiver.DecodeWavFile(wavPath, SsdvProfileId.GeoscanGfsk9600, settings);
            Assert.True(updates > 0);
            Assert.NotNull(lastSnapshot);
            Assert.Equal(ColorFecRefJpeg, lastSnapshot!.JpegBytes);
            Assert.Equal(48, lastSnapshot.Stats.WidthPixels);
            Assert.Equal(32, lastSnapshot.Stats.HeightPixels);
            Assert.True(lastSnapshot.Stats.HasEoi);
            Assert.False(string.IsNullOrWhiteSpace(lastSnapshot.SavedImagePath));
            Assert.True(File.Exists(lastSnapshot.SavedImagePath));
            Assert.Equal(ColorFecRefJpeg, File.ReadAllBytes(lastSnapshot.SavedImagePath!));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Geoscan_preserves_distinct_image_identities_and_marks_partial_receptions_without_eoi()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"oscarwatch-geoscan-multi-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var wire = new List<byte>();
            wire.AddRange(Enumerable.Repeat((byte)0xAA, 32));

            // Image #1: complete JPEG (includes EOI).
            for (var offset = 0; offset < ColorFecRefJpeg.Length; offset += 54)
            {
                var len = Math.Min(54, ColorFecRefJpeg.Length - offset);
                var payload = GeoscanDeframer.BuildV2ImagePayload(0x0E, 1, (uint)offset, ColorFecRefJpeg.AsSpan(offset, len));
                wire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
            }

            // Image #2: partial JPEG (first 4 chunks only — omits EOI 0xFF 0xD9).
            for (var offset = 0; offset < 54 * 4; offset += 54)
            {
                var payload = GeoscanDeframer.BuildV2ImagePayload(0x0E, 2, (uint)offset, ColorFecRefJpeg.AsSpan(offset, 54));
                wire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
            }

            wire.AddRange(Enumerable.Repeat((byte)0xAA, 16));
            var baseband = GeoscanGfsk9600Pipeline.ModulateBaseband9600(wire.ToArray(), sampleRate: 48000);
            var wavPath = Path.Combine(tempDir, "geoscan_multi.wav");
            WriteMonoPcm16Wav(wavPath, baseband, 48000);

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(audio);
            var snapshots = new Dictionary<SsdvImageKey, SsdvSessionSnapshot>();
            receiver.SessionUpdated += s => snapshots[s.Key] = s;

            var settings = new SsdvSettings { OutputFolder = tempDir, AutoSaveImages = true };
            receiver.DecodeWavFile(wavPath, SsdvProfileId.GeoscanGfsk9600, settings);

            Assert.Equal(2, snapshots.Count);
            var img1 = snapshots[new SsdvImageKey("GEOSCAN-4", 1)];
            var img2 = snapshots[new SsdvImageKey("GEOSCAN-4", 2)];

            Assert.True(img1.Stats.HasEoi);
            Assert.False(img2.Stats.HasEoi);
            Assert.NotEqual(img1.SavedImagePath, img2.SavedImagePath);
            Assert.True(File.Exists(img1.SavedImagePath));
            Assert.True(File.Exists(img2.SavedImagePath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void GeoscanDeframer_preserves_16bit_file_numbers_and_ignores_exif_thumbnail_eoi()
    {
        // Build a synthetic JPEG containing an APP1 EXIF segment with an embedded thumbnail EOI (0xFF 0xD9)
        // before the main SOS scan and outer EOI.
        var jpegWithExif = new List<byte>
        {
            0xFF, 0xD8,             // Outer SOI
            0xFF, 0xE1, 0x00, 0x0C, // APP1 length = 12 (2 length bytes + 10 payload bytes)
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
            0xFF, 0xD8, 0xFF, 0xD9, // Embedded EXIF thumbnail SOI + EOI inside APP1!
            0xFF, 0xDA, 0x00, 0x08, // SOS header length = 8
            0x01, 0x01, 0x00, 0x00, 0x3F, 0x00,
        };
        // Main image scan data (> 54 bytes so chunk 0 contains APP1 + partial scan, chunk 1 ends with outer EOI).
        for (var i = 0; i < 60; i++)
            jpegWithExif.Add((byte)(0x10 + (i % 64)));
        jpegWithExif.Add(0xFF);
        jpegWithExif.Add(0xD9); // True outer EOI
        var fullBytes = jpegWithExif.ToArray();

        var deframer = new GeoscanDeframer();
        var frames = new List<SsdvRawJpegFrame>();

        // Feed chunk 0 of file #263 (contains the APP1 EXIF thumbnail EOI, but NOT the outer EOI).
        var chunk0 = GeoscanDeframer.BuildV2ImagePayload(0x0C, fileNum: 263, offset: 0, fullBytes.AsSpan(0, 54));
        deframer.ProcessValidatedPayload(chunk0, f => frames.Add(f));
        Assert.Single(frames);
        Assert.Equal(263, frames[0].ImageId);
        Assert.False(frames[0].HasEoi); // Must NOT falsely trigger EOI on the EXIF thumbnail!
        Assert.Equal(54 + 2, frames[0].JpegBytes.Length); // Must NOT truncate at the APP1 EOI!

        // Feed chunk 1 of file #263 (completes the outer EOI).
        var chunk1 = GeoscanDeframer.BuildV2ImagePayload(0x0C, fileNum: 263, offset: 54, fullBytes.AsSpan(54));
        deframer.ProcessValidatedPayload(chunk1, f => frames.Add(f));
        Assert.Equal(2, frames.Count);
        Assert.Equal(263, frames[1].ImageId);
        Assert.True(frames[1].HasEoi);
        Assert.Equal(fullBytes, frames[1].JpegBytes);

        // Feed file #7 (same low byte as 263 = 0x0107) and verify distinct 16-bit identity & picture stem.
        var file7Chunk = GeoscanDeframer.BuildV2ImagePayload(0x0C, fileNum: 7, offset: 0, fullBytes.AsSpan(0, 54));
        deframer.ProcessValidatedPayload(file7Chunk, f => frames.Add(f));
        Assert.Equal(3, frames.Count);
        Assert.Equal(7, frames[2].ImageId);
        Assert.False(frames[2].HasEoi);

        var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        Assert.NotEqual(
            SsdvPaths.PictureStem(now, "Geoscan-2", "GEOSCAN-2", 7),
            SsdvPaths.PictureStem(now, "Geoscan-2", "GEOSCAN-2", 263));
    }

    [Fact]
    public void GeoscanDeframer_resets_safely_on_oversized_v1_rebase_without_hanging()
    {
        var deframer = new GeoscanDeframer();
        var frames = new List<SsdvRawJpegFrame>();

        // 1) Non-SOI starter chunk at offset 0x200000 (2 MiB) with 56 bytes.
        var distantPayload = GeoscanDeframer.BuildV1ImagePayload(
            satNum: 0x01,
            messageType: 0x0901,
            offset: 0x200000,
            jpegChunk: new byte[56]);
        deframer.ProcessValidatedPayload(distantPayload, f => frames.Add(f));
        Assert.Empty(frames);

        // 2) SOI chunk at offset 0 — rebasing would require 2,097,208 bytes (> 2 MiB limit)
        // and must safely discard the incompatible distant fragment instead of looping forever.
        byte[] miniJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xD9];
        var soiPayload = GeoscanDeframer.BuildV1ImagePayload(
            satNum: 0x01,
            messageType: 0x0901,
            offset: 0,
            jpegChunk: miniJpeg);
        deframer.ProcessValidatedPayload(soiPayload, f => frames.Add(f));

        Assert.Single(frames);
        Assert.True(frames[0].HasEoi);
        Assert.Equal(miniJpeg, frames[0].JpegBytes);
    }

    [Fact]
    public void SsdvReceiverService_namespaces_geoscan_v1_generated_ids_across_separate_wav_decodes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"oscarwatch-geoscan-v1-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var wire = new List<byte>();
            wire.AddRange(Enumerable.Repeat((byte)0xAA, 32));
            for (var offset = 0; offset < ColorFecRefJpeg.Length; offset += 56)
            {
                var len = Math.Min(56, ColorFecRefJpeg.Length - offset);
                var mtype = offset == 0 ? (ushort)0x0901 : (ushort)0x0905;
                var payload = GeoscanDeframer.BuildV1ImagePayload(0x01, mtype, (uint)offset, ColorFecRefJpeg.AsSpan(offset, len));
                wire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
            }

            wire.AddRange(Enumerable.Repeat((byte)0xAA, 16));
            var baseband = GeoscanGfsk9600Pipeline.ModulateBaseband9600(wire.ToArray(), sampleRate: 48000);
            var wav1 = Path.Combine(tempDir, "pass1.wav");
            var wav2 = Path.Combine(tempDir, "pass2.wav");
            WriteMonoPcm16Wav(wav1, baseband, 48000);
            WriteMonoPcm16Wav(wav2, baseband, 48000);

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(audio);
            var snapshots = new Dictionary<SsdvImageKey, SsdvSessionSnapshot>();
            receiver.SessionUpdated += s => snapshots[s.Key] = s;

            var settings = new SsdvSettings { OutputFolder = tempDir, AutoSaveImages = true };
            receiver.DecodeWavFile(wav1, SsdvProfileId.GeoscanGfsk9600, settings);
            receiver.DecodeWavFile(wav2, SsdvProfileId.GeoscanGfsk9600, settings);

            Assert.Equal(2, snapshots.Count);
            var savedPaths = snapshots.Values.Select(s => s.SavedImagePath).Distinct().ToList();
            Assert.Equal(2, savedPaths.Count);
            Assert.All(savedPaths, p => Assert.True(File.Exists(p)));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SsdvReceiverService_preserves_complete_geoscan_v2_image_when_subsequent_run_is_partial()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"oscarwatch-geoscan-v2-runs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fullWire = new List<byte>();
            fullWire.AddRange(Enumerable.Repeat((byte)0xAA, 32));
            for (var offset = 0; offset < ColorFecRefJpeg.Length; offset += 54)
            {
                var len = Math.Min(54, ColorFecRefJpeg.Length - offset);
                var payload = GeoscanDeframer.BuildV2ImagePayload(0x0E, 1, (uint)offset, ColorFecRefJpeg.AsSpan(offset, len));
                fullWire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
            }

            fullWire.AddRange(Enumerable.Repeat((byte)0xAA, 16));

            var partialWire = new List<byte>();
            partialWire.AddRange(Enumerable.Repeat((byte)0xAA, 32));
            for (var offset = 0; offset < 54 * 3; offset += 54)
            {
                var payload = GeoscanDeframer.BuildV2ImagePayload(0x0E, 1, (uint)offset, ColorFecRefJpeg.AsSpan(offset, 54));
                partialWire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
            }

            partialWire.AddRange(Enumerable.Repeat((byte)0xAA, 16));

            var fullWav = Path.Combine(tempDir, "full.wav");
            var partialWav = Path.Combine(tempDir, "partial.wav");
            WriteMonoPcm16Wav(fullWav, GeoscanGfsk9600Pipeline.ModulateBaseband9600(fullWire.ToArray(), 48000), 48000);
            WriteMonoPcm16Wav(partialWav, GeoscanGfsk9600Pipeline.ModulateBaseband9600(partialWire.ToArray(), 48000), 48000);

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(audio);
            var snapshots = new Dictionary<SsdvImageKey, SsdvSessionSnapshot>();
            receiver.SessionUpdated += s => snapshots[s.Key] = s;

            var settings = new SsdvSettings { OutputFolder = tempDir, AutoSaveImages = true };
            receiver.DecodeWavFile(fullWav, SsdvProfileId.GeoscanGfsk9600, settings);
            receiver.DecodeWavFile(partialWav, SsdvProfileId.GeoscanGfsk9600, settings);

            Assert.Equal(2, snapshots.Count);
            var completeSnap = snapshots[new SsdvImageKey("GEOSCAN-4", 1, 0)];
            var partialSnap = snapshots[new SsdvImageKey("GEOSCAN-4", 1, 1)];

            Assert.True(completeSnap.Stats.HasEoi);
            Assert.False(partialSnap.Stats.HasEoi);
            Assert.NotEqual(completeSnap.SavedImagePath, partialSnap.SavedImagePath);
            Assert.Equal(ColorFecRefJpeg, File.ReadAllBytes(completeSnap.SavedImagePath!));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SsdvReceiverService_preserves_complete_geoscan_v2_image_after_eviction_and_partial_retransmit()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"oscarwatch-geoscan-v2-evict-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // Single continuous WAV / reception run carrying:
            // - Complete Geoscan v2 file #1
            // - 9 more distinct file IDs (#2..#10) so file #1 is evicted from GeoscanDeframer's 8-entry cache
            // - A partial SOI-only retransmission of file #1
            var wire = new List<byte>();
            wire.AddRange(Enumerable.Repeat((byte)0xAA, 32));
            for (var offset = 0; offset < ColorFecRefJpeg.Length; offset += 54)
            {
                var len = Math.Min(54, ColorFecRefJpeg.Length - offset);
                var payload = GeoscanDeframer.BuildV2ImagePayload(0x0E, 1, (uint)offset, ColorFecRefJpeg.AsSpan(offset, len));
                wire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
            }

            byte[] miniJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xD9];
            for (ushort fileId = 2; fileId <= 10; fileId++)
            {
                var payload = GeoscanDeframer.BuildV2ImagePayload(0x0E, fileId, 0, miniJpeg);
                wire.AddRange(GeoscanDeframer.EncodeFrame(payload, preambleBytes: 8));
            }

            // Retransmit only the first 54 bytes (SOI, no EOI) of file #1 in the SAME run.
            var partialReplay = GeoscanDeframer.BuildV2ImagePayload(0x0E, 1, 0, ColorFecRefJpeg.AsSpan(0, 54));
            wire.AddRange(GeoscanDeframer.EncodeFrame(partialReplay, preambleBytes: 8));
            wire.AddRange(Enumerable.Repeat((byte)0xAA, 16));

            var wavPath = Path.Combine(tempDir, "evict.wav");
            WriteMonoPcm16Wav(wavPath, GeoscanGfsk9600Pipeline.ModulateBaseband9600(wire.ToArray(), 48000), 48000);

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(audio);
            var snapshots = new Dictionary<SsdvImageKey, SsdvSessionSnapshot>();
            receiver.SessionUpdated += s => snapshots[s.Key] = s;

            var settings = new SsdvSettings { OutputFolder = tempDir, AutoSaveImages = true };
            receiver.DecodeWavFile(wavPath, SsdvProfileId.GeoscanGfsk9600, settings);

            var originalKey = new SsdvImageKey("GEOSCAN-4", 1, 0);
            var replayKey = new SsdvImageKey("GEOSCAN-4", 1, 1);
            Assert.True(snapshots.ContainsKey(originalKey));
            Assert.True(snapshots.ContainsKey(replayKey));

            var original = snapshots[originalKey];
            var replay = snapshots[replayKey];
            Assert.True(original.Stats.HasEoi);
            Assert.False(replay.Stats.HasEoi);
            Assert.NotEqual(original.SavedImagePath, replay.SavedImagePath);
            Assert.Equal(ColorFecRefJpeg, File.ReadAllBytes(original.SavedImagePath!));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private static void FeedInChunks(float[] samples, int chunkSize, Action<ReadOnlySpan<float>> feed)
    {
        for (var offset = 0; offset < samples.Length; offset += chunkSize)
        {
            var len = Math.Min(chunkSize, samples.Length - offset);
            feed(samples.AsSpan(offset, len));
        }
    }

    private static void WriteMonoPcm16Wav(string path, float[] samples, int sampleRate)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        var dataBytes = samples.Length * 2;
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        foreach (var s in samples)
            bw.Write((short)Math.Clamp((int)Math.Round(s * 32767f), -32768, 32767));
    }
}
