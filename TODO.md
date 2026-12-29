# OscarWatch — application TODO

Tracked ideas and deferred work. Not a commitment order; items may be split or dropped.

## General

- [ ] Small dialog for triggering keyer memories on the IC-9700

## Radio / rig

See [building radio drivers](documents/building-radio-drivers.md) for adding rigs.

**Per new driver:** protocol client, `IRigDriver` + `RigType` + Settings list, pass init (SAT/split/VFO/mode/CTCSS), `RigController` hooks, tests + hardware smoke test.


## Larger projects (lower priority)

- [x] In-app satellite FT4 modem (Tools → FT4): duplex decode/TX via ft8_lib, PTT methods, auto-sequence, logbook save
- [x] Native SSTV receive (Tools → OscarWatch SSTV): Robot, Scottie, Martin, Wraase SC2-180 and PD modes, auto mode, slant correction, AFC, decode recordings
- [x] SSTV transmit through a satellite uplink (issue 272): all receive modes, layered picture builder with templates, macros and history, loopback check, shared PTT keyer and watchdog
- [ ] SSTV transmit follow-ups: FSK ID after the picture, QSO auto-log, MMSSTV `.mti` template import, Remote Link
- [x] Built-in packet interface (Tools → OscarWatch Terminal): AGWPE to Direwolf and UZ7HO, APRS and plain text per satellite, macros, QSO tracking and auto-log, statistics, UHM, APRS-IS gateway
- [x] OscarWatch Terminal: KISS over TCP and KISS serial transports
- [x] OscarWatch Terminal: built-in 1200 baud AFSK soundmodem (half and full duplex, CSMA, shared PTT keyer, watchdog, FT-847 same-band hold, WAV decode)

---