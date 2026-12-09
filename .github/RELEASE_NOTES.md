# OscarWatch Tracker v1.1.11 Release Notes

A big thank you to our newest supporter, **Simon M0YKS**. Your support keeps OscarWatch moving, and thank you as well to everyone who has already donated.

Welcome to version 1.1.11. This build brings Earth-Moon-Earth, and it is a beta. The Moon window, the planner and Moon tracking are new, so please tell me how they behave on your station: what looks right, what looks wrong, and what you would actually use on the air. The 1200 baud terminal modem is stronger on weak ISS beacons. On an Intel Mac, the 1.1.10 disk image would not open. This one should. Please say if it still will not.

## Moon and EME (beta)

Open it from **Window → Moon (EME)**. Feedback is wanted. Read the figures, try a sked, and send a note if a number, a window or a Doppler figure does not match what you expect.

The window on its own only shows figures. The rotator and the radio stay where they are until you turn **Track Moon** on, and that switch is off by default.

* **Live Moon figures.** Azimuth, elevation, hour angle, declination and the sublunar point. Distance, range rate, echo delay, the shift of your own echo, and path loss at the frequency you are using, with a plain word beside the number: good, fair, poor or bad. Phase, apparent size, the next perigee and apogee, sky noise, libration, and how close the Moon is to the Sun (and, below 1 GHz, the Galactic Centre). With a DX locator you also get the mutual window, spatial polarisation offset, and when that station next sees the Moon. Large digits show azimuth and elevation to one decimal place, and Copy puts the figures on the clipboard.
* **Your band.** Frequency, polarisation and beamwidth are remembered for the EME bands from 50 MHz to 76 GHz. Type a real frequency between 30 MHz and 100 GHz. Anything else shows a message, and Doppler and absolute path loss stay blank.
* **On the map and in the pass list.** The Moon can be drawn on the map. Rise and set can appear in Upcoming Passes, using your Moon elevation limit (0° by default, the centre of the Moon, so the times differ a little from a printed almanac). Those rows are there so you can see when the Moon is up. They stay off reminders, the hams.at post and the pass visualiser.
* **Track Moon.** With this on, the rotator points at the Moon's azimuth and apparent elevation, and the radio follows Moon Doppler on the real clock. Moving the map time leaves the hardware where it is. Below your elevation limit the rotator holds and CAT stops. The satellite you had selected is left alone. With no DX locator the radio uses your own-echo Doppler. Enter a Maidenhead locator and the receive dial uses the mutual Doppler. The transmit dial stays as you set it.
* **EME Planner.** From the Plan tab, **Open planner**. A 14, 30 or 90 day outlook, with a daily heatmap, sky and elevation views, and the best mutual or home windows ranked. You can set a Moon alert and export a sked to a calendar file.
* **OscarWatch.org.** Satellite Link status can carry the Moon figures and the current or next visibility window.

## Terminal and the modems

* **Weak 1200 baud.** Each tone offset now also runs a Direwolf-style mark and space correlator and a phase-rate discriminator, aimed at the ISS beacons that used to fall in the noise. On the WA8LMF TNC Test CD, Track 1 rose from 989 to 1005 frames with bit fixing off, and the weak-signal run at 10 dB rose from 84 to 96 of 100. A missed ISS beacon from WT0DX at 18:59 now decodes.
* **Clearer delay names.** **Send wait (s)** is the pause after you press Send, so your frame does not land on the station you are answering. **Carrier TX delay (ms)**, on the satellite profile, is the carrier the other end needs before it will decode. ISS still uses 400 ms when that box is empty.
* **Terminal window.** The map button sits clear of Disconnect, and the Settings button stays inside the window before you resize it.

## Mac disk image

* **Intel Macs.** The 1.1.10 Intel disk image (`OscarWatch-1.1.10-osx-x64.dmg`) would not open. The app inside it was Intel, but the small launcher macOS runs first had been built for Apple Silicon, so the Mac refused it. This build compiles that launcher, and the Troubleshooter, for the disk image you download. Apple Silicon: `OscarWatch-1.1.11-osx-arm64.dmg`. Intel: `OscarWatch-1.1.11-osx-x64.dmg`. That should clear the permission problem. If an Intel Mac still will not open the new disk image, please say which Mac you have. (#314)
* **Microphone.** Signed builds can now ask for the microphone. The first time you record a pass, or open CW, FT4, FT8 or SSTV, allow it when macOS asks. That is what gives those modes their audio.

## FT4 and FT8

* **A call that looks like a grid.** A reply such as F4IOZ AO50RQ was taken as a CQ with locator AO50rq, so European stations were spotted in the North Pacific. A six-character token that fits both a locator and a callsign is now a station-to-station exchange, with no heard grid. Four-character grids are unchanged. (#316)
* **A fresh decode list.** Starting an FT4 or FT8 listening session clears the lines left by the other mode.
* **Steadier audio.** The FT4 input uses a bounded buffer, so a long pass is less likely to fall behind, and an uplink trim keeps the transponder you had selected.

## Radios, Doppler and rotators

* **Hands-off Doppler on a busy IC-9700.** A missed Main CI-V read during CW used to drop hands-off tracking until the radio settled. When the last good read still matches the frequency OscarWatch wrote, tracking carries on. (#299)
* **CW keyboard.** Ctrl+K sends the queued characters in radio-sized pieces, and a rejected command leaves the keyboard usable.
* **450° parking.** Parking on 0° winds a 450° rotator back through the main travel, so the overlap clears and the beam still points north. The same unwind runs at the end of a pass.
* **Arrows on the polar plot.** The pass plot shows which way the track runs, on the sunlit and eclipsed parts. (#301)

## Logbook and the transponder list

* **The logbook you chose.** FT4 and Terminal QSOs go to the logbook selected in the Logbook window. That choice comes back next time you start. If that logbook has been deleted, OscarWatch uses the newest one.
* **LoTW names on the WSJT-X feed.** On the WSJT-X tab of Logbook Settings, tick **Remap satellite names for LoTW** when the logger wants the names Logbook of the World expects, such as ARISS for ISS. Leave it off for a logger that stores the common names. The logbook itself keeps the usual name.
* **Mode order.** Move up and Move down in the transponder editor. The frequency panel follows that order, and the mode you were using stays selected.

Thanks also to **Dave G4DPZ** for another round of work on pass prediction, the map and the waterfalls. A long session should feel a bit quicker.

**Full Changelog**: https://github.com/magicbug/OscarWatch-Tracker/compare/v1.1.10...v1.1.11
