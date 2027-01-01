# Remote Link phone app brief

This brief is for an agent building a phone app that operates OscarWatch FT4/FT8, OscarWatch Terminal, OscarWatch CW and remote voice remotely. The wire contract is [remote-link-protocol.md](remote-link-protocol.md). The phone agent does not need the Tracker source.

## Role split

OscarWatch Tracker on the shack PC is the station. The phone is a remote console.

The shack PC owns:

- FT4/FT8 decode
- the slot clock
- CAT and Doppler
- PTT
- TX audio tones
- the transmit watchdog and Halt
- Terminal modem, packet decode, macros, and Terminal PTT
- CW decode, the CW keyer, and CW keying
- radio receive capture, radio transmit playback, Opus encode and decode, voice PTT, and the voice watchdog

The phone shows what the shack reports and sends commands. The phone does not decode FT4/FT8, packet or CW, does not talk CAT, and does not pick shack soundcards or PTT method. The phone does encode and play Opus voice. Satellite selection, transponder selection and the frequency panel stay the same commands as FT4. Terminal and CW do not have a second Doppler API.

## Name

The channel is **Remote Link**. Satellite Link is a different, one-way logger feed on port 7373. The phone connects only when the operator has enabled Remote Link in OscarWatch Settings.

## Connection

- URL: `ws://<shack-host>:7374/remote-link`
- Default port: `7374`
- The operator can change the port in Settings.
- Version 1 is LAN or VPN only. There is no relay.
- The access token is the first client message, `auth`.
- Remote Link is off until the operator enables it.

Store the host, port, and token on the phone. Do not put the token in the URL.

## Operator flow

1. On the shack PC, open OscarWatch Settings, Integrations, Remote Link.
2. Turn on Remote Link.
3. Turn on LAN connections if the phone is on the local network.
4. Copy the access token into the phone.
5. On the phone, connect to the connection URL.
6. The phone authenticates and shows the snapshot.
7. If the modem is stopped, the operator starts the session from the phone.
8. The operator watches decodes and the waterfall, then answers a decode or calls CQ.

## Screens

### Connection

- Host or full `ws://` URL
- Port, default 7374
- Access token
- Connect and Disconnect
- Connection state: disconnected, authenticating, connected, rejected

### Operate

Show:

- Satellite name, azimuth, elevation, uplink and downlink
- Shack health from `station`: whether the radio is connected (`rigConnected`), whether CAT is paused (`catPaused`), whether the rotator is connected (`rotatorConnected`), and whether FT4/FT8 audio is available (`audioAvailable`)
- Standby, which the phone can set with `setStandby`
- The manual PTT prompt from `modem.manualPtt`. When `pttMethod` is `manual`, show `key` or `unkey` so the operator knows the shack radio has to be keyed by hand
- A schedule control for the next pass, sent with `setPassScheduled`
- Decode highlights from `decodes[].highlight`
- A satellite picker and a transponder picker. The transponder picker is how the operator chooses FT4 or FT8
- The frequency panel from the `frequency` event: Sat and Radio frequencies, Voice or CW, Doppler strategy, offsets, CTCSS, passband, dual-radio swap, Doppler lead, status report, Moon mode when Track Moon is on, and PTT when `panel.showPtt` is true. Draw the passband diagram from the marker, gutters, zone, scale labels and `passbandSpots`. Hide it with `setPassbandVisible`. Nudge it with `nudgePassband`, or tap the bar and send `tunePassband` with the mapped downlink. The matching commands are listed in the protocol
- A PTT control on the frequency panel when `panel.showPtt` is true. Idle label **PTT**. While `panel.pttKeyed` is true, show **TX** in a transmit colour. Disable the control while `panel.pttBlocked` is true. Press sends `setPtt` with `keyed` true to transmit, and `keyed` false to receive. Hide the control when `showPtt` is false. The shack operator must have turned on **Settings → Radio → Frequency panel PTT**. The phone does not key the radio itself
- The next pass for each satellite, from `satellites[].nextPass`. Show AOS, LOS and maximum elevation. When `inProgress` is true, show that the pass is in progress
- An upcoming-pass alert when `passAlert` arrives. This is the same scheduled-pass reminder OscarWatch sends on Satellite Link. The phone should notify the operator and may play its own alert sound
- FT4 or FT8, and the slot clock
- CQ modifier, Send report, Send 73, Pounce, Tune, TX message, Skip RRR, log contact, decode again, blocked callsigns, and TX level
- A call-alert sound on the phone when `callAlert` arrives and `modem.callAlertSoundEnabled` is true
- Decode list, newest first
- Calls to me, which are decodes whose `addressedToMe` is true
- Waterfall with RX and TX markers
- RX Hz and TX Hz
- Hold TX
- Even or odd slot
- CQ, Enable TX, and Halt

