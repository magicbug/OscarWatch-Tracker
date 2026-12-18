using OscarWatch.Core.Ssdv;
using OscarWatch.Core.Ssdv.Fec;
using OscarWatch.Core.Ssdv.Framing;
using OscarWatch.Core.Ssdv.Modem;
using OscarWatch.Core.Terminal;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Tests.Ssdv;

public sealed class SsdvIl2pAndHadesTests
{
    private static readonly byte[] ColorFecSsdv = Convert.FromBase64String(
        "VWYGEC0cKgAAAwIAAAAA5u1sfmxjnGf81tWln909ATjpVlbIxgFRhun4VtWNkDaq/fkjjvmrr4fS5GHxXvuPYxL20x5Xfbn+lWbS25X5eo9avajPa2Sq11KNwBPlj7x/AfTr0rDXxDdS3YitYVij5CM3zNx+nT6/WsYYGrOHuyt8v+HMpurWxPNFaOx0PnW1lD5lxKsa5wAep+g6nrXNnXt26Oxi6ZHmuP5D8uv5UrK7S7mdnLdWY5JP1PsKpNaAYZRhuh+la0cLTw95ylz+W3+Z1YvD0o8rm7tX9IRRC68fUYJzaLiKZKrtkgod3QRM00aGsnSyKGumSFODaFBtAlVmBhAtHCoAAQMCAAEAAz+5PPp9s/lyO8kg4KRAEj69vw61i3muXzObS3Agt16bTlznB5bjv6AcVPHbJF8+VPbGabJaIZ2fcBjBwD6Cqp4DDRerTNq1KlhoKUfj7+RQhszJyVOR7VdXTjbJ9oRGLr0BHBzx/WtLT7dZd5Bx075rRki3QMmF+XAz+NTUjCMuXmsTLEqVJ1Hvrb1MSFZZRlkH4A1qW2mRyDEhKn0ziobi7tdLXbPINxG4IOWP4fh16VBda5cM5a1iWNG+UMwy3Xr6dO2D9azdOcPfpO/Q+I0O7xffwayA88WTKiAD60hGh79bTvcbjwjB3r63OWFS9BFVZgYQLRwqAAIDAgT////rsc2FVbF35lot2z8tPoOMKWqfWGXW+2ThgpewnW5zPJmajwjVBusUUbKHYA2eY+wJyn+4RTbbxMHidxB9zlOcefpvaLVmy3QxEmfA7f5DTOkqXxgllrskoUJXcF0uM/xZWk/Ilcar1BFyRyDNXiOsyYo/eAX2m4SBojfQPY4TXDm6Lyh1Jos08dIngK2+Awyp6h/Y5VZ75GECFzAd7vO8GRoPiFWGa5TRMgfgjR7jbIlK/zjFtltEQWL3kP1O0xz5eu/oNeZL9LGS50BtNFk7YjZJG7WOK8hjMh/ucHJXKzHiN9QTud/iqGpJc29hIGrL");

    private static readonly byte[] ColorFecRefJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDABAMDA4MChAODg4SEhAUGCgaGBYWGDIkJh4oOjQ+PDo0ODhASFxOQERYRjg4UG5SWGBiaGhoPk5yenBkeFxmaGT/2wBDARISEhYWFjAaGjBkQjhCZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGT/wAARCAAgADADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDm7Wx+bGOcZ/zW1aWf3T0BOOlWVsjGAVGG6fhW1Y2QNqr9+SOO+auvh9LkYfFe+49jEvbTHld9uf6VZtLblfl6j1q9qM9rZKrXUo3AE+WPvH8B9OvSsNfEN1LdiK1hWKPkIzfM3H6dPr9axhgas4e7K3y/4cym6tbE80Vo7HQ+dbWUPmXEqxrnAB6n6Dqetc2de3bo7GLpkea4/kPy6/lSsrtLuZ2ct1Zjkk/U+wqk1oBhlGG6H6VrRwtPD3nKXP5bf5nVi8PSjyubu1f0Oinn0+2fy5HeSQcFIgCR9e34daxbzXL5nNpbgQW69Npy5zg8tx39AOKnjtki+fKntjNNktEM7PuAxg4B9BRTwGGi9WmaVqVLDQUo/H38ihDZmTkqcj2q6unG2T7QiMXXoCODnj+taWn26y7yDjp3zWjJFugZML8uBn8ampGEZcvNYmWJUqTqPfW3qYkKyyjLIPwBrUttMjkGJCVPpnFQ3F3a6Wu2eQbiNwQcsfw/Dr0qC61y4Zy1rEsaN8oZhluvX06dsH61m6c4e/Sd/XY5sKq2LvzLRbtn/9k=");

