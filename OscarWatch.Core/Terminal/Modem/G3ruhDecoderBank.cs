namespace OscarWatch.Core.Terminal.Modem;

/// <summary>Two G3RUH decoder paths: normal and inverted baseband polarity.</summary>
public sealed class G3ruhDecoderBank
{
    private readonly G3ruhDemodulator _demod;
    private readonly Path _normal;
    private readonly Path _inverted;
    private long _sample;

    public G3ruhDecoderBank(int sampleRate)
    {
        _demod = new G3ruhDemodulator(sampleRate);
        _normal = new Path("G3RUH", invert: false, sampleRate);
        _inverted = new Path("G3RUH inv", invert: true, sampleRate);
    }

    public int PathCount => 2;

    public string PathName(int path) => path == 0 ? _normal.Name : _inverted.Name;

    public bool Dcd => _normal.Hdlc.Dcd || _inverted.Hdlc.Dcd;

    public long Sample => _sample;

    public float Filtered => _demod.Filtered;

    public G3ruhDemodulator Demodulator => _demod;

    public void Reset()
    {
        _demod.Reset();
        _normal.Reset();
        _inverted.Reset();
    }

    public void Skip(int samples) => _sample += samples;

    public void Process(float sample, List<G3ruhCandidate> output)
    {
        _demod.Process(sample);
        _sample++;
        var normalBit = ProcessPath(_normal, output);
        var invertedBit = ProcessPath(_inverted, output);
        // One shared floating baseline: update from the polarity path with the open eye.
        if (normalBit && invertedBit)
        {
            if (_normal.Clock.LastMargin >= _inverted.Clock.LastMargin)
                NudgeFrom(_normal);
            else
                NudgeFrom(_inverted);
        }
        else if (normalBit)
        {
            NudgeFrom(_normal);
        }
        else if (invertedBit)
        {
            NudgeFrom(_inverted);
        }
    }

    private void NudgeFrom(Path path)
    {
        // Only nudge once flags have been seen; otherwise residual DC during acquisition walks the baseline.
        if (!path.Hdlc.Dcd)
            return;
        var soft = path.LastSoft;
        var decision = soft >= 0 ? 1f : -1f;
        var sharedSoft = path.Invert ? -soft : soft;
        var sharedDecision = path.Invert ? -decision : decision;
        _demod.NudgeBaseline(sharedSoft, sharedDecision);
    }

    private bool ProcessPath(Path path, List<G3ruhCandidate> output)
    {
        var demod = path.Invert ? -_demod.Filtered : _demod.Filtered;
        var sliced = path.Clock.Push(demod, path.Hdlc.Dcd);
        if (sliced < 0)
            return false;

        var softIn = path.Clock.LastSampledDemod;
        var decision = softIn >= 0 ? 1f : -1f;
        // Equalise only once HDLC is already in frame; cold-start taps pass the prompt through.
        var soft = path.Hdlc.Dcd
            ? path.Equaliser.Push(softIn, update: path.Clock.LastMargin > 0.45f, decision)
            : softIn;
        sliced = soft >= 0 ? 1 : 0;
        path.LastSoft = soft;

        var scrambled = sliced == 1;
        var lfsrBefore = path.Scrambler.State;
        var nrzi = path.Scrambler.DescrambleBit(scrambled);
        var hdlcBit = path.Nrzi.PushLevel(nrzi);
        var frame = path.Hdlc.PushBit(hdlcBit, soft, out var scrambledSoft);

        if (path.Hdlc.OpenedFrame)
        {
            if (frame is not null)
            {
                output.Add(new G3ruhCandidate(
                    frame,
                    path.Index,
                    _sample,
                    scrambledSoft,
                    path.LfsrAtOpen,
                    path.MarginSum,
                    path.MarginCount));
            }

            path.LfsrAtOpen = lfsrBefore;
            path.MarginSum = 0;
            path.MarginCount = 0;
        }
        else if (frame is not null)
        {
            output.Add(new G3ruhCandidate(
                frame,
                path.Index,
                _sample,
                scrambledSoft,
                path.LfsrAtOpen,
                path.MarginSum,
                path.MarginCount));
            path.MarginSum = 0;
            path.MarginCount = 0;
        }

        if (path.Hdlc.Dcd || path.Clock.TimingLocked)
        {
            path.MarginSum += Math.Abs(soft);
            path.MarginCount++;
        }

        return true;
    }

    private sealed class Path
    {
        public Path(string name, bool invert, int sampleRate)
        {
            Name = name;
            Invert = invert;
            Index = invert ? 1 : 0;
            Clock = new G3ruhClockRecovery(sampleRate);
            Equaliser = new G3ruhEqualiser();
        }

        public string Name { get; }
        public bool Invert { get; }
        public int Index { get; }
        public G3ruhClockRecovery Clock { get; }
        public G3ruhEqualiser Equaliser { get; }
        public G3ruhScrambler Scrambler { get; } = new();
        public G3ruhNrziDecoder Nrzi { get; } = new();
        public HdlcDecoder Hdlc { get; } = new();
        public uint LfsrAtOpen { get; set; } = 0x1FFFF;
        public float MarginSum { get; set; }
        public int MarginCount { get; set; }
        public float LastSoft { get; set; }

        public void Reset()
        {
            Clock.Reset();
            Equaliser.Reset();
            Scrambler.Reset();
            Nrzi.Reset();
            Hdlc.Reset();
            LfsrAtOpen = 0x1FFFF;
            MarginSum = 0;
            MarginCount = 0;
            LastSoft = 0;
        }
    }
}

/// <summary>A candidate G3RUH frame (FCS still attached) from one decoder path.</summary>
public readonly record struct G3ruhCandidate(
    byte[] FrameWithFcs,
    int Path,
    long Sample,
    float[]? ScrambledSoft = null,
    uint ScramblerStateBeforeFirst = 0x1FFFF,
    float MarginSum = 0,
    int MarginCount = 0);
