using OscarWatch.Core.Terminal;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Tests.Terminal.Modem;

/// <summary>Synthetic AFSK signals and channel impairments for the modem tests.</summary>
internal static class ModemTestSignals
{
    public static byte[] UiFrame(string text, string source = "MM9SQL-7", string path = "ARISS") =>
        Ax25Frame.CreateUi(Ax25Address.Parse("APRS"), Ax25Address.Parse(source), Ax25Frame.ParsePath(path), text).Encode();

    /// <summary>Short UI frame (~16 ms airtime at 9600 baud) for back-to-back frame tests.</summary>
    public static byte[] ShortUiFrame(string tag) => UiFrame(tag, source: "N0CALL", path: "");

    /// <summary>One 9600 G3RUH keyed transmission with leading and trailing silence.</summary>
    public static float[] G3ruhTransmission(
        IEnumerable<byte[]> frames,
        int sampleRate,
        double amplitude = 0.35,
        int txDelayMs = 200,
        int txTailMs = 30,
        double silenceSeconds = 0.2)
    {
        var bits = HdlcEncoder.EncodeG3ruhTransmission(frames, txDelayMs, txTailMs);
        var audio = G3ruhModulator.Modulate(bits, sampleRate, amplitude);
        var silence = (int)(sampleRate * silenceSeconds);
        var result = new float[audio.Length + 2 * silence];
        audio.CopyTo(result, silence);
        return result;
    }

    /// <summary>
    /// The audio Direwolf's <c>gen_packets -B 9600 -n count</c> writes: one keying per frame with 32 to 33
    /// symbols of silence, 32 preamble flags and 2 trailing flags, plus uniform noise rising linearly from
    /// frame 1 to the last. Uses gen_packets' seeded generator and noise scaling, so the output is the same
    /// on every run and roughly as hard as Direwolf's file (the modulator is ours, not Direwolf's).
    /// </summary>
    public static (float[] Audio, IReadOnlyList<byte[]> Frames) G3ruhGenPacketsNoiseLadder(
        int count,
        int sampleRate,
        int amplitudePercent = 50)
    {
        const int randMax = 0x7fffffff;
        var seed = 1;
        int NextRand() => seed = (int)(((uint)seed * 1103515245u + 12345u) & randMax);

        var signalAmplitude = amplitudePercent / 200.0;
        var samplesPerSymbol = sampleRate / HdlcEncoder.G3ruhBaud;
        var audio = new List<float>();
        var frames = new List<byte[]>(count);
        for (var i = 1; i <= count; i++)
        {
            var noiseLevel = 0.33 * (amplitudePercent / 200.0) * ((double)i / count);
            var frame = UiFrame($"The quick brown fox jumps over the lazy dog! {i:0000} of {count:0000}");
            frames.Add(frame);

            var silence = (int)(samplesPerSymbol * (32 + NextRand() / (double)randMax));
            var keyed = G3ruhModulator.Modulate(HdlcEncoder.EncodeG3ruhBits([frame], 32, 2), sampleRate, signalAmplitude);
            var segment = new float[silence + keyed.Length];
            keyed.CopyTo(segment, silence);
            foreach (var sample in segment)
            {
                var r = (NextRand() - randMax / 2.0) / (randMax / 2.0);
                audio.Add((float)Math.Clamp(sample + 5 * r * noiseLevel, -1, 1));
            }
        }

        return (audio.ToArray(), frames);
    }

    /// <summary>One keyed transmission with leading and trailing silence.</summary>
    public static float[] Transmission(
        IEnumerable<byte[]> frames,
        int sampleRate,
        double amplitude = 0.5,
        int txDelayMs = 200,
        int txTailMs = 30,
        double silenceSeconds = 0.2,
        double toneOffsetHz = 0) =>
        TransmissionAtToneFrequencies(frames, sampleRate, amplitude, txDelayMs, txTailMs, silenceSeconds,
            AfskModulator.MarkHz + toneOffsetHz, AfskModulator.SpaceHz + toneOffsetHz);

    public static float[] TransmissionAtToneFrequencies(
        IEnumerable<byte[]> frames,
        int sampleRate,
        double amplitude,
        int txDelayMs,
        int txTailMs,
        double silenceSeconds,
        double markHz,
        double spaceHz)
    {
        var tones = HdlcEncoder.EncodeTransmission(frames, txDelayMs, txTailMs);
        var audio = ModulateToneList(tones, sampleRate, amplitude, markHz, spaceHz);
        var silence = (int)(sampleRate * silenceSeconds);
        var result = new float[audio.Length + 2 * silence];
        audio.CopyTo(result, silence);
        return result;
    }

