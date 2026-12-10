# Improving the 1200 Baud AX.25 AFSK Modem

This document compares OscarWatch's built-in 1200 baud Bell 202 AFSK modem against **Direwolf (1.7 / 1.8)** and **UZ7HO SoundModem (and its open-source C++ port QtSoundModem)**. It records what OscarWatch already implements, identifies concrete DSP and code-level issues in the current pipeline, and sets out prioritised improvements for both the receiver and the transmitter.

The primary operating environment for OscarWatch is amateur satellite packet (such as ISS / ARISS APRS digipeating, weak-signal passes with spin fading, FM Doppler steps, and varied data-port or microphone audio chains), alongside standard terrestrial 1200 baud AX.25 benchmarks.

## 1. Current OscarWatch Baseline

OscarWatch's 1200 baud modem already implements a strong multi-path architecture:

- **Resampling** (`OscarWatch.Core/Terminal/Modem/PolyphaseResampler.cs`): Streaming rational polyphase resampler with a Kaiser-windowed sinc (beta 6.76, 70 dB stopband) from the soundcard rate (44.1 or 48 kHz) to 12 kHz (`AfskDemodulator.SampleRate`).
- **Front-end filtering** (`AfskBandPassFilter.cs`, `AfskDirewolfDemod.cs`): Shared 61-tap Hamming band-pass (650 to 2750 Hz), plus per-channel narrower sinc band-pass prefilters inside `AfskDirewolfDemod`.
- **Parallel demodulator bank** (`AfskSlicerBank.cs`, `AfskToneDemodulator.cs`, `AfskDirewolfDemod.cs`):
  - Quadrature moving-sum correlators (Correlator A: 12 samples + 1600 Hz 2nd-order Butterworth LPF; Correlator B: 10 samples, no LPF; Correlator C: 12 samples + 950 Hz LPF with higher DPLL inertia 0.85/0.55), sliced across fixed space-gain balances (−6 to +12 dB), per-tone fast-attack/slow-decay AGC (`AGC`), and a 2-sample delay-line discriminator (`D`).
  - Direwolf 1.7-inspired `AfskDirewolfDemod`: Profile A (mark/space quadrature mixing + RRC low-pass, 2.80 symbols, rolloff 0.20, 9 geometric space-gain slicers from −6 to +12 dB) and Profile B (centre-frequency quadrature mixing + RRC, 2.00 symbols, rolloff 0.40, `atan2` phase-rate discriminator, 5 thresholds from −0.50 to +0.50).
  - Optional frequency-offset channels (`AfskFrequencyOffsetDecoders.cs`) at −350, −175, +175, and +350 Hz to cover residual FM audio tone error between CAT Doppler steps.
- **Clock recovery, HDLC, and bit repair** (`AfskClockRecovery.cs`, `HdlcDecoder.cs`, `FrameBitFixer.cs`, `AfskReceiver.cs`):
  - 32-bit signed phase-accumulator DPLL with dual inertia (`LockedInertia = 0.74`, `SearchingInertia = 0.50`).
  - HDLC flag hunt, bit unstuffing, abort on 7 ones, and 2-consecutive-flag DCD with a 100 ms hold (`DcdHoldSamples`).
  - Hard-decision post-unstuff single-bit and adjacent-pair repair (`TryFix`) and soft-decision pre-NRZI symbol repair (`TryFixRawDemod`), including smeared-tone pair recovery in `SingleBit` mode and 14-weakest-symbol pair search in `SingleAndAdjacentPair` mode.
  - Current benchmark performance (`Wa8lmfBenchmarkTests.cs`): ~1005 frames on WA8LMF Track 1 (bit fixing off), 96 of 100 at 10 dB Eb/N0 on Track 3, and 73 against Direwolf's 72 on `gen_packets -n 100` (`terminal-builtin-modem-testing.md`).
- **Transmit path** (`AfskModulator.cs`, `AfskStreamModulator.cs`, `HdlcEncoder.cs`, `BuiltInModemTransport.cs`):
  - Continuous-phase 1200 / 2200 Hz FSK at any playback sample rate, 2 ms raised-cosine start/end ramps, seamless frame chaining (`EnqueueChainedAsync`), TXDELAY and TXTAIL flags, p-persistence CSMA, turnaround guard, half/full duplex, CAT/serial PTT keyer, watchdog, and FT-847 uplink hold.

## 2. Comparison Matrix: OscarWatch, Direwolf, and UZ7HO SoundModem

