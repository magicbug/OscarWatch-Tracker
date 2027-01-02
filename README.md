# OscarWatch

![OscarWatch main screen](screenshots/oscarwatch-mainscreen.png)

Desktop satellite tracking for amateur radio operators. OscarWatch shows where AMSAT spacecraft are, predicts passes over your station, works out Doppler-corrected uplink and downlink frequencies, and can drive your rotator and radio during a pass, all from one map-centred window.

TLEs are published from [tle.oscarwatch.org](https://tle.oscarwatch.org/). The transponder frequency database is published at [oscarwatch.org/satellite_database.json](https://oscarwatch.org/satellite_database.json).

## Who is this for?

Licensed amateurs working **VHF/UHF satellites**: FM cubesats (SO-50, ISS, …), linear transponders (RS-44, FO-29, …), and similar modes. You should already be comfortable with pass times, azimuth, elevation, and Doppler; OscarWatch handles the maths and optional hardware control so you can focus on the contact.

You do **not** need to be a programmer to use published builds.

## What OscarWatch does

- **Map and sky plot**: subpoint, ground track, footprint, and a polar view from your QTH; optional **pass elevation timeline** below the map (upcoming passes as elevation profiles over UTC time — click to focus); optional **DX station** marker and live Az/El at a remote grid for the focused satellite; status-bar **map time** buttons (−15m / −5m / Now / +5m / +15m) to preview footprints (rotator and CAT stay on live time)
- **Pass list**: upcoming passes with max elevation and time-to-AOS; right-click a row for a polar **pass plot** at your QTH; sidebar scrolls on smaller windows
- **Frequency panel**: transponder modes from a built-in database, live uplink/downlink with Doppler, RX offsets (separate for Voice and CW on linear SSB), and CTCSS (access/arm tones). Keyboard shortcuts: [oscarwatch.org/docs/keyboard-shortcuts](https://oscarwatch.org/docs/keyboard-shortcuts) (**Ctrl+W**, numpad **+** / **−** for RX offset, **S** for solo map view, map arrows, etc.)
- **Optional automation**: serial **rotator** tracking and **radio CAT** (Doppler, satellite/split layout, tones) during a pass
- **Optional extras**: voice “satellite rising” alerts, pass **WAV or MP3 recording**, **Cloudlog** frequency sync, **GPS** (NMEA serial or gpsd) for station position and optional UTC for tracking, local **OscarWatch Logbook** with ADIF export (**Tools → OscarWatch Logbook**), in-app **OscarWatch FT4** modem for duplex satellite digital (**Tools → OscarWatch FT4**; [help](https://oscarwatch.org/docs/ft4))

OscarWatch does **not** decode telemetry; it is a pass-tracking and station-assist tool for the shack or field, with a built-in lightweight logbook for satellite QSOs during a pass (export ADIF for your main logger).

## Getting started

### Download

Pre-built packages for Windows, macOS, and Linux are on the **[Releases](https://github.com/magicbug/OscarWatch-Tracker/releases)** page (see [Cross-platform publish](#cross-platform-publish) for platform names). On Windows and Linux, extract the archive and run `OscarWatch`.

**macOS:** download **`OscarWatch-<version>-osx-arm64.dmg`** (Apple Silicon) or **`OscarWatch-<version>-osx-x64.dmg`** (Intel). Double-click the disk image. Drag **OscarWatch** and **OscarWatch Troubleshooter** onto the Applications folder, then open OscarWatch from Applications. Keep the two apps in the same folder. The troubleshooter is there for when OscarWatch will not start. The disk image is signed with a Developer ID and notarised. Send people that file, not an `OscarWatch.app` you have already opened: the app is a folder, and passing the folder on breaks the signature. The first time you record a pass, or open CW, FT4, or SSTV, macOS asks for microphone access.

Releases from before code signing were an unsigned folder of files. Those still follow [oscarwatch.org/docs/macos-install](https://oscarwatch.org/docs/macos-install) (thanks to Tim GW4VXE for the operator walkthrough).

To build from source instead, see [Build and run](#build-and-run) below.

### First-time setup

1. Open **Settings → Station** and enter your latitude, longitude, and grid square.
2. **Satellites → Select satellites**: enable the spacecraft you plan to work.
3. **Satellites → Refresh TLEs**: refresh at least once per operating day (or enable automatic updates under **Settings → TLE → TLE updates**).
4. If you use a rig or rotator: **Settings → Radio** and **Settings → Rotator**: set COM ports (each device — rig, rotator, GPS — needs its **own** port).
5. If you rove with a USB GPS: **Settings → Integrations → GPS** — enable, pick COM port and baud (often 4800 or 9600), use **Refresh status** / **Apply fix to station** or turn on auto-update.
6. Click a satellite on the map or in the pass list to **focus** it. Live az/el and frequencies apply to the focused pass.

### During a pass

1. Confirm the correct **transponder mode** in the frequency panel on the map (e.g. FM voice, Mode B USB/LSB). On linear SSB modes, use **Voice** / **CW** in the panel title bar (or **Ctrl+W**). See [frequencies help](https://oscarwatch.org/docs/frequencies).
2. Watch **azimuth** and **elevation** in the sidebar. Point your antenna there (or let the rotator track if enabled).
3. Set your radio from the **Radio** / **Sat** columns in the overlay, or enable CAT so OscarWatch updates frequencies for Doppler.
4. On FM satellites, pick the correct **CTCSS** tone when access and arm are both listed.

### Standby (browsing only)

Press **Standby** in the sidebar when you are only planning or browsing: the rotator parks, CAT pauses, and accidental tracking stops. Press **Resume** before a real pass. While in Standby, menu **Rotator** opens manual az/el control for a quick contact between passes.

### Operator guide

Plain-language help is on the website at [oscarwatch.org/docs/tracker](https://oscarwatch.org/docs/tracker), and **Help → Operator guide** in the app opens it in your browser (an internet connection is needed). The guide is **English only**; the app UI can be switched under **Settings → Appearance → Language** (restart required). Topics include quick start, map and pass elevation timeline, frequencies, TLEs, pass planning, radio/rotator setup, recording, OscarWatch Logbook, and troubleshooting.

---

## Features

- **World map**: equirectangular Earth texture with satellite subpoint, ground track, footprint overlays (optional motion arrows), your QTH, and an optional remote **DX station** grid marker; **map time** scrubbing from the status bar (hardware tracking stays live)
- **Pass elevation timeline**: collapsible panel below the map showing up to 50 upcoming passes as filled elevation profiles on a time axis; click a pass to focus that satellite; hover for AOS/LOS and max elevation; scroll the mouse wheel to zoom the lookahead (30 minutes to 6 hours); in-progress passes are highlighted from AOS to now; follows map-time scrubbing (vertical **now** line stays on wall-clock time); show/hide via **Window → Pass elevation timeline** or the panel **✕**; drag the top grip to resize (height remembered)
- **Sky plot**: polar view of satellite azimuth/elevation relative to your station; click to focus; expand/collapse state is remembered
- **TLE catalog**: fetched from `https://tle.oscarwatch.org/`, cached locally (see [Settings location](#settings-location))
- **TLE auto-update**: manual refresh via **Satellites → Refresh TLEs**, on startup (if stale), or every 6 hours while running (**Settings → TLE → TLE updates**)
- **Satellite picker**: choose which spacecraft to track
- **Pass predictions**: upcoming passes with TCA (time of closest approach / max elevation), min-elevation and min-duration filters; sidebar **View pass plot** for a single-station polar chart
- **Pass planner**: choose a named settings profile (home / portable), pass quality filters, satellite filter, **pass radar gallery** (polar plots for all upcoming passes of one satellite), `.ics` calendar export, and **Add this pass to Google Calendar**
- **Moon (EME)**: Earth-Moon-Earth path loss, sky noise, polarisation, and Doppler in Moon mode; 48-hour Plan tab in the frequency panel; **EME Planner** window (14/30/90 day outlook, mutual windows, sked export, pass alerts) from **Open planner** on the Plan tab ([docs](https://oscarwatch.org/docs/eme))
- **Mutual pass finder**: find passes visible from two stations at once (Passes → Mutual pass finder)
- **DX station monitor**: enter a remote Maidenhead grid on the map; see where that station is and live azimuth/elevation for the focused satellite from their QTH (compact draggable overlay)
- **Live telemetry**: azimuth, elevation, range, and altitude updated every second (UTC)
- **Voice announcements**: optional spoken “rising” alerts when a satellite crosses a configurable elevation while ascending (e.g. “Alpha Oscar Zero Seven is rising”); Settings → Voice
- **Pass recording**: optional automatic audio capture (WAV, or MP3 when ffmpeg is on PATH) from a line-in or USB audio device while the **focused** satellite is above configurable elevation thresholds; Settings → Recording. Default output folder is under your OscarWatch app data directory (see [Settings location](#settings-location)). Files are named in UTC as `{sat-name}-{yy-MM-dd-HH-mm}.wav` or `.mp3`. A red **REC** badge appears on the pass row while recording.
- **Doppler frequencies**: draggable overlay on the world map with transponder modes from the satellite database, live radio/sat uplink & downlink, RX offsets (separate stored values for Voice and CW on linear SSB), CTCSS (access/arm), **Voice/CW** toggle for linear SSB (header buttons + **Ctrl+W**; CAT/Cloudlog follow **Settings → Radio → Linear CW: keep receive in USB/LSB**), and an optional **PTT** button (**Settings → Radio → Frequency panel PTT**, off by default, with a timeout in seconds) when the uplink radio can be keyed over CAT
- **Transponder database editor**: Satellites → Manage transponder database… (add satellites from your **TLE catalog** or a custom name, **Import/Export JSON**, edit modes); **Satellites → Update transponder database…** merges published modes from [oscarwatch.org/satellite_database.json](https://oscarwatch.org/satellite_database.json) (new entries added with your consent; local edits kept on conflicts unless you accept remote). See [documents/satellite-database.md](documents/satellite-database.md)
- **Radio CAT**: doppler tracking, satellite/split setup, Main/Sub VFOs, uplink CTCSS where supported; Settings → Radio (see [Supported hardware](#supported-hardware))
- **Rotator control**: serial pass tracking, manual park, and **manual rotator** (az/el dialog in Standby for quick contacts between passes); Settings → Rotator (see [Supported hardware](#supported-hardware))
- **Cloudlog**: optional Radio API v2 uplink/downlink when tracking (**Settings → Integrations → Cloudlog**)
- **OscarWatch Logbook**: local satellite logging (**Tools → OscarWatch Logbook**): UTC timestamps, multiple logbooks, fast entry during a pass (satellite/mode/frequencies from tracking), grid-line multi-grid support, ADIF export, optional forwarding of new contacts to DXLab DXKeeper or N3FJP Amateur Contact Log, and a shared **CW keyer** strip (`F1`–`F12` macros, `Ctrl+K` live keyboard, and linear-transponder **Align** / **Undo**) ([help](https://oscarwatch.org/docs/qso-logbook), [CW keyer](https://oscarwatch.org/docs/cw-keyer))
- **OscarWatch CW**: in-app Morse decoder (**Tools → OscarWatch CW**) using the local DeepCW ONNX model with waterfall, CAT Doppler feed-forward, note following, logbook callsign/grid highlighting, shared CW keyer strip, and operator-triggered **automatic CW uplink alignment** on linear transponders (**Align** / **Undo**) ([help](https://oscarwatch.org/docs/cw))
- **OscarWatch FT4**: in-app duplex FT4 (**Tools → OscarWatch FT4**) with waterfall, auto-sequence, PTT methods, slot-gated Doppler, echo calibration, and logbook save ([help](https://oscarwatch.org/docs/ft4))
- **OscarWatch SSTV**: SSTV receive and transmit (**Tools → OscarWatch SSTV**) for Robot 36/72, Scottie S1 to S4 and DX, Martin M1 to M4, Wraase SC2-180 and PD 50 to 290, with automatic mode pick, slant correction, AFC, SSB Doppler correction, signal spectrum and waterfall, PNG saving, a picture library filtered by date, satellite and mode, and decoding of recordings. The Transmit tab sends pictures through a satellite uplink, with a layered picture builder, templates, callsign macros, history, a Log QSO button, a loopback check and full duplex monitoring of your own downlink ([help](https://oscarwatch.org/docs/sstv))
- **Earth View**: the focused satellite's coverage on a globe centred on the point directly below it, in its own window (**Window → Earth View**). Distance from the centre is true ground distance, so the whole footprint is spread evenly. It shows the footprint, a ring for your minimum elevation, the ground track with direction arrows, your station, and the day and night boundary, with zoom. It also suits geostationary satellites such as QO-100, which have no passes
- **Appearance**: light, dark, or system theme (sky plot adapts; world map image stays light); UI scale from 80% to 150%; 12- or 24-hour clock; Blue Marble or political map style; optional greyline and footprint motion arrows on the map; footprint fill and outline opacity, with an optional custom outline colour

## Supported hardware

OscarWatch talks to rigs and rotators over **serial CAT** (COM port on Windows, device path on Linux/macOS). Rig and rotator must use **different** ports. On Linux, use a stable `by-id` or udev alias so `ttyUSB` numbers do not swap after reboot — see [oscarwatch.org/docs/linux-serial](https://oscarwatch.org/docs/linux-serial).

### Radios


| Radio               | Protocol          | Notes                                                                                                      |
| ------------------- | ----------------- | ---------------------------------------------------------------------------------------------------------- |
| **ICOM IC-910**     | CI-V              | Cross-band: satellite mode, Main/Sub, Sub uplink CTCSS. Receive-only (uplink 0): SAT off, downlink on Main |
| **ICOM IC-9100**    | CI-V              | Same as IC-9700; default CI-V address `7C`                                                                 |
| **ICOM IC-9700**    | CI-V              | Same layout as IC-910                                                                                      |
| **ICOM IC-821H**    | CI-V              | Satellite Main/Sub only (no split CAT); same-band modes keep Main on the downlink and move to the uplink only while transmitting; default CI-V `4C`; uplink tone manual on radio |
| **ICOM IC-820 / IC-820H** | CI-V        | Same CAT limits as the IC-821H. Satellite mode puts the downlink on Sub and the uplink on Main. Default CI-V `42`. Turn satellite mode on manually for cross-band passes. |
| **Yaesu FT-847**    | Yaesu CAT         | Satellite mode, SAT RX/TX VFOs, Doppler, uplink CTCSS. Optional [one-way CAT](https://oscarwatch.org/docs/radio-ft-847#one-way-cat) for early sets without read-back or CAT PTT. |
| **Yaesu FT-817 / FT-818** | Yaesu CAT (8N2) | **Dual radio only**: HF/6 m, 2 m, and 70 cm; downlink on one COM, uplink on another; full doppler; AO-07 Mode A downlink on 10 m supported; linear passband tuning on the downlink VFO; FM locks the dial via CAT |
| **Yaesu FT-857 / FT-857D** | Yaesu CAT (8N2) | **Dual radio only**: same CAT behaviour as FT-817/818; rear CAT/LINEAR jack, menu 019 = CAT, menu 020 CAT RATE (default 4800); HF/6 m, 2 m, and 70 cm; set RF power on the radio |
| **ICOM IC-705**     | CI-V              | **Dual radio only**: one or two IC-705s, or mixed with FT-817/818; one VFO per radio; per-leg CI-V address (default `A4`) |
| **ICOM IC-7300**    | CI-V              | **Dual radio only**: HF/6 m leg (1.8–54 MHz); default CI-V `94` / 115200; typical AO-07 Mode A downlink paired with a 2 m uplink radio |
| **ICOM IC-905**     | CI-V              | **Dual radio only**: one VFO per radio; default CI-V `AC` / 115200; VHF/UHF plus SHF (13 cm / 6 cm / 3 cm) |
| **ICOM IC-7100**    | CI-V              | **Dual radio only**: one VFO per radio; default CI-V `88` / 19200; HF/6 m, 2 m, and 70 cm (AO-07 Mode A downlink on 10 m); 23 cm not supported |
| **ICOM ID-5200**    | CI-V              | **Dual radio only**: no full duplex or split; tunes the MAIN band in VFO mode and sets simplex; FM, FM-N and DV on 2 m and 70 cm; default CI-V `B8` ([help](https://oscarwatch.org/docs/radio-icom#id-5200)) |
| **ICOM IC-706 / IC-706MKII / IC-706MKIIG** | CI-V | **Dual radio only**: shared CI-V driver; default addresses `48` / `4C` / `58`. All three cover HF/6 m and 2m; MKIIG adds 70cm (AO-07 Mode A downlink on 10 m). 23cm not supported |
| **Yaesu FT-991 / FT-991A** | Yaesu ASCII CAT (8N2) | **Dual radio only**: one or two FT-991(A)s, or mixed with other dual legs; VFO-A per radio; FM dial lock via `LK` |
| **Yaesu FTX-1 Field / FTX-1optima** | Yaesu ASCII CAT (8N2) | **Dual radio only**: same newcat subset as FT-991; use CAT-1 (Enhanced COM) per leg; HF/50/144/430 coverage |
| **SDR (rigctl TCP)** | Hamlib-style rigctl over TCP | **Dual radio downlink only**: SDR++, SDR Connect, or any rigctl server; bidirectional frequency for passband trim ([help](https://oscarwatch.org/docs/radio-sdr-dual)) |
| **SDR Console** | Kenwood CAT over virtual serial | Receiver 1 tuning and read-back, including QO-100. Use SDR Console TX sync or a separate uplink radio for independent TX control ([setup](https://oscarwatch.org/docs/radio-sdr-dual#sdr-console)). |
| **Kenwood TH-D74 / TH-D75** | Kenwood PC-command (8N1) | **Dual radio only**: Band B VFO; default 9600 baud; PC-command mode (not KISS); no RF power or CTCSS via CAT (set uplink tone on the HT) ([help](https://oscarwatch.org/docs/radio-kenwood)) |
| **Kenwood TS-990S / TS-890S / TS-590S / TS-590SG** | Kenwood ASCII CAT (COM; LAN on TS-990S and TS-890S) | **Dual radio only**: one radio per leg on main / VFO A; default 115200 baud; LAN on TCP 60000 with the radio's administrator or user ID; reads the radio's transverter mode and offset so the radio can be a 10 m, 2 m or 70 cm leg ([help](https://oscarwatch.org/docs/radio-kenwood#hf-dual-radio)) |
| **Dummy uplink (RX only)** | n/a | **Dual radio uplink leg only**: receive-only stations (beacons, SSTV); pair with any real downlink leg ([help](https://oscarwatch.org/docs/radio-sdr-dual)) |
| **Kenwood TS-2000** | Kenwood ASCII CAT | **Beta**: put the radio in **SAT** and turn **memory mode off** when you can; OscarWatch enters/maintains SATL via CAT (`SA` / `FA` / `FB`), programs pass frequencies, Doppler-tracks, and exits SATL on disconnect |
| **FlexRadio (SmartSDR API)** | SmartSDR TCP/IP API to the radio | **Single radio**: LAN UDP discovery (port 4992), full duplex, RX/TX slices for Doppler and uplink CTCSS ([help](https://oscarwatch.org/docs/radio-flex)). Dual-SCU models required for true FDX (e.g. **8600** / **8600M**; also 6600/6700) |
| **Dummy rig**       | n/a               | No serial I/O; for UI and doppler testing without a radio                                                  |


All tracked rigs: linear NOR/REV doppler, interactive receive-VFO passband tuning on USB/LSB/CW (resume and uplink waits are adjustable under Settings → Radio; on **dual radio** setups, spin the **downlink** radio while uplink doppler continues), TX/RX offset spinners, configurable CAT thresholds and pause.

More rigs: see [TODO.md](TODO.md) and [building radio drivers](documents/building-radio-drivers.md).

### Why not HamLib?

HamLib is a good fit for plenty of general rig control. Satellite passes are not one of them. You are not only setting a frequency on VFO A. You need satellite mode, sensible RX/TX routing, split or VFO exchange, uplink tone when the mode needs it, and doppler with a TX-fixed or RX-fixed plan, often with rig-specific CAT quirks on top.

Trackers that hand satellite work to HamLib have, in my experience, often lacked the right commands, mishandled VFO layout, or let doppler slip during a real pass. OscarWatch uses native drivers per protocol (`IRigDriver`) and shared pass logic in `RigController`. See [building radio drivers](documents/building-radio-drivers.md) for how that is structured.

Pull requests for more native rig support are welcome. A HamLib backend is not on the roadmap.

### Rotators


| Controller       | Protocol    | Notes                                               |
| ---------------- | ----------- | --------------------------------------------------- |
| **Yaesu GS-232** | GS-232      | Yaesu rotators and many GS-232 clones               |
| **SPID**         | SP (native) | Rot1Prog, Rot2Prog, rot2proG: set controller to **SP** mode and **Auto (A)**; 600 baud default (1200 for Rot1Prog) |
| **SPID MD-01 / MD-02** | Rot2Prog over TCP | Native Ethernet: host/port (default **23**); set MOTOR CONFIGURATION to **ETH** and protocol to **SPID ROT2** |
| **EasyComm**     | EasyComm II | M2 and other EasyComm-compatible controllers (SPID also works in **EC** mode if you prefer) |
| **SAEBRTrack**   | SAEBRTrack  | PSR-100, Arduino sketches, and similar fire-and-forget interfaces; 9600 baud; no position feedback |
| **OZ9AAR URC**   | TCP/JSON    | Ultimate Rotator Controller: host/port (default **1111**); set URC to **REM** mode |
| **Green Heron RT-21 Az-El** | DCU-1 (dual serial) | Two USB COM ports (azimuth + elevation), 4800 baud; choose this type, not GS-232 ([help](https://oscarwatch.org/docs/rotators)) |
| **PRO.SIS.TEL (Prosistel)** | Prosistel serial | One COM port, 9600 baud. Default **Combo az+el** (units A/B, tenths of a degree); choose **CBOX / D** for A/E whole degrees. GS-232 and RT-21 will not drive these boxes |
| **Network rotator (rotctld TCP)** | rotctld TCP | Host/port (default **4533**) for `rotctld` or compatible network adaptors (e.g. G-5500 network adaptors). Covers reading position (`p`), moving (`P`), and stopping (`S`) only — does not include general Hamlib support, back-end setup, or Hamlib radio control |

GS-232, SPID, EasyComm, SAEBRTrack, and PRO.SIS.TEL can also use **TCP serial** (e.g. ser2net) instead of a local COM port: choose **Connection → TCP serial** under Settings → Rotator.


Pass tracking when elevation is above the track-start threshold; manual **Park** in the sidebar; **manual rotator** in Standby (menu **Rotator…**: set az/el, Rotate, Stop, Park for a quick contact without resuming pass tracking). Azimuth range **360°** or **450°** (e.g. G-5500). On **450°** rotators, optional **smart azimuth** chooses 361–450° commands for the shortest path when the pass will cross north (Settings → Rotator). For a rotator whose end stop is not north, set the **azimuth end-stop heading**: OscarWatch holds any move that would cross the stop, or can optionally **reverse** the long way round and pick the pass up again; see [help](https://oscarwatch.org/docs/rotators#end-stop-reversal). Elevation range **0–90°** or **0–180°** (over-the-top). Optional **keyhole avoidance** on **0–180°** mounts pre-positions for high-elevation zenith passes; see [help](https://oscarwatch.org/docs/rotators#keyhole-avoidance). Optional **calibration offsets** correct pass tracking and manual moves; park uses your configured park az/el exactly.

More controllers: [building rotator drivers](documents/building-rotator-drivers.md).

## Settings

Open **Settings** from the menu. Tabs:


| Tab            | Purpose                                                                                                                                                                                                                                        |
| -------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Station**    | Display name (pass tool labels), latitude/longitude, Maidenhead grid square, altitude ASL; optional **horizon mask** for pass prediction and plots                                                                                                                                                                         |
| **TLE**        | Catalogue source (OscarWatch, AMSAT.org, custom URL, local file) and automatic update schedule                                                                                                                                                  |
| **Tracking**   | Minimum pass elevation, prediction window, transponder database check on startup                                                                                                                                                               |
| **Appearance** | UI language (restart required); local or UTC times; light / dark / system theme; UI scale (80% to 150%); 12- or 24-hour clock; map options (footprint arrows, footprint fill and outline opacity, optional custom outline colour, greyline, next-orbit ground track, map centre); check for application updates on startup                                                                                                                                       |
| **Voice**      | Enable announcements, trigger elevation (default −3°), voice selection, test button; optional **scheduled pass** alert (ding + window before AOS)                                                                                                                                                            |
| **Recording**  | Automatic pass recording (WAV or MP3 via ffmpeg), input device, start/stop elevation, output folder, test clip                                                                                                                                                       |
| **Rotator**    | Type (GS-232 / SPID / SPID MD-01 TCP / EasyComm / SAEBRTrack / OZ9AAR URC TCP / Green Heron RT-21 / PRO.SIS.TEL / Network rotator rotctld TCP), Serial or TCP serial connection (COM or host/port), connection test for network rotators, 360°/450° azimuth, smart 450°, azimuth end-stop heading with optional reversal at the stop, **0–90° / 0–180° elevation**, optional keyhole avoidance (0–180° only), park, track-start elevation, calibration offsets |
| **Radio**      | Rig type, COM port, **Dual radio** (FT-817/818, FT-857, FT-991(A), IC-705, IC-7300, IC-905, IC-7100, ID-5200, IC-706 series, TH-D74/D75, TS-990S/TS-890S/TS-590S/TS-590SG over COM or LAN, SDR rigctl downlink, Dummy uplink RX-only, or mixed; separate downlink/uplink), region, per-leg CI-V address for ICOM dual legs, linear CW receive mode (USB/LSB vs CW on both VFOs), Doppler CAT thresholds (FM default 350 Hz, SSB/CW default 50 Hz; adaptive and lead on by default), resume CAT after dial / uplink wait after dial (see [help](https://oscarwatch.org/docs/radio-doppler-tuning#passband-knob)), pause CAT |
| **Integrations** | **GPS** (NMEA serial or gpsd, see [help](https://oscarwatch.org/docs/settings#gps)); **hams.at** roves; **OscarWatch** status reporting (API token); **Cloudlog** (URL, API key, logbook, Radio API); **QRZ** and **HamQTH** callbook lookup for Logbook; **DXKeeper** and **N3FJP** QSO forwarding from Logbook Settings; **Satellite link** WebSocket for third-party loggers ([help](https://oscarwatch.org/docs/satellite-link)); **Remote Link** authenticated WebSocket so a phone can watch and operate FT4/FT8 ([help](https://oscarwatch.org/docs/remote-link)) |


Settings are stored in `settings.json` under your OscarWatch app data folder (see [Settings location](#settings-location)). Named [settings profiles](https://oscarwatch.org/docs/settings#profiles) keep full snapshots beside that file so you can switch radio, callsign, and QTH setups. To run a second window on another profile (for example LEO and GEO together), use **Manage profiles → Open in new window**, or start OscarWatch with `--profile GEO`.

The pass elevation timeline also reads persisted keys in that file: `IsTimelineExpanded`, `IsTimelineDetached`, `TimelinePanelHeightPx`, `TimelineWindowMinutes` (lookahead 30–360 minutes, default 120), and `TimelineDetachedWindow*` bounds for the floating window. Panel show/hide, detach (via the docked panel control), redock on closing the floating window, height, and wheel-zoom window length are adjustable in the UI.

### GPS (serial or gpsd)

Configure under **Settings → Integrations → GPS**. Choose **Serial (COM port)** or **gpsd (network)**:

- **Serial** — reads standard **$GPGGA** / **$GNGGA** and **$GPRMC** / **$GNRMC** on a dedicated COM port (8N1; baud usually **4800** or **9600**)
- **gpsd** — connects to a running [gpsd](https://gpsd.io/) daemon over TCP (default port **2947**); useful when a Pi or Linux host already shares the GPS on your LAN

- **Automatically update station position** — writes lat/lon (and grid square) from a valid fix; optional altitude from GGA
- **Use GPS UTC for satellite tracking** — orbit propagation uses GPS time instead of the PC clock (does **not** change the Windows system clock)
- **Apply fix to station** — one-shot update of **Settings → Station** fields
- Status bar shows **GPS** (green = fix, red = no fix) and **GPS Time** (when time sync is enabled) — see [help](https://oscarwatch.org/docs/map-and-sidebar#status-bar)

Serial GPS must use a **different** COM port from the radio and rotator. Network gpsd does not use a COM port.

Planned work is listed in [TODO.md](TODO.md). Transponder database merge/sync is documented in [documents/satellite-database.md](documents/satellite-database.md).

### Voice announcements (platform notes)


| Platform    | Text-to-speech                                          |
| ----------- | ------------------------------------------------------- |
| **Windows** | Built-in (`System.Speech`)                              |
| **macOS**   | Built-in (`/usr/bin/say`)                               |
| **Linux**   | Requires `espeak-ng` (preferred), legacy `espeak`, or `spd-say` on `PATH` |


If TTS is unavailable, the Voice tab shows a notice and announcements are skipped.

### Pass recording (platform notes)

Audio capture uses [PortAudio](https://www.portaudio.com/) (via PortAudioSharp2). Native runtimes are included in published builds for Windows x64, macOS (Intel/Apple Silicon), and Linux x64/ARM64.


| Platform    | Notes                                                                                                                                    |
| ----------- | ---------------------------------------------------------------------------------------------------------------------------------------- |
| **Windows** | Select your radio interface or sound card input in Settings → Recording                                                                  |
| **macOS**   | Core Audio devices. Grant microphone permission when macOS asks. Unsigned builds from before code signing may still block `libportaudio.dylib`: see [macOS install](https://oscarwatch.org/docs/macos-install) |
| **Linux**   | Requires PulseAudio or ALSA; install `libasound2` / PulseAudio as needed for your distro; install **ffmpeg** on PATH for MP3 output ([help](https://oscarwatch.org/docs/settings#ffmpeg)) |


WAV files are uncompressed (~5 MB/min mono at 44.1 kHz). Choose **File format → MP3** in Settings → Recording to convert finished clips with system [ffmpeg](https://ffmpeg.org/) (must be on PATH; uses libmp3lame). If ffmpeg is missing or conversion fails, the WAV is kept.

#### Installing ffmpeg (for MP3)

You only need this if you want MP3 output. After installing, restart OscarWatch and confirm Settings → Recording says ffmpeg was found. Check in a terminal with `ffmpeg -version`.

**Windows (PowerShell):**

```powershell
winget install ffmpeg
```

Then close PowerShell, fully quit OscarWatch, and start it again. If `winget` is missing on older Windows, install [App Installer](https://apps.microsoft.com/detail/9nblggh4nns1) from the Microsoft Store, or use Chocolatey: `choco install ffmpeg`.

**macOS (Homebrew):**

```bash
brew install ffmpeg
```

Install [Homebrew](https://brew.sh/) first if needed, then restart OscarWatch.

**Linux:**

```bash
# Debian / Ubuntu / Mint
sudo apt update && sudo apt install ffmpeg

# Fedora
sudo dnf install ffmpeg

# Arch
sudo pacman -S ffmpeg
```

Step-by-step operator notes: [oscarwatch.org/docs/settings#ffmpeg](https://oscarwatch.org/docs/settings#ffmpeg).

## Settings location

OscarWatch stores data under .NET `ApplicationData` (same paths **Help → Open logs folder** uses):

| Platform | Base folder |
| -------- | ----------- |
| **Windows** | `%AppData%/OscarWatch/` |
| **macOS** | `~/Library/Application Support/OscarWatch/` |
| **Linux** | `~/.config/OscarWatch/` |

On Linux this is the XDG config directory (`$XDG_CONFIG_HOME`, default `~/.config`). The operator guide at [oscarwatch.org/docs/settings](https://oscarwatch.org/docs/settings) and the bug report template give the same folders.

| File                    | Path (under base folder)                                                                         |
| ----------------------- | ------------------------------------------------------------------------------------------------ |
| Settings                | `settings.json` (live). Named profiles in `profiles.json` and `profiles/`                          |
| Recordings              | `recordings/` (default; configurable under Settings → Recording)                                 |
| TLE cache               | `tle-cache.txt`                                                                                  |
| Transponder DB (user)   | `satellite_database.json`                                                                        |
| Transponder DB (remote) | [oscarwatch.org/satellite_database.json](https://oscarwatch.org/satellite_database.json) |
| Logs                    | `logs/` (daily rolling `oscarwatch-YYYYMMDD.log`, 14 days retained)                              |
| Doppler pass CSVs       | `doppler-logs/` (optional; CSVs older than 14 days pruned)                                       |
| OscarWatch Logbook      | `qso_logbook.db` (local SQLite; export ADIF for backup)                                          |


Open the recordings or log folder from **Help → Open recordings folder** or **Help → Open logs folder**. Unhandled crashes and rig/rotator/CAT errors are written to logs (not API keys).

## Contributing

Pull requests are welcome for bug fixes, rig or rotator drivers, tracking behaviour, operator-facing features, **UI translations**, and **transponder database** entries (new satellites/modes or corrections with a credible source). For larger changes, open an issue first so we can agree direction before you spend time on a big diff.

Transponder data is also published at [oscarwatch.org/satellite_database.json](https://oscarwatch.org/satellite_database.json); see [documents/satellite-database.md](documents/satellite-database.md).

### Translations (UI)

OscarWatch strings live in `.resx` files under `OscarWatch/Resources/`. **British English** (`Strings.resx`, locale `en-GB`) is the source — add or change keys there first, then update the other locale files.

| Language | Locale | Resource file |
| -------- | ------ | ------------- |
| English (UK) | `en-GB` | `Strings.resx` |
| Japanese | `ja` | `Strings.ja.resx` |
| Portuguese (Brazil) | `pt-BR` | `Strings.pt-BR.resx` |
| Chinese (Simplified) | `zh-CN` | `Strings.zh-CN.resx` |
| Spanish | `es` | `Strings.es.resx` |
| Thai | `th` | `Strings.th.resx` |
| Indonesian | `id` | `Strings.id.resx` |
| Russian | `ru` | `Strings.ru.resx` |
| German | `de` | `Strings.de.resx` |
| Italian | `it` | `Strings.it.resx` |

**Using another language:** **Settings → Appearance → Language**, then restart the app.

**Improving an existing translation:** edit the matching `Strings.*.resx` file. Keep the `name="..."` keys identical to `Strings.resx`; only change the `<value>` text. Open a pull request with your changes — even a few corrected menu labels helps.

**Adding a new language:** please [open an issue](https://github.com/magicbug/OscarWatch-Tracker/issues) first (locale code, font/script needs, and whether you can maintain it across releases). In code you will typically need:

1. `OscarWatch/Resources/Strings.<locale>.resx` — copy `Strings.resx` and translate every `<value>` (600+ strings today).
2. `OscarWatch/Localization/LocalizationCulture.cs` — register the locale.
3. `OscarWatch/ViewModels/SettingsViewModel.cs` — add a `LanguageOption` so it appears in Settings.
4. `Settings.Language.*` entries in **all** `.resx` files for the language name shown in the picker.

The **operator guide** on [oscarwatch.org/docs](https://oscarwatch.org/docs/tracker) is not localized yet; translation PRs cover the desktop UI only. A few labels (rig and rotator type names in Settings) are still hard-coded in English.

After editing `.resx` files, run `dotnet build OscarWatch/OscarWatch.csproj` and spot-check the UI in your locale.

## Support

OscarWatch is **free** and open source. If you find it useful, you can support ongoing development via [GitHub Sponsors](https://github.com/sponsors/magicbug) or [PayPal](https://www.paypal.com/paypalme/PGoodhall). If you donate, please let Peter know your **callsign** so you can be thanked.

---

## For developers

### Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download)

### Build and run

```bash
dotnet build OscarWatch.slnx
dotnet run --project OscarWatch/OscarWatch.csproj
```

For lower memory use, prefer **Release** (`-c Release`). Debug builds include Avalonia diagnostics overhead.

```bash
dotnet run -c Release --project OscarWatch/OscarWatch.csproj
```

### Cross-platform publish

#### GitHub Actions

**[CI](.github/workflows/ci.yml)** builds and tests on Ubuntu and Windows for pull requests to `main` and for pushes to `main`.

**[Publish](.github/workflows/publish.yml)** runs on a version tag (`v`*) or a manual workflow dispatch. It builds and tests on Linux, then publishes installable packages per platform.

**Artifacts:**


| Artifact                 | Runtime                              |
| ------------------------ | ------------------------------------ |
| `OscarWatch-win-x64`     | Windows x64                          |
| `OscarWatch-win-arm64`   | Windows ARM64 (Snapdragon / ARM PCs)   |
| `OscarWatch-osx-arm64`   | macOS Apple Silicon. Disk image containing `OscarWatch.app` |
| `OscarWatch-osx-x64`     | macOS Intel. Disk image containing `OscarWatch.app` |
| `OscarWatch-linux-x64`   | Linux x64                            |
| `OscarWatch-linux-arm64` | Linux ARM64 (Raspberry Pi 64-bit OS) |


- **Manual run:** Actions → **Publish** → **Run workflow**
- **Release:** `git tag v1.0.0 && git push origin v1.0.0` → GitHub Release with all archives

### Local publish

```bash
# Windows x64
dotnet publish OscarWatch/OscarWatch.csproj -c Release -r win-x64 --self-contained

# Windows ARM64
dotnet publish OscarWatch/OscarWatch.csproj -c Release -r win-arm64 --self-contained

# macOS (Apple Silicon)
dotnet publish OscarWatch/OscarWatch.csproj -c Release -r osx-arm64 --self-contained

# macOS (Intel)
dotnet publish OscarWatch/OscarWatch.csproj -c Release -r osx-x64 --self-contained

# Signed OscarWatch disk image (macOS). Drag the app onto Applications.
# On GitHub this uses the Apple secrets. On a Mac that already has the Developer ID
# certificate, APPLE_NOTARY_KEYCHAIN_PROFILE=oscarwatch-notary selects the notarytool login.
./tools/package-macos-app.sh \
  --publish-dir OscarWatch/bin/Release/net10.0/osx-arm64/publish \
  --version 1.1.9 \
  --bundle-version 1.1.9 \
  --output-dmg OscarWatch-osx-arm64.dmg

# Linux x64
dotnet publish OscarWatch/OscarWatch.csproj -c Release -r linux-x64 --self-contained

# Raspberry Pi (64-bit OS)
dotnet publish OscarWatch/OscarWatch.csproj -c Release -r linux-arm64 --self-contained
```

Publish profiles are under `OscarWatch/Properties/PublishProfiles/` (e.g. `dotnet publish -p:PublishProfile=win-x64`).

### Project structure


| Project            | Role                                                                             |
| ------------------ | -------------------------------------------------------------------------------- |
| `OscarWatch.Core`  | Models, TLE parser, settings, Maidenhead grid, orbit interfaces, voice/phonetics |
| `OscarWatch.Orbit` | OrbitTools adapters, pass predictor, ground geometry                             |
| `OscarWatch`       | Avalonia UI                                                                      |


### Developer documentation

- [documents/](documents/): how to add **radio** and **rotator** drivers (`IRigDriver`, `IRotatorDriver`); [satellite transponder database](documents/satellite-database.md) (remote updates, merge policy, schema)
- **Help docs**: the operator guide is not in this repo. It lives in the OscarWatch website repo as markdown (`docs/*.md`, registered in `config/docs.php`) and is published at [oscarwatch.org/docs](https://oscarwatch.org/docs/tracker). When a feature changes, update the matching page there. `OscarWatch/Help/HelpLauncher.cs` maps app help buttons to those URLs.
- [docs/ACCESSIBILITY.md](docs/ACCESSIBILITY.md): UI contrast, colour-blind-safe tracking colours, keyboard, pass elevation timeline automation

### Orbit propagation

Uses [OrbitTools](http://www.zeptomoby.com/satellites/) Public Edition via [Zeptomoby.OrbitTools.Orbit](https://www.nuget.org/packages/Zeptomoby.OrbitTools.Orbit) for SGP4/SDP4 propagation (position, look angles, range rate). Pass prediction and footprint/ground-track geometry are implemented in this repository; they do not use OrbitTools' Track Library, and no current feature requires the paid Professional edition.

OrbitTools Public Edition is for [non-commercial use](http://www.zeptomoby.com/satellites/editionInfo.htm) only. OscarWatch's AGPL-3.0-or-later licence does not change that: commercial use or redistribution of OscarWatch still needs a paid OrbitTools Standard or Professional licence.

---

## License

Copyright © 2026 **Peter Goodhall (MM9SQL)**.

OscarWatch is free software: you can redistribute it and/or modify it under the terms of the [GNU Affero General Public License v3.0 or later](https://www.gnu.org/licenses/agpl-3.0.html) (AGPL-3.0-or-later). See [LICENSE.md](LICENSE.md) for the full license text.

**Forks and modified distributions:** the AGPL covers the source code only. It does **not** allow use of the OscarWatch name or branding, or use of Magicbug hosted feeds and APIs. See **[BRAND_AND_SERVICES.md](BRAND_AND_SERVICES.md)** before you publish a derivative build.

If you run a modified version as a network service, AGPL requires making the corresponding source available to users who interact with it over the network.

Third-party components (OrbitTools, Avalonia, TLE sources, map imagery, etc.) have their own licences. See [CREDITS.md](CREDITS.md) and the Orbit propagation section above.

## Credits

See [CREDITS.md](CREDITS.md).

## Supporters

Donors who have helped fund development are listed in [supporters.md](supporters.md).