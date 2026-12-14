using System.Runtime.InteropServices;
using OscarWatch.Core.Ssdv.Framing;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Core.Ssdv.Modem;

/// <summary>
/// Built-in 1200 baud Bell 202 AFSK + IL2P demodulator pipeline for IO-86 (LAPAN-A2) and
/// <c>ssdv2sat</c> SSDV transmissions. Reuses OscarWatch's <see cref="PolyphaseResampler"/> and
/// <see cref="AfskDemodulator"/> with NRZ clock recovery feeding dual diversity
/// <see cref="Il2pBitDeframer"/> paths (per-tone AGC correlator + delay-line discriminator).
/// </summary>
public sealed class Io86Il2pAudioPipeline : ISsdvAudioPipeline
{
    private const int WorkSampleRate = AfskDemodulator.SampleRate; // 12000 Hz
    private const int BaudRate = 1200;

    private readonly AfskDemodulator _demod = new([10]);
    private readonly AfskClockRecovery _agcClock = new(WorkSampleRate, BaudRate);
    private readonly AfskClockRecovery _discClock = new(WorkSampleRate, BaudRate);
    private readonly Il2pBitDeframer _agcDeframer = new();
    private readonly Il2pBitDeframer _discDeframer = new();
    private readonly List<float> _resampled = new(4096);
    private readonly List<SsdvPacket> _extracted = new(4);

    private PolyphaseResampler? _resampler;
    private int _lastInputRate;
    private float _prevI = 1f;
    private float _prevQ;
    private float[] _fmScratch = [];
    private int _recentFrameHold;

    public SsdvProfileId Profile => SsdvProfileId.Io86Il2p1200;
    public bool RequiresComplexIq => false;
    public bool IsLocked => _recentFrameHold > 0;
    public double CarrierOffsetHz => 0;

    public void Reset()
    {
        _resampler?.Reset();
        _demod.Reset();
        _agcClock.Reset();
        _discClock.Reset();
        _agcDeframer.Reset();
        _discDeframer.Reset();
        _prevI = 1f;
        _prevQ = 0f;
        _recentFrameHold = 0;
    }

    public void ProcessMono(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        if (samples.Length == 0 || sampleRate <= 0)
            return;

        ReadOnlySpan<float> work;
        if (sampleRate == WorkSampleRate)
        {
            work = samples;
        }
        else
        {
            if (_resampler is null || _lastInputRate != sampleRate)
            {
                _resampler = new PolyphaseResampler(sampleRate, WorkSampleRate);
                _lastInputRate = sampleRate;
            }

            _resampled.Clear();
            _resampler.Process(samples, _resampled);
            work = CollectionsMarshal.AsSpan(_resampled);
        }

        for (var i = 0; i < work.Length; i++)
        {
            if (_recentFrameHold > 0)
                _recentFrameHold--;

            _demod.Process(work[i]);

            // Path 1: Per-tone AGC correlator (NRZ bit from signed tone polarity, not NRZI!).
            if (_agcClock.Push(_demod.AgcOutput(0), locked: _recentFrameHold > 0) >= 0)
            {
                var nrzBit = _agcClock.LastSampledDemod > 0 ? 1 : 0;
                _agcDeframer.PushBit(nrzBit, frame => HandleIl2pFrame(frame, onPacket));
            }

            // Path 2: Delay-line discriminator diversity path.
            if (_discClock.Push(_demod.Discriminator, locked: _recentFrameHold > 0) >= 0)
            {
                var nrzBit = _discClock.LastSampledDemod > 0 ? 1 : 0;
                _discDeframer.PushBit(nrzBit, frame => HandleIl2pFrame(frame, onPacket));
            }
        }
    }

    public void ProcessComplexIq(
        ReadOnlySpan<float> interleavedIq,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        var complexCount = interleavedIq.Length / 2;
        if (complexCount == 0 || sampleRate <= 0)
            return;

        if (_fmScratch.Length < complexCount)
            _fmScratch = new float[complexCount];

        // FM quadrature demodulate stereo I/Q to real audio, then run AFSK+IL2P.
        var pi = _prevI;
        var pq = _prevQ;
        for (var i = 0; i < complexCount; i++)
        {
            var re = interleavedIq[2 * i];
            var im = interleavedIq[2 * i + 1];
            var dot = re * pi + im * pq;
            var cross = im * pi - re * pq;
            _fmScratch[i] = MathF.Atan2(cross, dot);
            pi = re;
            pq = im;
        }

        _prevI = pi;
        _prevQ = pq;
        ProcessMono(_fmScratch.AsSpan(0, complexCount), sampleRate, onPacket, onRawJpeg);
    }

    /// <summary>Generates clean 1200 baud Bell 202 NRZ AFSK audio from raw IL2P wire bytes (for tests).</summary>
    public static float[] ModulateNrzAfsk(ReadOnlySpan<byte> wireBytes, int sampleRate = 48000, double markHz = 1200, double spaceHz = 2200)
    {
        var totalBits = wireBytes.Length * 8;
        var totalSamples = (int)Math.Ceiling(totalBits * (double)sampleRate / BaudRate);
        var output = new float[totalSamples];
        var phase = 0.0;

        for (var n = 0; n < totalSamples; n++)
        {
            var bitIdx = (int)((long)n * BaudRate / sampleRate);
            if (bitIdx >= totalBits)
                bitIdx = totalBits - 1;
            var b = (wireBytes[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1;
            var freq = b != 0 ? markHz : spaceHz;
            phase += 2.0 * Math.PI * freq / sampleRate;
            if (phase >= 2.0 * Math.PI)
                phase -= 2.0 * Math.PI;
            output[n] = (float)(0.7 * Math.Sin(phase));
        }

        return output;
    }

    private void HandleIl2pFrame(Il2pDecodedFrame frame, Action<SsdvPacket> onPacket)
    {
        _recentFrameHold = WorkSampleRate * 2;
        if (frame.Payload.Length == 0)
            return;

        _extracted.Clear();
        SsdvPacketParser.ExtractPackets(frame.Payload, _extracted);
        foreach (var pkt in _extracted)
            onPacket(pkt);
    }
}