| Stage | OscarWatch (current) | Direwolf (1.7 / 1.8) | UZ7HO SoundModem / QtSoundModem |
|-------|----------------------|----------------------|---------------------------------|
| Internal RX sample rate | 12 kHz (10 samples/bit) | 44.1 / 48 kHz or decimated (often 22.05 / 24 kHz) | 11.025 / 12 kHz (classic) or higher in HS builds |
| Input pre-emphasis / tilt | None (handled via multi-slicer tone gains only) | Multi-slicers (`A+`, `E+`) plus per-tone AGC | Explicit configurable RX pre-emphasis (`PreEmphasisDB` +6/+12 dB, `PreEmphasisAll` parallel bank) |
| Band-pass prefilter | Shared 61-tap Hamming (650 to 2750 Hz) cascaded into rectangular-window sinc in `AfskDirewolfDemod` | Windowed (Cosine / Hamming) band-pass prefilter per demodulator | Configurable FIR BPF (`BPF Width`, `BPF Taps`) |
| Demodulator profiles | Moving-sum I/Q + RRC I/Q (Profile A) + `atan2` phase rate (Profile B) + delay-line discriminator | Profile A (tone I/Q + RRC + per-tone AGC), Profile B (FM phase discriminator + LPF), Profiles E / F | Non-coherent matched filter / quadrature tone detectors + configurable post-detection LPF |
| Frequency-offset bank | Optional ±175 and ±350 Hz (5 channels total, ~4x CPU) | Optional multi-modem channels / shifted tone pairs | Dense parallel receiver pairs (`NRRcvrPairs`, `RcvrShift`, typically 30 to 60 Hz steps) |
| Clock recovery (DPLL) | 32-bit accumulator, integer-sample zero-crossing nudge, dual inertia | 32-bit accumulator (`nudge_pll`), locked/searching inertia, per-slicer DPLL | Symbol clock sync per parallel decoder pair |
| DCD (Carrier Detect) | Flag-only (2 consecutive `0x7E` flags + 100 ms hold) | HDLC flag DCD plus energy / squelch carrier detect | Tone energy / SNR threshold DCD plus HDLC state |
| Bit repair | Hard single/pair + soft pre-NRZI single/smeared-pair/double, UI frames only | `FIX_BITS` single and adjacent pair, UI and connected-mode frames | Error recovery on marginal frames, optional `NonAX25Frm` filter |
| Forward Error Correction | None | FX.25 (RX + TX) and IL2P (RX + TX) | FX.25 (RX only or RX + TX, `FX25TagCorr`) |
| TX tone twist / pre-emphasis | Flat (0 dB only) | Flat by default (external mixer or audio chain) | Built-in `HiToneRaise` (adjustable dB high-tone boost/cut) |
| TX shaping & CSMA | Integer-sample step transitions, 2 ms ramp, p-persistence CSMA, turnaround guard | Continuous phase, TXDELAY/TXTAIL, p-persistence CSMA, `DWAIT`, energy + flag busy sense | Continuous phase, TXDELAY/TXTAIL, CSMA, `HiToneRaise`, FX.25 framing |

## 3. Code-Level Issues Found in the Current Implementation

These are concrete defects or unintended interactions in the existing code that can be fixed with low risk before larger architectural changes:

### 3.1 Double Band-Pass Filtering Attenuates Frequency-Offset Channels
In `AfskSlicerBank.Process` (`OscarWatch.Core/Terminal/Modem/AfskSlicerBank.cs`), every sample first passes through the shared `AfskBandPassFilter` (650 to 2750 Hz), and the filtered result `x` is then passed to `ch.Direwolf.Process(x)`.

- `AfskDirewolfDemod` already runs its own band-pass prefilter tuned to `[MarkHz - skirt, SpaceHz + skirt]`.
- For the ±350 Hz offset channels, the tones sit at 850 / 1850 Hz and 1550 / 2550 Hz. The 61-tap shared Hamming filter (650 to 2750 Hz) has a ~500 Hz transition band, so its skirts already start rolling off the 850 Hz and 2550 Hz tones and their modulation sidebands before `AfskDirewolfDemod` sees them.
- **Fix**: Pass the raw resampled 12 kHz `sample` directly to `ch.Direwolf.Process(sample)` (with a light DC blocker if needed), keeping `AfskBandPassFilter` only for `AfskToneDemodulator` (or widening `AfskBandPassFilter` when offset channels are enabled).

### 3.2 Rectangular-Windowed Prefilters in `AfskDirewolfDemod`
`AfskDirewolfDemod.DesignBandPass` (`OscarWatch.Core/Terminal/Modem/AfskDirewolfDemod.cs`) constructs a truncated sinc with a **rectangular window**. A rectangular window has ~−21 dB first sidelobes and significant passband ripple (Gibbs phenomenon), which lets adjacent-band noise, CTCSS sub-audible tones, and FM hiss leak into the mixers.

