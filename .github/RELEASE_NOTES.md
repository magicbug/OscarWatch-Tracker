# OscarWatch Tracker v1.1.15 Release Notes

A big thank you to our newest supporters, **Gabriele IK7FMQ**, **Gilles F1EFW**, **Chris KB3IAI**, **David G0IIQ**, **Peter DL6GBM** and **Glyn MM9KTW**. Your support keeps OscarWatch moving, and thank you as well to everyone who has already donated.

Welcome to version 1.1.15. This build adds Remote Link, so a phone on the shack LAN or a VPN can operate the frequency panel, FT4/FT8, OscarWatch Terminal and OscarWatch CW while the PC keeps CAT, Doppler, PTT and the modems. Terminal can watch for callsigns you care about. There is CAT for the IC-820 and IC-820H, the ID-5200 as a dual-radio leg, SDR Console over Kenwood serial CAT, and one-way CAT for early FT-847 radios. TX fixed and RX fixed now keep your own return in tune on linear SSB and CW satellites. You can reverse the long way round at a non-north azimuth end stop, scale every window together, and show a PTT button on the frequency panel when the radio can key over CAT.

## Remote Link

* **Phone console.** Settings → Integrations → Remote Link is off by default. Turn it on, copy the access token, and connect from a phone on this PC, your LAN or a VPN. Default port is 7374. Satellite Link stays a separate logger feed. The shack PC remains the station: decode, slot timing, CAT, Doppler, PTT, transmit audio, the Terminal modem and the CW keyer stay here. You remain the licensed operator.
* **Frequency panel, FT4/FT8, Terminal and CW.** A controlling phone can choose the satellite and transponder, work the frequency panel, run FT4/FT8, operate Terminal and CW, and Halt. Other phones can watch. Connecting a phone does not start Terminal or CW. The phone sends Connect or Start.
* **Passes and shack status.** Connected phones see the next pass, scheduled-pass alerts, radio and audio health, and confirmed logbook writes. A phone can schedule a pass or put Tracker into standby. If the controlling phone drops after it keyed PTT or armed transmit, OscarWatch unkeys or Halts.

## Radio and Doppler

* **TX fixed and RX fixed.** On a linear USB, LSB or CW transponder the moving dial now accounts for Doppler on both legs, including an inverting transponder such as RS-44, so your own return stays in tune. **Full**, FM, FT4, FT8 and other data modes are unchanged. Saved **ISO** choices now use **RX**.
* **Carry live offsets.** If you have nudged RX or TX without storing it, switching between Voice and CW can keep that live adjustment with the CW pitch shift, or load the saved pair. Neither choice overwrites the stored offsets. (#366)
* **Frequency panel PTT.** Settings → Radio → **Frequency panel PTT** is off by default. When it is on, and the uplink radio can key over CAT, a **PTT** button appears on the frequency panel. It unkeys on a second press, standby, disconnect, or after 3 minutes. A controlling Remote Link phone can use the same button.
* **IC-820 and IC-820H.** Satellite mode on this radio puts the downlink on Sub and the uplink on Main. Same-band modes keep satellite mode off and hold Main until Terminal transmits. Default CI-V address is **42**. (#185)
* **ID-5200.** The ID-5200 cannot transmit and receive at once, so it is offered only as one leg of a dual-radio station. OscarWatch tunes MAIN, sets simplex, and uses FM, FM-N or DV. Default CI-V address is **B8**. (#303)
* **SDR Console.** Choose **SDR Console (Kenwood CAT)** to tune receiver 1 over a virtual serial pair, including microwave frequencies for QO-100. Leave transmit sync to SDR Console, or pair it with a separate uplink radio. (#308)
* **Early FT-847 one-way CAT.** Some early FT-847s accept commands but cannot reply. Tick **Legacy FT-847 (one-way CAT)** and confirm the port. Doppler and on-screen tuning stay available. PTT on that CAT port is disabled, so use a separate PTT method. (#368)
* **TS-790 dial poll.** SSB and CW polls no longer ask the radio to switch MAIN or SUB on every read. (#361)

## Terminal, CW and Moon

* **Watch list.** Terminal settings can hold callsigns or patterns such as `VK*`, with an optional note. Matching frames show **WATCH**. You can play a sound the first time a watched station is heard in a pass. (#149)
* **Moon Data mode.** Moon tracking now has a **Data** button for Q65 and similar digital EME. CAT sends USB-D or DATA-USB on radios that have it. Doppler still follows the USB path. (#337)

## Rotator, display and windows

* **Reverse at the end stop.** When the azimuth end-stop is not north, Settings → Rotator can reverse the long way round if a pass crosses the stop, then pick the satellite up again. It is off by default, tried once per pass, and falls back to the hold if the antenna cannot rejoin in time. (#344)
* **UI scale.** Settings → Appearance can shrink or enlarge every OscarWatch window together, from 80% to 150%. The change previews at once. Save to keep it.
* **Maximised window.** On Windows, a maximised main window no longer starts with a thin strip of desktop along the left edge. (#364)
* **Pass screenshots.** Pass plot, mutual pass and radar gallery pictures now keep the window background, so the header and footer stay readable when you share them. (#362)

**Full Changelog**: https://github.com/magicbug/OscarWatch-Tracker/compare/v1.1.14...v1.1.15
