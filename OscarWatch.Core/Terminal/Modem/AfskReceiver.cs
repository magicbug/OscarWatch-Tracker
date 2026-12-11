namespace OscarWatch.Core.Terminal.Modem;

/// <summary>A decoded AX.25 frame (no FCS) and where it came from.</summary>
public sealed record AfskDecodedFrame(
    byte[] Ax25,
    long EndSample,
    string DecoderName,
    int Quality,
    bool Fixed)
{
    /// <summary>Seconds of input (at the demodulator rate) before the closing flag.</summary>
    public double EndSeconds => EndSample / (double)AfskDemodulator.SampleRate;
}

/// <summary>
/// Complete 1200 baud AFSK receiver: resample to 12 kHz, run the decoder bank, check the FCS, merge the
/// same frame decoded by several paths, and repair a frame no path decoded cleanly when bit fixing is on.
/// <see cref="AfskDecodedFrame.Quality"/> is the percentage of centre-bank paths that decoded the frame cleanly.
/// Not thread safe; feed it from one thread.
/// </summary>
public sealed class AfskReceiver
{
    /// <summary>Candidates closing within this many samples (20 ms) are the same transmission.</summary>
    private const int ClusterSamples = 240;

    /// <summary>The same frame again within one second is a duplicate from another path, not a repeat.</summary>
    private const int DuplicateSamples = AfskDemodulator.SampleRate;

    private const int DcdHoldSamples = AfskDemodulator.SampleRate / 10;
    private const int MaxFixAttemptsPerCluster = 12;

    private readonly PolyphaseResampler _resampler;
    private readonly AfskSlicerBank _bank;
    private readonly List<float> _resampled = new(4096);
    private readonly List<AfskCandidate> _candidates = new();
    private readonly List<(ulong Hash, long Sample)> _recent = new();
    private readonly int[] _pathCounts;
    private long _lastDcdSample = long.MinValue / 2;
    private long _lastEnergyDcdSample = long.MinValue / 2;
    private float _peak;
    private bool _blanked;

    public AfskReceiver(
        int inputSampleRate,
        AfskBitFixMode bitFix = AfskBitFixMode.SingleBit,
        bool frequencyOffsetDecoders = true,
        AfskFrequencyOffsetPreset offsetPreset = AfskFrequencyOffsetPreset.SatelliteFm)
    {
        InputSampleRate = inputSampleRate;
        _resampler = new PolyphaseResampler(inputSampleRate, AfskDemodulator.SampleRate);
        BitFix = bitFix;
        FrequencyOffsetDecoders = frequencyOffsetDecoders;
        OffsetPreset = offsetPreset;
        _bank = new AfskSlicerBank(frequencyOffsetDecoders, offsetPreset);
        _pathCounts = new int[_bank.PathCount];
    }

    public int InputSampleRate { get; }
    public AfskBitFixMode BitFix { get; set; }
    public bool Fx25Rx
    {
        get => _bank.Fx25Rx;
        set => _bank.Fx25Rx = value;
    }
    public bool FrequencyOffsetDecoders { get; }
    public AfskFrequencyOffsetPreset OffsetPreset { get; }

    public int PathCount => _bank.PathCount;
    public string PathName(int path) => _bank.PathName(path);

    /// <summary>Frames each path was first or joint decoder of.</summary>
    public int PathDecodeCount(int path) => _pathCounts[path];

    public int FrameCount { get; private set; }
    public int FixedCount { get; private set; }

    /// <summary>Samples at 12 kHz since construction.</summary>
    public long Sample => _bank.Sample;

    /// <summary>HDLC flag-based data carrier detect, held for 100 ms after the last path dropped it.</summary>
    public bool FlagDcd => _bank.Sample - _lastDcdSample <= DcdHoldSamples;

    /// <summary>Tone-dominance carrier detect, held for 100 ms after tone dominance drops.</summary>
    public bool EnergyDcd => _bank.Sample - _lastEnergyDcdSample <= DcdHoldSamples;

