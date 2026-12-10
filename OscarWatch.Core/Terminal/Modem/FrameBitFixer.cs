namespace OscarWatch.Core.Terminal.Modem;

/// <summary>How hard the receiver tries to repair a frame that failed its FCS.</summary>
public enum AfskBitFixMode
{
    Off,
    SingleBit,
    SingleAndAdjacentPair
}

/// <summary>
/// Repairs frames with one flipped bit (or two adjacent bits) by trial. A repaired frame is only
/// accepted when it is a plausible UI frame, because with hundreds of trials a random block can pass
/// the 16-bit FCS by chance.
/// </summary>
public static class FrameBitFixer
{
    /// <summary>Returns the repaired frame without its FCS, or null.</summary>
    public static byte[]? TryFix(ReadOnlySpan<byte> frameWithFcs, AfskBitFixMode mode)
    {
        if (mode == AfskBitFixMode.Off || frameWithFcs.Length < HdlcDecoder.MinFrameBytes)
            return null;

        var work = frameWithFcs.ToArray();
        var bits = work.Length * 8;
        for (var i = 0; i < bits; i++)
        {
            Flip(work, i);
            if (Accept(work) is { } fixedSingle)
                return fixedSingle;

            if (mode == AfskBitFixMode.SingleAndAdjacentPair && i + 1 < bits)
            {
                Flip(work, i + 1);
                if (Accept(work) is { } fixedPair)
                    return fixedPair;
                Flip(work, i + 1);
            }

            Flip(work, i);
        }

        return null;
    }

/// <summary>How far apart two samples of one smeared noisy tone may sit and still count as one impairment.</summary>
private const int SmearedToneSpan = 3;

/// <summary>A symbol this far below the frame's median confidence is treated as undecided.</summary>
private const float UndecidedConfidenceFraction = 0.50f;

private const int SmearedPairCandidateLimit = 8;

/// <summary>
/// Soft-decision pre-NRZI symbol repair. <paramref name="rawDemod"/> starts with the last symbol of the
/// opening flag (index 0, seeding NRZI) followed by the raw body symbols before the closing flag.
/// Flips the lowest-confidence tone symbol(s) before NRZI decoding and HDLC unstuffing, so a single noisy
/// tone (which corrupts two adjacent NRZI bits and can disturb bit stuffing) is repaired cleanly.
/// Single-bit mode also flips two neighbouring symbols when both sit well below the eye opening: one noisy
/// tone smeared by resampling. Separated weak symbols stay on the adjacent-pair setting.
/// </summary>
    public static byte[]? TryFixRawDemod(ReadOnlySpan<float> rawDemod, AfskBitFixMode mode)
    {
        if (mode == AfskBitFixMode.Off || rawDemod.Length < HdlcDecoder.MinFrameBytes * 8 + 1)
            return null;

        var bodyCount = rawDemod.Length - 1;
        var indices = new int[bodyCount];
        var confidences = new float[bodyCount];
        for (var i = 0; i < bodyCount; i++)
        {
            indices[i] = i + 1;
            confidences[i] = MathF.Abs(rawDemod[i + 1]);
        }

        // Sort body symbol positions by |demod| ascending (lowest-confidence symbols first).
        Array.Sort(confidences, indices);

        var tones = new bool[rawDemod.Length];
        for (var i = 0; i < rawDemod.Length; i++)
            tones[i] = rawDemod[i] > 0;

        var work = new byte[HdlcDecoder.MaxFrameBytes + 2];

        // Single pre-NRZI symbol flip: try up to the 64 weakest symbols.
        var singleLimit = Math.Min(bodyCount, 64);
        for (var k = 0; k < singleLimit; k++)
        {
            var idx = indices[k];
            tones[idx] = !tones[idx];
            if (TryUnstuffAndAccept(tones, work) is { } fixedSingle)
                return fixedSingle;
            tones[idx] = !tones[idx];
        }

        if (mode == AfskBitFixMode.SingleBit
            && TrySmearedTonePair(tones, indices, confidences, work) is { } smeared)
            return smeared;

        // Double pre-NRZI symbol flip in SingleAndAdjacentPair mode: try pairs among the 14 weakest symbols.
        if (mode == AfskBitFixMode.SingleAndAdjacentPair)
        {
            if (TryWeakPair(tones, indices, Math.Min(bodyCount, 14), work) is { } fixedDouble)
                return fixedDouble;
        }

        return null;
    }