- Direwolf applies a smooth window (Cosine or Hamming) to its band-pass prefilter.
- **Fix**: Apply a Hamming or Cosine window inside `AfskDirewolfDemod.DesignBandPass` (matching `AfskBandPassFilter.DesignBandPass`) and verify tap length against WA8LMF Tracks 1 to 4.

### 3.3 Missing Post-Discriminator Low-Pass Filter on Profile B
In `AfskDirewolfDemod.Process`, Profile B computes instantaneous phase via `Math.Atan2(centreQ, centreI)` and takes the raw first difference `phase - _previousPhase` as `PhaseRate`.

- Differentiation amplifies high-frequency noise at +6 dB/octave (the classic parabolic FM discriminator noise spectrum). Without a post-discriminator low-pass filter, sharp phase-noise spikes directly hit the Profile B slicers and DPLL.
- **Fix**: Filter `PhaseRate` through a baseband low-pass filter (for example a 2nd-order Butterworth around 650 to 800 Hz, or a short RRC filter matching Direwolf Profile B) before slicing.

### 3.4 `QualityPathCount` Omits Centre RRC and Phase Paths
In `AfskSlicerBank.cs`:

```csharp
public int QualityPathCount { get; } = BalancesADb.Length + BalancesBDb.Length + BalancesCDb.Length + 2;
```

This evaluates to 20, counting only the `AfskToneDemodulator` paths on the 0 Hz channel and omitting the 9 centre-channel RRC paths and 5 centre-channel Phase paths (34 centre paths in total). In `AfskReceiver.ResolveCluster`, `centrePaths` is computed as `g.Paths.Count(p => p < _bank.QualityPathCount)`. When a weak frame is decoded only by the centre RRC or Phase paths (indices 20 to 33), `centrePaths` is 0 and the quality calculation falls back to the offset-channel denominator (`g.Paths.Count / 3.0`), over-reporting or distorting the `Q%` shown to the operator.

- **Fix**: Track a boolean `IsCentre` on each `Path` (or place all 34 centre-channel paths before offset paths and compute `QualityPathCount` dynamically from `paths.Count(p => p.Channel.OffsetHz == 0)`).

## 4. Decoder (RX) Improvements

Ordered by expected real-world improvement on weak satellite passes (ISS / ARISS) and stressed terrestrial audio (WA8LMF Tracks 1 to 4):

### 4.1 Per-Tone AGC on the RRC (Profile A) Path (Direwolf)
Currently `AfskToneDemodulator.Correlator` has a per-tone fast-attack / slow-decay AGC (`AgcFastAttack = 0.50f`, `AgcSlowDecay = 0.0025f`), whereas `AfskDirewolfDemod` outputs raw un-normalised `Mark` and `Space` RRC envelopes.

- **Why it matters**: During satellite spin fading (QSB) or mobile flutter (WA8LMF Track 4), signal amplitude can swing by 10 to 20 dB within a single packet. Without AGC normalisation on the RRC path, `RawDemod` magnitudes in the faded portion of a frame look artificially weak compared to the strong portion. Because `FrameBitFixer.TrySmearedTonePair` gates candidate symbols against `median * UndecidedConfidenceFraction` (`0.50f`), a mid-frame fade confuses soft-decision ranking.
- **Improvement**: Add a Direwolf-style per-tone AGC path (and/or normalised difference `(Mark - Space) / (Mark + Space + eps)`) on the `AfskDirewolfDemod` RRC output, and normalise `RawDemod` against local envelope amplitude before passing it to `HdlcDecoder` and `FrameBitFixer`.

### 4.2 Pre-Emphasis / De-Emphasis Tilt Compensation Branch (UZ7HO `PreEmphasisAll`)
UZ7HO SoundModem's `PreEmphasisDB` (+6 dB / +12 dB) and `PreEmphasisAll` (running flat and pre-emphasised decoders in parallel) directly compensate for FM receiver de-emphasis circuits before the tone filters.

- **Why it matters**: Fixed tone-gain slicers (`RrcSpaceGains`, `BalancesADb`) equalise the *average* amplitude of 1200 Hz versus 2200 Hz, but they do not flatten the spectral tilt across each tone's modulation sidebands (roughly 600 to 2800 Hz). On heavily de-emphasised speaker audio (like WA8LMF Track 2 or handheld transceiver audio), steep rolloff skews pulse transitions and introduces inter-symbol interference.
- **Improvement**: Add a lightweight first-order pre-emphasis filter (`y[n] = x[n] - alpha * x[n - 1]`, with `alpha` around 0.6 to 0.85 at 12 kHz for ~+6 dB/octave across 1200 to 2200 Hz) feeding a dedicated fast RRC/Phase sub-bank, or expose a selectable RX audio profile (Flat / Speaker De-emphasised / Auto Parallel).