    /// <summary>
    /// Combined DCD for diagnostics: HDLC flags or tone-dominance carrier, held for 100 ms.
    /// Channel-access CSMA must use <see cref="EnergyDcd"/> only; FlagDcd false-triggers on open squelch.
    /// </summary>
    public bool Dcd => FlagDcd || EnergyDcd;

    /// <summary>Recent input peak (0 to 1), falling slowly.</summary>
    public float InputPeak => _peak;

    /// <summary>While true the input is counted but not decoded (half duplex, while the transmitter is keyed).</summary>
    public bool Blanked
    {
        get => _blanked;
        set
        {
            if (_blanked == value)
                return;
            _blanked = value;
            if (!value)
                _bank.Reset();
        }
    }

    /// <summary>Clears demodulator, clock and HDLC state; counters are kept.</summary>
    public void Reset()
    {
        _resampler.Reset();
        _bank.Reset();
        _candidates.Clear();
    }

    public void Process(ReadOnlySpan<float> input, List<AfskDecodedFrame> output)
    {
        var peak = _peak;
        foreach (var s in input)
        {
            var a = Math.Abs(s);
            peak = a > peak ? a : peak * 0.99995f;
        }

        _peak = peak;

        _resampled.Clear();
        _resampler.Process(input, _resampled);
        if (_blanked)
        {
            _bank.Skip(_resampled.Count);
        }
        else
        {
            foreach (var s in _resampled)
            {
                _bank.Process(s, _candidates);
                if (_bank.Dcd)
                    _lastDcdSample = _bank.Sample;
                if (_bank.EnergyDcd)
                    _lastEnergyDcdSample = _bank.Sample;
            }
        }

        Resolve(output, flush: false);
    }

    /// <summary>Emits anything still waiting for other paths (end of a file).</summary>
    public void Flush(List<AfskDecodedFrame> output) => Resolve(output, flush: true);

    /// <summary>Decodes a whole buffer, for recordings and tests.</summary>
    public static List<AfskDecodedFrame> DecodeAll(
        ReadOnlySpan<float> samples,
        int sampleRate,
        AfskBitFixMode bitFix = AfskBitFixMode.SingleBit,
        bool frequencyOffsetDecoders = true,
        AfskFrequencyOffsetPreset offsetPreset = AfskFrequencyOffsetPreset.SatelliteFm)
    {
        var receiver = new AfskReceiver(sampleRate, bitFix, frequencyOffsetDecoders, offsetPreset);
        var frames = new List<AfskDecodedFrame>();
        const int block = 4096;
        for (var i = 0; i < samples.Length; i += block)
            receiver.Process(samples.Slice(i, Math.Min(block, samples.Length - i)), frames);

        // Push the tail through the filters before flushing.
        receiver.Process(new float[sampleRate / 10], frames);
        receiver.Flush(frames);
        return frames;
    }

    private void Resolve(List<AfskDecodedFrame> output, bool flush)
    {
        var now = _bank.Sample;
        _recent.RemoveAll(r => now - r.Sample > DuplicateSamples);

        while (_candidates.Count > 0)
        {
            var first = _candidates[0].Sample;
            if (!flush && now - first <= ClusterSamples * 2)
                break;

            var end = 0;
            while (end < _candidates.Count && _candidates[end].Sample - first <= ClusterSamples)
                end++;

            ResolveCluster(_candidates.GetRange(0, end), output);
            _candidates.RemoveRange(0, end);
        }
    }

