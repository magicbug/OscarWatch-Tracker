namespace OscarWatch.Core.Terminal.Modem;

/// <summary>A candidate frame (FCS still attached) from one decoder path, with optional raw pre-NRZI demod samples.</summary>
public readonly record struct AfskCandidate(
    byte[]? FrameWithFcs,
    int Path,
    long Sample,
    float[]? RawDemod = null,
    bool IsFx25 = false);

/// <summary>
/// Parallel decoder paths over shared band-pass filtering and one or more tone-offset correlator banks.
/// Each path has its own decision, clock recovery and HDLC state.
/// </summary>
public sealed class AfskSlicerBank
{
    private const int CorrelatorA = 0;
    private const int CorrelatorB = 1;
    private const int CorrelatorC = 2;

    /// <summary>First-order pre-emphasis factor at 12 kHz (~+5 dB from 1200 to 2200 Hz, UZ7HO-style).</summary>
    private const float PreEmphasisAlpha = 0.92f;

    /// <summary>Tone-dominance DCD smoothing (~15 ms at 12 kHz) and hysteresis thresholds.</summary>
    private const float EnergyDcdAlpha = 0.006f;
    private const float EnergyDcdOnThreshold = 0.50f;
    private const float EnergyDcdOffThreshold = 0.38f;
    private const float EnergyDcdMinAmplitude = 1e-4f;

    private static readonly int[] BalancesADb = [-6, -4, -2, 0, 2, 4, 6, 8, 10, 12];
    private static readonly int[] BalancesBDb = [-3, 0, 3, 6];
    private static readonly int[] BalancesCDb = [-3, 0, 3, 6];

    /// <summary>Direwolf profile A slicers, geometric from −6 dB to +12 dB of space gain.</summary>
    private static readonly float[] RrcSpaceGains = BuildRrcGains();

    /// <summary>Direwolf profile B decision offsets. Positive demod is mark, so the offset is subtracted.</summary>
    private static readonly float[] PhaseThresholds = [-0.5f, -0.25f, 0f, 0.25f, 0.5f];

    private readonly AfskBandPassFilter _filter = new();
    private readonly ToneChannel[] _channels;
    private readonly ToneChannel _preEmphasis;
    private readonly Path[] _paths;
    private float _prevFiltered;
    private float _toneDominance;
    private bool _energyDcd;
    private long _sample;