### Terminal

When `hello.capabilities.terminal` is true, add a Terminal operate screen:

- Connect and Disconnect. Holding Remote Link does not start Terminal. Send `terminalConnect`.
- Message log from `terminalMessage`
- Packet waterfall from `terminalWaterfall`, plus `terminal.inputLevel` and `terminal.dcd`, even when the waterfall is idle
- Send, F1 to F8 from `terminal.macros`, and Send position
- QSO and Heard lists from `terminalStations`
- Log QSO
- Format (`aprs` or `plain`) and send wait (`txDelaySeconds`)
- Halt

Show the shack macro labels and send `terminalSendMacro`. Do not hard-code QSO text and do not edit macros. Leave the Terminal map and Terminal settings (modem, soundcard, PTT, macros editor, APRS-IS, UHM, colours) on the shack PC.

### CW

When `hello.capabilities.cw` is true, add a CW operate screen:

- Start and Stop. Holding Remote Link does not start CW. Send `cwStart`. Stop is refused while the desktop CW window is open.
- Status, input level, tone, speed, Doppler, and the pending letters
- Copy from `cwCopy`, with the same highlights as the shack: new call, new grid, worked, and your own call
- CW waterfall from `cwWaterfall`. Shade the decode band and mark the tone. Tap a trace to send `cwTune` with that hertz. A reset control sends `cwResetTune`.
- Keyer memories F1 to F12 from `cw.macros`, sent with `cwSendMacro` and `index`
- Free text with `cwSendText`
- Stop send with `cwStopSend`
- Align and Undo when `canAlign` or `canUndoAlign` is true
- WPM with `cwSetWpm`
- Tap a callsign or locator to send `cwFill`. Log with `cwLogQso` when `canLog` is true. Filling a call may open the shack logbook.
- Halt

Show the shack macro labels. Do not hard-code QSO text and do not edit memories. Leave CW settings (input device, noise filter, keying route, memories editor) on the shack PC.

### Voice

When `hello.capabilities.audio` is true, add a voice strip on the operate screen:

- RX meter from binary peaks while listening, otherwise `voice.rxLevel`
- Listen on after `startListen`. Watchers may listen
- Hold to talk. Idle label **HOLD TO TALK**. While keyed, show **TX**. Press sends `setVoicePtt` with `keyed` true, release sends `keyed` false
- TX meter from shack playback peak
- Mic meter from the local phone microphone. This does not need the wire
- PWR from `voice.rfPowerWatts` only when `voice.rfPowerAvailable` is true
- Receive gain slider from `voice.rxGain`, sent with `setVoiceRxGain` and `gain` from 0.05 to 2
- Transmit level slider from `voice.txLevelSetting`, sent with `setVoiceTxLevel` and `level` from 0.05 to 1
- Show `blockedReason` and `manualPtt` in words. Do not invent shack state
- Keep listen on during TX when `fullDuplex` is true
- If audio is unavailable, hide the strip and keep CAT panel PTT when `panel.showPtt` is true

Request microphone permission before talk. Encode Opus at `hello.audio.defaultSampleRateHz` and 20 ms frames. Play RX through a jitter buffer of about 40 ms on LAN, up to about 80 ms on a VPN. Conceal a missing frame and drop late frames. Prefer a headset. If the socket drops while keyed, assume the shack unkeys, then confirm from the next `voice` event after reconnect. Do not pick shack soundcards, PTT method, or Remote Link token UI beyond the existing connection screen.