    /// <summary>
    /// Soft-decision repair for a cross-path diversity-combined symbol stream. Because multiple independent
    /// demodulator paths agreed on the frame length and averaged out uncorrelated noise, the weakest-symbol
    /// ranking is sharp enough to safely test pairs among the 6 weakest symbols (15 trials) even in SingleBit mode.
    /// </summary>
    internal static byte[]? TryFixCombinedRawDemod(ReadOnlySpan<float> rawDemod, AfskBitFixMode mode, int pathCount)
    {
        if (TryFixRawDemod(rawDemod, mode) is { } repaired)
            return repaired;

        if (mode != AfskBitFixMode.SingleBit || pathCount < 3 || rawDemod.Length < HdlcDecoder.MinFrameBytes * 8 + 1)
            return null;

        var bodyCount = rawDemod.Length - 1;
        var indices = new int[bodyCount];
        var confidences = new float[bodyCount];
        for (var i = 0; i < bodyCount; i++)
        {
            indices[i] = i + 1;
            confidences[i] = MathF.Abs(rawDemod[i + 1]);
        }

        Array.Sort(confidences, indices);
        var tones = new bool[rawDemod.Length];
        for (var i = 0; i < rawDemod.Length; i++)
            tones[i] = rawDemod[i] > 0;

        var work = new byte[HdlcDecoder.MaxFrameBytes + 2];
        return TryWeakPair(tones, indices, Math.Min(bodyCount, 6), work);
    }

    private static byte[]? TryWeakPair(bool[] tones, int[] indices, int pairLimit, byte[] work)
    {
        for (var a = 0; a < pairLimit; a++)
        {
            var ia = indices[a];
            tones[ia] = !tones[ia];
            for (var b = a + 1; b < pairLimit; b++)
            {
                var ib = indices[b];
                tones[ib] = !tones[ib];
                if (TryUnstuffAndAccept(tones, work) is { } fixedDouble)
                    return fixedDouble;
                tones[ib] = !tones[ib];
            }

            tones[ia] = !tones[ia];
        }

        return null;
    }

    /// <summary>
    /// Flips two undecided symbols that are close enough to be one smeared tone. Far-apart pairs are left
    /// for <see cref="AfskBitFixMode.SingleAndAdjacentPair"/>.
    /// </summary>
    private static byte[]? TrySmearedTonePair(bool[] tones, int[] indices, float[] confidences, byte[] work)
    {
        var bodyCount = confidences.Length;
        if (bodyCount < 2)
            return null;

        var median = confidences[bodyCount / 2];
        if (median <= 1e-6f)
            return null;

        var gate = median * UndecidedConfidenceFraction;
        Span<int> weak = stackalloc int[SmearedPairCandidateLimit];
        var count = 0;
        for (var k = 0; k < bodyCount && count < SmearedPairCandidateLimit; k++)
        {
            if (confidences[k] > gate)
                break;
            weak[count++] = indices[k];
        }

        if (count < 2)
            return null;

        for (var a = 0; a < count; a++)
        {
            var ia = weak[a];
            tones[ia] = !tones[ia];
            for (var b = a + 1; b < count; b++)
            {
                var ib = weak[b];
                if (Math.Abs(ia - ib) > SmearedToneSpan)
                    continue;
                tones[ib] = !tones[ib];
                if (TryUnstuffAndAccept(tones, work) is { } repaired)
                    return repaired;
                tones[ib] = !tones[ib];
            }

            tones[ia] = !tones[ia];
        }

        return null;
    }

