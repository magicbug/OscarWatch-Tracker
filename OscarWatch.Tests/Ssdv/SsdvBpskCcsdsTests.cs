using OscarWatch.Core.Ssdv;
using OscarWatch.Core.Ssdv.Fec;
using OscarWatch.Core.Ssdv.Framing;
using OscarWatch.Core.Ssdv.Modem;

namespace OscarWatch.Tests.Ssdv;

public sealed class SsdvBpskCcsdsTests
{
    private static readonly byte[] ColorFecSsdv = Convert.FromBase64String(
        "VWYGEC0cKgAAAwIAAAAA5u1sfmxjnGf81tWln909ATjpVlbIxgFRhun4VtWNkDaq/fkjjvmrr4fS5GHxXvuPYxL20x5Xfbn+lWbS25X5eo9avajPa2Sq11KNwBPlj7x/AfTr0rDXxDdS3YitYVij5CM3zNx+nT6/WsYYGrOHuyt8v+HMpurWxPNFaOx0PnW1lD5lxKsa5wAep+g6nrXNnXt26Oxi6ZHmuP5D8uv5UrK7S7mdnLdWY5JP1PsKpNaAYZRhuh+la0cLTw95ylz+W3+Z1YvD0o8rm7tX9IRRC68fUYJzaLiKZKrtkgod3QRM00aGsnSyKGumSFODaFBtAlVmBhAtHCoAAQMCAAEAAz+5PPp9s/lyO8kg4KRAEj69vw61i3muXzObS3Agt16bTlznB5bjv6AcVPHbJF8+VPbGabJaIZ2fcBjBwD6Cqp4DDRerTNq1KlhoKUfj7+RQhszJyVOR7VdXTjbJ9oRGLr0BHBzx/WtLT7dZd5Bx075rRki3QMmF+XAz+NTUjCMuXmsTLEqVJ1Hvrb1MSFZZRlkH4A1qW2mRyDEhKn0ziobi7tdLXbPINxG4IOWP4fh16VBda5cM5a1iWNG+UMwy3Xr6dO2D9azdOcPfpO/Q+I0O7xffwayA88WTKiAD60hGh79bTvcbjwjB3r63OWFS9BFVZgYQLRwqAAIDAgT////rsc2FVbF35lot2z8tPoOMKWqfWGXW+2ThgpewnW5zPJmajwjVBusUUbKHYA2eY+wJyn+4RTbbxMHidxB9zlOcefpvaLVmy3QxEmfA7f5DTOkqXxgllrskoUJXcF0uM/xZWk/Ilcar1BFyRyDNXiOsyYo/eAX2m4SBojfQPY4TXDm6Lyh1Jos08dIngK2+Awyp6h/Y5VZ75GECFzAd7vO8GRoPiFWGa5TRMgfgjR7jbIlK/zjFtltEQWL3kP1O0xz5eu/oNeZL9LGS50BtNFk7YjZJG7WOK8hjMh/ucHJXKzHiN9QTud/iqGpJc29hIGrL");

    [Fact]
    public void Ccsds_pseudo_randomizer_matches_ccsds_131_0_b_4_table()
    {
        var zeros = new byte[8];
        CcsdsSsdvDeframer.ApplyCcsdsRandomizer(zeros);

        // CCSDS 131.0-B-4 Section 10 known-answer prefix: FF 48 0E C0 9A 0D 70 BC.
        Assert.Equal([0xFF, 0x48, 0x0E, 0xC0, 0x9A, 0x0D, 0x70, 0xBC], zeros);

        var longBuf = new byte[1400];
        for (var i = 0; i < longBuf.Length; i++)
            longBuf[i] = (byte)((i * 53 + 17) & 0xFF);

        var copy = (byte[])longBuf.Clone();
        CcsdsSsdvDeframer.ApplyCcsdsRandomizer(copy);
        Assert.NotEqual(longBuf, copy);
        CcsdsSsdvDeframer.ApplyCcsdsRandomizer(copy);
        Assert.Equal(longBuf, copy);
    }

