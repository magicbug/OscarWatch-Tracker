# OscarWatch Tracker v1.1.10 Release Notes

A big thank you to our newest supporters, **Nick M1DDD**, **Dave G0OFC**, **Craig EI3FW**, **Dario IW0DYI**, and **Andreas DL1CMM**. Your support keeps OscarWatch moving, and thank you as well to everyone who has already donated.

Welcome to version 1.1.10. The Mac build is now a signed file. Download the disk image, open it, and drag OscarWatch into Applications: Apple has checked the signature, so a normal double-click is enough. This release also adds D-STAR on supported Icom radios, FT4 on SO-131, a 9k6 packet digipeater on Marina, a passband indicator in the frequency panel, and stronger 1200 and 9600 baud modems.

## Signed Mac builds

If the shack laptop is a Mac, this is the release to install. OscarWatch is signed with an Apple Developer ID and notarised by Apple, and the download is a disk image. macOS can check that file itself. You no longer have to right-click, choose Open, or clear a quarantine flag to get past Gatekeeper.

* **Pick the disk image for your Mac.** Apple Silicon: `OscarWatch-1.1.10-osx-arm64.dmg`. Intel: `OscarWatch-1.1.10-osx-x64.dmg`. Both are signed and notarised.
* **Install from the image.** Double-click it. Drag **OscarWatch** and **OscarWatch Troubleshooter** onto the Applications folder, then open OscarWatch from Applications. Keep the two apps in the same folder. The troubleshooter is there for when OscarWatch will not start, and the OscarWatch logo is on the disk image so you can see you have the right file.
* **Share the disk image.** The app is a folder. Sending someone an OscarWatch.app you have already opened breaks the signature. Send the `.dmg`.
* **Menus in the menu bar.** The tracker and the logbook now use the macOS menu bar, under the OscarWatch name.
* **Microphone.** The first time you record a pass, or open CW, FT4, or SSTV, macOS asks for microphone access. Allow it if you want those features.

Earlier releases were an unsigned folder of files. If you are staying on one of those, the install notes at https://oscarwatch.org/docs/macos-install still apply. Thank you to Tim GW4VXE for that walkthrough.

## Satellites, passes, and the map

* **D-STAR digital voice.** Supported Icom radios can run DV, with the same tuning approach as FM, plus ADIF and Cloudlog mappings. SO-131 now includes a D-STAR transponder on 145.925 MHz up and 436.888 MHz down.
* **FT4 on SO-131.** That same pair is in the database as FT4, DATA-USB both ways. FT4 stays available when the transponder is on the satellite, even if another mode is selected.
* **Marina 9k6 packet digipeater.** Packet (9k6) is on 145.925 MHz uplink and 436.680 MHz downlink. The existing SSDV receive-only mode is unchanged. (#288)
* **Direction chevrons on the sky plot.** The sidebar sky plot shows which way the pass runs from AOS to LOS. (#265)
* **Passes already in progress.** Open OscarWatch after AOS and the pass keeps its real acquisition time. The clock starts from the satellite, not from the moment prediction began. (#290)
* **Passband indicator.** The frequency overlay shows where you are in the satellite passband, the edges, and digital and beacon spots.
* **Transponder database check.** Saved passband edges are kept, so an update no longer flags a conflict when the published mode already matches.
* **Old element sets.** A decayed satellite that can no longer be placed is left off the map, and the Earth view keeps drawing the rest. If a TLE download times out, OscarWatch uses the catalogue already saved on disk, so startup still has satellites and Select Satellites stays open.
* **Clear selected satellites.** The troubleshooter can empty the enabled-satellite lists, after a backup, so a test start has nothing selected. A missing list is written too, otherwise OscarWatch would turn ISS, SO-50, and AO-91 back on.

## FT4

* **Sound when called.** An optional alert plays three short notes when a station calls you to start a contact. It is a different sound from a pass alert. Later messages in that contact stay quiet, and the same station does not play it again for a minute if you do not answer. There is a test button. The sound comes from the computer speakers, not the FT4 transmit output.
* **Signal reports kept when you log.** Clicking the same station's 73 keeps the reports you exchanged. If you log by hand and a report is missing, OscarWatch can recover it from the transmission in progress or from recent activity, and it stops at a new CQ so an earlier contact is not reused.
* **Earlier RS-44 copies.** The satellite DT window now accepts early RS-44 decodes down to a WSJT-X display DT of −0.9 s. The known false decode near R+35 is still rejected. (#275)
* **Watchdog.** Time spent listening is no longer counted. A PTT key that fails no longer blocks later slots until you open the FT4 window again.
* **Call alerts in a busy slot.** The call alert still fires when another decode appears earlier in the same slot.

## Radios, Doppler, and rotators

* **Icom clock.** The first CI-V connection in a session sets the date and time on the IC-705, IC-7100, IC-7300, IC-905, and IC-9700. The radio's UTC offset is read and left alone. (#285)
* **Doppler pauses for CW text.** Frequency writes wait while CI-V or Kenwood CW text is sending. A rig command that times out is dropped, so a late reply is not cut short when sending stops. (#280)
* **RX fixed parks the downlink.** Choosing RX Doppler puts the undopplered downlink on the radio straight away, in the same way as TX fixed, and that leg is not walked with range rate.
* **Doppler tooltips.** Full Doppler has its own tooltip, and the fixed-mode descriptions have been rewritten. Old SatPC32 wording has come out of the related settings text.
* **GS-232 command gap.** Some basic GS-232 interfaces ignore a move sent in the same instant as a position reply. **Command gap (ms)** waits a quiet time before each write. Try 200 to 300 if the rotator moves once and then stops. The troubleshooter can check the timing.

## Terminal and packet

* **TX delay per satellite.** In the Terminal satellite profiles, TX delay (ms) can give one satellite a longer or shorter carrier than the modem TX delay. Leave it empty to keep the modem value. ISS uses 400 ms when the box is empty, because the station radio needs a longer carrier before it will decode. The delay applies to the built-in modem and to KISS.
* **1200 baud decode.** The AFSK modem copes better with weak, clipped, and off-frequency signals, including open-squelch hiss into a full-quieting burst.
* **9600 baud G3RUH.** Matched filtering, equalisation, and soft-decision frame repair make the 9k6 modem more robust, and transmit levels are steadier.
* **Test PTT.** Terminal Settings can key the radio for two seconds with the PTT settings on screen, before you send a packet. (#273)

## Logbook

* **Satellite mode in exports.** ADIF export, WSJT-X UDP, and Cloudlog uploads now include SAT_MODE, worked out from the uplink and downlink frequencies.
* **WSJT-X QSO Logged.** The logged-QSO message now carries the satellite name, sat mode, and receive frequency, so loggers such as MacLoggerDX can read them. (#248)
* **ADIF export on macOS.** Saving a log on a Mac no longer adds a second `.adi` on the end of the file name.
* **AntRunner.** An error reply from the rotator no longer starts a second line in the log.

**Full Changelog**: https://github.com/magicbug/OscarWatch-Tracker/compare/v1.1.9...v1.1.10
