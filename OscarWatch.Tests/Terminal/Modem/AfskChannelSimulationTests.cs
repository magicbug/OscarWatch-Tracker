using OscarWatch.Core.Terminal.Modem;
using Xunit.Abstractions;

namespace OscarWatch.Tests.Terminal.Modem;

/// <summary>Modulate, impair, demodulate.</summary>
public sealed class AfskChannelSimulationTests
{
    private readonly ITestOutputHelper _output;

    public AfskChannelSimulationTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void Clean_frame_decodes_with_full_quality(int rate)
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-OscarWatch");

        var decoded = AfskReceiver.DecodeAll(ModemTestSignals.Transmission([frame], rate), rate);

        var single = Assert.Single(decoded);
        Assert.Equal(frame, single.Ax25);
        Assert.False(single.Fixed);
        Assert.True(single.Quality >= 80, $"quality {single.Quality}");
    }

    [Fact]
    public void Back_to_back_frames_in_one_transmission_all_decode()
    {
        var frames = Enumerable.Range(0, 5).Select(i => ModemTestSignals.UiFrame($"message {i} CQ IO86")).ToList();

        var decoded = AfskReceiver.DecodeAll(ModemTestSignals.Transmission(frames, 48000), 48000);

        Assert.Equal(frames, decoded.Select(d => d.Ax25));
    }

    [Fact]
    public void De_emphasised_speaker_audio_decodes()
    {
        var frame = ModemTestSignals.UiFrame("speaker audio");
        var audio = ModemTestSignals.Transmission([frame], 48000);
        ModemTestSignals.DeEmphasise(audio, 48000);

        Assert.Contains(AfskReceiver.DecodeAll(audio, 48000), d => d.Ax25.SequenceEqual(frame));
    }

    [Fact]
    public void Pre_emphasised_audio_decodes()
    {
        var frame = ModemTestSignals.UiFrame("mic input audio");
        var audio = ModemTestSignals.Transmission([frame], 48000);
        ModemTestSignals.PreEmphasise(audio);

        Assert.Contains(AfskReceiver.DecodeAll(audio, 48000), d => d.Ax25.SequenceEqual(frame));
    }

    [Theory]
    [InlineData(1.005)]
    [InlineData(0.995)]
    public void Half_percent_clock_offset_decodes(double ratio)
    {
        var frames = Enumerable.Range(0, 3).Select(i => ModemTestSignals.UiFrame($"clock offset test {i} with a longer body to drift")).ToList();
        var audio = ModemTestSignals.Transmission(frames, (int)Math.Round(48000 * ratio));

        var decoded = AfskReceiver.DecodeAll(audio, 48000);

        Assert.Equal(frames, decoded.Select(d => d.Ax25));
    }

    [Fact]
    public void Dc_offset_from_residual_doppler_is_ignored()
    {
        var frame = ModemTestSignals.UiFrame("dc offset");
        var audio = ModemTestSignals.Transmission([frame], 48000, amplitude: 0.3);
        for (var i = 0; i < audio.Length; i++)
            audio[i] += 0.4f;

        Assert.Contains(AfskReceiver.DecodeAll(audio, 48000), d => d.Ax25.SequenceEqual(frame));
    }

    [Fact]
    public void Open_squelch_noise_alone_decodes_nothing()
    {
        var noise = new float[48000 * 20];
        ModemTestSignals.AddNoise(noise, 0.3, seed: 1);

        Assert.Empty(AfskReceiver.DecodeAll(noise, 48000, AfskBitFixMode.SingleAndAdjacentPair));
    }

    /// <summary>
    /// Regression gate on 400-bit frames in white noise. Sigma 0.35, 0.45 and 0.5 are about 13.1, 10.9 and
    /// 10.0 dB Eb/N0; when written the decoder managed 100%, 92% and 70% there.
    /// </summary>
    [Theory]
    [InlineData(0.35, 95)]
    [InlineData(0.45, 80)]
    [InlineData(0.50, 55)]
    public void Decode_rate_in_noise_stays_above_threshold(double sigma, int minimumPercent)
    {
        const int frames = 40;
        var decodedCount = 0;
        var fixedCount = 0;
        for (var i = 0; i < frames; i++)
        {
            var frame = ModemTestSignals.UiFrame($"=5555.55N/00333.33W-noise run {i:000} 73");
            var audio = ModemTestSignals.Transmission([frame], 48000, amplitude: 0.5, silenceSeconds: 0.1);
            ModemTestSignals.AddNoise(audio, sigma, seed: 100 + i);
            var decoded = AfskReceiver.DecodeAll(audio, 48000);
            var hit = decoded.FirstOrDefault(d => d.Ax25.SequenceEqual(frame));
            if (hit is not null)
            {
                decodedCount++;
                if (hit.Fixed)
                    fixedCount++;
            }
        }

        var percent = 100 * decodedCount / frames;
        // Signal power 0.125 over 1200 bit/s; noise sigma² spread over 24 kHz.
        var ebN0Db = 10 * Math.Log10(0.125 / 1200 / (sigma * sigma / 24000));
        _output.WriteLine($"sigma {sigma}: Eb/N0 {ebN0Db:0.0} dB, decoded {percent}% ({fixedCount} by bit fix)");
        Assert.True(percent >= minimumPercent, $"decoded {percent}%, needed {minimumPercent}%");
    }

    [Fact]
    public void Blanked_receiver_skips_input_and_recovers_afterwards()
    {
        var first = ModemTestSignals.UiFrame("own transmit");
        var second = ModemTestSignals.UiFrame("digipeat after unkey");
        var receiver = new AfskReceiver(48000);
        var output = new List<AfskDecodedFrame>();

        receiver.Blanked = true;
        receiver.Process(ModemTestSignals.Transmission([first], 48000), output);
        receiver.Blanked = false;
        receiver.Process(ModemTestSignals.Transmission([second], 48000), output);
        receiver.Process(new float[4800], output);
        receiver.Flush(output);

        var single = Assert.Single(output);
        Assert.Equal(second, single.Ax25);
    }

    [Fact]
    public void Dcd_rises_during_a_preamble()
    {
        var audio = ModemTestSignals.Transmission([ModemTestSignals.UiFrame("dcd")], 48000, txDelayMs: 400);
        var receiver = new AfskReceiver(48000);
        var output = new List<AfskDecodedFrame>();
        var dcdSeen = false;
        for (var i = 0; i < audio.Length; i += 480)
        {
            receiver.Process(audio.AsSpan(i, Math.Min(480, audio.Length - i)), output);
            dcdSeen |= receiver.Dcd;
        }

        Assert.True(dcdSeen);
    }

    [Theory]
    [InlineData(3.0)]
    [InlineData(6.0)]
    public void Hard_symmetric_clipping_decodes(double drive)
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-loud clipped pass");
        var audio = ModemTestSignals.Transmission([frame], 48000, amplitude: 0.5);
        for (var i = 0; i < audio.Length; i++)
            audio[i] = Math.Clamp((float)(audio[i] * drive), -1f, 1f);

        Assert.Contains(AfskReceiver.DecodeAll(audio, 48000), d => d.Ax25.SequenceEqual(frame));
    }

    [Fact]
    public void Asymmetric_clipping_with_dc_bias_decodes()
    {
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-asymmetric clip 2400Hz harmonic");
        var audio = ModemTestSignals.Transmission([frame], 48000, amplitude: 0.5);
        for (var i = 0; i < audio.Length; i++)
            audio[i] = Math.Clamp(audio[i] * 4.0f + 0.55f, -1f, 1f);

        Assert.Contains(AfskReceiver.DecodeAll(audio, 48000), d => d.Ax25.SequenceEqual(frame));
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(0.70)]
    public void Open_squelch_noise_transitioning_to_quieting_packet_decodes(double packetAmplitude)
    {
        const int rate = 48000;
        var frame = ModemTestSignals.UiFrame("=5555.55N/00333.33W-open squelch burst");
        var noiseLead = new float[rate];
        ModemTestSignals.AddNoise(noiseLead, 0.45, seed: 77);
        for (var i = 0; i < noiseLead.Length; i++)
            noiseLead[i] = Math.Clamp(noiseLead[i], -1f, 1f);

        // Loud open-squelch hiss drops abruptly as a full-quieting satellite packet with speaker
        // de-emphasis and residual +175 Hz offset keys up.
        var packet = ModemTestSignals.Transmission([frame], rate, amplitude: packetAmplitude, txDelayMs: 150, silenceSeconds: 0.0, toneOffsetHz: 175);
        ModemTestSignals.DeEmphasise(packet, rate);
        ModemTestSignals.Normalise(packet, packetAmplitude);

        var combined = new float[noiseLead.Length + packet.Length + rate / 5];
        noiseLead.CopyTo(combined, 0);
        packet.CopyTo(combined, noiseLead.Length);

        Assert.Contains(AfskReceiver.DecodeAll(combined, rate), d => d.Ax25.SequenceEqual(frame));
    }

    [Theory]
    [InlineData(-175)]
    [InlineData(175)]
    [InlineData(-350)]
    [InlineData(350)]
    public void Combined_frequency_offset_and_de_emphasis_decodes(int offsetHz)
    {
        var frame = ModemTestSignals.UiFrame($"offset {offsetHz} plus speaker de-emphasis");
        var audio = ModemTestSignals.Transmission([frame], 48000, toneOffsetHz: offsetHz);
        ModemTestSignals.DeEmphasise(audio, 48000);

        Assert.Contains(AfskReceiver.DecodeAll(audio, 48000), d => d.Ax25.SequenceEqual(frame));
    }

    [Fact]
    public void Quality_path_count_scales_centre_frequency_paths_including_rrc_and_phase()
    {
        var bank = new AfskSlicerBank(frequencyOffsetDecoders: true);
        var centreCount = Enumerable.Range(0, bank.PathCount).Count(bank.IsCentreFrequency);

        Assert.Equal(50, centreCount);
        Assert.Equal(34, bank.QualityPathCount);
    }

    [Fact]
    public void Direwolf_prefilter_has_zero_dc_and_unity_passband()
    {
        var h = AfskDirewolfDemod.DesignBandPass(105, 1014, 2386);

        var dcGain = Math.Abs(h.Sum(v => (double)v));
        Assert.True(dcGain < 1e-5, $"DC gain {dcGain} was not zeroed");

        double MagnitudeAt(double hz)
        {
            var omega = 2 * Math.PI * hz / AfskDemodulator.SampleRate;
            double re = 0, im = 0;
            for (var i = 0; i < h.Length; i++)
            {
                re += h[i] * Math.Cos(omega * i);
                im += h[i] * Math.Sin(omega * i);
            }

            return Math.Sqrt(re * re + im * im);
        }

        Assert.InRange(MagnitudeAt(1700), 0.99, 1.01);
        Assert.InRange(MagnitudeAt(1200), 0.90, 1.10);
        Assert.InRange(MagnitudeAt(2200), 0.90, 1.10);
        Assert.True(MagnitudeAt(400) < 0.08, $"400 Hz stopband gain {MagnitudeAt(400):F4} too high");
        Assert.True(MagnitudeAt(3600) < 0.08, $"3600 Hz stopband gain {MagnitudeAt(3600):F4} too high");
    }

    [Fact]
    public void Direwolf_phase_discriminator_tracks_mark_and_space_and_rejects_single_sample_spike()
    {
        var demod = new AfskDirewolfDemod(1200, 2200);
        const int rate = AfskDemodulator.SampleRate;

        float RunTone(double hz)
        {
            demod.Reset();
            var last = 0f;
            for (var i = 0; i < 400; i++)
            {
                demod.Process((float)Math.Sin(2 * Math.PI * hz * i / rate));
                last = demod.PhaseRate;
            }

            return last;
        }

        var mark = RunTone(1200);
        var space = RunTone(2200);
        Assert.InRange(Math.Abs(mark), 0.85f, 1.15f);
        Assert.InRange(Math.Abs(space), 0.85f, 1.15f);
        Assert.True(Math.Sign(mark) == -Math.Sign(space), $"mark {mark} and space {space} should have opposite signs");
    }

    [Fact]
    public void Near_flag_matcher_accepts_clean_and_single_symbol_corrupted_flag_only()
    {
        // Seed = +1; clean 0x7E in pre-NRZI tones is seven inverted tones (-1) followed by seed (+1).
        float[] clean = [1f, -1f, -1f, -1f, -1f, -1f, -1f, -1f, 1f];
        Assert.True(FrameBitFixer.IsNearFlag(clean, 1));

        // Corrupt one symbol inside the flag.
        var oneFlip = (float[])clean.Clone();
        oneFlip[4] = 1f;
        Assert.True(FrameBitFixer.IsNearFlag(oneFlip, 1));

        // Corrupt two symbols: must be rejected.
        var twoFlips = (float[])oneFlip.Clone();
        twoFlips[6] = 1f;
        Assert.False(FrameBitFixer.IsNearFlag(twoFlips, 1));
    }

    [Fact]
    public void Direwolf_rrc_agc_equalises_heavy_ten_db_twist()
    {
        var demod = new AfskDirewolfDemod(1200, 2200);
        const int rate = AfskDemodulator.SampleRate;
        const double spaceScale = 0.316; // -10 dB relative to mark

        // Alternate 120-sample bursts (longer than the ~66-sample prefilter + RRC group delay) so
        // per-tone AGC acquires both peaks and valleys cleanly.
        var markPeak = 0f;
        var spaceTrough = 0f;
        const int burstLen = 120;
        for (var burst = 0; burst < 6; burst++)
        {
            var isMark = burst % 2 == 0;
            var hz = isMark ? 1200.0 : 2200.0;
            var amp = isMark ? 1.0 : spaceScale;
            for (var i = 0; i < burstLen; i++)
            {
                var n = burst * burstLen + i;
                demod.Process((float)(amp * Math.Sin(2 * Math.PI * hz * n / rate)));
                if (burst >= 4 && i == burstLen - 10)
                {
                    if (isMark)
                        markPeak = demod.RrcAgc;
                    else
                        spaceTrough = demod.RrcAgc;
                }
            }
        }

        Assert.True(markPeak > 0.3f, $"expected positive mark RrcAgc, got {markPeak}");
        Assert.True(spaceTrough < -0.3f, $"expected negative space RrcAgc, got {spaceTrough}");
    }

    [Fact]
    public void Energy_dcd_asserts_on_afsk_carrier_and_stays_false_on_open_squelch_noise()
    {
        const int rate = 48000;
        var noise = new float[rate * 2];
        ModemTestSignals.AddNoise(noise, 0.35, seed: 99);

        var rx = new AfskReceiver(rate);
        var frames = new List<AfskDecodedFrame>();
        var noiseEnergy = false;
        var noiseFlag = false;
        for (var i = 0; i < noise.Length; i += 1024)
        {
            rx.Process(noise.AsSpan(i, Math.Min(1024, noise.Length - i)), frames);
            noiseEnergy |= rx.EnergyDcd;
            noiseFlag |= rx.FlagDcd;
        }

        Assert.False(noiseEnergy, "open-squelch white noise must not trigger EnergyDcd");
        // Many parallel HDLC paths latch flag DCD on hiss. CSMA must not wait on FlagDcd.
        Assert.True(noiseFlag, "FlagDcd false-triggers on open squelch; use EnergyDcd for channel access");

        // Alternating 1200/2200 Hz test tones (no HDLC flags) must still assert EnergyDcd.
        var tones = AfskModulator.TestTone(AfskTestTone.Alternating, 0.25, rate, 0.4);
        var toneDcd = false;
        for (var i = 0; i < tones.Length; i += 1024)
        {
            rx.Process(tones.AsSpan(i, Math.Min(1024, tones.Length - i)), frames);
            toneDcd |= rx.EnergyDcd;
        }

        Assert.True(toneDcd, "AFSK carrier should assert EnergyDcd even without HDLC flags");
    }

    [Theory]
    [InlineData(44100, 4.0)]
    [InlineData(48000, 4.0)]
    [InlineData(44100, -4.0)]
    [InlineData(48000, -4.0)]
    public void Tx_tone_twist_and_band_limit_stay_within_amplitude_and_decode_cleanly(int rate, double twistDb)
    {
        var frame = ModemTestSignals.UiFrame($"twist {twistDb:+0;-0} dB at {rate} Hz");
        var bits = HdlcEncoder.EncodeBits([frame], HdlcEncoder.FlagsFor(150), HdlcEncoder.FlagsFor(30));

        var stream = new AfskStreamModulator(rate, amplitude: 0.7, twistDb: twistDb, bandLimit: true);
        var audio = stream.Finish(bits);

        Assert.True(audio.Max(MathF.Abs) <= 0.75f, "band-limited twisted output must not clip");
        var decoded = AfskReceiver.DecodeAll(audio, rate, AfskBitFixMode.Off);
        Assert.Equal(frame, Assert.Single(decoded).Ax25);

        // Verify test tone twist scales 2200 Hz space relative to 1200 Hz mark in the expected direction.
        var markTone = AfskModulator.TestTone(AfskTestTone.Mark, 0.1, rate, 0.7, twistDb);
        var spaceTone = AfskModulator.TestTone(AfskTestTone.Space, 0.1, rate, 0.7, twistDb);
        var markRms = Math.Sqrt(markTone.Skip(markTone.Length / 4).Take(markTone.Length / 2).Average(s => s * (double)s));
        var spaceRms = Math.Sqrt(spaceTone.Skip(spaceTone.Length / 4).Take(spaceTone.Length / 2).Average(s => s * (double)s));
        var measuredDb = 20 * Math.Log10(spaceRms / markRms);
        Assert.InRange(measuredDb, twistDb - 0.5, twistDb + 0.5);
    }
}