    public AfskSlicerBank(
        bool frequencyOffsetDecoders = true,
        AfskFrequencyOffsetPreset offsetPreset = AfskFrequencyOffsetPreset.SatelliteFm)
    {
        var channels = new List<ToneChannel>();
        foreach (var offset in AfskFrequencyOffsetDecoders.AllOffsetsHz(frequencyOffsetDecoders, offsetPreset))
        {
            var tone = offset == 0
                ? new AfskToneDemodulator(
                    AfskFrequencyOffsetDecoders.MarkHz,
                    AfskFrequencyOffsetDecoders.SpaceHz,
                    [12, 10, 12],
                    [1600, 0, 950])
                : new AfskToneDemodulator(
                    AfskFrequencyOffsetDecoders.MarkHz + offset,
                    AfskFrequencyOffsetDecoders.SpaceHz + offset,
                    [12],
                    [1600]);
            var mark = AfskFrequencyOffsetDecoders.MarkHz + offset;
            var space = AfskFrequencyOffsetDecoders.SpaceHz + offset;
            channels.Add(new ToneChannel(offset, tone, new AfskDirewolfDemod(mark, space)));
        }

        _channels = channels.ToArray();
        _preEmphasis = new ToneChannel(
            0,
            new AfskToneDemodulator(AfskFrequencyOffsetDecoders.MarkHz, AfskFrequencyOffsetDecoders.SpaceHz, [10], [0]),
            new AfskDirewolfDemod(AfskFrequencyOffsetDecoders.MarkHz, AfskFrequencyOffsetDecoders.SpaceHz),
            isPreEmphasis: true);
        var paths = new List<Path>();
        foreach (var ch in _channels)
        {
            if (ch.OffsetHz == 0)
            {
                foreach (var db in BalancesADb)
                    paths.Add(new Path(ch, $"A{db:+0;-0;0}", PathKind.Balance, CorrelatorA, (float)Math.Pow(10, db / 20.0)));
                foreach (var db in BalancesBDb)
                    paths.Add(new Path(ch, $"B{db:+0;-0;0}", PathKind.Balance, CorrelatorB, (float)Math.Pow(10, db / 20.0)));
                foreach (var db in BalancesCDb)
                    paths.Add(new Path(ch, $"C{db:+0;-0;0}", PathKind.Balance, CorrelatorC, (float)Math.Pow(10, db / 20.0), lockedInertia: 0.85, searchingInertia: 0.55));
                paths.Add(new Path(ch, "AGC", PathKind.Agc, CorrelatorA, 1));
                paths.Add(new Path(ch, "D", PathKind.Discriminator, 0, 1));
            }
            else
            {
                var tag = $"F{ch.OffsetHz:+0;-0;0}";
                paths.Add(new Path(ch, $"{tag} A0", PathKind.Balance, CorrelatorA, 1));
                paths.Add(new Path(ch, $"{tag} A+6", PathKind.Balance, CorrelatorA, (float)Math.Pow(10, 6 / 20.0)));
                paths.Add(new Path(ch, $"{tag} AGC", PathKind.Agc, CorrelatorA, 1));
                paths.Add(new Path(ch, $"{tag} D", PathKind.Discriminator, 0, 1));
            }

            var prefix = ch.OffsetHz == 0 ? "" : $"F{ch.OffsetHz:+0;-0;0} ";
            foreach (var gain in RrcSpaceGains)
            {
                var db = 20 * Math.Log10(gain);
                paths.Add(new Path(ch, $"{prefix}R{db:+0;-0;0}", PathKind.Rrc, 0, gain));
            }

            paths.Add(new Path(ch, $"{prefix}RAGC", PathKind.RrcAgc, 0, 1f));

            foreach (var threshold in PhaseThresholds)
                paths.Add(new Path(ch, $"{prefix}P{threshold:+0.00;-0.00;0}", PathKind.Phase, 0, 1, threshold));

            if (ch.OffsetHz == 0)
            {
                // High-inertia DPLL companions on the primary matched-filter, RRC, and phase paths ride
                // through noisy bits at low Eb/N0 without chasing noise transitions.
                paths.Add(new Path(ch, "B0H", PathKind.Balance, CorrelatorB, 1f, lockedInertia: 0.88, searchingInertia: 0.65));
                paths.Add(new Path(ch, "R0H", PathKind.Rrc, 0, 1f, lockedInertia: 0.88, searchingInertia: 0.65));
                paths.Add(new Path(ch, "R+3H", PathKind.Rrc, 0, (float)Math.Pow(10, 3 / 20.0), lockedInertia: 0.88, searchingInertia: 0.65));
                paths.Add(new Path(ch, "RAGCH", PathKind.RrcAgc, 0, 1f, lockedInertia: 0.88, searchingInertia: 0.65));
                paths.Add(new Path(ch, "P0H", PathKind.Phase, 0, 1f, 0f, lockedInertia: 0.88, searchingInertia: 0.65));
            }
        }

        // UZ7HO-style pre-emphasised 0 Hz branch flattens steep receiver de-emphasis (speaker audio, WA8LMF Track 2).
        paths.Add(new Path(_preEmphasis, "PE B0", PathKind.Balance, 0, 1f));
        paths.Add(new Path(_preEmphasis, "PE B+3", PathKind.Balance, 0, (float)Math.Pow(10, 3 / 20.0)));
        paths.Add(new Path(_preEmphasis, "PE B+6", PathKind.Balance, 0, (float)Math.Pow(10, 6 / 20.0)));
        paths.Add(new Path(_preEmphasis, "PE AGC", PathKind.Agc, 0, 1f));
        paths.Add(new Path(_preEmphasis, "PE D", PathKind.Discriminator, 0, 1f));
        paths.Add(new Path(_preEmphasis, "PE R0", PathKind.Rrc, 0, 1f));
        paths.Add(new Path(_preEmphasis, "PE R+3", PathKind.Rrc, 0, (float)Math.Pow(10, 3 / 20.0)));
        paths.Add(new Path(_preEmphasis, "PE R+6", PathKind.Rrc, 0, (float)Math.Pow(10, 6 / 20.0)));
        paths.Add(new Path(_preEmphasis, "PE RAGC", PathKind.RrcAgc, 0, 1f));
        paths.Add(new Path(_preEmphasis, "PE P0", PathKind.Phase, 0, 1f, 0f));

        _paths = paths.ToArray();
        // Extreme positive/negative twist slicers are mutually exclusive on any single frame, so a clean
        // flat signal decodes on most of the primary (non-pre-emphasised) 0 Hz paths.
        QualityPathCount = Math.Max(1, paths.Count(p => p.Channel.OffsetHz == 0 && !p.Channel.IsPreEmphasis) - 6);
    }

