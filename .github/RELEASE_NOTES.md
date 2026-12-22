# OscarWatch Tracker v1.1.14 Release Notes

Thank you to everyone who has donated. Your support keeps OscarWatch moving.

Welcome to version 1.1.14. This build adds named settings profiles, so you can keep separate radio, callsign and QTH setups, and open a second OscarWatch window on another profile. OscarWatch SSDV can decode pictures from IO-86, HADES, Geoscan, Erminaz and AO-123. Linear birds get an optional ISO Doppler button that keeps your own signal on the parked receive frequency. There are also radio fixes for the IC-821H, the TS-790 and Dual radio, plus CO-128 in the catalogue.

## Settings profiles

* **Named settings profiles.** Settings → Station and **Manage profiles** keep full snapshots of radio, callsign and QTH beside `settings.json`. Once you have more than one, the status bar shows **Profile: name** so you can switch. (#251, #249)
* **Pass planner and a second window.** Pass planner uses the same named profiles. **Manage profiles → Open in new window**, or `OscarWatch --profile GEO`, opens another OscarWatch window on that profile, for example LEO and GEO together.

## OscarWatch SSDV

* **Built-in SSDV receiver.** **Tools → OscarWatch SSDV** decodes Slow Scan Digital Video pictures. It is receive only. Profiles cover IO-86 1200 baud AFSK, HADES FSK, Geoscan 9k6 GFSK, Erminaz 9k6 GMSK and AO-123 9k6 BPSK, plus a raw UDP packet feed. **Auto** follows the satellite in focus. Thanks to **Dave G4DPZ** for the decoder. (#291, #319)

## Radio and Doppler

* **RX isofrequency.** Turn on **Settings → Radio → RX isofrequency Doppler button** to add **ISO** beside Full, TX and RX. On a linear USB, LSB or CW transponder the receiver stays where you tune it and the uplink follows, so your own signal returns on that frequency for the whole pass. FT4, FT8, FM and other data modes keep the three existing buttons. (#327)
* **IC-821H same-band.** When uplink and downlink are on the same band, Main stays on the Doppler downlink while you receive. Terminal moves Main to the Doppler uplink for the frame, then returns. Leave satellite mode off for those modes. Cross-band passes still use satellite Main and Sub. (#358)
* **TS-790 same-band.** The TS-790 cannot split or put MAIN and SUB on one band, so same-band passes now track the downlink on MAIN only. (#356)
* **Dual radio swap.** In Dual radio, an icon between the uplink and downlink frequencies exchanges the two radios for the current session. Settings stay as they are. The icon shows only when both legs are ordinary dual-capable radios. (#357)
* **FT4 callsign and grid.** A Modem option lets FT4 use the callsign and grid from the selected logbook, so you can change on-air identity without editing Settings → Station. (#333)
* **LoTW satellite remap.** ADIF export remembers **Remap satellite names for LoTW** between sessions. (#331)

## Rotator, catalogue and sources

* **macOS Rotator menu.** On macOS the Rotator menu now appears in Standby, with **Manual rotator control**. (#354)
* **CO-128.** MARMOTSat (CO-128) is in the bundled transponder database. (#355)
* **AMSAT GP bulletin.** The built-in AMSAT TLE source now uses `orbdata.amsat.org`. Saved custom URLs that still pointed at the old test host are mapped to that source.

## Performance

* **Tracking and EME.** The 4 Hz display tick shares orbit, notice, Satellite Link and Moon work instead of repeating it. EME planner hover, Moon scans and the 90-day window search are lighter. Thanks to **Dave G4DPZ**.

**Full Changelog**: https://github.com/magicbug/OscarWatch-Tracker/compare/v1.1.13...v1.1.14