    [Theory]
    [InlineData(13, 2)]
    [InlineData(50, 4)]
    [InlineData(120, 6)]
    [InlineData(190, 8)]
    [InlineData(239, 16)]
    public void Il2pReedSolomon_corrects_up_to_half_parity_errors_and_rejects_excess(int dataLen, int parityLen)
    {
        var codeword = new byte[dataLen + parityLen];
        for (var i = 0; i < dataLen; i++)
            codeword[i] = (byte)((i * 29 + 7) & 0xFF);

        Il2pReedSolomon.Encode(codeword.AsSpan(0, dataLen), codeword.AsSpan(dataLen, parityLen), parityLen);
        var original = (byte[])codeword.Clone();

        var maxErrors = parityLen / 2;
        for (var e = 0; e < maxErrors; e++)
            codeword[(e * 11) % codeword.Length] ^= (byte)(0x55 + e);

        Assert.Equal(maxErrors, Il2pReedSolomon.Decode(codeword, parityLen));
        Assert.Equal(original, codeword);

        // One more than maxErrors must fail cleanly without mutating.
        var uncorrectable = (byte[])original.Clone();
        for (var e = 0; e <= maxErrors; e++)
            uncorrectable[(e * 7) % uncorrectable.Length] ^= 0xA3;
        var snapshot = (byte[])uncorrectable.Clone();
        Assert.Equal(-1, Il2pReedSolomon.Decode(uncorrectable, parityLen));
        Assert.Equal(snapshot, uncorrectable);
    }

    [Fact]
    public void Il2pCodec_scrambles_descrambles_and_deframes_with_bit_errors_and_polarity_inversion()
    {
        var payload = ColorFecSsdv[..256];
        var scrambled = new byte[payload.Length];
        var descrambled = new byte[payload.Length];
        Il2pCodec.ScrambleBlock(payload, scrambled);
        Assert.NotEqual(payload, scrambled);
        Il2pCodec.DescrambleBlock(scrambled, descrambled);
        Assert.Equal(payload, descrambled);

        var wire = Il2pCodec.EncodeTransparentFrame(payload, maxFec: true, preambleBytes: 4);
        // Flip 1 bit in sync word, 1 byte in header (RS(15,13) corrects 1), and 6 bytes in payload block 0 (RS corrects 8).
        wire[4] ^= 0x01; // sync word 1-bit error
        wire[10] ^= 0xFF; // header byte error
        for (var i = 0; i < 6; i++)
            wire[24 + i * 10] ^= 0x7E;

        // Test both normal and inverted bit polarities!
        foreach (var invert in new[] { false, true })
        {
            var deframer = new Il2pBitDeframer();
            Il2pDecodedFrame? decoded = null;
            foreach (var b in wire)
            {
                for (var bit = 7; bit >= 0; bit--)
                {
                    var rx = (b >> bit) & 1;
                    if (invert)
                        rx ^= 1;
                    deframer.PushBit(rx, f => decoded = f);
                }
            }

            Assert.NotNull(decoded);
            Assert.Equal(payload, decoded!.Payload);
            Assert.True(decoded.SymbolsCorrected >= 7);
        }
    }