### 4.3 Sub-Sample Zero-Crossing Interpolation in `AfskClockRecovery` (and Optional 24 kHz Rate)
At `AfskDemodulator.SampleRate = 12000`, one 1200 baud bit is exactly 10 samples.

- **Current limitation**: `AfskClockRecovery.Push` detects transitions only at integer samples (`positive != _prevPositive`). A transition occurring anywhere between sample `n - 1` and sample `n` is snapped to sample `n`, injecting up to ±5% (±18°) of bit-period timing quantisation jitter on every edge, and up to 10% between consecutive edges.
- **Improvement (cheap, high value)**: Use linear interpolation between the previous demodulator sample `prevDemod` and current `demod` (`frac = prevDemod / (prevDemod - demod)`) to compute the exact fractional-sample phase error when nudging `_pll`. This costs one floating-point division per tone transition (at most once per bit) and eliminates most of the 12 kHz timing quantisation error.
- **Optional follow-up**: Evaluate moving the internal demodulator rate to **24 kHz** (20 samples/bit, exact 2:1 decimation from 48 kHz soundcards) once FIR convolutions are SIMD-vectorised (see 4.5).

### 4.4 Energy-Assisted DCD Alongside Flag DCD (Direwolf and UZ7HO)
Currently `HdlcDecoder.Dcd` only becomes `true` after **two consecutive `0x7E` flags** (`_flagRun >= 2`).

- **Three failure modes this causes**:
  1. On weak satellite packets or short TXDELAY preambles where only one opening flag decodes cleanly, `Dcd` remains `false` for the entire packet. `AfskClockRecovery` stays stuck in `SearchingInertia` (0.50) instead of `LockedInertia` (0.74), making the DPLL over-react to noise pulses inside the payload.
  2. `HdlcDecoder.OnFlag` (`HdlcDecoder.cs` line 135) only captures `rawDemod` for non-byte-aligned candidates when `Dcd` is `true`, so single-flag weak bursts with one disturbed bit-stuffing symbol are never sent to `FrameBitFixer.TryFixRawDemod`.
  3. `BuiltInModemTransport.WaitForChannelAsync` relies solely on `!_dcd` for CSMA, so OscarWatch can transmit over a busy FM channel carrying voice or a weak packet whose preamble flags were not decoded.
- **Improvement**: Add a fast in-band tone-energy / SNR carrier detector (comparing energy inside 1000 to 2400 Hz against an adaptive noise-floor estimate, or mark+space correlator energy versus out-of-band energy, as in Direwolf and UZ7HO):
  - Use **flag DCD** for tight DPLL locking once a flag is seen (and consider locking DPLL inertia after even a *single* valid flag while energy DCD is high).
  - Use **energy DCD OR flag DCD** for CSMA busy detection (with a user-configurable option or sensible hysteresis so open-squelch white noise does not permanently block transmit).

### 4.5 Fine-Grained UZ7HO Frequency-Offset Grid and SIMD Optimisation
`AfskFrequencyOffsetDecoders` currently spaces extra channels at ±175 and ±350 Hz (aimed at FM CAT Doppler steps), and `AfskReceiverPerformanceTests` records a **4.03x CPU increase** when offset decoders are enabled.

- **Narrowband offset gap**: UZ7HO SoundModem's `NRRcvrPairs` / `RcvrShift` typically spaces parallel decoders by **30 to 60 Hz** (for example ±40, ±80 Hz). Even a 60 to 80 Hz tone shift (from crystal drift, slightly off-tune SSB/FM receivers, or uncompensated residual Doppler) measurably degrades a 2.8-symbol RRC matched filter before the ±175 Hz channel takes over.
- **CPU optimisation**: `StreamingFir.Process` (`AfskDirewolfDemod.cs`) and `AfskBandPassFilter.Process` currently run scalar `for` loops. Using `System.Numerics.Tensors.TensorPrimitives.Dot` (or `Vector<float>`) on the already-doubled contiguous `_history` span will cut FIR cost by 3x to 5x on x64 AVX2 / ARM NEON.
- **Improvement**:
  1. Vectorise `StreamingFir`, `AfskBandPassFilter`, and `PolyphaseResampler` using `TensorPrimitives.Dot`.
  2. Use the freed CPU budget to offer selectable offset profiles (for example **FM Satellite**: ±175 / ±350 Hz; **Weak-Signal / Drift (UZ7HO-style)**: ±50 / ±100 Hz; or a combined hybrid grid).
  3. Skip running redundant `AfskToneDemodulator` moving-sum paths on offset channels where `AfskDirewolfDemod` RRC + Phase already dominates (verify on `AfskFrequencyOffsetTests` and `SpaceCorpusTests`).