    private static float[] BuildRrcGains()
    {
        const int count = 9;
        var gains = new float[count];
        gains[0] = 0.5f;
        var step = Math.Pow(4.0 / 0.5, 1.0 / (count - 1));
        for (var i = 1; i < count; i++)
            gains[i] = (float)(gains[i - 1] * step);
        return gains;
    }

    /// <summary>
    /// Reference denominator for centre-bank quality percentage, counting the centre correlator,
    /// root-raised-cosine, and phase paths minus the mutually exclusive extreme-twist slicers.
    /// </summary>
    public int QualityPathCount { get; }

    /// <summary>True for every slicer whose tones are the nominal pair, including root-raised-cosine and phase paths.</summary>
    public bool IsCentreFrequency(int path) => _paths[path].Channel.OffsetHz == 0;

    public bool Fx25Rx { get; set; } = true;

    public int PathCount => _paths.Length;

    public string PathName(int path) => _paths[path].Name;

    /// <summary>True while any path holds HDLC flag DCD.</summary>
    public bool Dcd
    {
        get
        {
            foreach (var p in _paths)
            {
                if (p.Hdlc.Dcd)
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Tone-dominance carrier detect: true when one AFSK tone consistently dominates the other
    /// (scale-independent, stays false on stationary open-squelch white noise).
    /// </summary>
    public bool EnergyDcd => _energyDcd;

    /// <summary>Samples processed at 12 kHz since construction (not cleared by <see cref="Reset"/>).</summary>
    public long Sample => _sample;

    public float Filtered => _filter.Last;

    public void Reset()
    {
        _filter.Reset();
        _prevFiltered = 0;
        _toneDominance = 0;
        _energyDcd = false;
        foreach (var ch in _channels)
        {
            ch.Tone.Reset();
            ch.Direwolf.Reset();
        }
        _preEmphasis.Tone.Reset();
        _preEmphasis.Direwolf.Reset();
        foreach (var p in _paths)
        {
            p.Clock.Reset();
            p.Hdlc.Reset();
            p.Fx25?.Reset();
        }
    }

    /// <summary>Counts a sample without decoding it (receive blanked while transmitting).</summary>
    public void Skip(int samples) => _sample += samples;

    public void Process(float sample, List<AfskCandidate> output)
    {
        var x = _filter.Process(sample);
        var pe = x - PreEmphasisAlpha * _prevFiltered;
        _prevFiltered = x;
        foreach (var ch in _channels)
        {
            ch.Tone.ProcessFiltered(x);
            ch.Direwolf.Process(ch.OffsetHz == 0 ? x : sample);
        }

        _preEmphasis.Tone.ProcessFiltered(pe);
        _preEmphasis.Direwolf.Process(pe);

        // Update tone-dominance carrier detect from the 0 Hz RRC envelope (flat + pre-emphasised).
        var dw = _channels[0].Direwolf;
        var sum = dw.Mark + dw.Space;
        var dom = sum > EnergyDcdMinAmplitude ? MathF.Abs(dw.Mark - dw.Space) / sum : 0f;
        var peDw = _preEmphasis.Direwolf;
        var peSum = peDw.Mark + peDw.Space;
        if (peSum > EnergyDcdMinAmplitude)
            dom = MathF.Max(dom, MathF.Abs(peDw.Mark - peDw.Space) / peSum);
        _toneDominance += EnergyDcdAlpha * (dom - _toneDominance);
        if (!_energyDcd && _toneDominance >= EnergyDcdOnThreshold)
            _energyDcd = true;
        else if (_energyDcd && _toneDominance <= EnergyDcdOffThreshold)
            _energyDcd = false;

        _sample++;
        for (var i = 0; i < _paths.Length; i++)
        {
            var p = _paths[i];
            var tone = p.Channel.Tone;
            var demod = p.Kind switch
            {
                PathKind.Balance => tone.MarkAmplitude(p.Correlator) - tone.SpaceAmplitude(p.Correlator) * p.SpaceGain,
                PathKind.Agc => tone.AgcOutput(p.Correlator),
                PathKind.Rrc => p.Channel.Direwolf.Mark - p.Channel.Direwolf.Space * p.SpaceGain,
                PathKind.RrcAgc => p.Channel.Direwolf.RrcAgc,
                PathKind.Phase => p.Channel.Direwolf.PhaseRate - p.Threshold,
                _ => tone.Discriminator
            };

            var bit = p.Clock.Push(demod, p.Hdlc.Dcd);
            if (bit < 0)
                continue;
            var bitBool = bit == 1;
            var frame = p.Hdlc.PushBit(bitBool, p.Clock.LastSampledDemod, out var rawDemod);
            if (frame is not null || rawDemod is not null)
                output.Add(new AfskCandidate(frame, i, _sample, rawDemod));
            if (Fx25Rx && p.Fx25 is not null && p.Fx25.PushBit(bitBool, out _) is { } fxAx25)
                output.Add(new AfskCandidate(Fcs16.Append(fxAx25), i, _sample, IsFx25: true));
        }
    }

    private enum PathKind
    {
        Balance,
        Agc,
        Discriminator,
        Rrc,
        RrcAgc,
        Phase
    }

    private sealed class ToneChannel(int offsetHz, AfskToneDemodulator tone, AfskDirewolfDemod direwolf, bool isPreEmphasis = false)
    {
        public int OffsetHz { get; } = offsetHz;
        public AfskToneDemodulator Tone { get; } = tone;
        public AfskDirewolfDemod Direwolf { get; } = direwolf;
        public bool IsPreEmphasis { get; } = isPreEmphasis;
    }

    private sealed class Path
    {
        public Path(
            ToneChannel channel,
            string name,
            PathKind kind,
            int correlator,
            float spaceGain,
            float threshold = 0,
            double lockedInertia = AfskClockRecovery.LockedInertia,
            double searchingInertia = AfskClockRecovery.SearchingInertia)
        {
            Channel = channel;
            Name = name;
            Kind = kind;
            Correlator = correlator;
            SpaceGain = spaceGain;
            Threshold = threshold;
            Clock = new AfskClockRecovery(AfskDemodulator.SampleRate, lockedInertia: lockedInertia, searchingInertia: searchingInertia);
            if (name is "B0" or "R0" or "R+3" or "RAGC" or "P0" or "PE B0" or "PE R0")
                Fx25 = new Fx25Decoder();
        }

        public ToneChannel Channel { get; }
        public string Name { get; }
        public PathKind Kind { get; }
        public int Correlator { get; }
        public float SpaceGain { get; }
        public float Threshold { get; }
        public AfskClockRecovery Clock { get; }
        public HdlcDecoder Hdlc { get; } = new();
        public Fx25Decoder? Fx25 { get; }
    }
}