    private void ResolveCluster(List<AfskCandidate> cluster, List<AfskDecodedFrame> output)
    {
        var good = new List<(ulong Hash, byte[] Ax25, long Sample, List<int> Paths, bool AnyFx25)>();
        foreach (var c in cluster)
        {
            if (c.FrameWithFcs is null || !Fcs16.Check(c.FrameWithFcs))
                continue;
            var ax25 = c.FrameWithFcs.AsSpan(0, c.FrameWithFcs.Length - 2);
            if (!Ax25Frame.TryParse(ax25, out _))
                continue;

            var hash = Hash(ax25);
            var existing = good.FindIndex(g => g.Hash == hash);
            if (existing >= 0)
            {
                var item = good[existing];
                if (!item.Paths.Contains(c.Path))
                    item.Paths.Add(c.Path);
                if (c.IsFx25 && !item.AnyFx25)
                    good[existing] = (item.Hash, item.Ax25, item.Sample, item.Paths, true);
            }
            else
            {
                good.Add((hash, ax25.ToArray(), c.Sample, [c.Path], c.IsFx25));
            }
        }

        if (good.Count > 0)
        {
            foreach (var g in good)
            {
                if (IsRecent(g.Hash))
                    continue;
                _recent.Add((g.Hash, g.Sample));
                foreach (var p in g.Paths)
                    _pathCounts[p]++;
                FrameCount++;
                var centrePaths = g.Paths.Count(p => _bank.IsCentreFrequency(p));
                var quality = centrePaths > 0
                    ? (int)Math.Round(100.0 * centrePaths / _bank.QualityPathCount)
                    : (int)Math.Round(100.0 * g.Paths.Count / 3.0);
                quality = Math.Min(100, quality);
                var name = g.AnyFx25 && g.Paths.Count == 1
                    ? "FX25 " + _bank.PathName(g.Paths[0])
                    : _bank.PathName(g.Paths[0]);
                output.Add(new AfskDecodedFrame(g.Ax25, g.Sample, name, quality, Fixed: false));
            }

            return;
        }

        if (TryCombineSoftPaths(cluster, out var combinedAx25, out var combinedFixed, out var combinedSample))
        {
            var hash = Hash(combinedAx25!);
            if (IsRecent(hash))
                return;
            _recent.Add((hash, combinedSample));
            FrameCount++;
            if (combinedFixed)
                FixedCount++;
            output.Add(new AfskDecodedFrame(
                combinedAx25!,
                combinedSample,
                combinedFixed ? "combined fixed" : "combined",
                combinedFixed ? 0 : 10,
                Fixed: combinedFixed));
            return;
        }

        if (TryRecoverCorruptedFlag(cluster, out var flagAx25, out var flagFixed, out var flagSample, out var flagPath))
        {
            var hash = Hash(flagAx25!);
            if (IsRecent(hash))
                return;
            _recent.Add((hash, flagSample));
            if (flagPath >= 0)
                _pathCounts[flagPath]++;
            FrameCount++;
            if (flagFixed)
                FixedCount++;
            var name = flagPath >= 0 ? _bank.PathName(flagPath) : "combined";
            output.Add(new AfskDecodedFrame(
                flagAx25!,
                flagSample,
                flagFixed ? name + " fixed" : name,
                flagFixed ? 0 : 10,
                Fixed: flagFixed));
            return;
        }

        if (BitFix == AfskBitFixMode.Off)
            return;

        // Rank distinct byte-aligned candidate frames by how many paths agreed on them (tie-breaking toward
        // centre-bank paths) so the highest-confidence near-miss is always attempted first.
        var ranked = new List<(ulong Hash, AfskCandidate Representative, int Votes, bool HasCentre)>();
        var rawOnly = new List<AfskCandidate>();
        foreach (var c in cluster)
        {
            if (c.FrameWithFcs is null)
            {
                if (c.RawDemod is not null)
                    rawOnly.Add(c);
                continue;
            }

            var h = Hash(c.FrameWithFcs);
            var isCentre = _bank.IsCentreFrequency(c.Path);
            var existing = ranked.FindIndex(r => r.Hash == h);
            if (existing >= 0)
            {
                var item = ranked[existing];
                var rep = item.Representative.RawDemod is null && c.RawDemod is not null ? c : item.Representative;
                ranked[existing] = (item.Hash, rep, item.Votes + 1, item.HasCentre || isCentre);
            }
            else
            {
                ranked.Add((h, c, 1, isCentre));
            }
        }

        ranked.Sort((a, b) =>
        {
            var byVotes = b.Votes.CompareTo(a.Votes);
            if (byVotes != 0)
                return byVotes;
            return b.HasCentre.CompareTo(a.HasCentre);
        });

        var attempts = Math.Min(ranked.Count, MaxFixAttemptsPerCluster);
        for (var i = 0; i < attempts; i++)
        {
            var c = ranked[i].Representative;
            var repaired = (c.RawDemod is not null ? FrameBitFixer.TryFixRawDemod(c.RawDemod, BitFix) : null)
                           ?? FrameBitFixer.TryFix(c.FrameWithFcs!, BitFix);
            if (repaired is null)
                continue;

            var hash = Hash(repaired);
            if (IsRecent(hash))
                return;
            _recent.Add((hash, c.Sample));
            _pathCounts[c.Path]++;
            FrameCount++;
            FixedCount++;
            output.Add(new AfskDecodedFrame(repaired, c.Sample, _bank.PathName(c.Path) + " fixed", 0, Fixed: true));
            return;
        }

        // Also attempt soft-decision pre-NRZI repair on candidates whose bit stuffing was disturbed by a single noisy symbol.
        var rawAttempts = Math.Min(rawOnly.Count, MaxFixAttemptsPerCluster);
        for (var i = 0; i < rawAttempts; i++)
        {
            var c = rawOnly[i];
            if (FrameBitFixer.TryFixRawDemod(c.RawDemod!, BitFix) is not { } repaired)
                continue;

            var hash = Hash(repaired);
            if (IsRecent(hash))
                return;
            _recent.Add((hash, c.Sample));
            _pathCounts[c.Path]++;
            FrameCount++;
            FixedCount++;
            output.Add(new AfskDecodedFrame(repaired, c.Sample, _bank.PathName(c.Path) + " fixed", 0, Fixed: true));
            return;
        }
    }