### 4.6 Bit-Repair and Cluster-Combining Enhancements (`FrameBitFixer`, `AfskReceiver`)
OscarWatch's soft-decision pre-NRZI repair (`TryFixRawDemod`) is already ahead of basic hard-decision TNCs, but three extensions from Direwolf and modern soft-decoding practice remain:

1. **Support connected-mode (non-UI) frames in `FrameBitFixer`**: `IsPlausibleUi` currently rejects every frame where `!frame.IsUi`. Replacing or complementing this with `IsPlausibleAx25` (valid address fields, callsign check, valid AX.25 control byte, and valid PID when present, matching Direwolf's `hdlc_rec2.c`) enables bit recovery on connected-mode BBS, Winlink, and digipeater control frames (`SABM`, `UA`, `RR`, `I`).
2. **Cross-path soft-decision combining**: In `AfskReceiver.ResolveCluster`, when multiple paths emit same-length `RawDemod` arrays that fail FCS, normalise each array by its median `|demod|` and average them (diversity combining across Profile A, Profile B, and Correlator A) before running `TryFixRawDemod`. Noise spikes that hit one demodulator architecture often miss another.
3. **Corrupted opening/closing flag recovery**: If a single bit error hits the opening or closing `0x7E` flag, `HdlcDecoder` misses the frame boundary completely. When energy DCD is active and an expected frame ends without a clean flag (or exceeds `MaxFrameBytes`), scanning the recent raw symbol buffer for a 1-bit-corrupted `0x7E` pattern can recover packets lost to preamble/postamble noise.

### 4.7 FX.25 Forward Error Correction (RX)
Both Direwolf (1.6+) and UZ7HO SoundModem (1.13+) implement **FX.25**, which prepends a 64-bit correlation tag and appends Reed-Solomon parity bytes around a standard AX.25 frame.

- **Why it fits OscarWatch**: FX.25 is **100% backward-compatible** with legacy AX.25; stations without FX.25 decode the inner AX.25 frame normally, while FX.25 receivers gain 3 to 6 dB of weak-signal resilience against burst noise and fading.
- **Implementation outline**: Run a lightweight 64-bit correlation-tag matcher (allowing up to 6 to 8 bit errors in the tag, matching Direwolf and UZ7HO's `FX25TagCorr`) on the NRZI-decoded bit stream of the primary RRC/Phase paths. On tag match, collect the fixed-length Reed-Solomon block (`RS(255, 239)` / `RS(255, 223)` / `RS(255, 191)` shortened codes per the FX.25 specification), correct byte errors, and feed the recovered AX.25 frame into the normal cluster deduplicator.
- **Note on IL2P**: Direwolf 1.7+ also supports IL2P, which replaces HDLC bit-stuffing with scrambled fixed-structure Reed-Solomon blocks. Because IL2P is **not** backward-compatible with legacy AX.25 digipeaters such as ISS / ARISS, it should be treated as a separate, lower-priority mode for point-to-point or terrestrial links rather than a core 1200 baud satellite AX.25 upgrade.

## 5. Transmitter (TX) Improvements

On a 1200 baud FM satellite pass, transmit audio quality and channel access are often the difference between getting digipeated by the ISS on the first try or never breaking the receiver capture threshold.

### 5.1 Configurable TX Tone Twist / Pre-Emphasis (`HiToneRaise` in UZ7HO)
`AfskModulator` and `AfskStreamModulator` currently emit 1200 Hz (mark) and 2200 Hz (space) at **identical flat amplitude**.

- **The FM pre-emphasis problem**:
  - Feeding flat audio into a **flat data port** (9600 / DATA / ACC / USB-D, which bypasses the transceiver's +6 dB/octave mic pre-emphasis) causes the receiver's −6 dB/octave de-emphasis to attenuate the 2200 Hz space tone by ~5.3 dB relative to the 1200 Hz mark tone.
  - Conversely, feeding flat audio into a **microphone input** that already applies +6 dB/octave pre-emphasis boosts 2200 Hz by ~5.3 dB; if the operator sets level on 1200 Hz, the 2200 Hz tone over-deviates and clips the FM limiter.
- **Improvement**: Add a configurable **TX Twist (High-Tone Gain)** parameter in dB (matching UZ7HO's `HiToneRaise`, range −6 dB to +6 dB, default 0 dB flat), with clear presets in Terminal settings:
  - **Flat (0 dB)**: Standard default for rigs that match input and output emphasis.
  - **Data port (+4 dB to +5 dB)**: Boosts 2200 Hz (or equivalently attenuates 1200 Hz so peak output never clips `[-1, +1]`) to match FM receiver de-emphasis.
  - **Mic input (−3 dB to −5 dB)**: Pre-attenuates 2200 Hz when a rig's mic pre-emphasis is overly aggressive.
- **Amplitude transition hygiene**: When mark and space have different amplitudes, ramp the amplitude smoothly over 1 to 2 samples at tone changes (or pass through a gentle TX filter) so step changes in amplitude do not create broadband clicks.

### 5.2 Fractional-Sample Bit Timing and TX Band-Limiting (`AfskStreamModulator`)
In `AfskStreamModulator.Render` (`OscarWatch.Core/Terminal/Modem/AfskStreamModulator.cs`), the bit boundary is rounded to the nearest integer sample via `(long)(n / _samplesPerBit)`.

- **Timing jitter**: At 44.1 kHz (`36.75` samples/bit), snapping frequency switches to integer samples introduces up to ±0.5 sample timing jitter per transition, and an instantaneous step in frequency creates higher-order audio harmonics above 3 kHz.
- **Improvement**:
  1. Integrate exact fractional phase across bit boundaries (`phase += frac * oldStep + (1 - frac) * newStep` on the boundary sample), eliminating fractional-rate timing jitter at 44.1 kHz.
  2. Add an optional gentle **TX band-pass / low-pass filter** (300 to 3000 Hz, linear-phase FIR) or brief raised-cosine frequency transition (~10% of a symbol) to keep audio harmonics out of the transmitter's FM limiter and adjacent channels without closing the Bell 202 eye.

### 5.3 Channel Access Upgrades: Energy CSMA and `DWAIT` (`BuiltInModemTransport`)
In `BuiltInModemTransport.WaitForChannelAsync`:

```csharp
if (!_dcd && !InGuard() && _random.Next(256) <= modem.Persist)
    return true;
```

- **Energy-based busy sense**: Combining energy DCD (section 4.4) with flag DCD stops OscarWatch from keying over weak stations, voice transmissions, or partially decoded packets on shared half-duplex frequencies like 145.825 MHz.
- **`DWAIT` (post-DCD quiet delay)**: Direwolf and standard KISS TNCs wait a configurable `DWAIT` period (typically 0 to 200 ms, default 0 to 100 ms) after *another station's* DCD drops before starting p-persistence slot rolls. OscarWatch currently has `TurnaroundGuardMs` after its *own* transmission, but no `DWAIT` after receiving another station. Adding `DWAIT` reduces collisions with immediate digipeater replies and connected-mode ACKs.
- **Audio buffer tail safety**: `BuiltInModemTransport.TransmitBatchAsync` waits for `_audio.WaitForDrainAsync` plus `_audio.OutputLatencySeconds` before unkeying PTT. On some USB audio drivers, reported latency can under-estimate actual playback buffer drain. Ensuring at least 1 to 2 clean TXTAIL flags (plus a short configurable post-ramp silent pad before unkeying) protects the closing flag from PTT tail truncation.

### 5.4 TX Calibration and Deviation Aids
Over-deviation (clipping the FM transmitter's deviation limiter) is the single most common reason 1200 baud uplinks fail to digipeat on satellites.

- `AfskModulator.TestTone` currently supports `Alternating`, `Mark`, and `Space`.
- **Improvement**:
  - Make `TestTone` respect the configured **TX Twist** setting so operators can verify both 1200 Hz and 2200 Hz deviation balance with a second receiver or SDR.
  - Add a **Dual-Tone / Alternating Calibration** note in the Terminal test-tone UI explaining target FM deviation (~3 kHz peak on 25 kHz wide FM, ~1.5 to 2 kHz on 12.5 kHz narrow FM, and checking that mark and space sound equal on a de-emphasised monitor receiver).

### 5.5 FX.25 Transmit Support (Optional, Per-Profile)
Once FX.25 receive is implemented, adding optional FX.25 transmit (`Off`, `RX only`, `RX + TX`, matching UZ7HO) is straightforward: wrap the HDLC-encoded frame in the shortest matching FX.25 Reed-Solomon block and correlation tag.

- Keep FX.25 TX **off by default** on congested shared satellite digipeaters (such as ISS / ARISS), where the extra 16 to 64 parity bytes increase airtime and collision probability, and allow enabling it per profile or for point-to-point links with Direwolf / UZ7HO peers.

## 6. Recommended Implementation Phases and Verification Gates

Every change to the modem should be gated by the existing automated test suites documented in [terminal-builtin-modem-testing.md](terminal-builtin-modem-testing.md).

### Phase 1: Low-Risk Fixes and Vectorisation (Completed)
1. Fixed `AfskSlicerBank.QualityPathCount` so all 34 centre-frequency paths (including RRC and Phase) count toward `Q%`.
2. Bypassed the shared `AfskBandPassFilter` on frequency-offset `AfskDirewolfDemod` channels (keeping it on the 0 Hz centre channel where it adds out-of-band noise rejection) and zeroed DC gain in `AfskDirewolfDemod.DesignBandPass`. Benchmarking showed that replacing Direwolf's truncated sinc with a Hamming or cosine window at the same narrow skirt (`PrefilterBaudFraction = 0.155`) slightly attenuated mark/space sidebands and regressed Track 1 and Track 3, so the truncated sinc was retained.
3. Added a 3-tap median click suppressor (`Median3`) to Profile B (`AfskDirewolfDemod.PhaseRate`). Linear IIR and FIR post-discriminator LPFs smeared single-sample FM threshold clicks and closed the already RRC-filtered eye on `IssWeakCqRecordingTests`, whereas `Median3` rejected isolated clicks without blurring the eye and improved Track 3 at 8 dB Eb/N0 from 4 to 6 of 100.
4. Vectorised `StreamingFir`, `AfskBandPassFilter`, and `PolyphaseResampler` using `System.Numerics.Vector<float>` (`SimdDot`), cutting the offset-bank CPU ratio in `AfskReceiverPerformanceTests` from ~4.0x down to 1.15x in Release mode.

**Measured results**: 409 of 409 Terminal tests pass (including `IssWeakCqRecordingTests`); WA8LMF Track 3 scores 100/100 down to 12 dB, 96/100 at 10 dB, and 6/100 at 8 dB; Track 4 scores 109 frames (gate 105); Track 1 scores 1004 bit-fix-off and 1016 single-bit-fixed (gate 995).

### Phase 2: Weak-Signal RX Upgrades (Completed)
- Sub-sample zero-crossing interpolation in `AfskClockRecovery` (also extended fixed-LO tone-offset tolerance past +500 Hz).
- High-inertia DPLL companions (`B0H`, `R0H`, `R+3H`, `RAGCH`, `P0H`, `0.88 / 0.65`) on the 0 Hz bank.
- Cross-path soft-decision combining (`AfskReceiver.TryCombineSoftPaths` + `FrameBitFixer.TryFixCombinedRawDemod`), single-flag `rawDemod` capture in `HdlcDecoder`, and corrupted opening/closing `0x7E` flag recovery (`TryRecoverCorruptedFlag`, `TryExtractBeforeAbort`).
- Per-tone fast-attack/slow-decay AGC (`RrcAgc`, `RAGC` / `RAGCH` paths) on `AfskDirewolfDemod` Profile A.
- UZ7HO-style first-order RX pre-emphasis branch (`PE`, `alpha = 0.92` on band-passed 12 kHz audio, ~+5 dB from 1200 to 2200 Hz) feeding dedicated 0 Hz matched-filter, RRC, AGC, and phase slicers.
- Scale-independent tone-dominance `EnergyDcd` (with hysteresis, staying false on open-squelch white noise) wired alongside HDLC `FlagDcd` in `AfskReceiver.Dcd`.
- Connected-mode AX.25 plausibility (`FrameBitFixer.IsPlausibleAx25`) enabling bit repair on I, S (`RR`, `RNR`, `REJ`, `SREJ`), and U (`SABM`, `SABME`, `DISC`, `DM`, `UA`, `FRMR`, `XID`, `TEST`) frames as well as UI frames.
- Selectable frequency-offset presets (`AfskFrequencyOffsetPreset`: `SatelliteFm` ±175 / ±350 Hz, UZ7HO-style `NarrowDrift` ±50 / ±100 Hz, and `Hybrid` ±75 / ±175 / ±350 Hz).
- **Measured results**: 414 of 414 Terminal tests pass with 0 open-squelch false positives; WA8LMF Track 1 rose to **1012 bit-fix-off / 1026 single-bit-fixed** (up from 1005 / 1016), Track 2 rose to **1000 bit-fix-off** (up from 987, gate 970), Track 3 weak-signal curve improved to **99/100 at 10 dB** (up from 96) and **13/100 at 8 dB** (up from 4), and Track 4 scored **111 frames (110 clean, 1 fixed)** (up from 109).

**Gates**: Raise `Wa8lmfBenchmarkTests` Track 1 / Track 2 / Track 4 gates and Track 3 8 to 10 dB Eb/N0 gates after measuring gains; verify `DirewolfInteropTests` stays at or above Direwolf 1.8.1 on `gen_packets -n 100`; verify `SpaceCorpusTests` and `FrameBitFixerTests` (confirming false-positive rate on pure noise stays zero).

### Phase 3: Transmitter and CSMA Upgrades (Completed)
- Added configurable 1200 AFSK TX tone twist (`TxTwistDb`, −6.0 to +6.0 dB, UZ7HO `HiToneRaise` style, default 0.0 dB flat) to `AfskModulator`, `AfskStreamModulator`, `TerminalBuiltInModemSettings`, `TerminalBuiltInModemViewModel`, `TerminalSettingsWindow.axaml` (with all 10 locale `.resx` files), and `TestTone`.
- Added exact fractional-sample phase integration across bit boundaries (eliminating ±0.5-sample jitter at 44.1 kHz), smooth envelope slewing between twisted tones, and a gentle 3200 Hz Butterworth TX low-pass filter (`bandLimit: true`) in `AfskStreamModulator`.
- Wired `DwaitMs` (0 to 1000 ms, default 0 ms) into `BuiltInModemTransport.WaitForChannelAsync` alongside `TurnaroundGuardMs` and energy-assisted `Dcd`.

**Gates**: Unit tests cover TX twist amplitude accuracy and clean decode across 44.1 / 48 kHz, band-limited stream modulation, settings clamping/NaN fallback, and half-duplex `DWAIT` hold timing; on-air / dummy-load hardware smoke test remains recommended before a release.

### Phase 4: FX.25 Forward Error Correction (Completed)
- Implemented $\text{GF}(2^8)$ (`0x11D`, `fcr = 1`) Reed-Solomon encoding and Berlekamp-Massey / Chien / Forney decoding in `ReedSolomon.cs` supporting 16, 32, and 64 check bytes across all shortened block lengths.
- Implemented all 11 standard Stensat FX.25 v01.06 correlation tags (`0x01` through `0x0B`), `Fx25Codec` encoder, and streaming bit-level `Fx25Decoder` (matching up to 6 tag bit errors, compatible with Direwolf and UZ7HO SoundModem).
- Wired `Fx25Mode` (`Off`, `RxOnly` default, `RxAndTx`) into `AfskSlicerBank` (7 primary 0 Hz paths), `AfskReceiver` (automatic deduplication with HDLC), `BuiltInModemTransport`, `TerminalBuiltInModemSettings`, `TerminalBuiltInModemViewModel`, `TerminalSettingsWindow.axaml`, and all 10 locale `.resx` files.
- Verified with unit tests in `Fx25CodecTests` (RS correction up to `T/2` bytes, legacy AX.25 backward compatibility, deduplication, and 5-byte payload + 4-bit tag burst recovery where legacy AX.25 fails).

## 7. Benchmark Reference vs Direwolf (10 December 2026)

Snapshot recorded after adding RRC per-tone AGC and the UZ7HO-style RX pre-emphasis branch (Release build, 411 of 411 Terminal tests passing, 0 open-squelch false positives) alongside published Direwolf 1.7 / 1.8 typical figures:

| Benchmark | OscarWatch (current) | Direwolf (1.7 / 1.8 typical) | Notes |
|-----------|----------------------|------------------------------|-------|
| WA8LMF Track 1 (bit fix off) | **1012** | ~1005 to 1018 | Right alongside Direwolf; well ahead of classic hardware TNCs (~800 to 900) |
| WA8LMF Track 1 (single-bit fix) | **1026** | ~1020 to 1035 | Same top tier |
| WA8LMF Track 2 (de-emphasised, bit fix off) | **1000** | ~1000 to 1010 | Closed the de-emphasis gap (+13 frames from 987) with RRC AGC and the `PE` branch |
| WA8LMF Track 3 (20 / 14 / 12 dB Eb/N0) | **100 / 100 / 100** | 100 / 100 / 100 | Clean |
| WA8LMF Track 3 (10 dB / 8 dB Eb/N0) | **99 / 13** | Comparable cliff (~95 to 100 at 10 dB) | Up from 96 / 4 before Phase 1 and Phase 2 |
| WA8LMF Track 4 (mobile fading) | **111** (1 fixed, 110 clean) | Comparable | Gate 105; up from 109 (2 fixed) |
| Direwolf `gen_packets -n 100` (bit fix off) | **73+** (73 pre-upgrade) | **72** (Direwolf 1.8.1) | Recorded in [terminal-builtin-modem-testing.md](terminal-builtin-modem-testing.md) |
| Satellite / FM Doppler offsets | 5-bank (±175 / ±350 Hz) | Single centre channel by default | Built-in advantage for satellite passes |
| FX.25 / IL2P FEC | FX.25 RX + optional TX (11 standard tags, RS 16/32/64) | FX.25 and IL2P (RX + TX) | Backward-compatible FX.25 shipped in Phase 4 (RX on by default, TX opt-in) |