    [Fact]
    public void Io86Il2pAudioPipeline_decodes_full_image_end_to_end_from_48khz_afsk_audio()
    {
        var wireBytes = new List<byte>();
        for (var i = 0; i < 3; i++)
        {
            var pkt = ColorFecSsdv.AsSpan(i * 256, 256);
            wireBytes.AddRange(Il2pCodec.EncodeTransparentFrame(pkt, maxFec: true, preambleBytes: 12));
            wireBytes.AddRange(new byte[8]); // brief inter-frame idle
        }

        var audio = Io86Il2pAudioPipeline.ModulateNrzAfsk(wireBytes.ToArray(), sampleRate: 48000);
        // Pad with short silence tail to flush resampler/correlator delay.
        var padded = new float[audio.Length + 4800];
        Array.Copy(audio, padded, audio.Length);

        var pipeline = new Io86Il2pAudioPipeline();
        var session = new SsdvImageSession(new SsdvImageKey("G4DPZ", 42));

        const int chunk = 2048;
        for (var off = 0; off < padded.Length; off += chunk)
        {
            var len = Math.Min(chunk, padded.Length - off);
            pipeline.ProcessMono(padded.AsSpan(off, len), 48000, pkt => session.AddPacket(pkt));
        }

        Assert.True(session.IsComplete);
        Assert.Equal(3, session.SystematicPacketCount);
        Assert.Equal(ColorFecRefJpeg, session.ReconstructJpeg());
    }

    [Fact]
    public void Io86Il2pAudioPipeline_decodes_full_image_end_to_end_from_48khz_1k2_ax25_ssdv_audio()
    {
        var dest = Ax25Address.Parse("SSDV");
        var src = Ax25Address.Parse("G4DPZ");
        var frames = new List<byte[]>(3);
        for (var i = 0; i < 3; i++)
        {
            var pkt = ColorFecSsdv.AsSpan(i * 256, 256).ToArray();
            var ax25 = new Ax25Frame(dest, src, [], Ax25Frame.UiControl, Ax25Frame.NoLayer3Pid, pkt);
            frames.Add(ax25.Encode());
        }

        var tones = HdlcEncoder.EncodeTransmission(frames, txDelayMs: 120, txTailMs: 60);
        var audio = AfskModulator.Modulate(tones, sampleRate: 48000, amplitude: 0.7);
        var padded = new float[audio.Length + 4800];
        Array.Copy(audio, padded, audio.Length);

        var pipeline = new Io86Il2pAudioPipeline();
        var session = new SsdvImageSession(new SsdvImageKey("G4DPZ", 42));

        const int chunk = 2048;
        for (var off = 0; off < padded.Length; off += chunk)
        {
            var len = Math.Min(chunk, padded.Length - off);
            pipeline.ProcessMono(padded.AsSpan(off, len), 48000, pkt => session.AddPacket(pkt));
        }

        Assert.True(pipeline.IsLocked);
        Assert.True(session.IsComplete);
        Assert.Equal(3, session.SystematicPacketCount);
        Assert.Equal(ColorFecRefJpeg, session.ReconstructJpeg());
    }

