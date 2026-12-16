# OscarWatch Tracker v1.1.13 Release Notes

## Rotator fix since 1.1.12

If you stayed on a **360°** azimuth range with a **north** end-stop, 1.1.12 could hold the beam when a pass crossed north and leave the western sky frozen. That hold now applies only to **non-north** stops. With the stop at 0° (north), OscarWatch sends compass bearings again. A Yaesu G-5500 (or other 450° rotator) should still use **Azimuth range: 450°** with Smart 450° so a north-crossing pass can use the overlap. (#345)

The rest of this build matches 1.1.12.

---

A big thank you to our newest supporter, **George M1GEO**. Your support keeps OscarWatch moving, and thank you as well to everyone who has already donated.

Welcome to version 1.1.13. This build adds a Network rotator for Hamlib rotctld, an azimuth end-stop guard so the beam will not take the short way across a hard stop, and Audio Explorer so you can scrub a pass recording with QSO and AOS/LOS markers. The built-in 1200 baud Terminal modem is stronger again, with FX.25 Reed-Solomon receive (and optional transmit). There is also an on-screen passband tune for linear birds when you are away from the physical dial, CW keyer controls in OscarWatch CW Settings, and a pile of FT4, Terminal, SSTV and logbook fixes from the week on the air.

## Rotators

* **Network rotator (Hamlib rotctld).** Settings now offer a Network rotator that talks TCP to a standard Hamlib `rotctld` server (default port 4533), including adaptors such as the G-5500 Hamlib Adaptor. Use **Test connection** for a read-only probe. When you disconnect, OscarWatch asks the controller to stop before it quits the session, so a G-5500-style adaptor does not keep slewing after you leave. Thanks to **Dave G4DPZ** for the driver and the connection test. (#340)
* **Azimuth end-stop guard.** Each rotator can name the compass heading of its anticlockwise travel limit (default 0° north). For **non-north** stops, tracking, manual moves, parking and keyhole flips will not command a path that would cross that stop. AntRunner is left alone. Smart 450° travel and the park unwind only apply when the stop is north and the range is 450°. When a move is held, a short warning appears in the main window and the manual rotator dialogue.
* **RT-21 parking near north.** Automatic park no longer keeps retrying when the beam is already home. Arrival uses fresh per-axis feedback, automatic retries stop after three, and a new manual Park can try again. (#338)
* **macOS Rotator menu.** The Rotator menu shows only while the rotator is in standby, so it does not sit in the way during a pass.

## Audio Explorer and pass recordings

* **Audio Explorer.** Open a pass recording, see the waveform, and jump on QSO, AOS, LOS and mode markers. New recordings write a small JSON sidecar so those markers line up. You can filter by satellite and UTC day. Older files without a sidecar still open, with a banner that the timing is approximate.
* **Packet and APRS capture.** Packet and APRS leave satellite mode on many radios, so pass recording now follows the Terminal soundcard input instead of the sat-mode Recording device.
* **CW and SSTV while recording.** On Linux, CW and SSTV can open a soundcard that pass recording already holds, by retrying with the host buffer the way FT4 does.

## Terminal and 1200 baud

* **Stronger weak-signal decode.** More work on the built-in 1200 baud modem: sub-sample clock recovery, soft combining across decoder paths, flag recovery, energy DCD, and related receive and transmit clean-ups. Aimed at the ISS beacons and other soft packet that used to fall in the noise.
* **FX.25 Reed-Solomon.** Terminal can receive FX.25 frames (and optionally transmit them), compatible with Direwolf and UZ7HO SoundModem style tags. Default is receive only; you can turn it off or enable transmit in Terminal settings.
* **Half-duplex that does not stick busy.** Open-squelch hiss was latching Flag DCD across parallel decoder paths, so CSMA kept saying the channel was busy with nothing on air. Channel access now uses Energy DCD. Digipeat and turnaround time after your own transmit no longer eat the whole channel-busy limit, and a lost persistence roll does not time the next send out for no reason.

## Radio, CW and linear birds

* **On-screen passband tune.** Settings → Radio can show −/+, marker drag, and Left/Right (Shift for 1 kHz) with the same NOR/REV trim as the Main dial, so you can hunt a linear passband without the physical knob. Absolute bar clicks and dial-lag guards keep the marker and CAT from fighting each other.
* **CW keyer in OscarWatch CW Settings.** Turn the keyer strip on and set WPM from CW Settings, using the same values as the logbook, without digging through Logbook settings. (#343)
* **WPM only when it should change.** OscarWatch pushes keyer speed on connect and when you change it, not before every macro or Ctrl+K session. If the OscarWatch keyer is disabled, the radio keyer is left alone. (#342)
* **Doppler during CW macros.** Doppler keeps running while a CW macro is on the air.
* **Windows speech.** A short silence lead-in stops the first word of spoken announcements being clipped.

## FT4, logbook and LoTW

* **New Call against the selected logbook only.** You can shade new FT4, CW and Terminal calls against the logbook you have selected, so a special-event or second-call logbook can treat stations worked under the home call as new again. (#332)
* **Free-text 73 is not a new call.** A decode such as `LY1R 73` is that station signing off, not a fresh callsign painted New Call.
* **Compound call replies.** While working something like SM/R1CR, an addressed report from R1CR stays with that contact. The full compound call stays in the log, and a different prefix does not steal it. (#334)
* **LoTW satellite names.** With Remap satellite names for LoTW, AO-07 exports as AO-7 and QMR-KWT-2 as RS95S, matching LoTW’s list. (#330)

## Passes, SSTV and the catalogue

* **Long mutual searches, with Cancel.** A custom mutual pass search longer than 30 days is allowed. The status line warns that TLE accuracy drops and the search may be slow. Find becomes Cancel while it runs.
* **Selected satellites first.** The satellite picker groups Selected at the top and Not Selected below, so a long catalogue is easier to scan. Ticking a box leaves the row where it is until you reopen, search or change the Show filter.
* **SSTV post-processing.** Non-destructive SSTV editing with previews, and protection for the noise bands you do not want to paint over.
* **SO-131 notices.** Operating notices for SO-131 can follow a week-of-month schedule.
* **Transponder Apply.** When a transponder update only carries notices, catalogue numbers or renames (nothing optional to tick), the button simply says Apply.

**Full Changelog**: https://github.com/magicbug/OscarWatch-Tracker/compare/v1.1.11...v1.1.13