    /// <summary>
    /// Recovers frames whose opening or closing <c>0x7E</c> flag had a single corrupted tone symbol,
    /// leaving an extra 8-symbol near-flag at the front or back of <see cref="AfskCandidate.RawDemod"/>
    /// (or recovered before an abort). Tries clean zero-flip decoding first, then soft-decision repair
    /// when bit fixing is enabled.
    /// </summary>
    private bool TryRecoverCorruptedFlag(
        List<AfskCandidate> cluster,
        out byte[]? ax25,
        out bool fixedFrame,
        out long sample,
        out int path)
    {
        ax25 = null;
        fixedFrame = false;
        sample = 0;
        path = -1;

        var trimmed = new List<(ReadOnlyMemory<float> Slice, long Sample, int Path)>();
        foreach (var c in cluster)
        {
            if (c.RawDemod is not { Length: >= HdlcDecoder.MinFrameBytes * 8 + 1 } raw)
                continue;

            // Abort-extracted candidates may already be trimmed to a clean body with zero flips.
            if (c.FrameWithFcs is null && FrameBitFixer.TryDecodeRawDemod(raw) is { } cleanAbort)
            {
                ax25 = cleanAbort;
                sample = c.Sample;
                path = c.Path;
                return true;
            }

            if (raw.Length < HdlcDecoder.MinFrameBytes * 8 + 9)
                continue;

            var trimStart = FrameBitFixer.IsNearFlag(raw, 1);
            var trimEnd = FrameBitFixer.IsNearFlag(raw, raw.Length - 8);

            if (trimStart)
            {
                var slice = raw.AsMemory(8);
                if (FrameBitFixer.TryDecodeRawDemod(slice.Span) is { } clean)
                {
                    ax25 = clean;
                    sample = c.Sample;
                    path = c.Path;
                    return true;
                }

                trimmed.Add((slice, c.Sample, c.Path));
            }

            if (trimEnd)
            {
                var slice = raw.AsMemory(0, raw.Length - 8);
                if (FrameBitFixer.TryDecodeRawDemod(slice.Span) is { } clean)
                {
                    ax25 = clean;
                    sample = c.Sample;
                    path = c.Path;
                    return true;
                }

                trimmed.Add((slice, c.Sample, c.Path));
            }

            if (trimStart && trimEnd && raw.Length >= HdlcDecoder.MinFrameBytes * 8 + 17)
            {
                var slice = raw.AsMemory(8, raw.Length - 16);
                if (FrameBitFixer.TryDecodeRawDemod(slice.Span) is { } clean)
                {
                    ax25 = clean;
                    sample = c.Sample;
                    path = c.Path;
                    return true;
                }

                trimmed.Add((slice, c.Sample, c.Path));
            }
        }

        if (BitFix == AfskBitFixMode.Off || trimmed.Count == 0)
            return false;

        var limit = Math.Min(trimmed.Count, MaxFixAttemptsPerCluster);
        for (var i = 0; i < limit; i++)
        {
            var t = trimmed[i];
            if (FrameBitFixer.TryFixRawDemod(t.Slice.Span, BitFix) is { } repaired)
            {
                ax25 = repaired;
                fixedFrame = true;
                sample = t.Sample;
                path = t.Path;
                return true;
            }
        }

        return false;
    }