    [Fact]
    public void ViterbiK7Decoder_recovers_clean_bits_under_awgn_and_handles_bpsk_phase_inversion()
    {
        var data = new byte[96];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)((i * 73 + 29) & 0xFF);

        var encoded = ViterbiK7Decoder.Encode(data, invertG2: true, tailBits: 64);

        // Add AWGN (sigma = 0.45) to soft BPSK symbols.
        var rng = new Random(12345);
        var noisy = new float[encoded.Length];
        for (var i = 0; i < encoded.Length; i++)
        {
            var u1 = Math.Max(1e-12, 1.0 - rng.NextDouble());
            var u2 = 1.0 - rng.NextDouble();
            var gauss = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            noisy[i] = encoded[i] + (float)(gauss * 0.45);
        }

        // Normal polarity decode.
        var decoded = DecodeAllBits(noisy);
        Assert.Equal(data, decoded[..data.Length]);

        // 180-degree inverted BPSK soft symbols -> exact bitwise-inverted decoded stream!
        var invertedNoisy = new float[noisy.Length];
        for (var i = 0; i < noisy.Length; i++)
            invertedNoisy[i] = -noisy[i];
        var decodedInv = DecodeAllBits(invertedNoisy);
        for (var i = 0; i < data.Length; i++)
            Assert.Equal((byte)~data[i], decodedInv[i]);
    }

    [Theory]
    [InlineData(true, false)]  // Standard CCSDS dual-basis, non-differential
    [InlineData(false, true)]  // ASRTU-1 (AO-123) conventional-basis, differential precoded
    public void CcsdsSsdvDeframer_repairs_rs_errors_and_extracts_kiss_wrapped_ssdv(
        bool useDualBasis,
        bool differentialEncode)
    {
        var pkt = ColorFecSsdv[..256];
        var kissBytes = BuildKissFrame(pkt);

        // Split KISS-wrapped 256-byte SSDV packet across two 223-byte CCSDS TM frames
        // (each with a 6-byte CCSDS TM primary header starting with version bits 00).
        var frames = PackIntoCcsdsTmFrames(kissBytes);
        Assert.True(frames.Count >= 2);

        var wire = new List<byte>();
        foreach (var payload223 in frames)
        {
            var cadu = CcsdsSsdvDeframer.EncodeCcsdsFrame(
                payload223,
                useDualBasis: useDualBasis,
                applyRandomizer: true,
                differentialEncode: differentialEncode,
                preambleBytes: 8);

            // Inject 10 byte errors inside the RS codeword when not differentially encoded
            // (differential encoding spreads 1 bit flip to 2 bits; inject 5 byte errors there).
            var errorCount = differentialEncode ? 5 : 10;
            for (var e = 0; e < errorCount; e++)
                cadu[12 + e * 21] ^= 0x3C;

            wire.AddRange(cadu);
        }

        var deframer = new CcsdsSsdvDeframer();
        var decoded = new List<SsdvPacket>();
        foreach (var b in wire)
        {
            for (var bit = 7; bit >= 0; bit--)
                deframer.PushBit((b >> bit) & 1, p => decoded.Add(p));
        }

        Assert.Equal(frames.Count, deframer.ValidCcsdsFramesCount);
        Assert.True(deframer.TotalRsCorrectedBytes >= frames.Count * 5);
        Assert.Single(decoded);
        Assert.Equal(pkt, decoded[0].RawBytes);
    }

    [Fact]
    public void CcsdsSsdvDeframer_retains_trailing_bytes_across_back_to_back_streamed_ssdv_packets()
    {
        // Pack two consecutive 256-byte SSDV packets (512 bytes) directly across three 223-byte CCSDS frames.
        // Frame 0 + Frame 1 = 446 bytes -> packet 0 completes at byte 256, leaving 190 trailing bytes of packet 1!
        var twoPackets = ColorFecSsdv[..512];
        var wire = new List<byte>();
        for (var offset = 0; offset < twoPackets.Length; offset += CcsdsSsdvDeframer.Interleave1PayloadBytes)
        {
            var payload = new byte[CcsdsSsdvDeframer.Interleave1PayloadBytes];
            var len = Math.Min(payload.Length, twoPackets.Length - offset);
            twoPackets.AsSpan(offset, len).CopyTo(payload);
            wire.AddRange(CcsdsSsdvDeframer.EncodeCcsdsFrame(payload, useDualBasis: true, applyRandomizer: true));
        }

        var deframer = new CcsdsSsdvDeframer();
        var decoded = new List<SsdvPacket>();
        foreach (var b in wire)
        {
            for (var bit = 7; bit >= 0; bit--)
                deframer.PushBit((b >> bit) & 1, p => decoded.Add(p));
        }

        Assert.Equal(2, decoded.Count);
        Assert.Equal(ColorFecSsdv[..256], decoded[0].RawBytes);
        Assert.Equal(ColorFecSsdv[256..512], decoded[1].RawBytes);
    }

    [Fact]
    public void CcsdsSsdvDeframer_retains_trailing_partial_packet_across_interleave5_frames()
    {
        // Build 5 complete 256-byte SSDV packets (1280 bytes) split across two interleave-5
        // (1115-byte) CCSDS frames: frame 0 holds 4 packets (1024 B) + 91 bytes of packet 5;
        // frame 1 holds the remaining 165 bytes of packet 5.
        var fivePackets = new byte[5 * 256];
        ColorFecSsdv.AsSpan(0, 256).CopyTo(fivePackets.AsSpan(0, 256));
        ColorFecSsdv.AsSpan(256, 256).CopyTo(fivePackets.AsSpan(256, 256));
        ColorFecSsdv.AsSpan(512, 256).CopyTo(fivePackets.AsSpan(512, 256));
        ColorFecSsdv.AsSpan(0, 256).CopyTo(fivePackets.AsSpan(768, 256));
        ColorFecSsdv.AsSpan(256, 256).CopyTo(fivePackets.AsSpan(1024, 256));

        var wire = new List<byte>();
        for (var offset = 0; offset < fivePackets.Length; offset += CcsdsSsdvDeframer.Interleave5PayloadBytes)
        {
            var payload = new byte[CcsdsSsdvDeframer.Interleave5PayloadBytes];
            var len = Math.Min(payload.Length, fivePackets.Length - offset);
            fivePackets.AsSpan(offset, len).CopyTo(payload);
            wire.AddRange(EncodeInterleave5CcsdsFrame(payload));
        }

        var deframer = new CcsdsSsdvDeframer();
        var decoded = new List<SsdvPacket>();
        foreach (var b in wire)
        {
            for (var bit = 7; bit >= 0; bit--)
                deframer.PushBit((b >> bit) & 1, p => decoded.Add(p));
        }

        Assert.Equal(5, decoded.Count);
        Assert.Equal(ColorFecSsdv[256..512], decoded[4].RawBytes);
    }

    private static byte[] EncodeInterleave5CcsdsFrame(ReadOnlySpan<byte> payload1115)
    {
        var cadu = new byte[8 + 4 + CcsdsSsdvDeframer.Interleave5FrameBytes];
        cadu.AsSpan(0, 8).Fill(0x55);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
            cadu.AsSpan(8, 4),
            CcsdsSsdvDeframer.AttachedSyncMarker);

        var body = cadu.AsSpan(12, CcsdsSsdvDeframer.Interleave5FrameBytes);
        Span<byte> cw = stackalloc byte[CcsdsSsdvDeframer.Interleave1FrameBytes];
        for (var branch = 0; branch < 5; branch++)
        {
            for (var j = 0; j < CcsdsSsdvDeframer.Interleave1PayloadBytes; j++)
                cw[j] = payload1115[j * 5 + branch];
            CcsdsReedSolomon255.EncodeDualBasis(
                cw[..CcsdsSsdvDeframer.Interleave1PayloadBytes],
                cw[CcsdsSsdvDeframer.Interleave1PayloadBytes..]);
            for (var j = 0; j < CcsdsSsdvDeframer.Interleave1FrameBytes; j++)
                body[j * 5 + branch] = cw[j];
        }

        CcsdsSsdvDeframer.ApplyCcsdsRandomizer(body);
        return cadu;
    }

    [Theory]
    [InlineData(48000, 600.0, 0.0)]
    [InlineData(48000, 0.0, 0.22)]
    [InlineData(48000, 600.0, 0.22)]
    [InlineData(96000, -450.0, 0.18)]
    public void Ao123Bpsk9600Pipeline_decodes_ccsds_concatenated_ssdv_with_doppler_and_awgn(
        int sampleRate,
        double dopplerHz,
        double noiseSigma)
    {
        var pkt = ColorFecSsdv[..256];
        var kissBytes = BuildKissFrame(pkt);
        var tmPayloads = PackIntoCcsdsTmFrames(kissBytes);

        // Build ASRTU-1 (AO-123) exact framing: conventional RS + CCSDS randomizer + differential precoding.
        var ccsdsStream = new List<byte>();
        // Leading alternating preamble bytes so Gardner timing and Costas carrier loops lock before frame 0.
        ccsdsStream.AddRange(Enumerable.Repeat((byte)0x55, 64));
        foreach (var payload223 in tmPayloads)
        {
            ccsdsStream.AddRange(CcsdsSsdvDeframer.EncodeCcsdsFrame(
                payload223,
                useDualBasis: false,
                applyRandomizer: true,
                differentialEncode: true,
                preambleBytes: 12));
        }

        ccsdsStream.AddRange(Enumerable.Repeat((byte)0x55, 24));

        // Inner CCSDS K=7, r=1/2 convolutional code -> BPSK symbols.
        var bpskSymbols = ViterbiK7Decoder.Encode(ccsdsStream.ToArray(), invertG2: true, tailBits: 64);
        var iq = Ao123Bpsk9600Pipeline.ModulateComplexBpsk(
            bpskSymbols,
            sampleRate: sampleRate,
            carrierOffsetHz: dopplerHz,
            initialPhaseRad: 1.9,
            noiseSigma: noiseSigma,
            seed: 9001);

        var pipeline = SsdvPipelineFactory.Create(SsdvProfileId.Ao123Bpsk9600);
        Assert.NotNull(pipeline);
        Assert.True(pipeline!.RequiresComplexIq);

        var decoded = new List<SsdvPacket>();
        const int chunkFloats = 4096;
        for (var offset = 0; offset < iq.Length; offset += chunkFloats)
        {
            var len = Math.Min(chunkFloats, iq.Length - offset);
            len &= ~1;
            if (len > 0)
                pipeline.ProcessComplexIq(iq.AsSpan(offset, len), sampleRate, p => decoded.Add(p));
        }

        var bpsk = (Ao123Bpsk9600Pipeline)pipeline!;
        Assert.True(
            decoded.Count == 1,
            $"Expected 1 packet, got {decoded.Count}. ValidCcsds={bpsk.ValidCcsdsFramesCount}, Locked={bpsk.IsLocked}, OffsetHz={bpsk.CarrierOffsetHz:F1}");
        Assert.Equal(pkt, decoded[0].RawBytes);
        Assert.True(pipeline.IsLocked);
        Assert.InRange(pipeline.CarrierOffsetHz, dopplerHz - 120.0, dopplerHz + 120.0);
    }

    private static byte[] DecodeAllBits(float[] symbols)
    {
        var dec = new ViterbiK7Decoder(invertG2: true);
        var bits = new List<int>(symbols.Length / 2);
        for (var i = 0; i + 1 < symbols.Length; i += 2)
        {
            var b = dec.PushSymbolPair(symbols[i], symbols[i + 1]);
            if (b >= 0)
                bits.Add(b);
        }

        dec.Flush(b => bits.Add(b));
        var byteCount = bits.Count / 8;
        var result = new byte[byteCount];
        for (var i = 0; i < byteCount; i++)
        {
            byte v = 0;
            for (var bit = 0; bit < 8; bit++)
                v = (byte)((v << 1) | bits[i * 8 + bit]);
            result[i] = v;
        }

        return result;
    }

    private static byte[] BuildKissFrame(ReadOnlySpan<byte> payload)
    {
        var list = new List<byte>(payload.Length + 16) { 0xC0, 0x00 };
        foreach (var b in payload)
        {
            if (b == 0xC0)
            {
                list.Add(0xDB);
                list.Add(0xDC);
            }
            else if (b == 0xDB)
            {
                list.Add(0xDB);
                list.Add(0xDD);
            }
            else
            {
                list.Add(b);
            }
        }

        list.Add(0xC0);
        return list.ToArray();
    }

    private static List<byte[]> PackIntoCcsdsTmFrames(ReadOnlySpan<byte> data)
    {
        const int hdrLen = 6;
        const int chunkMax = CcsdsSsdvDeframer.Interleave1PayloadBytes - hdrLen; // 217 bytes
        var frames = new List<byte[]>();
        var frameCount = 0;

        for (var offset = 0; offset < data.Length; offset += chunkMax)
        {
            var payload = new byte[CcsdsSsdvDeframer.Interleave1PayloadBytes];
            // 6-byte CCSDS TM primary header (version=00, SCID=0x123, VCID=0).
            payload[0] = 0x01;
            payload[1] = 0x23;
            payload[2] = (byte)(frameCount & 0xFF);
            payload[3] = (byte)(frameCount & 0xFF);
            payload[4] = 0x00;
            payload[5] = 0x00;

            var len = Math.Min(chunkMax, data.Length - offset);
            data.Slice(offset, len).CopyTo(payload.AsSpan(hdrLen));
            frames.Add(payload);
            frameCount++;
        }

        return frames;
    }

    [Fact]
    public void CcsdsSsdvDeframer_decodes_zero_prefix_interleave5_frame_without_truncating_at_255()
    {
        // Build an interleave-5 CCSDS payload whose first 255 bytes are all zeros (so the first
        // 255 randomized-then-derandomized bytes are a zero-error RS(255,223) codeword with e1 == 0),
        // followed by a valid 256-byte SSDV packet at offset 300.
        var payload1115 = new byte[CcsdsSsdvDeframer.Interleave5PayloadBytes];
        ColorFecSsdv.AsSpan(0, 256).CopyTo(payload1115.AsSpan(300));

        // Encode across 5 interleaved dual-basis RS(255,223) codewords + CCSDS randomizer + ASM.
        var raw1275 = new byte[CcsdsSsdvDeframer.Interleave5FrameBytes];
        Span<byte> cw = stackalloc byte[CcsdsSsdvDeframer.Interleave1FrameBytes];
        for (var branch = 0; branch < 5; branch++)
        {
            for (var j = 0; j < CcsdsSsdvDeframer.Interleave1PayloadBytes; j++)
                cw[j] = payload1115[j * 5 + branch];
            CcsdsReedSolomon255.EncodeDualBasis(cw[..CcsdsSsdvDeframer.Interleave1PayloadBytes], cw[CcsdsSsdvDeframer.Interleave1PayloadBytes..]);
            for (var j = 0; j < CcsdsSsdvDeframer.Interleave1FrameBytes; j++)
                raw1275[j * 5 + branch] = cw[j];
        }

        CcsdsSsdvDeframer.ApplyCcsdsRandomizer(raw1275);

        var wire = new List<byte>(8 + 4 + raw1275.Length);
        wire.AddRange(Enumerable.Repeat((byte)0x55, 8));
        wire.Add(0x1A);
        wire.Add(0xCF);
        wire.Add(0xFC);
        wire.Add(0x1D);
        wire.AddRange(raw1275);

        var deframer = new CcsdsSsdvDeframer();
        var packets = new List<SsdvPacket>();
        foreach (var b in wire)
        {
            for (var bit = 7; bit >= 0; bit--)
                deframer.PushBit((b >> bit) & 1, p => packets.Add(p));
        }

        Assert.Equal(1, deframer.ValidCcsdsFramesCount);
        Assert.Single(packets);
        Assert.Equal(ColorFecSsdv[..256], packets[0].RawBytes);
    }
}