    /// <summary>
    /// Soft-decision G3RUH repair. <paramref name="scrambledSoft"/> starts with the last scrambled symbol of
    /// the opening flag (index 0, seeding NRZI after descramble) followed by the body scrambled symbols.
    /// Flips the weakest scrambled symbols so the self-synchronising descrambler regenerates the triple
    /// error pattern, then NRZI-decodes and unstuffs.
    /// </summary>
    public static byte[]? TryFixG3ruhScrambled(
        ReadOnlySpan<float> scrambledSoft,
        uint scramblerStateBeforeFirst,
        AfskBitFixMode mode)
    {
        if (mode == AfskBitFixMode.Off || scrambledSoft.Length < HdlcDecoder.MinFrameBytes * 8 + 1)
            return null;

        var bodyCount = scrambledSoft.Length - 1;
        var indices = new int[bodyCount];
        var confidences = new float[bodyCount];
        for (var i = 0; i < bodyCount; i++)
        {
            indices[i] = i + 1;
            confidences[i] = MathF.Abs(scrambledSoft[i + 1]);
        }

        Array.Sort(confidences, indices);

        var hard = new bool[scrambledSoft.Length];
        for (var i = 0; i < scrambledSoft.Length; i++)
            hard[i] = scrambledSoft[i] >= 0;

        var work = new byte[HdlcDecoder.MaxFrameBytes + 2];

        var singleLimit = Math.Min(bodyCount, 64);
        for (var k = 0; k < singleLimit; k++)
        {
            var idx = indices[k];
            hard[idx] = !hard[idx];
            if (TryDescrambleNrziUnstuff(hard, scramblerStateBeforeFirst, work) is { } fixedSingle)
                return fixedSingle;
            hard[idx] = !hard[idx];
        }

        if (mode == AfskBitFixMode.SingleAndAdjacentPair)
        {
            var pairLimit = Math.Min(bodyCount, 14);
            for (var a = 0; a < pairLimit; a++)
            {
                var ia = indices[a];
                hard[ia] = !hard[ia];
                for (var b = a + 1; b < pairLimit; b++)
                {
                    var ib = indices[b];
                    hard[ib] = !hard[ib];
                    if (TryDescrambleNrziUnstuff(hard, scramblerStateBeforeFirst, work) is { } fixedDouble)
                        return fixedDouble;
                    hard[ib] = !hard[ib];
                }

                hard[ia] = !hard[ia];
            }
        }

        return null;
    }

    private static byte[]? TryDescrambleNrziUnstuff(bool[] scrambled, uint lfsrState, byte[] work)
    {
        var scrambler = new G3ruhScrambler { State = lfsrState };
        var nrziLevels = new bool[scrambled.Length];
        for (var i = 0; i < scrambled.Length; i++)
            nrziLevels[i] = scrambler.DescrambleBit(scrambled[i]);

        return TryUnstuffAndAccept(nrziLevels, work);
    }

    /// <summary>
    /// True when the 8 pre-NRZI symbols starting at <paramref name="start"/> (seeded by <c>raw[start - 1]</c>)
    /// match an HDLC flag (<c>0x7E</c>: seven inverted tones followed by the seed tone) with at most one
    /// corrupted tone symbol.
    /// </summary>
    internal static bool IsNearFlag(ReadOnlySpan<float> raw, int start)
    {
        if (start < 1 || start + 8 > raw.Length)
            return false;

        var seed = raw[start - 1] > 0;
        var mismatches = 0;
        for (var i = 0; i < 7; i++)
        {
            if ((raw[start + i] > 0) == seed && ++mismatches > 1)
                return false;
        }

        if ((raw[start + 7] > 0) != seed)
            mismatches++;

        return mismatches <= 1;
    }

    /// <summary>
    /// Decodes a pre-NRZI soft symbol stream with zero bit flips (used after cross-path diversity combining
    /// or corrupted-flag trimming). Requires a valid CRC-16 FCS and parseable AX.25 frame.
    /// </summary>
    internal static byte[]? TryDecodeRawDemod(ReadOnlySpan<float> rawDemod)
    {
        if (rawDemod.Length < HdlcDecoder.MinFrameBytes * 8 + 1)
            return null;

        var tones = new bool[rawDemod.Length];
        for (var i = 0; i < rawDemod.Length; i++)
            tones[i] = rawDemod[i] > 0;

        var work = new byte[HdlcDecoder.MaxFrameBytes + 2];
        return TryUnstuff(tones, work, requirePlausibleUi: false);
    }

    private static byte[]? TryUnstuffAndAccept(bool[] tones, byte[] work) =>
        TryUnstuff(tones, work, requirePlausibleUi: true);