Halt is always visible.

Tap a decode to answer it with `answer` and that decode's `id`.

Tap the waterfall to set RX Hz. A separate control sets TX Hz.

## UI expectations

- Draw the FT4 waterfall from the 400 bins over 200–3000 Hz.
- Draw the Terminal waterfall from the 400 bins over 300–3000 Hz, with marks at 1200 Hz and 2200 Hz.
- Draw the CW waterfall from the 400 bins over 0–2000 Hz.
- Mark RX and TX on the FT4 waterfall.
- Show whether this phone is the controller or a watcher.
- If the socket drops, show disconnected. Do not assume FT4/FT8 transmit stopped unless a later `modem` event says `txArmed` is false. If the socket drops while voice is keyed, assume the shack unkeys.
- If `modem.running` is false, offer Start session.
- Show `error` messages to the operator.

## What the phone must not do

- Do not generate FT4/FT8, Terminal packet or CW audio.
- Do not talk CAT.
- Do not key PTT over CAT. Commands such as `answer`, `cq`, `enableTx`, `sendReport`, `send73`, `tune`, `terminalSend`, `terminalSendMacro`, `terminalSendPosition`, `cwSendMacro`, `cwSendText`, `cwAlign`, and `setPtt` ask the shack to transmit, and the shack keys the radio.
- Do not reuse Satellite Link.
- Do not assume transmit has stopped after a dropped socket unless a later event says so. `modem.txArmed` covers FT4/FT8. `panel.pttKeyed` covers frequency-panel PTT. If the controlling phone drops after it keyed panel PTT, the shack unkeys. If the controlling phone drops after it keyed voice PTT, the shack unkeys voice.

## Out of scope for the first phone app

- Relay
- Radio setup
- Remote Control settings and the shack monitor
- Logbook editing. `logQso` only logs the current contact
- Terminal map and Terminal settings
- CW settings, the input device, and the keyer memories editor
- Rotator jog

## Framing

Messages are UTF-8 JSON text frames. Each object has `type`, `version` (`1`), and `timestampUtc`. Property names are camelCase. Ignore unknown fields. After authentication, binary frames carry Opus voice when `capabilities.audio` is true.

Server events: `hello`, `station`, `satellites`, `transponders`, `frequency`, `passAlert`, `modem`, `decode`, `waterfall`, `callAlert`, `terminal`, `terminalMessage`, `terminalStations`, `terminalWaterfall`, `cw`, `cwCopy`, `cwWaterfall`, `voice`, `ok`, `error`, `pong`.

Client commands: `auth`, `ping`, `claimControl`, `startSession`, `stopSession`, `selectSatellite`, `selectTransponder`, `setPassScheduled`, `setStandby`, `setRxHz`, `setTxHz`, `setHoldTx`, `answer`, `cq`, `enableTx`, `halt`, `setEvenSlot`, `setAutoReply`, `clearDecodes`, `setCqModifier`, `sendReport`, `send73`, `pounce`, `cancelPounce`, `tune`, `setTxMessage`, `setSkipRrr`, `logQso`, `decodeAgain`, `setBlockedCallsigns`, `setTxLevel`, `setCallAlert`, `setOperatingStyle`, `setDopplerStrategy`, `setOffsetLeg`, `setOffset`, `nudgeOffset`, `storeOffset`, `selectCtcss`, `setPassbandVisible`, `nudgePassband`, `tunePassband`, `setDualRadioSwap`, `setLeadTuningVisible`, `setLeadTuning`, `reportSatelliteStatus`, `setMoonMode`, `setMoonBand`, `setMoonRadioMode`, `setMoonTab`, `setMoonSetup`, `setMoonLargeDigits`, `setPtt`, `startListen`, `stopListen`, `setVoicePtt`, `setVoiceRxGain`, `setVoiceTxLevel`, `terminalConnect`, `terminalDisconnect`, `terminalSend`, `terminalSendMacro`, `terminalSendPosition`, `terminalLogCall`, `setTerminalFormat`, `setTerminalTxDelay`, `cwStart`, `cwStop`, `cwClear`, `cwTune`, `cwResetTune`, `cwSendMacro`, `cwSendText`, `cwStopSend`, `cwAlign`, `cwUndoAlign`, `cwSetWpm`, `cwFill`, `cwLogQso`.

