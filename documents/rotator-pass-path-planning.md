# Whole-pass rotator path planning: design and implementation plan

> **Tracks:** [GitHub Issue #323: Plan the rotator path for a whole pass](https://github.com/magicbug/OscarWatch-Tracker/issues/323)
> **Status:** Revised design, ready for implementation

---

## 1. Context and problem statement

Today, OscarWatch combines two local mechanisms when driving a rotator during a satellite pass:

1. **`KeyholePlanner`** (`OscarWatch.Core/Rotator/KeyholePlanner.cs`) runs on `SetActivePass` or a target change. It builds a 1 Hz `PassProfile` from AOS to LOS, and only when `KeyholeAvoidanceEnabled` is true, the rotator is not azimuth-only, and elevation range is 0° to 180°. A pass whose `MaxElevationDeg` is below `KeyholeThresholdDeg` is always Normal. For a keyhole pass, `Analyse` compares signal loss for azimuth offset 0° versus 180° using `ShortestAngularDistance`. A constant 180° offset does not change that distance, so `normalLoss` always equals `flippedLoss` and `Analyse` never chooses `FlippedStart`. Live tracking therefore never auto-flips today. Controller tests inject flipped plans. `KeyholePlanner` also ignores elevation slew and does not model a true over-the-top transition through 90° elevation.
2. **`RotatorAzimuthPlanner`** (`OscarWatch.Core/Rotator/RotatorAzimuthPlanner.cs`) runs tick-by-tick at about 1 Hz inside `RotatorController.TryTrack(...)`. It uses the last commanded azimuth (or last polled azimuth), the current compass azimuth, an optional few-seconds-ahead azimuth, and `RemainingPathCrossesNorthEastToWest` against `LosAzimuthDeg`.

Pass profiles are built today only inside `RecomputeKeyholePlan`, and only when a propagator, ground station, active pass, and cached target are all present. Ordinary tracking uses live `GetLookAngles`, not the profile. `PassProfileBuilder` skips failed samples and returns `null` only when more than half fail, so a returned profile can still contain gaps.

Moon tracking is out of scope. EME keeps today's az/el commands. Help already states that keyhole avoidance is not used for the Moon.

### Concrete failure modes of the current local rules

1. **Short north crossing on a 360° rotator triggers a full 360° unwind**
   On a 360° rotator (`[0°, 360°]`), a pass that grazes across north (for example `5° → 1° → 359.3° → 0° → 5°`) crosses the `0°/360°` stop by less than 1° (often smaller than `MovementThresholdDeg` and well inside antenna beamwidth). A north stop on a 360° range does not use `AzimuthEndStopGuard`, so tracking commands `359.3°` and the rotator unwinds through south.
2. **Mid-pass 360° unwind on a 450° rotator when AOS is between 45° and 90°**
   `RotatorAzimuthPlanner.EastDescentMaxDeg` is `45°`. A pass starting at `80°` and descending through north to `340°` (`80° → 50° → 40° → 0° → 340°`) fits continuously inside `[340°, 440°] ⊂ [0°, 450°]`. Because `80° >= 45°`, tracking starts in the primary band (`80°`), then at `44°` jumps `+360°` to `404°` mid-pass.
3. **Pass crossing both the 0° end and the 450° end**
   A pass sweeping clockwise across north and past east (for example `350° → 0° → 45° → 90° → 100°`) spans `110°` across `[350°, 460°]`. It cannot stay in normal `[0°, 450°]` without hitting either the `0°` or `450°` end stop. On a 180° elevation rotator, flipping the pass (`az + 180°`, `180° − el`) maps it to `170° → 180° → 225° → 270° → 280°`: one continuous path with zero unwinds.
4. **Starting antenna position is ignored**
   If a pass fits cleanly in both the primary band (for example `10° → 50°`) and the extended band (`370° → 410°`), the current rules do not prefer the path starting closest to where the antenna already sits at planning time. After a target change, `_lastAzimuth` is cleared. Some controllers report overlap headings as compass `0°` to `360°`, so a poll of `20°` must not hide a last command of `380°`. Park already uses `MechanicalAzimuthForPark` for that reason.
5. **Keyhole planner does not model mechanical azimuth travel**
   Compass-shortest azimuth rates cannot tell a 360° rotator that staying at zenith will outrun the azimuth axis. Whole-pass planning should implement the intended whole-pass flip when that reduces mechanical lag. It should not copy the current `0°` versus `180°` comparison. Turning whole-pass planning on with keyhole avoidance also on is therefore a live behaviour change: zenith passes can start flipped, which does not happen today.

### Draft issues this revision corrects

The earlier draft used Viterbi/DP, waypoint replay, and several statements that do not match the code:

- Property 7 in `RotatorControllerKeyholeTests` (`FeatureDisabled_MeansNormalTracking_NoKeyholeActive`) only checks that keyhole status flags stay off. It does not assert `el <= 90` or that `az + 180` was never sent. The no-flip invariant when `KeyholeAvoidanceEnabled` is false is still required. Implementation should add an explicit command assertion.
- Tracking uses live look angles. Replaying 1 Hz AOS-LOS waypoints would miss track-start before AOS (default `-3°`) and a mid-pass join.
- Mid-pass join is already a Smart 450 case (`Smart450_mid_pass_join_at_34_deg_uses_extended_before_west_jump`).
- Help lives in the website repo (`docs/rotators.md`, `docs/passes.md`, and the Moon note in `docs/eme.md`).

---

## 2. Goals, acceptance criteria and non-goals

### Goals (from Issue #323)

- Before tracking starts, compute a whole-pass mechanical branch from:
  - Pass profile (`PassProfile`: 1 Hz sky az/el from AOS to LOS, or from the join sample to LOS),
  - Rotator type, azimuth range (`360°` or `450°`, plus `AzimuthEndStopDeg` and `SmartAzimuth450`),
  - Rotator elevation range (`0°` to `90°`, `0°` to `180°` when flip is permitted, or azimuth-only),
  - Axis speeds (azimuth and elevation slew rates),
  - Calibration offsets (`AzimuthOffsetDeg`, `ElevationOffsetDeg`),
  - Step size (`MovementThresholdDeg`),
  - Antenna position at planning time (overlap-aware mechanical heading, else park).
- Prefer the continuous path that starts closest to where the antenna already is.
- Absorb a small north (or end-stop) overshoot inside the travel limits and step size instead of commanding a 360° unwind.
- Clip elevation to the rotator's minimum and maximum.
- Keep 450° overlap results for FO-29 and RS-44 class passes.
- When keyhole avoidance is on, choose a whole-pass flip from mechanical followability, not from the current compass-shortest keyhole comparison.

### Acceptance criteria

1. A short north crossing on a 360° rotator does not command a 360° unwind.
2. A pass that would cross both the 0° end and the 450° end follows one continuous path when a continuous path exists (450° overlap, a permitted flip, or overshoot within `MovementThresholdDeg`). If no continuous path exists, the unavoidable unwind is placed at the lowest-elevation feasible point.
3. The plan is computed from the pass profile before tracking starts, and tracking follows that branch using live look angles.

### Setting

Add `RotatorSettings.WholePassPathPlanning`, default **true**.

- When on, and a pass profile can be built, tracking follows the planned branch.
- When off, tracking, preview, and pre-position stay as they are today (`KeyholePlanner` plus `RotatorAzimuthPlanner`).
- Operators can turn the new planner off without changing keyhole or Smart 450° settings.
- `System.Text.Json` keeps the property initializer when the key is missing, so older `settings.json` files load as `true` if the property is declared `= true`.
- `SettingsViewModel` writes a new `RotatorSettings` object on save. The new flag, and every other rotator field, must be copied there or a save will reset it.

### Non-goals and preserved invariants

- Do **not** remove `RotatorAzimuthPlanner` or `KeyholePlanner` public or internal APIs that have existing unit and property tests. Keep both as the real-time path when whole-pass planning is off, when no pass profile is available, or when planning fails.
- When `KeyholeAvoidanceEnabled` is false, the controller must never command `el > 90°` or `az + 180°`. Strengthen tests so this is asserted on commanded positions, not only on keyhole status flags.
- Do **not** bypass `AzimuthEndStopGuard` for non-north end stops (`AzimuthEndStopDeg != 0`). Commanding the stop itself remains allowed.
- Do **not** change wire protocols or individual rotator drivers.
- Do **not** apply whole-pass planning to Moon tracking.
- v1 does **not** switch between normal and flipped mid-pass. A pass is whole-pass normal or whole-pass flipped.
- Do **not** add a separate elevation slew-rate setting in this change.

---

## 3. Core algorithm: candidate whole-pass paths

Score a small set of whole-pass candidate paths. Do not search a per-sample state graph.

### 3.1 Coordinate system and preprocessing

Build a 1 Hz `PassProfile` with `PassProfileBuilder` (same AOS-to-LOS sampling as keyhole). For a mid-pass join, drop samples before the current time and plan from the current sample to LOS.

If the builder returns `null`, fall back. If the profile has a time gap longer than 2 s, or a consecutive sky-azimuth step whose shortest distance is 180° or more, resample that span from the propagator at 5 Hz or finer before unwrapping. Near zenith, satellite azimuth can change by more than 180° in one second, and a shortest-step unwrap would then reverse the path.

For each profile point `(t_i, skyAz_i, skyEl_i)`:

1. **Apply calibration offsets** (same as tracking today):
   - `calAz_i = Normalize360(skyAz_i + AzimuthOffsetDeg)`
   - `calEl_i = IsAzimuthOnly ? 0 : skyEl_i + ElevationOffsetDeg`
2. **Stop-relative azimuth**:
   - Let `s_stop = AzimuthEndStopDeg` (`0` for standard north-stop rotators).
   - Map into stop-relative coordinates: `a_i = Normalize360(calAz_i - s_stop)` in `[0, 360)`.
   - Effective mechanical travel span in stop-relative coordinates is `[0, A_max]` where:
     - `A_max = 450` when `SmartAzimuth450 && SupportsSmartAzimuth450` (`AzimuthRange == Deg450`, `AzimuthEndStopDeg == 0`, not `AntRunner`),
     - `A_max = 360` otherwise.
   - Wire command from a planned stop-relative azimuth `u` in `[0, A_max]`:
     - If `s_stop == 0`: command `u` (preserving `361°` to `450°` overlap).
     - If `s_stop != 0`: command `Normalize360(u + s_stop)` in `[0, 360)`. The end-stop guard still decides whether that GOTO is allowed.
3. **Elevation clipping**:
   - Normal elevation: `e_norm_i = Clamp(calEl_i, E_min, E_max)` with `E_min = 0` and `E_max = 90` or `180`. Azimuth-only forces `0`.
   - Flipped elevation, when flip is allowed: `e_flip_i = Clamp(180 - calEl_i, E_min, E_max)`.

AntRunner stays on compass commands. The GRBL driver already chooses the wrap with `GrblCommandFormatter.ResolveMachineX`. Do not plan a 450° overlap or an end-stop clamp for AntRunner. Whole-pass planning may still absorb a small north graze for AntRunner only if that does not fight the driver wrap; the safe v1 rule is to leave AntRunner on compass commands and today's fallback.

### 3.2 Unwrap, then build candidate paths

Unwrap the calibrated stop-relative azimuth sequence with shortest-step deltas so a north cross is continuous. For example `20° → 0° → 340°` becomes `20° → 0° → -20°`. Use the resampled profile from section 3.1 when a 1 Hz step is ambiguous.

Let `U_i` be that unwrapped sequence. A candidate path is `U_i + 360° * k` for an integer `k`, optionally after a whole-pass flip. In practice only the shifts that can land inside `[0, A_max]` need trying:

1. **Normal primary:** the shift that keeps the path in the primary turn when that is feasible (`k` chosen so AOS maps near `a_0`).
2. **Normal extended:** primary plus `360°`, only when Smart 450 overlap is supported.
3. **Whole-pass flipped:** sky azimuth plus `180°`, then the same unwrap and primary mapping. Allowed only when `!IsAzimuthOnly && ElevationRange == Deg180 && KeyholeAvoidanceEnabled`.
4. **Flipped extended:** flipped unwrap plus `360°`, under the same flip gate and Smart 450 gate.

A candidate is **continuous** if every sample stays in `[0, A_max]`, or only overshoots an end stop by at most `MovementThresholdDeg`. Those overshoot samples clamp to the nearer stop. On a 360° north-stop rotator, clamp a graze to `0°` rather than `360°`. On a 450° rotator, `360°` is inside travel and may be commanded. Overshoot absorption is exactly `MovementThresholdDeg`, matching the issue wording "travel limits and step size". Do not add a separate 2° margin.

If no shift keeps the path continuous, the candidate is discontinuous: it must unwind at some sample. Among discontinuous placements, put that unwind at the lowest sky-elevation sample where both sides of the jump are inside travel.

Flipped candidates:

- Keyhole threshold still gates zenith-driven whole-pass flips. If `Pass.MaxElevationDeg >= KeyholeThresholdDeg`, compare mechanical followability of the best normal path and the best flipped path. Prefer flipped when it reduces time where required mechanical slew exceeds the sample interval. Required azimuth motion is the mechanical delta on the candidate path, not `ShortestAngularDistance` of compass bearings.
- A travel-limit flip may also be chosen when keyhole avoidance is on, even below the threshold, and only when neither normal primary nor normal extended is continuous. That is the continuous solution for AC2 on 450°/180° mounts, for example `350° → 0° → 100°`. Do not flip a mid-elevation pass that already has a continuous normal path.
- With keyhole avoidance off, never generate flipped candidates.

Axis rates on planner options are `AzimuthSlewRateDegPerSec` and `ElevationSlewRateDegPerSec`. Both default to `RotatorSettings.SlewRateDegPerSec`. Use the actual `Δt` between profile samples, which may exceed 1 s when a sample failed. Use `max(azimuthTime, elevationTime)` when estimating whether a move can finish in that interval, and when computing pre-position lead time.

### 3.3 Scoring

Apply this order:

1. Prefer a continuous path over a path that needs an unwind.
2. Among continuous paths, prefer the one that stays within axis slew rates (especially near high elevation).
3. Prefer the continuous, followable path whose first mechanical heading is closest to the current antenna azimuth. Use mechanical difference on `[0, A_max]`, not compass-shortest distance, so `10°` and `370°` are different starts.
4. Prefer less total clamp error.
5. Prefer less total mechanical travel.
6. If normal and flipped are otherwise equal, stay normal.

If no continuous path exists, choose the feasible path that places the unavoidable unwind at the lowest-elevation point, then follow the same start-distance and travel tie-breakers.

A FO-29 class pass from park `0°` still chooses the overlap path (`380°` at AOS `20°`), because the primary unwrap does not fit. Pre-position then slews from park to that start.

```mermaid
flowchart TD
  profile[PassProfile AOS to LOS]
  unwrap[Unwrap sky azimuth]
  candidates[Build candidate paths]
  score[Score continuous then start distance]
  plan[Lock branch for the pass]
  tick[Live look angles each tick]
  map[Map onto planned branch]
  send[Dead-band end-stop arrival retry]
  fallback[Local KeyholePlanner and RotatorAzimuthPlanner]

  profile --> unwrap --> candidates --> score --> plan --> tick --> map --> send
  profile -->|setting off or plan failed| fallback
```

### 3.4 Walkthrough of key scenarios

| Scenario | Rotator | Current behaviour | Whole-pass plan |
|---|---|---|---|
| `5° → 1° → 359.2° → 1° → 5°` (short north graze) | 360° / 90° | Commands `359.2°`, then a 360° unwind | Holds `0°` across `359.2°` (`err = 0.8°` at default 1.0° step), 0 unwinds |
| `80° → 50° → 40° → 0° → 340°` | 450° / 90° | Starts at `80°`, jumps to `404°` at `44°` | Starts at `440°`, then `410° → 400° → 360° → 340°`, 0 unwinds |
| `350° → 0° → 45° → 90° → 100°` | 450° / 180° (flip on) | Hits `450°` stop at `90°`, unwinds to `100°` | Flipped `170° → 180° → 225° → 270° → 280°`, 0 unwinds |
| `350° → 0° → 45° → 90° → 100°` | 450° / 180° (flip off) | Hits `450°` stop, unwinds | No continuous path; unwind at lowest elevation |
| `350° → 0° → 45° → 90° → 91°` | 450° / 90° (no flip) | Hits `450°` stop at `90°`, unwinds to `91°` | Holds `450°` at `91°` (`err = 1°`), 0 unwinds |
| `10° → 30° → 50°` (antenna currently at `380°`) | 450° / 90° | Commands `10°` (370° slew) unless last command already sits in overlap | Starts at `370° → 390° → 410°` (10° initial slew) |
| `10° → 30° → 50°` (antenna currently at `0°`) | 450° / 90° | Commands `10° → 30° → 50°` | Starts at `10° → 30° → 50°` (10° initial slew) |
| `20° → 0° → 340° → 232°` (FO-29 class) | 450° / 90° | `380° → 360° → 340° → 232°` | Same: `380° → 360° → 340° → 232°` |
| RS-44 northbound, LOS still about `20°` | 450° / 90° | Stays in the primary band | Same: stays primary |
| Mid-pass join at `34°`, later west of north | 450° / 90° | Uses overlap from the join | Same branch, planned from the join sample |
| Zenith pass whose mechanical azimuth rate exceeds slew | 360° / 180° (flip on, above threshold) | Current `KeyholePlanner` does not flip | Whole-pass flipped from AOS when that reduces lag |

v1 does not do a mid-pass over-the-top switch through `el = 90°` while staying on the sky azimuth. Zenith keyhole in v1 is a whole-pass flip, matching today's intended flipped-start behaviour.

### 3.5 Live mapping onto the planned branch

Tracking does not replay waypoints. `MapLive` takes the live sky az/el and applies the locked branch:

1. Apply the same calibration offsets as section 3.1.
2. If the branch is flipped, replace azimuth with `Normalize360(calAz + 180)` and elevation with `180 - calEl`.
3. If the branch is extended, command `mappedAz + 360` when that value is `<= A_max`; otherwise command `mappedAz`. That is how FO-29 stays at `380°` near AOS and later commands `232°` after leaving the overlap.
4. If the plan absorbs overshoot and the live heading is past a stop by at most `MovementThresholdDeg`, command that stop. If live overshoot exceeds the margin, do not clamp; command the unclamped heading on the planned branch. A late unwind is preferable to pointing tens of degrees off the satellite.
5. Clip elevation to `[E_min, E_max]`.

`MapLive` must use live angles before AOS and after LOS while elevation is still at or above `TrackStartElevationDeg`. It must not snap to the AOS waypoint.

### 3.6 Performance

Candidate scoring walks each profile once per candidate (at most four paths), plus any local resample near zenith. For `N = 1200` samples that is a few thousand comparisons. Execution should stay well under 5 ms, excluding propagator time for the profile itself.

---

## 4. Proposed architecture and types

All pure planning code lives in `OscarWatch.Core/Rotator/` and `OscarWatch.Core/Models/` so it is UI-independent and testable without the controller.

### 4.1 New models (`OscarWatch.Core/Models/`)

- **`RotatorPassPlanOptions`**:
  - `RotatorType Type`
  - `double MaxAzimuthDeg` (`360` or `450`)
  - `int AzimuthEndStopDeg` (`0` to `359`)
  - `bool UseSmartAzimuth450`
  - `double MinElevationDeg` (`0`)
  - `double MaxElevationDeg` (`90` or `180`)
  - `bool IsAzimuthOnly`
  - `bool AllowElevationFlip`
  - `double KeyholeThresholdDeg`
  - `double AzimuthSlewRateDegPerSec`
  - `double ElevationSlewRateDegPerSec`
  - `double MovementThresholdDeg`
  - `double OvershootAbsorptionDeg` (equal to `MovementThresholdDeg`)
  - `double AzimuthOffsetDeg`
  - `double ElevationOffsetDeg`
  - `double StartAzimuthDeg` (overlap-aware mechanical az, or park az)
  - `double StartElevationDeg` (current mechanical el, or park el)
  - Factory helper: `RotatorPassPlanOptions.FromSettings(RotatorSettings settings, double? currentAzDeg, double? currentElDeg)`
  - `FromSettings` sets `UseSmartAzimuth450` from `settings.SmartAzimuth450 && settings.SupportsSmartAzimuth450`, and `AllowElevationFlip` from keyhole, 0° to 180° range, and not azimuth-only.

- **`RotatorPassBranch`**: chosen whole-pass mode (`NormalPrimary`, `NormalExtended`, `FlippedPrimary`, `FlippedExtended`), plus whether overshoot clamp is used.

- **`MappedCommand`** (readonly record struct): `CommandAzimuthDeg`, `CommandElevationDeg`, `CompassAzimuthDeg`, `IsFlipped`, `IsOvershootClamped`.

- **`RotatorPassWaypoint`** (readonly record struct), for preview and diagnostics, not for tick-by-tick replay:
  - `DateTime Utc`
  - `double CommandAzimuthDeg` (wire-ready, post-offset, in `[0, MaxAzimuthDeg]`)
  - `double CommandElevationDeg` (wire-ready, post-offset, clipped to `[MinEl, MaxEl]`)
  - `double CompassAzimuthDeg` (unflipped sky azimuth for display)
  - `double SkyElevationDeg`
  - `bool IsFlipped`
  - `bool IsOvershootClamped`
  - `double PointingErrorDeg`

- **`RotatorPassPlan`**:
  - `PassInfo Pass`
  - `RotatorPassBranch Branch`
  - `IReadOnlyList<RotatorPassWaypoint> Waypoints`
  - Summary metadata:
    - `bool UsesExtendedBand`
    - `bool UsesFlippedElevation`
    - `bool StartsFlipped`
    - `int AbsorbedOvershootPoints`
    - `int UnwindCount` (count of consecutive jumps `> 180°`)
    - `TimeSpan EstimatedSignalLoss`
    - `TimeSpan PrePositionLeadTime` (from start az/el to the first planned mechanical heading, using axis speeds plus a 5 s settling margin)
  - `RotatorPassWaypoint Evaluate(DateTime utc)`: binary-search the planned mechanical heading for the visualiser and diagnostics. Tracking does not replay these waypoints.
  - `MappedCommand MapLive(double skyAzimuthDeg, double skyElevationDeg)`: the tracking entry point in section 3.5.

### 4.2 New planner (`OscarWatch.Core/Rotator/RotatorPassPathPlanner.cs`)

```csharp
public static class RotatorPassPathPlanner
{
    public static RotatorPassPlan? Plan(PassProfile profile, RotatorPassPlanOptions options);
}
```

- Pure, deterministic, thread-safe, no external dependencies.
- Returns `null` if `profile.Points.Count == 0`.
- Does not call the propagator. Resampling, when needed, happens before `Plan` in the controller or a small profile helper.

### 4.3 Setting

- `RotatorSettings.WholePassPathPlanning { get; set; } = true`
- Persist with the other rotator settings. Missing JSON from older settings files must load as `true`.

---

## 5. Integration with `RotatorController`

### 5.1 Start heading

Planning start azimuth uses the same overlap-aware rule as park:

- Prefer `_lastAzimuth` if it is `>= 360`.
- Else prefer `_lastKnownAzimuth` if it is `>= 360`.
- Else last poll, else last command, else `ParkAzimuthDeg`.

Start elevation: last poll, else last command, else `ParkElevationDeg`.

### 5.2 When the plan is computed and invalidated

In `OscarWatch/Rotator/RotatorController.cs`:

- When `WholePassPathPlanning` is on, build a pass profile for every tracked satellite pass, not only when keyhole avoidance is enabled. Skip Moon / celestial-body targets.
- Profile build needs the same ingredients as keyhole today: propagator, ground station, active pass, and cached target. Existing controller tests that construct `RotatorController` without a propagator therefore keep using the fallback even with the setting defaulting on.
- Keep `_keyholePlan` for the fallback path. Add `_passPlan` (`RotatorPassPlan?`) and `_passPlanFingerprint` capturing pass identity and relevant settings: `NoradId`, `AosUtc`, `LosUtc`, `Type`, `AzimuthRange`, `AzimuthEndStopDeg`, `ElevationRange`, `IsAzimuthOnly`, `SmartAzimuth450`, `KeyholeAvoidanceEnabled`, `KeyholeThresholdDeg`, `WholePassPathPlanning`, `SlewRateDegPerSec`, `MovementThresholdDeg`, `AzimuthOffsetDeg`, `ElevationOffsetDeg`, `ParkAzimuthDeg`, `ParkElevationDeg`.
- Compute `_passPlan` when:
  1. `SetActivePass(pass)` arrives and `_cachedTarget` is present,
  2. Target satellite changes,
  3. Any fingerprint field changes **before** tracking starts (`!_passTrackingActive`),
  4. The overlap-aware mechanical start heading changes by at least `MovementThresholdDeg` while idle before tracking starts (first poll, or park completing after the plan was made).
- Tracking can start before AOS because default `TrackStartElevationDeg` is `-3`. Lock the plan when `_passTrackingActive` becomes true, not at AOS. Pre-position does not set `_passTrackingActive` today; keep that, so a plan can still refresh during pre-position if the start heading changes.
- Once tracking has started for the current pass, do **not** re-plan on routine polls. Clear `_passPlan` on pass end, satellite switch, disconnect, or `SetActivePass(null)`.
- If the setting is off, skip `_passPlan` and keep today's keyhole and Smart 450 path.

### 5.3 Pre-AOS pre-positioning

When whole-pass planning is on:

- If `_passPlan.StartsFlipped` and keyhole avoidance is on, pre-position to the flipped start azimuth at `FlippedElevationDeg(KeyholePrePositionElevationDeg(settings), settings.MaxElevationDeg)`, starting at `AosUtc - _passPlan.PrePositionLeadTime`. Keep the existing insufficient-lead-time fallback (`remaining < 1 s`).
- Also pre-position when the planned start heading is far from the current antenna and the slew cannot finish after track-start. Example: planned start `440°` while parked at `0°`, or FO-29 overlap start `380°` from park `0°`. Use slew time plus the existing 5 s margin.
- Lead time uses the overlap-aware mechanical position when known, not only park. Today's keyhole lead time uses `ParkAzimuthDeg`.
- Pre-position commands still go through `AllowAzimuth`.

When the setting is off, keep `TryHandleKeyholePrePosition` unchanged.

### 5.4 Following the plan in `RunTrackingIteration`

When `lookAngles.ElevationDeg >= settings.TrackStartElevationDeg`:

- If `_passPlan` is not null and matches the target NORAD id:
  - Map **live** look angles onto the planned branch with `MapLive`. Do not replay waypoints by clock time.
  - **Pre-AOS / post-LOS (`TrackStartElevationDeg < 0`)**: live angles still drive pointing. `MapLive` uses the same branch as the plan so the antenna stays on the overlap or flipped side before AOS and after LOS until track-start is left.
  - **Mid-pass join**: the plan already starts at the join sample. Live mapping uses that branch.
  - Send the mapped command through a planned-track path that:
    - Does **not** re-run `RotatorAzimuthPlanner.ResolveCommandAz`,
    - Does **not** apply calibration a second time (already inside `MapLive`),
    - Still runs `AllowAzimuth(commandAz)` (`AzimuthEndStopGuard`),
    - Still applies `MovementThresholdDeg` dead-band and `HasOutstandingArrivalError` retry logic,
    - Updates `_keyholeFlippedActive` from the planned branch so the sky plot can keep showing the true beam,
    - Sets `_displayCompassAzimuth` from the unflipped sky azimuth, matching today.
- If `_passPlan` is null (setting off, propagation failed, no active pass, Moon target, or a unit test without a propagator): fall back to existing `TryTrack` plus `RotatorAzimuthPlanner.ResolveCommandAz`, and existing keyhole flip.

### 5.5 Pass visualiser and diagnostics

- When whole-pass planning is on, `PassVisualizerViewModel` should preview with `RotatorPassPathPlanner.Plan(...)` so polar-plot tooltips and the subtitle (extended band, flipped) match the planned branch. When the setting is off, keep `SmartAzimuthPassPreview`. Mutual pass visualiser stays unchanged.
- Preview has no live antenna position. Seed start from park.
- Show planned rotor azimuth in the hover tooltip when the command differs from sky azimuth, including flipped headings and clamped stops, not only when the command is above `360°`.
- `RotatorTrace`: emit one line when a plan is computed, for example:
  `Pass plan for 25544: 612 pts, az 340°..440° (extended), normal el, 0 unwinds, 0 clamped, est loss 0.0s, start from az 350° el 0°`.

### 5.6 Settings UI and help

- Checkbox on Settings, Rotator tab, near Smart 450° azimuth and keyhole avoidance.
- Slew rate is currently shown only inside the keyhole section, which is hidden for 0° to 90° rotators and azimuth-only GS-232. Whole-pass planning uses slew rate for followability, unwind placement, and pre-position even when keyhole is off. Show the existing slew-rate control whenever whole-pass planning is on, including 0° to 90° mounts. Keep the default `3.0` °/s.
- English (UK) label and note in `Strings.resx`, and the same keys in `Strings.de.resx`, `Strings.es.resx`, `Strings.id.resx`, `Strings.it.resx`, `Strings.ja.resx`, `Strings.pt-BR.resx`, `Strings.ru.resx`, `Strings.th.resx`, and `Strings.zh-CN.resx`.
- Suggested English (UK) copy:
  - Label: `Plan the rotator path for the whole pass`
  - Note: `Before tracking starts, OscarWatch chooses one continuous azimuth and elevation path for the pass, using the rotator travel, axis speed, and the current antenna position. Turn this off to use the previous tick-by-tick tracking.`
- Operator help is in the website repo, not this repo:
  - `C:\Users\peter\Herd\oscarwatch\docs\rotators.md`: describe the new setting, whole-pass planning, slew rate used by that planner, and that turning the setting off restores tick-by-tick tracking. Update Smart 450°, keyhole, and end-stop notes where the planned path now decides overlap, clamp, or flip. State that keyhole avoidance on plus whole-pass planning can now actually choose a flipped start.
  - `C:\Users\peter\Herd\oscarwatch\docs\passes.md`: mention that the home-station pass plot can show the planned rotor azimuth when whole-pass planning is on.
  - `C:\Users\peter\Herd\oscarwatch\docs\eme.md`: leave the Moon note as standard az/el; whole-pass planning does not apply.

---

## 6. Locked design decisions

These close the questions from the earlier draft.

1. **Elevation flip gating (`0°` to `180°`)**
   Flipped candidates only when `!IsAzimuthOnly && ElevationRange == Deg180 && KeyholeAvoidanceEnabled`. Keyhole threshold still gates zenith-driven whole-pass flips. A travel-limit flip may also be used when keyhole avoidance is on, even below the threshold, and only when no continuous normal path exists. With keyhole avoidance off, never command `el > 90°` or `az + 180°`.
2. **Overshoot absorption**
   Absorb only up to `MovementThresholdDeg`.
3. **Axis speeds**
   Planner options take both axis rates, both defaulting to `SlewRateDegPerSec`. No new elevation slew setting. Show the existing slew-rate control whenever whole-pass planning is on.
4. **Pre-positioning before AOS**
   Keep flipped-start pre-position. Also pre-position when the planned start heading is far from the current antenna, using slew time plus the existing 5 s margin.
5. **Mid-pass over-the-top flip**
   v1 is whole-pass normal or whole-pass flipped. Mid-pass normal to flipped transitions are a follow-up.

---

## 7. Phased implementation and verification plan

### Phase 1: Core planner and models (`OscarWatch.Core`)

- Add `RotatorPassPlanOptions`, `RotatorPassBranch`, `MappedCommand`, `RotatorPassWaypoint`, `RotatorPassPlan`, and `RotatorPassPathPlanner`.
- Add `RotatorSettings.WholePassPathPlanning` default `true`, including load of older settings JSON.
- Write unit tests (`RotatorPassPathPlannerTests.cs`):
  - **AC1**: Short north crossing on 360° rotator (`5° → 0° → 359.3° → 0° → 5°`) holds `0°`, zero unwinds.
  - **AC1 negative**: Deep north crossing on 360°/90° rotator (`20° → 0° → 320°`) does not clamp `320°` to `0°`; places the unavoidable unwind cleanly.
  - **AC2**: `80° → 45° → 0° → 340°` on 450° rotator starts at `440°` and follows one continuous path.
  - **AC2**: `350° → 0° → 90° → 100°` on 450°/180° rotator (flip enabled) follows one continuous flipped path (`170° → 280°`).
  - **AC2 without flip**: the same pass with flip off does not invent a continuous normal path; unwind is at lowest elevation.
  - **No gratuitous flip**: a mid-elevation 450° pass that fits in overlap stays normal even if keyhole avoidance is on.
  - **Initial position**: Pass fitting in both `[10°, 50°]` and `[370°, 410°]` picks `[370°, 410°]` when the antenna starts at `380°`, and `[10°, 50°]` when it starts at `0°`.
  - **Overlap-aware start**: last command `380°` with a compass poll of `20°` still counts as start `380°`.
  - **MapLive**: FO-29 live `20°` on an extended branch maps to `380°`; live `232°` maps to `232°`. A 360° graze at live `359.2°` maps to `0°`. Live `350°` on that graze plan does not clamp.
  - **Elevation clipping**: Negative or over-limit elevations (including with `ElevationOffsetDeg`) are clipped to `[0, MaxElevationDeg]`; `IsAzimuthOnly` forces `0°`.
  - **Regression parity**: FO-29 (`20° → 0° → 232°`), RS-44 northbound (`145° → 20°`, no north cross), and zenith keyhole passes produce expected continuous or flipped paths.
  - **Mid-pass join**: join at `34°` on a pass that later goes west of north uses the extended band.
  - **Non-north end stop**: `AzimuthEndStopDeg = 180` absorbs small south overshoot without unwinding. Commands stay in `[0, 360)`.
  - **Flip gate**: keyhole off never returns a flipped branch.
  - **Unwrap**: a synthetic zenith step of more than 180° in 1 s is not unwrapped the short way without resampling.
  - **Performance**: 1200-point pass plans in `< 5 ms`.

### Phase 2: `RotatorController` integration (`OscarWatch`)

- Wire `RotatorPassPathPlanner` into `RotatorController` with settings fingerprinting, overlap-aware start heading, pre-AOS planning, live branch mapping in `RunTrackingIteration`, and fallback when the setting is off or no plan exists.
- Add the Settings checkbox, slew-rate visibility, `SettingsViewModel` save/load, and localisation keys.
- Add integration tests (`RotatorControllerPassPlanTests.cs`):
  - Plan is computed before AOS and followed during tracking without commanding a 360° unwind on a short north graze.
  - `TrackStartElevationDeg < 0` acquires the planned branch before `AosUtc` using live look angles.
  - Mid-pass join uses the planned overlap branch.
  - Settings change before tracking starts triggers re-plan; mid-pass polls do not re-plan.
  - Park completing before tracking starts can re-plan from the new heading.
  - Setting off restores current Smart 450 and keyhole behaviour.
  - With keyhole avoidance disabled, commanded elevation never exceeds `90°` and azimuth is never the flipped heading.
  - Moon targets stay on standard az/el commands.
  - Existing `RotatorControllerTests`, `RotatorControllerKeyholeTests`, `RotatorEndStopTests`, and `RotatorAzimuthPlannerTests` remain green. Tests without a propagator keep the fallback. Keyhole controller tests that inject `_keyholePlan` must set `WholePassPathPlanning` off, or inject `_passPlan` as well, so an injected keyhole plan is not ignored.

### Phase 3: Pass visualiser, diagnostics, help, full test run

- Update `PassVisualizerViewModel` to preview the whole-pass plan when the setting is on.
- Add `RotatorTrace` plan summary logging.
- Update website help in `docs/rotators.md` and `docs/passes.md`. Leave `docs/eme.md` stating that Moon tracking does not use keyhole or whole-pass flip.
- Run the full `dotnet test` suite and verify all tests pass.