    private static byte[]? TryUnstuff(bool[] tones, byte[] work, bool requirePlausibleUi)
    {
        var ones = 0;
        var bitCount = 0;
        var maxBits = HdlcDecoder.MaxFrameBytes * 8;
        var prevTone = tones[0];
        for (var i = 1; i < tones.Length; i++)
        {
            var tone = tones[i];
            var bit = tone == prevTone;
            prevTone = tone;

            if (bit)
            {
                if (++ones >= 6)
                    return null; // Unstuffed 6+ ones inside body means invalid flag/abort.
            }
            else
            {
                if (ones == 5)
                {
                    ones = 0;
                    continue; // Remove stuffed zero.
                }

                ones = 0;
            }

            if (bitCount >= maxBits)
                return null;

            var byteIndex = bitCount >> 3;
            if ((bitCount & 7) == 0)
                work[byteIndex] = 0;
            if (bit)
                work[byteIndex] |= (byte)(1 << (bitCount & 7));
            bitCount++;
        }

        if (bitCount == 0 || (bitCount & 7) != 0)
            return null;

        var bytes = bitCount >> 3;
        if (bytes < HdlcDecoder.MinFrameBytes || bytes > HdlcDecoder.MaxFrameBytes)
            return null;

        var span = work.AsSpan(0, bytes);
        if (!Fcs16.Check(span))
            return null;
        var frame = span[..^2];
        if (requirePlausibleUi)
            return IsPlausibleAx25(frame) ? frame.ToArray() : null;
        return Ax25Frame.TryParse(frame, out _) ? frame.ToArray() : null;
    }

    /// <summary>
    /// A UI frame whose every address is 1 to 6 letters or digits (space padded) and whose source
    /// looks like a real callsign.
    /// </summary>
    public static bool IsPlausibleUi(ReadOnlySpan<byte> ax25) =>
        IsPlausibleAx25(ax25, uiOnly: true);

    /// <summary>
    /// A plausible AX.25 frame (UI or connected-mode I, S, or U frame) whose every address is 1 to 6
    /// letters or digits (space padded), whose source looks like a real callsign, and whose control
    /// byte, PID, and length conform to AX.25 v2.2.
    /// </summary>
    public static bool IsPlausibleAx25(ReadOnlySpan<byte> ax25) =>
        IsPlausibleAx25(ax25, uiOnly: false);

    private static bool IsPlausibleAx25(ReadOnlySpan<byte> ax25, bool uiOnly)
    {
        if (!Ax25Frame.TryParse(ax25, out var frame) || frame is null)
            return false;

        if (uiOnly && !frame.IsUi)
            return false;

        var addressBytes = (2 + frame.Digipeaters.Count) * Ax25Address.EncodedLength;
        for (var a = 0; a < addressBytes; a += Ax25Address.EncodedLength)
        {
            var seenSpace = false;
            for (var i = 0; i < 6; i++)
            {
                var c = (char)(ax25[a + i] >> 1);
                if ((ax25[a + i] & 1) != 0)
                    return false;
                if (c == ' ')
                {
                    seenSpace = true;
                    continue;
                }

                if (seenSpace || c is not ((>= 'A' and <= 'Z') or (>= '0' and <= '9')))
                    return false;
            }
        }

        if (!TerminalText.LooksLikeCallsign(frame.Source.Callsign))
            return false;

        var ctrl = frame.Control;
        if ((ctrl & 0x01) == 0)
        {
            // I-frame: requires a recognised PID and non-empty info.
            return frame.Pid is byte pid && IsKnownPid(pid) && frame.Info.Length > 0;
        }

        if ((ctrl & 0x03) == 0x01)
        {
            // S-frame (RR, RNR, REJ, SREJ): no PID or info bytes.
            return (ctrl & 0x0F) is 0x01 or 0x05 or 0x09 or 0x0D
                   && ax25.Length == addressBytes + 1;
        }

        // U-frame (ignoring P/F bit 0x10).
        return (ctrl & 0xEF) switch
        {
            Ax25Frame.UiControl => frame.Pid is byte uiPid && IsKnownPid(uiPid),
            0x2F or 0x6F or 0x43 or 0x0F or 0x63 => ax25.Length == addressBytes + 1, // SABM, SABME, DISC, DM, UA
            0x87 or 0xAF or 0xE3 => true, // FRMR, XID, TEST
            _ => false
        };
    }

    private static bool IsKnownPid(byte pid) =>
        pid is Ax25Frame.NoLayer3Pid or 0xCC or 0xCD or 0xCF or 0x08 or 0x01;

    private static byte[]? Accept(byte[] work)
    {
        if (!Fcs16.Check(work))
            return null;
        var frame = work.AsSpan(0, work.Length - 2);
        return IsPlausibleAx25(frame) ? frame.ToArray() : null;
    }

    private static void Flip(byte[] data, int bit) => data[bit >> 3] ^= (byte)(1 << (bit & 7));
}