    [Theory]
    [InlineData(800, 50000, 600.0)]
    [InlineData(200, 50000, -400.0)]
    public void HadesFskAudioPipeline_decodes_full_image_end_to_end_from_complex_iq(
        int baud,
        int sampleRate,
        double carrierOffsetHz)
    {
        var wireBytes = new List<byte>();
        for (var i = 0; i < 3; i++)
        {
            var pkt = ColorFecSsdv.AsSpan(i * 256, 256);
            wireBytes.AddRange(HadesSsdvDeframer.EncodeHadesSsdvFrame(pkt, trainingBytes: 24));
            wireBytes.AddRange(Enumerable.Repeat((byte)0xAA, 8));
        }

        var iq = HadesFskAudioPipeline.ModulateComplexFsk(
            wireBytes.ToArray(),
            sampleRate: sampleRate,
            baud: baud,
            deviationHz: 820.0,
            carrierOffsetHz: carrierOffsetHz);

        var padded = new float[iq.Length + sampleRate / 2];
        Array.Copy(iq, padded, iq.Length);

        var pipeline = new HadesFskAudioPipeline();
        var sessions = new SsdvSessionManager();

        const int chunkFloats = 8192;
        for (var off = 0; off < padded.Length; off += chunkFloats)
        {
            var len = Math.Min(chunkFloats, padded.Length - off) & ~1;
            pipeline.ProcessComplexIq(padded.AsSpan(off, len), sampleRate, pkt => sessions.IngestPacket(pkt));
        }

        Assert.Single(sessions.Sessions);
        var session = sessions.Sessions[0];
        Assert.True(session.IsComplete);
        Assert.Equal(3, session.SystematicPacketCount);

        var jpeg = session.ReconstructJpeg();
        Assert.True(jpeg.Length > 800);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
        Assert.Equal(0xFF, jpeg[^2]);
        Assert.Equal(0xD9, jpeg[^1]);
    }

    [Theory]
    [InlineData(800, 48000, 1500.0, 820.0)]
    [InlineData(800, 48000, 1650.0, 820.0)]
    [InlineData(200, 48000, 1500.0, 820.0)]
    public void HadesFskAudioPipeline_decodes_full_image_end_to_end_from_real_audio_mono_subcarrier_fsk(
        int baud,
        int sampleRate,
        double centerHz,
        double deviationHz)
    {
        var wireBytes = new List<byte>();
        for (var i = 0; i < 3; i++)
        {
            var pkt = ColorFecSsdv.AsSpan(i * 256, 256);
            wireBytes.AddRange(HadesSsdvDeframer.EncodeHadesSsdvFrame(pkt, trainingBytes: 24));
            wireBytes.AddRange(Enumerable.Repeat((byte)0xAA, 8));
        }

        var audio = HadesFskAudioPipeline.ModulateMonoAudioFsk(
            wireBytes.ToArray(),
            sampleRate: sampleRate,
            baud: baud,
            centerHz: centerHz,
            deviationHz: deviationHz);

        var padded = new float[audio.Length + sampleRate / 4];
        Array.Copy(audio, padded, audio.Length);

        var pipeline = new HadesFskAudioPipeline();
        var sessions = new SsdvSessionManager();

        const int chunk = 4096;
        for (var off = 0; off < padded.Length; off += chunk)
        {
            var len = Math.Min(chunk, padded.Length - off);
            pipeline.ProcessMono(padded.AsSpan(off, len), sampleRate, pkt => sessions.IngestPacket(pkt));
        }

        Assert.Single(sessions.Sessions);
        var session = sessions.Sessions[0];
        Assert.True(session.IsComplete);
        Assert.Equal(3, session.SystematicPacketCount);
        Assert.Equal(ColorFecRefJpeg, session.ReconstructJpeg());
    }

    [Fact]
    public void HadesSsdvDeframer_repairs_damaged_bytes_with_ccsds_rs()
    {
        var frame = HadesSsdvDeframer.EncodeHadesSsdvFrame(ColorFecSsdv[..256], trainingBytes: 4);
        // Flip 10 bytes inside the 251-byte body after sync+sizeByte.
        var syncEnd = 4 + 2;
        for (var i = 0; i < 10; i++)
            frame[syncEnd + 5 + i * 20] ^= 0x5A;

        var deframer = new HadesSsdvDeframer();
        SsdvPacket? decoded = null;
        foreach (var b in frame)
        {
            for (var bit = 7; bit >= 0; bit--)
                deframer.PushBit((b >> bit) & 1, p => decoded = p);
        }

        Assert.NotNull(decoded);
        Assert.Equal(10, decoded!.CorrectedErrors);
        Assert.Equal(42, decoded.Header.ImageId);
        Assert.Equal(0, decoded.Header.PacketId);
    }
}
