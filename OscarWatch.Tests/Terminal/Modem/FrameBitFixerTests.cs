using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Tests.Terminal.Modem;

public sealed class FrameBitFixerTests
{
    [Fact]
    public void Single_flipped_bit_is_repaired()
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-test");
        var damaged = Fcs16.Append(frame);
        damaged[20] ^= 0x04;

        var repaired = FrameBitFixer.TryFix(damaged, AfskBitFixMode.SingleBit);

        Assert.Equal(frame, repaired);
    }

    [Fact]
    public void Adjacent_pair_needs_the_pair_mode()
    {
        var frame = ModemTestSignals.UiFrame("pair test");
        var damaged = Fcs16.Append(frame);
        damaged[18] ^= 0x18;

        Assert.Null(FrameBitFixer.TryFix(damaged, AfskBitFixMode.SingleBit));
        Assert.Equal(frame, FrameBitFixer.TryFix(damaged, AfskBitFixMode.SingleAndAdjacentPair));
    }

    [Fact]
    public void Off_never_repairs()
    {
        var damaged = Fcs16.Append(ModemTestSignals.UiFrame("off"));
        damaged[16] ^= 0x01;

        Assert.Null(FrameBitFixer.TryFix(damaged, AfskBitFixMode.Off));
    }

    [Fact]
    public void Random_blocks_are_rejected_even_when_a_flip_passes_the_fcs()
    {
        var random = new Random(7);
        var accepted = 0;
        for (var trial = 0; trial < 300; trial++)
        {
            var block = new byte[120];
            random.NextBytes(block);
            if (FrameBitFixer.TryFix(block, AfskBitFixMode.SingleAndAdjacentPair) is not null)
                accepted++;
        }

        Assert.Equal(0, accepted);
    }

    [Fact]
    public void Plausibility_rejects_bad_callsigns()
    {
        Assert.True(FrameBitFixer.IsPlausibleUi(ModemTestSignals.UiFrame("ok")));

        var bad = ModemTestSignals.UiFrame("bad");
        bad[8] = (byte)('#' << 1);
        Assert.False(FrameBitFixer.IsPlausibleUi(bad));
    }

    [Fact]
    public void Soft_decision_pre_nrzi_repairs_single_noisy_tone_symbol()
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-soft pre-nrzi single");
        var bits = HdlcEncoder.EncodeBits([frame], preambleFlags: 1, tailFlags: 1);
        var tones = HdlcEncoder.ToTones(bits);
        // Opening flag is 8 bits (0..7); seed symbol is index 7, body is 8..(tones.Length - 9).
        var bodyLen = tones.Length - 16;
        var raw = new float[bodyLen + 1];
        for (var i = 0; i < raw.Length; i++)
            raw[i] = tones[7 + i] ? 1.0f : -1.0f;

        // Corrupt one tone symbol with low confidence (flips two adjacent NRZI bits and may disturb stuffing).
        raw[95] = raw[95] > 0 ? -0.04f : 0.04f;

        var repaired = FrameBitFixer.TryFixRawDemod(raw, AfskBitFixMode.SingleBit);

        Assert.Equal(frame, repaired);
    }

    [Fact]
    public void Soft_decision_pre_nrzi_repairs_two_weak_symbols_in_pair_mode()
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-soft pre-nrzi double");
        var bits = HdlcEncoder.EncodeBits([frame], preambleFlags: 1, tailFlags: 1);
        var tones = HdlcEncoder.ToTones(bits);
        var bodyLen = tones.Length - 16;
        var raw = new float[bodyLen + 1];
        for (var i = 0; i < raw.Length; i++)
            raw[i] = tones[7 + i] ? 1.0f : -1.0f;

        raw[60] = raw[60] > 0 ? -0.03f : 0.03f;
        raw[180] = raw[180] > 0 ? -0.05f : 0.05f;

        Assert.Null(FrameBitFixer.TryFixRawDemod(raw, AfskBitFixMode.SingleBit));
        Assert.Equal(frame, FrameBitFixer.TryFixRawDemod(raw, AfskBitFixMode.SingleAndAdjacentPair));
    }

    [Fact]
    public void Soft_decision_single_bit_repairs_one_tone_smeared_across_two_neighbouring_symbols()
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-smeared tone");
        var bits = HdlcEncoder.EncodeBits([frame], preambleFlags: 1, tailFlags: 1);
        var tones = HdlcEncoder.ToTones(bits);
        var bodyLen = tones.Length - 16;
        var raw = new float[bodyLen + 1];
        for (var i = 0; i < raw.Length; i++)
            raw[i] = tones[7 + i] ? 1.0f : -1.0f;

        // Two samples of one hit, with a healthy symbol between them. Far-apart pairs stay on pair mode.
        raw[90] = raw[90] > 0 ? -0.02f : 0.02f;
        raw[92] = raw[92] > 0 ? -0.04f : 0.04f;

        Assert.Equal(frame, FrameBitFixer.TryFixRawDemod(raw, AfskBitFixMode.SingleBit));
    }

    [Fact]
    public void Connected_mode_sabm_rr_and_i_frames_are_repaired_when_one_bit_flips()
    {
        var dest = new OscarWatch.Core.Terminal.Ax25Address("RS0ISS", 0);
        var src = new OscarWatch.Core.Terminal.Ax25Address("MM9SQL", 7);

        var sabm = new OscarWatch.Core.Terminal.Ax25Frame(dest, src, [], 0x2F, null, []).Encode();
        var rr = new OscarWatch.Core.Terminal.Ax25Frame(dest, src, [], 0x01, null, []).Encode();
        var info = new OscarWatch.Core.Terminal.Ax25Frame(dest, src, [], 0x00, 0xF0, "hello"u8.ToArray()).Encode();

        foreach (var frame in new[] { sabm, rr, info })
        {
            Assert.True(FrameBitFixer.IsPlausibleAx25(frame));
            Assert.False(FrameBitFixer.IsPlausibleUi(frame));

            var damaged = Fcs16.Append(frame);
            damaged[3] ^= 0x10;
            Assert.Equal(frame, FrameBitFixer.TryFix(damaged, AfskBitFixMode.SingleBit));
        }

        // S-frame with trailing junk byte must be rejected.
        var badRr = rr.Concat([(byte)0x42]).ToArray();
        Assert.False(FrameBitFixer.IsPlausibleAx25(badRr));
    }
}