    /// <summary>Linear tone offset drift across one transmission (simulates mistune changing during a frame).</summary>
    public static float[] TransmissionWithToneDrift(
        byte[] frame,
        int sampleRate,
        double startOffsetHz,
        double endOffsetHz,
        double amplitude = 0.5)
    {
        var tones = HdlcEncoder.EncodeTransmission([frame], 200, 30);
        var samplesPerBit = sampleRate / AfskModulator.Baud;
        var total = (int)Math.Ceiling(tones.Length * samplesPerBit);
        var silence = (int)(sampleRate * 0.2);
        var output = new float[total + 2 * silence];
        var phase = 0.0;
        for (var n = 0; n < total; n++)
        {
            var t = n / (double)Math.Max(1, total - 1);
            var offset = startOffsetHz + (endOffsetHz - startOffsetHz) * t;
            var markHz = AfskModulator.MarkHz + offset;
            var spaceHz = AfskModulator.SpaceHz + offset;
            var bit = Math.Min(tones.Length - 1, (int)(n / samplesPerBit));
            var step = 2 * Math.PI * (tones[bit] ? markHz : spaceHz) / sampleRate;
            output[n + silence] = (float)(amplitude * Math.Sin(phase));
            phase += step;
            if (phase > 2 * Math.PI)
                phase -= 2 * Math.PI;
        }

        return output;
    }

    private static float[] ModulateToneList(IReadOnlyList<bool> tones, int sampleRate, double amplitude, double markHz, double spaceHz)
    {
        var samplesPerBit = sampleRate / AfskModulator.Baud;
        var toneCount = tones.Count;
        var total = (int)Math.Ceiling(toneCount * samplesPerBit);
        var output = new float[total];
        var phase = 0.0;
        var markStep = 2 * Math.PI * markHz / sampleRate;
        var spaceStep = 2 * Math.PI * spaceHz / sampleRate;
        for (var n = 0; n < total; n++)
        {
            var bit = Math.Min(toneCount - 1, (int)(n / samplesPerBit));
            output[n] = (float)(amplitude * Math.Sin(phase));
            phase += tones[bit] ? markStep : spaceStep;
            if (phase > 2 * Math.PI)
                phase -= 2 * Math.PI;
        }

        return output;
    }