On connect the server sends a snapshot of station, satellites, transponders, modem, recent decodes, and waterfall history. When Terminal is available it also sends Terminal state, recent Terminal messages, stations, and the Terminal waterfall. When CW is available it also sends CW state, the copy, and the CW waterfall.

Decode fields: `id`, `slotUtc`, `text`, `freqHz`, `timeSec`, `dtSec`, `snrDb`, `callTo`, `callDe`, `extra`, `isOwnEcho`, `isTransmitted`, `isApriori`, `isRejected`, `addressedToMe`, `highlight`.

Waterfall: 400 bins over 200–3000 Hz. `bins` is base64 of 400 unsigned bytes. 0 is the noise floor and 255 is 40 dB above it.

Terminal waterfall: 400 bins over 300–3000 Hz, 25 dB range. `terminalSend` can wait up to 60 seconds of send delay plus channel wait. The matching `ok` or `error` arrives when the send finishes. Other commands, including `halt`, are still accepted meanwhile.

Timing: FT4 slots are 7.5 s and FT8 slots are 15 s. Early decode is around 6.0 s for FT4 and 13.6 s for FT8. Waterfall rows arrive about 5 times a second.

The full field list is in [remote-link-protocol.md](remote-link-protocol.md).

## Sample session

Connect to `ws://192.168.1.20:7374/remote-link`.

Send:

```json
{"type":"auth","version":1,"timestampUtc":"2026-12-23T13:20:00.000Z","requestId":"1","token":"<token>","clientName":"OscarWatch Mobile","wantControl":true}
```

Expect `hello`, then `station`, `satellites`, `transponders`, `frequency`, `modem`, `decode`, and `waterfall`. When remote voice is offered, the snapshot also includes `voice`.

Send `ping` about every 5 seconds.

To call CQ:

```json
{"type":"startSession","version":1,"timestampUtc":"2026-12-23T13:20:01.000Z","requestId":"2"}
{"type":"cq","version":1,"timestampUtc":"2026-12-23T13:20:02.000Z","requestId":"3"}
```

To stop transmitting:

```json
{"type":"halt","version":1,"timestampUtc":"2026-12-23T13:20:20.000Z","requestId":"4"}
```

Voice session, when remote voice is enabled:

```json
{"type":"startListen","version":1,"timestampUtc":"2026-12-23T13:21:00.000Z","requestId":"v1"}
{"type":"setVoiceRxGain","version":1,"timestampUtc":"2026-12-23T13:21:02.000Z","requestId":"v1g","gain":1.25}
{"type":"setVoiceTxLevel","version":1,"timestampUtc":"2026-12-23T13:21:03.000Z","requestId":"v1t","level":0.4}
{"type":"setVoicePtt","version":1,"timestampUtc":"2026-12-23T13:21:05.000Z","requestId":"v2","keyed":true}
```

After `startListen` returns `ok`, play the binary RX Opus frames. While hold to talk is down, send binary TX Opus frames every 20 ms. Release with `setVoicePtt` and `keyed` false. Halt unkeys voice. Use `setVoiceRxGain` and `setVoiceTxLevel` for the shack receive gain and transmit level. Do not send FT4 `setTxLevel` for voice.

## Acceptance checks