    private bool TryCombineSoftPaths(
        List<AfskCandidate> cluster,
        out byte[]? ax25,
        out bool fixedFrame,
        out long sample)
    {
        ax25 = null;
        fixedFrame = false;
        sample = 0;

        var byLength = new Dictionary<int, List<AfskCandidate>>();
        foreach (var c in cluster)
        {
            if (c.RawDemod is not { Length: >= HdlcDecoder.MinFrameBytes * 8 + 1 } raw)
                continue;
            if (!byLength.TryGetValue(raw.Length, out var list))
            {
                list = [];
                byLength[raw.Length] = list;
            }

            list.Add(c);
        }

        if (byLength.Count == 0)
            return false;

        var groups = byLength.Values
            .Where(g => g.Count >= 2)
            .OrderByDescending(g => g.Count)
            .Take(4)
            .ToList();

        foreach (var group in groups)
        {
            var combined = CombineNormalised(group);
            if (combined is null)
                continue;

            if (FrameBitFixer.TryDecodeRawDemod(combined) is { } clean)
            {
                ax25 = clean;
                fixedFrame = false;
                sample = group[0].Sample;
                return true;
            }
        }

        if (BitFix == AfskBitFixMode.Off)
            return false;

        foreach (var group in groups)
        {
            var combined = CombineNormalised(group);
            if (combined is null)
                continue;

            if (FrameBitFixer.TryFixCombinedRawDemod(combined, BitFix, group.Count) is { } repaired)
            {
                ax25 = repaired;
                fixedFrame = true;
                sample = group[0].Sample;
                return true;
            }
        }

        return false;
    }

    private static float[]? CombineNormalised(List<AfskCandidate> group)
    {
        var length = group[0].RawDemod!.Length;
        var sum = new float[length];
        var mags = new float[length];
        var used = 0;

        foreach (var c in group)
        {
            var raw = c.RawDemod!;
            for (var i = 0; i < length; i++)
                mags[i] = MathF.Abs(raw[i]);
            Array.Sort(mags);
            var median = mags[length / 2];
            if (median <= 1e-6f)
                continue;

            var scale = 1f / median;
            if (used > 0)
            {
                var dot = 0f;
                for (var i = 0; i < length; i++)
                    dot += sum[i] * raw[i];
                if (dot < 0)
                    scale = -scale;
            }

            for (var i = 0; i < length; i++)
                sum[i] += raw[i] * scale;
            used++;
        }

        return used >= 2 ? sum : null;
    }

    private bool IsRecent(ulong hash)
    {
        foreach (var r in _recent)
        {
            if (r.Hash == hash)
                return true;
        }

        return false;
    }

    private static ulong Hash(ReadOnlySpan<byte> data)
    {
        var h = 14695981039346656037UL;
        foreach (var b in data)
        {
            h ^= b;
            h *= 1099511628211UL;
        }

        return h ^ (ulong)data.Length;
    }
}