    public static void AddNoise(float[] samples, double sigma, int seed)
    {
        var random = new Random(seed);
        for (var i = 0; i < samples.Length; i++)
        {
            var u1 = 1.0 - random.NextDouble();
            var u2 = random.NextDouble();
            samples[i] += (float)(sigma * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2));
        }
    }

    /// <summary>One-pole low-pass with a 300 Hz corner: the 6 dB per octave tilt of speaker audio.</summary>
    public static void DeEmphasise(float[] samples, int sampleRate)
    {
        var a = Math.Exp(-2 * Math.PI * 300 / sampleRate);
        var y = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            y = a * y + (1 - a) * samples[i];
            samples[i] = (float)y;
        }

        Normalise(samples, 0.5);
    }

    /// <summary>First difference: rising about 6 dB per octave, as a pre-emphasised mic input would give.</summary>
    public static void PreEmphasise(float[] samples)
    {
        var previous = 0f;
        for (var i = 0; i < samples.Length; i++)
        {
            var x = samples[i];
            samples[i] = x - 0.95f * previous;
            previous = x;
        }

        Normalise(samples, 0.5);
    }

    public static void Normalise(float[] samples, double peak)
    {
        var max = samples.Max(Math.Abs);
        if (max <= 0)
            return;
        var g = (float)(peak / max);
        for (var i = 0; i < samples.Length; i++)
            samples[i] *= g;
    }

    /// <summary>
    /// Mild high-frequency tilt plus a one-sample group-delay bump: models a 9600 data port that is
    /// not flat to 7 kHz. Used to exercise the decision-directed equaliser.
    /// </summary>
    public static void ApplyDataPortTilt(float[] samples, int sampleRate)
    {
        // First-order shelf: lift content above ~3 kHz by about 3 dB, then a short all-pass-ish delay mix.
        var a = Math.Exp(-2 * Math.PI * 3000 / sampleRate);
        var lp = 0.0;
        var prev = 0f;
        for (var i = 0; i < samples.Length; i++)
        {
            var x = samples[i];
            lp = a * lp + (1 - a) * x;
            var high = x - lp;
            var tilted = (float)(lp + 1.4 * high);
            samples[i] = 0.85f * tilted + 0.15f * prev;
            prev = tilted;
        }

        Normalise(samples, 0.35);
    }

    /// <summary>Adds a constant discriminator baseline (FM data-port DC) across the whole buffer.</summary>
    public static void AddDiscriminatorDcOffset(Span<float> samples, float offset)
    {
        for (var i = 0; i < samples.Length; i++)
            samples[i] += offset;
    }

    /// <summary>Sudden baseline step at <paramref name="stepIndex"/> (CAT frequency hop on the data port).</summary>
    public static void AddDiscriminatorDcStep(Span<float> samples, int stepIndex, float step)
    {
        for (var i = Math.Clamp(stepIndex, 0, samples.Length); i < samples.Length; i++)
            samples[i] += step;
    }

    /// <summary>Linear discriminator drift (residual uncorrected Doppler on the FM demod output).</summary>
    public static void AddDiscriminatorDcRamp(Span<float> samples, int sampleRate, float startOffset, float voltsPerSecond)
    {
        for (var i = 0; i < samples.Length; i++)
            samples[i] += startOffset + voltsPerSecond * (i / (float)sampleRate);
    }

    /// <summary>First sample index of keyed G3RUH audio (after leading silence).</summary>
    public static int G3ruhPayloadStart(int sampleRate, double silenceSeconds = 0.2) =>
        (int)(sampleRate * silenceSeconds);

    /// <summary>Sample index at the middle of the AX.25 payload (inside the frame, after TXDELAY flags).</summary>
    public static int G3ruhMidFrameSample(int sampleRate, int txDelayMs = 200, double silenceSeconds = 0.2)
    {
        var start = G3ruhPayloadStart(sampleRate, silenceSeconds);
        var frame = UiFrame("mid-frame marker 9600 G3RUH");
        var delayFlags = HdlcEncoder.FlagsFor(txDelayMs, HdlcEncoder.G3ruhBaud);
        var keyed = HdlcEncoder.EncodeG3ruhTransmission([frame], txDelayMs, txTailMs: 0);
        var delayOnly = HdlcEncoder.EncodeG3ruhBits([], delayFlags, 0);
        var keyedSamples = G3ruhModulator.Modulate(keyed, sampleRate, 0.35).Length;
        var delaySamples = G3ruhModulator.Modulate(delayOnly, sampleRate, 0.35).Length;
        var mid = start + delaySamples + (keyedSamples - delaySamples) / 2;
        AssertMidFramePlacement(start, start + keyedSamples, mid);
        return mid;
    }

    /// <summary>
    /// Sample index in the middle of TXDELAY preamble flags. A CAT step here lets the matched filter
    /// settle before the AX.25 payload bits, which is the realistic hop-during-preamble case.
    /// </summary>
    public static int G3ruhMidPreambleSample(int sampleRate, int txDelayMs = 200, double silenceSeconds = 0.2)
    {
        var start = G3ruhPayloadStart(sampleRate, silenceSeconds);
        var delayFlags = HdlcEncoder.FlagsFor(txDelayMs, HdlcEncoder.G3ruhBaud);
        var delayOnly = HdlcEncoder.EncodeG3ruhBits([], delayFlags, 0);
        var delaySamples = G3ruhModulator.Modulate(delayOnly, sampleRate, 0.35).Length;
        // Three-quarters through the preamble: step detector is armed and edge EMA is trained.
        var mid = start + (delaySamples * 3) / 4;
        AssertMidFramePlacement(start, start + delaySamples, mid);
        return mid;
    }

    /// <summary>Sample index in the inter-frame flag gap after <paramref name="firstFrameIndex"/>.</summary>
    public static int G3ruhInterFrameGapSample(
        IReadOnlyList<byte[]> frames,
        int firstFrameIndex,
        int sampleRate,
        int txDelayMs = 200,
        double silenceSeconds = 0.2)
    {
        var start = G3ruhPayloadStart(sampleRate, silenceSeconds);
        var delayFlags = HdlcEncoder.FlagsFor(txDelayMs, HdlcEncoder.G3ruhBaud);
        var prefix = frames.Take(firstFrameIndex + 1).ToArray();
        var bitsThroughFirst = HdlcEncoder.EncodeG3ruhBits(prefix, delayFlags, 1);
        var throughSamples = G3ruhModulator.Modulate(bitsThroughFirst, sampleRate, 0.35).Length;
        var flagSamples = (int)Math.Round(sampleRate / (double)HdlcEncoder.G3ruhBaud * 8);
        return start + throughSamples - flagSamples / 2;
    }

    private static void AssertMidFramePlacement(int keyedStart, int keyedEnd, int mid)
    {
        if (mid <= keyedStart || mid >= keyedEnd)
            throw new InvalidOperationException($"Mid-frame step {mid} lies outside keyed audio [{keyedStart}, {keyedEnd}).");
    }
}