1. With Remote Link off, the connection fails.
2. With Remote Link on and a wrong token, the server returns `unauthorized` and closes.
3. With the correct token, the phone receives `hello`, `station`, `satellites`, `transponders`, `frequency`, `modem`, `decode`, and `waterfall`.
4. `startSession` starts the modem. `modem.running` becomes true.
5. New decodes appear in `decode`.
6. Waterfall rows decode to 400 levels.
7. `setRxHz`, `setTxHz`, `setHoldTx`, `answer`, `cq`, `enableTx`, `halt`, and `setEvenSlot` each return `ok` when this client is controller.
8. A watcher that sends `cq` receives `notController`.
9. A watcher can still `halt`.
10. If the controlling phone disconnects after it armed transmit, the shack disarms transmit.
11. Turning Remote Link off closes the socket.
12. `selectSatellite` changes the focused satellite, and `selectTransponder` chooses an FT4 or FT8 transponder.
13. `callAlert` arrives when a station starts calling the operating station.
14. Each satellite in `satellites` carries `nextPass`, or `null` when OscarWatch has no predicted pass for it.
15. `passAlert` arrives when a scheduled pass enters its reminder window.
16. `station` reports `rigConnected`, `rotatorConnected`, and `audioAvailable`.
17. `setStandby` puts Tracker into standby or takes it out of standby.
18. `setPassScheduled` schedules or unschedules a predicted pass.
19. `logQso` returns `ok` with `loggedCall` only after OscarWatch has written the contact. A failed log returns `logFailed`.
20. `modem.manualPtt` shows when the operator at the shack must key or unkey the radio.
21. `decodes[].highlight` matches the desktop decode highlight.
22. The `frequency` event matches the shack frequency panel, and the frequency-panel commands change that panel.
23. When Terminal is available, `hello.capabilities.terminal` is true and the snapshot includes `terminal`, `terminalMessage`, `terminalStations`, and `terminalWaterfall`.
24. `terminal.macros` matches the shack F1 to F8 list. `terminalSendMacro` uses that shack text.
25. The controller can `terminalConnect`, `terminalSend`, `terminalSendMacro`, and `terminalLogCall`.
26. A watcher that sends `terminalSend` receives `notController`.
27. A watcher can still `halt`, and that unkeys Terminal.
28. `terminalDisconnect` is refused with `desktopWindowOpen` while the desktop Terminal window is open.
29. When frequency-panel PTT is offered, `frequency.panel.showPtt` is true. The controller can `setPtt` with `keyed` true and false. `panel.pttKeyed` follows the shack.
30. A watcher that sends `setPtt` receives `notController`.
31. A watcher can still `halt`, and that unkeys frequency-panel PTT.
32. If the controlling phone disconnects after it keyed panel PTT, the shack unkeys.
33. When remote voice is offered, `hello.capabilities.audio` is true and the snapshot includes `voice`.
34. `startListen` returns `ok` and binary RX frames follow. A watcher may listen.
35. The controller can `setVoicePtt`. A watcher that sends `setVoicePtt` receives `notController`.
36. Halt unkeys voice PTT. If the controlling phone disconnects while keyed, the shack unkeys.
37. The controller can `setVoiceRxGain` and `setVoiceTxLevel`. The next `voice` event reports the new `rxGain` and `txLevelSetting`. A watcher that sends either command receives `notController`. `setTxLevel` stays the FT4 transmit level.

## Agent handoff for the Android app

This Tracker repository does not contain the Android app. Give the phone agent these two files:

- `documents/remote-link-phone-app.md`
- `documents/remote-link-protocol.md`

Ask it to add frequency-panel PTT and remote voice. The phone shows **PTT** when `frequency.panel.showPtt` is true, shows **TX** while `panel.pttKeyed` is true, disables the control while `panel.pttBlocked` is true, and sends `setPtt` with `keyed`. When `capabilities.audio` is true, show the voice strip, send `startListen`, play binary RX Opus, hold to talk with `setVoicePtt`, send binary TX Opus, and offer receive gain and transmit level with `setVoiceRxGain` and `setVoiceTxLevel`. Halt already exists and now also unkeys panel PTT and voice PTT. The phone must not talk CAT, must not pick shack soundcards, and must not invent a local PTT path. `setTxLevel` remains the FT4 transmit level.
