using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Tests.Terminal.Modem;

public sealed class Fx25CodecTests
{
    [Theory]
    [InlineData(32, 16, 8)]
    [InlineData(64, 16, 8)]
    [InlineData(128, 16, 8)]
    [InlineData(239, 16, 8)]
    [InlineData(64, 32, 16)]
    [InlineData(223, 32, 16)]
    [InlineData(128, 64, 32)]
    [InlineData(191, 64, 32)]
    public void Reed_solomon_corrects_up_to_half_check_bytes(int dataBytes, int checkBytes, int maxErrors)
    {
        var rng = new Random(dataBytes * 100 + checkBytes);
        var original = new byte[dataBytes + checkBytes];
        rng.NextBytes(original.AsSpan(0, dataBytes));
        ReedSolomon.Encode(original.AsSpan(0, dataBytes), original.AsSpan(dataBytes, checkBytes), checkBytes);

        // Zero errors.
        var clean = (byte[])original.Clone();
        Assert.Equal(0, ReedSolomon.Decode(clean, checkBytes));
        Assert.Equal(original, clean);

        // Exactly maxErrors distinct byte positions corrupted.
        var damaged = (byte[])original.Clone();
        var positions = Enumerable.Range(0, damaged.Length).OrderBy(_ => rng.Next()).Take(maxErrors).ToArray();
        foreach (var pos in positions)
            damaged[pos] ^= (byte)(1 + rng.Next(255));

        var corrected = ReedSolomon.Decode(damaged, checkBytes);
        Assert.Equal(maxErrors, corrected);
        Assert.Equal(original, damaged);

        // One more than maxErrors must be rejected.
        var tooDamaged = (byte[])original.Clone();
        var tooMany = Enumerable.Range(0, tooDamaged.Length).OrderBy(_ => rng.Next()).Take(maxErrors + 1).ToArray();
        foreach (var pos in tooMany)
            tooDamaged[pos] ^= (byte)(1 + rng.Next(255));

        Assert.Equal(-1, ReedSolomon.Decode(tooDamaged, checkBytes));
    }

    [Fact]
    public void Fx25_audio_is_backward_compatible_with_legacy_ax25_and_deduplicates()
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-FX25 compat");
        var bits = Fx25Codec.EncodeTransmissionBits([frame], HdlcEncoder.FlagsFor(150), HdlcEncoder.FlagsFor(30));
        var audio = AfskModulator.Modulate(HdlcEncoder.ToTones(bits), 48000, 0.7);

        // Legacy AX.25 receiver (FX.25 off) still decodes the inner AX.25 frame.
        var legacyRx = new AfskReceiver(48000, AfskBitFixMode.Off) { Fx25Rx = false };
        var legacyFrames = new List<AfskDecodedFrame>();
        legacyRx.Process(audio, legacyFrames);
        legacyRx.Process(new float[4800], legacyFrames);
        legacyRx.Flush(legacyFrames);
        Assert.Equal(frame, Assert.Single(legacyFrames).Ax25);

        // FX.25 receiver decodes cleanly and emits a single deduplicated frame.
        var fxFrames = AfskReceiver.DecodeAll(audio, 48000, AfskBitFixMode.Off);
        Assert.Equal(frame, Assert.Single(fxFrames).Ax25);
    }

    [Fact]
    public void Fx25_recovers_multi_byte_burst_and_tag_errors_where_ax25_fails()
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-FX25 burst recovery test");
        var fxBits = Fx25Codec.EncodeFrameBits(frame, checkBytes: 16)!;

        // Corrupt 4 bits inside the 64-bit correlation tag (within MaxTagBitErrors = 6).
        fxBits[3] = !fxBits[3];
        fxBits[19] = !fxBits[19];
        fxBits[37] = !fxBits[37];
        fxBits[58] = !fxBits[58];

        // Corrupt 5 separate bytes inside the payload (far beyond 1- or 2-bit AX.25 repair).
        foreach (var byteOffset in new[] { 4, 11, 18, 25, 33 })
        {
            var bitPos = 64 + byteOffset * 8;
            fxBits[bitPos] = !fxBits[bitPos];
            fxBits[bitPos + 3] = !fxBits[bitPos + 3];
        }

        var full = new List<bool>();
        full.AddRange(HdlcEncoder.FlagBits(HdlcEncoder.FlagsFor(150)));
        full.AddRange(fxBits);
        full.AddRange(HdlcEncoder.FlagBits(HdlcEncoder.FlagsFor(30)));
        var audio = AfskModulator.Modulate(HdlcEncoder.ToTones(full), 48000, 0.7);

        // Legacy AX.25 with maximum bit fixing cannot recover 5 corrupted bytes.
        var legacyRx = new AfskReceiver(48000, AfskBitFixMode.SingleAndAdjacentPair) { Fx25Rx = false };
        var legacyFrames = new List<AfskDecodedFrame>();
        legacyRx.Process(audio, legacyFrames);
        legacyRx.Process(new float[4800], legacyFrames);
        legacyRx.Flush(legacyFrames);
        Assert.Empty(legacyFrames);

        // FX.25 recovers the exact AX.25 frame with bit fixing completely off.
        var fxFrames = AfskReceiver.DecodeAll(audio, 48000, AfskBitFixMode.Off);
        var hit = Assert.Single(fxFrames);
        Assert.Equal(frame, hit.Ax25);
        Assert.False(hit.Fixed);
    }
}
