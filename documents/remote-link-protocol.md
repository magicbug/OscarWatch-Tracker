# Remote Link protocol

Remote Link is the authenticated WebSocket between OscarWatch Tracker on the shack PC and a phone console. This document is the frozen wire contract for protocol version 1. Tracker and the phone app both implement it.

Satellite Link is a separate, one-way logger feed on port 7373. Do not use Satellite Link for Remote Link.

## Connection

| Item | Value |
|---|---|
| Scheme | `ws://` |
| Default port | `7374` |
| Path | `/remote-link` (the server also accepts `/`) |
| Transport | WebSocket text frames, UTF-8 JSON, plus binary Opus audio after authentication when voice is offered |
| Reach | LAN or a VPN such as Tailscale or WireGuard |

The operator must turn on **Enable Remote Link WebSocket server** in OscarWatch Settings. Remote Link is off by default. When **Allow connections from local network** is off, only `127.0.0.1` accepts connections. When it is on, OscarWatch listens on all IPv4 interfaces.

Example URL:

```text
ws://192.168.1.20:7374/remote-link
```

The access token is not part of the URL. The client sends it in the first message.

## Framing

Every message is one WebSocket text frame containing one JSON object.

Common fields on every message:

| Field | Type | Meaning |
|---|---|---|
| `type` | string | Message kind |
| `version` | integer | Protocol version. Version 1 is `1` |
| `timestampUtc` | string | UTC time, `yyyy-MM-dd'T'HH:mm:ss.fff'Z'` |

Rules:

- Property names are camelCase.
- Unknown fields are ignored.
- Unknown `type` values from the server are ignored by the phone.
- An unknown client `type` is answered with `error` and code `unknownCommand`.
- A client message whose `version` is not `1` is rejected with `error` and code `unsupportedVersion`.
- Null and omitted optional fields mean the same thing.
- JSON control stays on text frames. After authentication, binary frames carry Opus voice audio when `hello.capabilities.audio` is true. An unauthenticated client, or a client that was not offered audio, is closed if it sends a binary frame.
- The server accepts client JSON messages up to 16 KiB. A binary audio frame is a 16-byte header plus one Opus packet, at most 1040 bytes.
- Stay on protocol version 1. Binary audio is an additive capability.

Client commands include `requestId`, a string chosen by the client. The matching `ok` or `error` echoes it.

## Authentication

The first client message must be `auth`, sent within 5 seconds of the WebSocket opening.

```json
{
  "type": "auth",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:00.000Z",
  "requestId": "a1",
  "token": "k3J9mQ2pL8sV4nR7tW1xYc",
  "clientName": "OscarWatch Mobile",
  "wantControl": true
}
```

| Field | Type | Required | Meaning |
|---|---|---|---|
| `token` | string | yes | Access token from OscarWatch Settings |
| `clientName` | string | no | Name shown in OscarWatch status |
| `wantControl` | boolean | no | Default `true`. Ask to become the controlling client |

If the token is wrong, the server sends `error` with code `unauthorized` and closes the socket. If `auth` does not arrive in time, the server sends `error` with code `authTimeout` and closes the socket. Any other first message is rejected the same way.

On success the server sends `hello`, then a snapshot: `station`, `satellites`, `transponders`, `frequency`, `modem`, `decode`, and `waterfall`. When Terminal is available the snapshot also includes `terminal`, `terminalMessage`, `terminalStations`, and `terminalWaterfall`. When CW is available the snapshot also includes `cw`, `cwCopy`, and `cwWaterfall`. When remote voice is offered the snapshot also includes `voice`.

### Control lock

One authenticated client is the controller. Other authenticated clients are watchers.

- If no controller exists and `wantControl` is true, this client becomes controller.
- If a controller already exists, this client becomes a watcher even when `wantControl` is true.
- `claimControl` lets a watcher take control.
- Watchers receive the same events. Only the controller may send operating commands, except `halt`, `ping`, `startListen`, and `stopListen`.
- `halt` is accepted from every authenticated client.

The desktop FT4 window remains the local console. The desktop operator can still change frequencies and transmit.

### Heartbeat

The client sends `ping` about every 5 seconds. The server answers `pong`. If an authenticated client sends nothing for 20 seconds, the server closes that client. TX audio binary frames count as client activity.

## Server events

### hello

```json
{
  "type": "hello",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:00.050Z",
  "server": "OscarWatch",
  "clientId": "6f1c2b0e8a4d4c1a9b7e2d3f5a6b7c8d",
  "role": "control",
  "controllerClientId": "6f1c2b0e8a4d4c1a9b7e2d3f5a6b7c8d",
  "capabilities": {
    "watch": true,
    "operate": true,
    "relay": false,
    "audio": false,
    "voiceTx": false,
    "terminal": true,
    "cw": true
  },
  "waterfall": {
    "minHz": 200,
    "maxHz": 3000,
    "columns": 400,
    "historyRows": 120,
    "encoding": "u8-db-base64",
    "rangeDb": 40
  }
}
```

| Field | Type | Meaning |
|---|---|---|
| `server` | string | Always `OscarWatch` |
| `clientId` | string | This client's id |
| `role` | string | `control` or `watch` |
| `controllerClientId` | string or null | Client that currently holds control |
| `capabilities.watch` | boolean | Decodes, waterfall, modem and station events |
| `capabilities.operate` | boolean | Operating commands |
| `capabilities.relay` | boolean | `false` in version 1. Reserved for a later relay |
| `capabilities.audio` | boolean | `true` when remote voice listen is available. `false` when remote voice is off or the radio input cannot be used |
| `capabilities.voiceTx` | boolean | `true` when talk and voice PTT are available |
| `capabilities.terminal` | boolean | `true` when OscarWatch Terminal can be operated over Remote Link |
| `capabilities.cw` | boolean | `true` when OscarWatch CW can be operated over Remote Link |
| `audio` | object | Present when audio is offered. Codec, sample rates, frame length, channels, and binary header version |

When `audio` is present:

| Field | Type | Meaning |
|---|---|---|
| `codec` | string | `opus` |
| `sampleRatesHz` | array of integers | Offered rates. `16000` and `24000` |
| `defaultSampleRateHz` | integer | `16000` unless a later slice negotiates otherwise |
| `frameMs` | integer | `20` |
| `channels` | integer | `1` |
| `headerVersion` | integer | Binary header version. Currently `1` |

### voice

Sent on connect when voice is offered, then on change, and about 10 times a second while a client is connected so meters stay live even before listen starts.

```json
{
  "type": "voice",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:00.100Z",
  "available": true,
  "listenAvailable": true,
  "talkAvailable": true,
  "listening": false,
  "keyed": false,
  "blocked": false,
  "youAreController": true,
  "blockedReason": "none",
  "pttMethod": "cat",
  "manualPtt": "none",
  "fullDuplex": true,
  "operatingStyle": "voice",
  "rxLevel": 0.12,
  "txLevel": 0.0,
  "rfPowerWatts": null,
  "rfPowerAvailable": false,
  "timeoutSeconds": 60,
  "timeoutRemainingSeconds": 0,
  "codec": "opus",
  "sampleRateHz": 16000,
  "frameMs": 20,
  "rxGain": 1.0,
  "txLevelSetting": 0.5,
  "inputReady": true,
  "outputReady": true,
  "controllerKeyed": false
}
```

| Field | Type | Meaning |
|---|---|---|
| `available` | boolean | Remote voice is enabled and radio input is ready |
| `listenAvailable` | boolean | This client may `startListen` |
| `talkAvailable` | boolean | Talk and voice PTT can be offered |
| `listening` | boolean | This client has started listen |
| `keyed` | boolean | Voice PTT is keyed |
| `blocked` | boolean | Talk is blocked for the reason in `blockedReason` |
| `youAreController` | boolean | This client holds control |
| `blockedReason` | string | `none`, `ft4Running`, `terminalTx`, `cwTx`, `sstvTx`, `standby`, `belowHorizon`, `beaconOnly`, `rigDisconnected`, `catPaused`, `sameBandDownlinkOnly`, `noAudio`, `manualPtt`, `notController`, or `panelPtt` |
| `unavailableReason` | string | Short code when voice cannot start. Same style as other Remote Link reasons |
| `unavailableMessage` | string | English support text for `unavailableReason` |
| `pttMethod` | string | `vox`, `cat`, `catPortHandshake`, `separateComPort`, or `manual` |
| `manualPtt` | string | `none`, `key`, or `unkey` |
| `fullDuplex` | boolean | `true` for linear transponders. Keep listen on during TX |
| `operatingStyle` | string | `voice`, `cw`, or empty |
| `rxLevel` | number | Radio-input peak, 0 to 1 |
| `txLevel` | number | Peak of audio played into the radio, 0 to 1 |
| `rfPowerWatts` | number or null | Uplink RF power while keyed, when CAT can read it |
| `rfPowerAvailable` | boolean | Hide the power meter when false |
| `timeoutSeconds` | integer | Voice PTT timeout |
| `timeoutRemainingSeconds` | number | Remaining keyed time |
| `codec` | string | `opus` |
| `sampleRateHz` | integer | Negotiated or default rate |
| `frameMs` | integer | `20` |
| `rxGain` | number | Shack receive gain, 0.05 to 2. Change it with `setVoiceRxGain` |
| `txLevelSetting` | number | Shack transmit level, 0.05 to 1. Change it with `setVoiceTxLevel` |
| `inputReady` | boolean | Radio input is ready |
| `outputReady` | boolean | Radio output is ready |
| `controllerKeyed` | boolean | The controlling phone holds voice PTT |

`station.audioAvailable` stays FT4 audio readiness. Voice readiness lives on `voice`.

### Binary audio

One Opus packet per WebSocket binary frame. Do not batch frames. Do not use base64.

Header, 16 bytes, little-endian:

| Offset | Size | Field |
|---|---|---|
| 0 | 1 | Version. `1` |
| 1 | 1 | Direction. `1` = RX shack to phone, `2` = TX phone to shack |
| 2 | 1 | Peak, 0 to 255, mapped from 0 to 1 |
| 3 | 1 | Flags. `0` |
| 4 | 2 | Sequence, unsigned, wraps at 65535 |
| 6 | 4 | Capture timestamp, milliseconds |
| 10 | 2 | Payload length |
| 12 | 2 | Reserved. `0` |
| 16 | n | One Opus packet |

RX frames go from the shack to every listening client. TX frames go from the controller to the shack only. Watcher TX binary is ignored.

While audio is flowing, draw meters from the peak byte. Otherwise use `voice.rxLevel` and `voice.txLevel`.

If TX frames stop for about 450 ms while keyed, the shack unkeys. A slow listener drops RX frames and does not stall CAT.

### station

Sent on connect and about once a second while the focused satellite changes, and at least every 2 seconds.

```json
{
  "type": "station",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:00.100Z",
  "satelliteName": "RS-44",
  "noradId": "44909",
  "modeType": "FT4",
  "uplinkHz": 145935000,
  "downlinkHz": 435610000,
  "uplinkMode": "DATA-USB",
  "downlinkMode": "DATA-USB",
  "uplinkBand": "2m",
  "downlinkBand": "70cm",
  "azimuthDeg": 182.4,
  "elevationDeg": 34.1,
  "rangeRateKmPerSec": -1.2,
  "standby": false,
  "modemEligible": true,
  "rigEnabled": true,
  "rigConnected": true,
  "catPaused": false,
  "rotatorEnabled": true,
  "rotatorConnected": true,
  "audioAvailable": true
}
```

| Field | Type | Meaning |
|---|---|---|
| `satelliteName` | string | Focused satellite name. Empty when none |
| `noradId` | string | NORAD catalogue id. Empty when none |
| `modeType` | string | Selected transponder type, for example `FT4` or `FT8` |
| `uplinkHz` | number | Doppler-corrected uplink dial, hertz. `0` when unknown |
| `downlinkHz` | number | Doppler-corrected downlink dial, hertz. `0` when unknown |
| `uplinkMode` | string | Uplink radio mode |
| `downlinkMode` | string | Downlink radio mode |
| `uplinkBand` | string | Uplink band label |
| `downlinkBand` | string | Downlink band label |
| `azimuthDeg` | number or null | Azimuth, degrees |
| `elevationDeg` | number or null | Elevation, degrees |
| `rangeRateKmPerSec` | number or null | Range rate, kilometres per second |
| `standby` | boolean | Tracker is in standby |
| `modemEligible` | boolean | The focused transponder is an FT4 or FT8 transponder |
| `transponderId` | string | Id of the selected transponder on the focused satellite |
| `rigEnabled` | boolean | Rig control is enabled in OscarWatch Settings |
| `rigConnected` | boolean | The radio is connected |
| `catPaused` | boolean | CAT updates are paused |
| `rotatorEnabled` | boolean | Rotator control is enabled in OscarWatch Settings |
| `rotatorConnected` | boolean | The rotator is connected |
| `audioAvailable` | boolean | FT4/FT8 audio input and output are available. While the modem is running, both audio streams are open. While it is stopped, OscarWatch can see an input device and an output device |

### satellites

The satellites OscarWatch is tracking. Sent on connect and when the list or focus changes.

```json
{
  "type": "satellites",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:00.100Z",
  "satellites": [
    {
      "noradId": "44909",
      "name": "RS-44",
      "azimuthDeg": 182.4,
      "elevationDeg": 34.1,
      "focused": true,
      "nextPass": {
        "aosUtc": "2026-12-23T13:15:00.000Z",
        "losUtc": "2026-12-23T13:28:00.000Z",
        "maxElevationDeg": 61.2,
        "maxElevationUtc": "2026-12-23T13:21:30.000Z",
        "aosAzimuthDeg": 210.4,
        "losAzimuthDeg": 48.1,
        "inProgress": true,
        "scheduled": true
      }
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `noradId` | string | NORAD catalogue id |
| `name` | string | Satellite name |
| `azimuthDeg` | number or null | Azimuth, degrees |
| `elevationDeg` | number or null | Elevation, degrees |
| `focused` | boolean | This is the focused satellite |
| `nextPass` | object or null | The pass in progress, or otherwise the earliest upcoming pass. `null` when OscarWatch has no predicted pass for this satellite |
| `nextPass.aosUtc` | string | Acquisition of signal, UTC |
| `nextPass.losUtc` | string | Loss of signal, UTC |
| `nextPass.maxElevationDeg` | number | Maximum elevation, degrees |
| `nextPass.maxElevationUtc` | string | Time of maximum elevation, UTC |
| `nextPass.aosAzimuthDeg` | number | Azimuth at AOS, degrees |
| `nextPass.losAzimuthDeg` | number | Azimuth at LOS, degrees |
| `nextPass.inProgress` | boolean | The pass is in progress now |
| `nextPass.scheduled` | boolean | The operator has scheduled this pass in OscarWatch |

`nextPass` is always present. The phone can count down to `aosUtc` from its own clock.

### transponders

The transponders of the focused satellite. Sent on connect and when the focused satellite or the selected transponder changes.

```json
{
  "type": "transponders",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:00.100Z",
  "noradId": "44909",
  "transponders": [
    {
      "id": "0:FT4:435610:145935:DATA-USB:DATA-USB",
      "type": "FT4",
      "label": "FT4",
      "summary": "145.935 ↑ · 435.610 ↓ · DATA-USB/DATA-USB",
      "uplinkHz": 145935000,
      "downlinkHz": 435610000,
      "uplinkMode": "DATA-USB",
      "downlinkMode": "DATA-USB",
      "protocol": "FT4",
      "modemEligible": true,
      "selected": true
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `noradId` | string | Focused satellite |
| `id` | string | Transponder id for `selectTransponder` |
| `type` | string | Catalogue transponder type |
| `label` | string | Short label |
| `summary` | string | Nominal frequencies and modes |
| `uplinkHz` | number | Nominal uplink, hertz |
| `downlinkHz` | number | Nominal downlink, hertz |
| `uplinkMode` | string | Uplink radio mode |
| `downlinkMode` | string | Downlink radio mode |
| `protocol` | string or null | `FT4`, `FT8`, or null when the row is not an FT4/FT8 transponder |
| `modemEligible` | boolean | The FT4/FT8 modem can use this transponder |
| `selected` | boolean | This transponder is selected |

### frequency

The frequency panel. Sent on connect and when the panel changes. The server compares the panel itself, so a new timestamp alone does not resend it.

```json
{
  "type": "frequency",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:00.110Z",
  "panel": {
    "moonMode": false,
    "satelliteName": "RS-44",
    "hasTransponderData": true,
    "operatingStyle": "voice",
    "dopplerStrategy": "full",
    "receiveOffsetKHz": 0,
    "transmitOffsetKHz": 0,
    "offsetLeg": "rx"
  }
}
```

`panel` carries the same operating state the shack frequency panel shows. Optional fields that are null are omitted.

| Field | Type | Meaning |
|---|---|---|
| `moonMode` | boolean | Track Moon is on |
| `satelliteName` | string | Focused satellite, or `Moon` |
| `emptyStateMessage` | string | Shown when there is no focused transponder |
| `hasTransponderData` | boolean | The panel has frequencies to show |
| `beaconOnly` | boolean | This mode has a downlink only |
| `notice` | string | Satellite notice, or empty |
| `showCommunityStatus` | boolean | Community status is available |
| `communityStatus` | string | Community status text |
| `communityStatusKind` | string | `on`, `off`, `telemetryOnly`, or `unknown` |
| `communityStatusStale` | boolean | The community status is stale |
| `canReportStatus` | boolean | A status report can be sent now |
| `showOperatingStyle` | boolean | Voice and CW are offered |
| `operatingStyle` | string | `voice`, `cw`, or empty |
| `satelliteTransmitText` | string | Sat TX frequency text |
| `satelliteReceiveText` | string | Sat RX frequency text |
| `radioTransmitText` | string | Radio TX frequency text |
| `radioReceiveText` | string | Radio RX frequency text |
| `radioReceiveKHz` | number | Radio RX, kilohertz, when known |
| `dopplerShiftText` | string | Doppler shift text |
| `showDopplerStrategy` | boolean | Doppler strategy buttons are offered |
| `dopplerStrategy` | string | `full`, `tx` (TX fixed) or `rx` (RX fixed) |
| `rxIsofrequencyAvailable` | boolean | Always `false` for compatibility with older clients |
| `showDopplerLead` | boolean | The Doppler lead indicator is shown |
| `dopplerLeadActive` | boolean | Doppler lead is applying now |
| `showLeadTuning` | boolean | The lead tuning controls are open |
| `leadGainPercent` | integer | Lead gain, 10 to 100 |
| `leadMs` | integer | Lead time, 0 to 100 |
| `showCtcss` | boolean | CTCSS is shown |
| `ctcssSelectable` | boolean | The operator can choose a CTCSS tone |
| `ctcssText` | string | Selected CTCSS text |
| `ctcssHz` | number | Selected CTCSS tone, hertz |
| `ctcssHint` | string | CTCSS hint, or empty |
| `ctcssTones` | array | Offered tones: `role`, `label`, `hz`, `selected` |
| `showDualRadioSwap` | boolean | Dual-radio swap is offered |
| `dualRadioSwapped` | boolean | The uplink and downlink radios are swapped |
| `uplinkRadioLabel` | string | Uplink radio label, or empty |
| `downlinkRadioLabel` | string | Downlink radio label, or empty |
| `showPassband` | boolean | The passband diagram is shown |
| `passbandHidden` | boolean | The passband diagram is hidden and can be shown |
| `passbandTuneEnabled` | boolean | On-screen passband tune is on |
| `passbandBadge` | string | Passband badge text |
| `passbandStatus` | string | Passband status text |
| `passbandZone` | string | `inBand`, `nearEdge`, `outOfBand`, or empty |
| `passbandDownlinkKHz` | number | Satellite downlink in the passband, kilohertz |
| `passbandUplinkKHz` | number | Satellite uplink in the passband, kilohertz |
| `passbandDownlinkMinKHz` | number | Passband downlink minimum, kilohertz |
| `passbandDownlinkMaxKHz` | number | Passband downlink maximum, kilohertz |
| `passbandUplinkMinKHz` | number | Passband uplink minimum, kilohertz |
| `passbandUplinkMaxKHz` | number | Passband uplink maximum, kilohertz |
| `passbandInverting` | boolean | The transponder is inverting. The uplink scale then runs from maximum on the left to minimum on the right |
| `passbandWidthKHz` | number | Passband width, kilohertz |
| `passbandMarkerPosition` | number | Tuning marker, 0 to 1 across the bar, including the gutters |
| `passbandGutterFraction` | number | Fraction of the bar reserved at each end for the out-of-band gutters. Currently `0.12` |
| `passbandOffsetFromCentreKHz` | number | Downlink offset from the passband centre, kilohertz |
| `passbandOutOfBandDeltaKHz` | number | How far the downlink sits outside the passband, kilohertz. Zero when in band |
| `passbandSpots` | array | Sibling modes drawn on the bar: `label`, `downlinkKHz`, `normalizedPosition`, `spanNormalized`, `isBeacon` |
| `passbandDownlinkLeft` | string | Downlink scale left label |
| `passbandDownlinkCentre` | string | Downlink scale centre label |
| `passbandDownlinkRight` | string | Downlink scale right label |
| `showPassbandUplinkScale` | boolean | The uplink passband scale is shown |
| `passbandUplinkLeft` | string | Uplink scale left label |
| `passbandUplinkCentre` | string | Uplink scale centre label |
| `passbandUplinkRight` | string | Uplink scale right label |
| `receiveOffsetKHz` | number | RX offset, kilohertz |
| `transmitOffsetKHz` | number | TX offset, kilohertz |
| `offsetLeg` | string | `rx` or `tx` |
| `showOffsetLegToggle` | boolean | The RX/TX offset leg can be changed |
| `offsetHint` | string | Offset hint, or empty |
| `showPtt` | boolean | Frequency-panel PTT is offered. **Settings → Radio → Frequency panel PTT** is on, the uplink radio can be keyed over CAT, and the current mode can transmit |
| `pttKeyed` | boolean | The uplink radio is keyed by frequency-panel PTT |
| `pttBlocked` | boolean | PTT is offered but unavailable while FT4/FT8, Terminal, or CW is transmitting |
| `moon` | object | Present only while Track Moon is on |

When `moon` is present:

| Field | Type | Meaning |
|---|---|---|
| `bandId` | string | Selected Moon band id, such as `144` |
| `bandLabel` | string | Band label |
| `bands` | array | Offered bands: `id`, `label` |
| `radioMode` | string | `USB`, `CW`, or `DATA-USB` |
| `frequencyText` | string | Working frequency text |
| `frequencyError` | string | Frequency error, or empty |
| `dxLocator` | string | DX locator |
| `dxLocatorError` | string | DX locator error, or empty |
| `beamwidthText` | string | Beamwidth text |
| `circular` | boolean | Circular polarisation |
| `largeDigits` | boolean | Large azimuth and elevation digits |
| `tab` | string | `Now`, `Path`, `Polar`, `Moon`, `Plan`, or `Setup` |
| `moonTransmitText` | string | Moon TX frequency text |
| `moonReceiveText` | string | Moon RX frequency text |
| `radioTransmitText` | string | Radio TX frequency text |
| `radioReceiveText` | string | Radio RX frequency text |
| `ownEchoText` | string | Own-echo frequency text |
| `dxSignalText` | string | DX signal frequency text |
| `showDxSignal` | boolean | DX signal is shown |
| `radioHeld` | boolean | The radio is held |
| `radioHeldText` | string | Radio-held text |
| `nowAzElText` | string | Azimuth and elevation text |
| `extraLossValueText` | string | Extra path-loss value |
| `extraLossClassText` | string | Extra path-loss class |
| `extraLossLevel` | number | Extra path-loss level |
| `showSkyNoise` | boolean | Sky noise is shown |
| `skyNoiseText` | string | Sky noise text |
| `skyNoiseLevel` | number | Sky noise level |
| `polarisationLine1` | string | Polarisation line |
| `polarisationLine2` | string | Second polarisation line, or empty |
| `pathRows` | array | Path rows: `label`, `value` |
| `polarisationRows` | array | Polarisation rows: `label`, `value` |
| `moonRows` | array | Moon-tab rows: `label`, `value` |
| `planSummaryText` | string | Plan summary |
| `homeWindows` | array | Home windows: `startUtc`, `endUtc` |
| `dxWindows` | array | DX windows: `startUtc`, `endUtc` |
| `receiveOffsetKHz` | number | Moon RX offset, kilohertz |
| `transmitOffsetKHz` | number | Moon TX offset, kilohertz |
| `offsetLeg` | string | `rx` or `tx` |

Phone layout chrome is not included: the panel is not collapsed or dragged from Remote Link, and Help, Copy, and the desktop planner stay on the shack PC.

### passAlert

Sent when a scheduled pass enters its reminder window. This is the same reminder OscarWatch sends on Satellite Link. It is sent once, when the reminder becomes due, to every authenticated Remote Link client. A phone that connects after that moment does not receive the earlier `passAlert`. Use `satellites[].nextPass` for the pass itself.

The reminder is only sent when scheduled-pass reminders are turned on in OscarWatch. The lead time is the same lead time used on the shack PC.

```json
{
  "type": "passAlert",
  "version": 1,
  "timestampUtc": "2026-12-23T13:10:00.000Z",
  "pass": {
    "satellite": {
      "name": "RS-44",
      "noradId": "44909"
    },
    "aosUtc": "2026-12-23T13:15:00.000Z",
    "losUtc": "2026-12-23T13:28:00.000Z",
    "maxElevationDeg": 61.2,
    "secondsUntilAos": 300
  }
}
```

| Field | Type | Meaning |
|---|---|---|
| `pass.satellite.name` | string | Satellite name |
| `pass.satellite.noradId` | string | NORAD catalogue id. `MOON` for a Moon window |
| `pass.aosUtc` | string | Acquisition of signal, UTC |
| `pass.losUtc` | string | Loss of signal, UTC |
| `pass.maxElevationDeg` | number | Maximum elevation, degrees |
| `pass.secondsUntilAos` | integer | Whole seconds until AOS. `0` when AOS has already started |

### callAlert

Sent when a station starts calling the operating station. The phone should play its own call-alert sound when this arrives and `callAlertSoundEnabled` is true. The shack PC still plays its own call-alert sound.

```json
{
  "type": "callAlert",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:06.100Z",
  "decodeId": "1a2b3c4d5e6f7081",
  "theirCall": "G4ABC",
  "text": "MM9SQL G4ABC IO91",
  "callAlertSoundEnabled": true
}
```

### modem

Sent on connect and whenever modem state changes, and about four times a second so the slot clock stays current.

```json
{
  "type": "modem",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:00.200Z",
  "running": true,
  "protocol": "FT4",
  "slotSeconds": 7.5,
  "burstSeconds": 5.04,
  "earlyDecodeSeconds": 6.0,
  "slotStartUtc": "2026-12-23T13:20:00.000Z",
  "slotEven": true,
  "isTxSlot": false,
  "rxHz": 1500,
  "txHz": 1500,
  "holdTx": true,
  "preferEvenSlot": false,
  "autoReply": true,
  "phase": "idle",
  "txArmed": false,
  "transmitting": false,
  "tuning": false,
  "txMessage": "",
  "theirCall": "",
  "theirGrid": "",
  "status": "Listening",
  "callsign": "MM9SQL",
  "grid": "IO85",
  "controllerClientId": "6f1c2b0e8a4d4c1a9b7e2d3f5a6b7c8d",
  "youAreController": true,
  "txArmedByRemote": false,
  "desktopWindowOpen": false,
  "pttMethod": "manual",
  "manualPtt": "key",
  "lastLoggedCall": "G4ABC"
}
```

| Field | Type | Meaning |
|---|---|---|
| `running` | boolean | The shack modem session is listening |
| `protocol` | string | `FT4` or `FT8` |
| `slotSeconds` | number | `7.5` for FT4, `15` for FT8 |
| `burstSeconds` | number | Transmit burst length |
| `earlyDecodeSeconds` | number | Seconds into the slot when the early decode is attempted |
| `slotStartUtc` | string | Start of the current slot |
| `slotEven` | boolean | Current slot is an even slot |
| `isTxSlot` | boolean | The current slot is a transmit slot for this station |
| `rxHz` | number | RX audio offset, hertz, 200 to 3000 |
| `txHz` | number | TX audio offset, hertz, 200 to 3000 |
| `holdTx` | boolean | Hold TX frequency |
| `preferEvenSlot` | boolean | Transmit on even slots |
| `autoReply` | boolean | Auto reply |
| `phase` | string | `idle`, `callingCq`, `inQso`, or `finished` |
| `txArmed` | boolean | Transmit is armed |
| `transmitting` | boolean | Audio is being transmitted now |
| `tuning` | boolean | Tune carrier is on |
| `txMessage` | string | Current TX message |
| `theirCall` | string | Station being worked |
| `theirGrid` | string | Their grid |
| `status` | string | Modem status text |
| `callsign` | string | Operating callsign |
| `grid` | string | Operating grid |
| `controllerClientId` | string or null | Client that holds control |
| `youAreController` | boolean | This connection holds control |
| `txArmedByRemote` | boolean | The current TX arm came from a Remote Link client |
| `desktopWindowOpen` | boolean | The desktop FT4 window is open |
| `cqModifier` | string | CQ modifier, such as `POTA`. Empty when none |
| `cqModifiers` | array of strings | Preset CQ modifiers: `POTA`, `SOTA`, `DX`, `TEST` |
| `skipRrr` | boolean | Skip RRR |
| `pounceTarget` | string | Armed pounce target. Empty when none |
| `pounceArmed` | boolean | Pounce is armed |
| `txLevel` | number | TX audio level, 0.05 to 1 |
| `callAlertSoundEnabled` | boolean | Call-alert sound is enabled |
| `blockedCallsigns` | array of strings | Blocked callsigns |
| `canLog` | boolean | The current contact can be logged |
| `pttMethod` | string | How the shack keys PTT: `vox`, `cat`, `catPortHandshake`, `separateComPort`, or `manual` |
| `manualPtt` | string | Manual PTT prompt: `none`, `key`, or `unkey`. `key` means the operator at the shack must key the radio. `unkey` means the operator at the shack must unkey the radio |
| `lastLoggedCall` | string | Callsign of the last contact OscarWatch wrote to the logbook. Empty when none |

`youAreController` is personalised for each client.

### decode

The full recent decode list, newest first. Replace the phone's list with this array.

```json
{
  "type": "decode",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:06.100Z",
  "replace": true,
  "decodes": [
    {
      "id": "1a2b3c4d5e6f7081",
      "slotUtc": "2026-12-23T13:20:00.000Z",
      "text": "CQ G4ABC IO91",
      "freqHz": 1234,
      "timeSec": 0.6,
      "dtSec": 0.1,
      "snrDb": -8,
      "callTo": "CQ",
      "callDe": "G4ABC",
      "extra": "IO91",
      "isOwnEcho": false,
      "isTransmitted": false,
      "isApriori": false,
      "isRejected": false,
      "addressedToMe": false,
      "highlight": "cq"
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `replace` | boolean | Always `true` in version 1. The array is the whole list |
| `decodes` | array | Newest first, at most 200 |
| `id` | string | Stable id for `answer` |
| `slotUtc` | string | Slot start UTC |
| `text` | string | Decoded message text |
| `freqHz` | number | Audio frequency, hertz |
| `timeSec` | number | Raw DT in seconds from the slot start |
| `dtSec` | number | DT in the WSJT-X convention |
| `snrDb` | number | Signal to noise, dB |
| `callTo` | string or null | Addressed call |
| `callDe` | string or null | Sending call |
| `extra` | string or null | Grid or report |
| `isOwnEcho` | boolean | Own uplink echo |
| `isTransmitted` | boolean | A line for our own transmission |
| `isApriori` | boolean | A priori decode |
| `isRejected` | boolean | Rejected a priori decode |
| `addressedToMe` | boolean | `callTo` is the operating callsign |
| `highlight` | string | The same highlight the desktop FT4 window uses: `none`, `callingMe`, `replying`, `cq`, `newCall`, `newOnSatellite`, `newGrid`, or `pounceTarget` |

Calls to me are decodes with `addressedToMe` true. `highlight` is the desktop decode colouring. `newCall` is a callsign not yet worked. `newOnSatellite` is a callsign already logged, but not yet worked on the focused satellite in the current FT4 or FT8 mode. `newGrid` is a grid field not yet worked. `replying` is the station being worked.

### waterfall

```json
{
  "type": "waterfall",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:06.200Z",
  "replace": false,
  "minHz": 200,
  "maxHz": 3000,
  "columns": 400,
  "encoding": "u8-db-base64",
  "rangeDb": 40,
  "rows": [
    {
      "seq": 41,
      "timestampUtc": "2026-12-23T13:20:06.200Z",
      "bins": "AAAA..."
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `replace` | boolean | `true` on the connect snapshot. Replace history. `false` means append these rows |
| `minHz` | number | `200` |
| `maxHz` | number | `3000` |
| `columns` | integer | `400` |
| `encoding` | string | `u8-db-base64` |
| `rangeDb` | number | `40` |
| `rows` | array | Oldest row first |
| `rows[].seq` | integer | Increasing row number |
| `rows[].bins` | string | Base64 of 400 bytes |

Each byte is an unsigned level from 0 to 255. Level 0 is the noise floor. Level 255 is `rangeDb` above that floor.

```text
levelDb = byte / 255 * rangeDb
hz = minHz + (maxHz - minHz) * index / (columns - 1)
```

Index 0 is 200 Hz. Index 399 is 3000 Hz. Rows arrive about 5 times a second. Keep up to 120 rows.

### terminal

OscarWatch Terminal operate state. Sent on connect and about 5 times a second while a Remote Link client is connected. Holding a Remote Link session does not start the Terminal modem. The phone sends `terminalConnect`.

```json
{
  "type": "terminal",
  "version": 1,
  "timestampUtc": "2026-12-24T13:20:00.100Z",
  "terminal": {
    "running": true,
    "connected": true,
    "transport": "BuiltIn",
    "modem": "OscarWatch 1200 AFSK",
    "status": "Connected",
    "profile": "ISS",
    "format": "aprs",
    "path": "ARISS",
    "txDelaySeconds": 0,
    "callsign": "MM9SQL",
    "grid": "IO85",
    "satelliteName": "ISS",
    "belowHorizon": false,
    "canTransmit": true,
    "canSendPosition": true,
    "desktopWindowOpen": false,
    "transmitting": false,
    "inputLevel": 0.42,
    "dcd": true,
    "decodedFrames": 18,
    "waterfallAvailable": true,
    "lastSendResult": "sent",
    "lastSendFailure": "",
    "uniqueCallsigns": 4,
    "myTx": 3,
    "myRx": 2,
    "digipeatSuccessPercent": 66.7,
    "digipeated": 2,
    "medianDelaySeconds": 1.4,
    "macros": [
      { "index": 0, "label": "CQ", "text": "CQ {MYGRID4}", "sendsToCq": true },
      { "index": 1, "label": "Report", "text": "{MYGRID4} 599", "sendsToCq": false },
      { "index": 2, "label": "R73", "text": "R73", "sendsToCq": false },
      { "index": 3, "label": "73", "text": "73 TU", "sendsToCq": false }
    ]
  }
}
```

| Field | Type | Meaning |
|---|---|---|
| `running` | boolean | Terminal has been started |
| `connected` | boolean | The modem is connected |
| `transport` | string | `BuiltIn`, `Agwpe`, `KissTcp`, or `KissSerial` |
| `modem` | string | Modem description from the shack |
| `status` | string | Connection status or the last connection error |
| `profile` | string | Resolved satellite profile name |
| `format` | string | `aprs` or `plain` |
| `path` | string | Digipeater path |
| `txDelaySeconds` | integer | Send wait, 0 to 60 |
| `callsign` | string | Terminal callsign |
| `grid` | string | Station grid |
| `satelliteName` | string | Focused satellite |
| `belowHorizon` | boolean | Built-in modem will refuse transmit because the satellite is down |
| `canTransmit` | boolean | A send can be attempted |
| `canSendPosition` | boolean | APRS position send is available |
| `desktopWindowOpen` | boolean | The desktop Terminal window is open |
| `transmitting` | boolean | Built-in modem is keyed |
| `inputLevel` | number | Receive peak, 0 to 1 |
| `dcd` | boolean | Decoder carrier detect |
| `decodedFrames` | integer | Frames copied since the modem started |
| `waterfallAvailable` | boolean | Built-in modem is connected and a packet waterfall is available |
| `lastSendResult` | string | `sent`, `failed`, or empty |
| `lastSendFailure` | string | Shack failure text after a failed send |
| `macros` | array | Shack F1 to F8 list. `index` is 0 to 7 |

Macros are published from the shack. The phone does not edit them. A macro whose text is `{POSITION}` sends position.

### terminalMessage

Message log rows. The connect snapshot uses `replace: true` and the most recent 200 rows. Later events append new rows.

```json
{
  "type": "terminalMessage",
  "version": 1,
  "timestampUtc": "2026-12-24T13:20:00.110Z",
  "replace": true,
  "terminalMessages": [
    {
      "id": 12,
      "utc": "2026-12-24T13:19:58.000Z",
      "kind": "Cq",
      "from": "G4ABC",
      "to": "CQ",
      "text": "CQ IO91",
      "delaySec": null,
      "quality": 4,
      "monitor": "1:Fm G4ABC To CQ <UI>"
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `id` | integer | Increasing row id |
| `utc` | string | UTC time of the row |
| `kind` | string | `Normal`, `ToMe`, `Cq`, `MyTx`, `MyDigipeated`, `Telemetry`, or `Beacon` |
| `from` | string | Sending callsign |
| `to` | string | Destination |
| `text` | string | Message text |
| `delaySec` | number or null | Digipeat delay when known |
| `quality` | integer or null | Decoder copies, built-in modem only |
| `monitor` | string | Raw frame monitor line |

### terminalStations

QSO and Heard stations.

```json
{
  "type": "terminalStations",
  "version": 1,
  "timestampUtc": "2026-12-24T13:20:00.120Z",
  "terminalStations": [
    {
      "call": "G4ABC",
      "grid": "IO91",
      "state": "Cq",
      "inQso": false,
      "logged": false,
      "uhm": "NotChecked",
      "cqCount": 2,
      "txCount": 2,
      "lastHeardUtc": "2026-12-24T13:19:58.000Z",
      "elevationDeg": 18,
      "distanceKm": 412.5
    }
  ]
}
```

`inQso` true means the row belongs on the QSO list. Otherwise it belongs on Heard. `elevationDeg` and `distanceKm` are omitted when unknown.

### terminalWaterfall

Packet waterfall, separate from the FT4 `waterfall` event. 400 columns, 300 to 3000 Hz, `u8-db-base64`, 25 dB range. Mark 1200 Hz and 2200 Hz on the phone. Idle or external-modem sessions send no rows. Rows are droppable and arrive about 5 times a second while the built-in modem is connected.

```json
{
  "type": "terminalWaterfall",
  "version": 1,
  "timestampUtc": "2026-12-24T13:20:00.130Z",
  "replace": true,
  "minHz": 300,
  "maxHz": 3000,
  "columns": 400,
  "encoding": "u8-db-base64",
  "rangeDb": 25,
  "rows": []
}
```

### cw

OscarWatch CW operate state. Sent on connect and when the state changes. Holding a Remote Link session does not start CW. The phone sends `cwStart`. Connecting a phone does not open the desktop CW window.

| Field | Type | Meaning |
|---|---|---|
| `running` | boolean | The CW decoder is listening |
| `desktopWindowOpen` | boolean | The desktop CW window is open |
| `status` | string | Status line |
| `pendingText` | string | Letters the decoder may still revise |
| `inputLevel` | number | Input level, 0 to 1 |
| `toneHz` | number | Strongest steady note, hertz |
| `toneOutOfBand` | boolean | The note is outside the decode band |
| `speedWpm` | number | Sending speed heard, words per minute |
| `dopplerText` | string | Doppler line |
| `bandOffsetHz` | number | Decode-band offset from 400 to 1200 Hz |
| `bandMinHz` | number | Home decode-band low edge, currently 400 |
| `bandMaxHz` | number | Home decode-band high edge, currently 1200 |
| `waterfallAvailable` | boolean | CW waterfall rows are being produced |
| `keyerEnabled` | boolean | The CW keyer is enabled in settings |
| `keyerVisible` | boolean | The keyer can send now: enabled, and the station is in CW |
| `wpm` | integer | Keyer speed |
| `sending` | boolean | A macro, keyboard text, or alignment is transmitting |
| `aligning` | boolean | Uplink alignment is running |
| `canAlign` | boolean | Align can start |
| `canUndoAlign` | boolean | The last alignment can be undone |
| `alignStatus` | string | Align button status or refusal |
| `theirCall` | string | Callsign in the logbook entry |
| `theirGrid` | string | Grid in the logbook entry |
| `canLog` | boolean | The current entry can be logged |
| `macros` | array | Twelve keyer memories: `index` 0 to 11, `label`, `text` |

### cwCopy

The settled CW copy. Sent on connect with `replace` true, and again with `replace` true when the copy changes. Each line has `stamp` and `words`. Each word has `text` and `highlight`: `none`, `newCall`, `workedCall`, `newGrid`, `workedGrid`, or `you`. A callsign or locator also has `link` (`call` or `grid`) and `value`.

### cwWaterfall

CW waterfall, separate from the FT4 `waterfall` event. 400 columns, 0 to 2000 Hz, `u8-db-base64`, 40 dB range. Shade the decode band from `bandMinHz + bandOffsetHz` to `bandMaxHz + bandOffsetHz`, and mark `toneHz`. Rows are droppable and arrive about 5 times a second while CW is listening.

### ok

```json
{
  "type": "ok",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:07.000Z",
  "requestId": "c3",
  "command": "setRxHz"
}
```

A successful `logQso`, `terminalLogCall`, or `cwLogQso` also includes `loggedCall`, the callsign that was written to the logbook.

### error

```json
{
  "type": "error",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:07.000Z",
  "requestId": "c3",
  "command": "setRxHz",
  "code": "notController",
  "message": "This client is watching. Claim control before sending commands."
}
```

| code | Meaning |
|---|---|
| `unauthorized` | Token rejected |
| `authTimeout` | `auth` was not the first message, or arrived too late |
| `unsupportedVersion` | `version` is not 1 |
| `unknownCommand` | Unknown `type` |
| `invalidArgument` | Missing or out-of-range field |
| `notController` | This client is a watcher |
| `modemStopped` | The modem session is not running |
| `modemUnavailable` | The modem could not start |
| `decodeNotFound` | `decodeId` is not in the current decode list |
| `blocked` | The shack refused the command, for example transmit is not allowed on this transponder |
| `desktopWindowOpen` | `stopSession`, `terminalDisconnect`, or `cwStop` was refused because the matching desktop window is open |
| `busy` | The server could not complete the command |
| `disabled` | Remote Link was turned off |
| `satelliteNotFound` | `noradId` is not a tracked satellite |
| `transponderNotFound` | `transponderId` is not on the focused satellite |
| `passNotFound` | The requested pass is not in the predicted passes |
| `logFailed` | OscarWatch did not write the contact to the logbook |
| `unavailable` | That frequency-panel control is not available for the current mode |

### pong

```json
{
  "type": "pong",
  "version": 1,
  "timestampUtc": "2026-12-23T13:20:10.000Z",
  "requestId": "p1"
}
```

## Client commands

Every command carries `type`, `version`, `timestampUtc`, and `requestId`.

### auth

See Authentication.

### ping

```json
{ "type": "ping", "version": 1, "timestampUtc": "2026-12-23T13:20:10.000Z", "requestId": "p1" }
```

### claimControl

Take the control lock. The previous controller becomes a watcher.

```json
{ "type": "claimControl", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c1" }
```

### startSession

Start the shack FT4/FT8 modem if it is not already running. The desktop FT4 window does not need to be open.

```json
{ "type": "startSession", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c2" }
```

### stopSession

Stop a modem session that Remote Link started. Refused with `desktopWindowOpen` while the desktop FT4 window is open.

```json
{ "type": "stopSession", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c3" }
```

### setPassScheduled

Schedule or unschedule a predicted pass. A scheduled pass produces `passAlert` when it enters its reminder window.

```json
{ "type": "setPassScheduled", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c27", "noradId": "44909", "aosUtc": "2026-12-23T13:15:00.000Z", "enabled": true }
```

`enabled` is required. `aosUtc` is optional. When it is omitted, OscarWatch uses that satellite's next pass. When it is present, it must match the AOS of a predicted pass for that satellite. The Moon cannot be scheduled this way.

### setStandby

Put Tracker into standby or take it out of standby. Entering standby halts transmit first.

```json
{ "type": "setStandby", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c28", "enabled": true }
```

### setRxHz

```json
{ "type": "setRxHz", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c4", "hz": 1500 }
```

`hz` is an audio offset from 200 to 3000. Values outside that range are rejected.

### setTxHz

```json
{ "type": "setTxHz", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c5", "hz": 1500 }
```

If Hold TX is off, RX follows TX.

### setHoldTx

```json
{ "type": "setHoldTx", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c6", "enabled": true }
```

### answer

Answer a received decode.

```json
{ "type": "answer", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c7", "decodeId": "1a2b3c4d5e6f7081" }
```

### cq

Start calling CQ. Optional `evenSlot` sets the transmit slot.

```json
{ "type": "cq", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c8", "evenSlot": false }
```

### enableTx

Arm or disarm transmit.

```json
{ "type": "enableTx", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c9", "enabled": true }
```

`enabled` defaults to `true`. `enabled: false` is the same as `halt`.

### halt

Stop transmit immediately. Accepted from any authenticated client. Halt unkeys FT4/FT8, Terminal, and frequency-panel PTT, and drops a queued remote Terminal send. Halt also stops a CW send.

```json
{ "type": "halt", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c10" }
```

### setEvenSlot

```json
{ "type": "setEvenSlot", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c11", "evenSlot": true }
```

### setAutoReply

```json
{ "type": "setAutoReply", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c12", "enabled": true }
```

### selectSatellite

Focus a tracked satellite.

```json
{ "type": "selectSatellite", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c14", "noradId": "44909" }
```

If transmit is active, the shack halts transmit before changing satellite.

### selectTransponder

Select a transponder on the focused satellite. Choosing an FT4 or FT8 transponder selects that modem protocol.

```json
{ "type": "selectTransponder", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c15", "transponderId": "0:FT4:435610:145935:DATA-USB:DATA-USB" }
```

If transmit is active, the shack halts transmit before changing transponder.

### Frequency panel

These commands change the same controls as the shack frequency panel. They need control. A control that is not available for the current mode returns `unavailable`.

| Command | Fields |
|---|---|
| `setOperatingStyle` | `style`: `voice` or `cw` |
| `setDopplerStrategy` | `strategy`: `full`, `tx` or `rx`. Older clients sending `iso` select `rx`. |
| `setOffsetLeg` | `leg`: `rx` or `tx` |
| `setOffset` | `offsetKHz`, optional `leg` |
| `nudgeOffset` | `deltaHz` |
| `storeOffset` | none |
| `selectCtcss` | `toneHz` |
| `setPassbandVisible` | `enabled` |
| `nudgePassband` | `deltaHz`. The desktop fine step is 100 and the coarse step is 1000 |
| `tunePassband` | `downlinkKHz`, satellite-frame downlink. A click on the bar maps to this frequency: clamp the horizontal position to the passband, between `passbandGutterFraction` and `1 - passbandGutterFraction`, then interpolate from `passbandDownlinkMinKHz` to `passbandDownlinkMaxKHz` |
| `setDualRadioSwap` | `enabled` |
| `setLeadTuningVisible` | `enabled` |
| `setLeadTuning` | `gainPercent` and/or `leadMs` |
| `reportSatelliteStatus` | `status`: `on`, `off`, or `telemetryOnly` |
| `setMoonMode` | `enabled` |
| `setMoonBand` | `bandId` |
| `setMoonRadioMode` | `radioMode`: `USB`, `CW`, or `DATA-USB` |
| `setMoonTab` | `tab`: `Now`, `Path`, `Polar`, `Moon`, `Plan`, or `Setup` |
| `setMoonSetup` | any of `frequencyText`, `locator`, `beamwidth`, `circular`. `beamwidth` is empty, or greater than 0 and at most 180 |
| `setMoonLargeDigits` | `enabled` |
| `setPtt` | `keyed`: `true` keys the uplink radio, `false` unkeys it |
| `startListen` | none. Any authenticated client, including a watcher |
| `stopListen` | none. Any authenticated client |
| `setVoicePtt` | `keyed`: `true` starts voice transmit, `false` stops it. Controller only |
| `setVoiceRxGain` | `gain`: receive gain from 0.05 to 2. Controller only |
| `setVoiceTxLevel` | `level`: transmit level from 0.05 to 1. Controller only |

`setMoonMode` halts transmit before changing mode. Moon RX and TX offsets use the same `setOffset`, `nudgeOffset`, and `setOffsetLeg` commands while Track Moon is on. Moon offsets are stored with the band, so `storeOffset` is only for satellite offsets.

`setPtt` needs control. It returns `unavailable` when frequency-panel PTT is not offered, and `blocked` while FT4/FT8, Terminal, or CW is transmitting. The phone does not talk CAT. The shack keys the radio. Halt unkeys frequency-panel PTT, even from a watcher. If the controlling phone disconnects after it keyed panel PTT, the shack unkeys. The panel PTT timeout still applies (default 180 seconds).

### setPtt

```json
{ "type": "setPtt", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c17", "keyed": true }
```

`setPtt` stays the CAT frequency-panel button. Remote voice uses `setVoicePtt`.

### startListen

```json
{ "type": "startListen", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c18" }
```

Any authenticated client may start listen, including a watcher. After `ok`, the shack sends binary RX frames to that client.

### stopListen

```json
{ "type": "stopListen", "version": 1, "timestampUtc": "2026-12-23T13:20:12.000Z", "requestId": "c19" }
```

### setVoicePtt

```json
{ "type": "setVoicePtt", "version": 1, "timestampUtc": "2026-12-23T13:20:13.000Z", "requestId": "c20", "keyed": true }
```

Needs control. Distinct from CAT `setPtt`. Returns `unavailable` when talk is not offered, `blocked` when transmit is blocked, `notController` from a watcher, and `invalidArgument` when `keyed` is missing. Hold-to-talk: key, send TX frames while held, unkey on release.

### setVoiceRxGain

```json
{ "type": "setVoiceRxGain", "version": 1, "timestampUtc": "2026-12-23T13:20:14.000Z", "requestId": "c21", "gain": 1.25 }
```

Needs control. Sets the shack receive gain applied to radio audio before it is sent to the phone. `gain` must be from 0.05 to 2. The next `voice` event reports the new `rxGain`. This is not FT4 `setTxLevel`.

### setVoiceTxLevel

```json
{ "type": "setVoiceTxLevel", "version": 1, "timestampUtc": "2026-12-23T13:20:15.000Z", "requestId": "c22", "level": 0.4 }
```

Needs control. Sets the level of phone transmit audio played into the radio. `level` must be from 0.05 to 1. The next `voice` event reports the new `txLevelSetting`. This is not FT4 `setTxLevel`.

### setCqModifier

```json
{ "type": "setCqModifier", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c16", "modifier": "POTA" }
```

`modifier` is empty, or up to 4 letters, or 3 digits.

### sendReport

```json
{ "type": "sendReport", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c17" }
```

### send73

```json
{ "type": "send73", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c18" }
```

### pounce

Wait for a station or grid. Send `target`, or `decodeId` to pounce on the sender of a decode.

```json
{ "type": "pounce", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c19", "target": "G4ABC" }
```

### cancelPounce

```json
{ "type": "cancelPounce", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c20" }
```

### tune

```json
{ "type": "tune", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c21", "enabled": true }
```

### setTxMessage

```json
{ "type": "setTxMessage", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c22", "text": "CQ POTA MM9SQL IO85" }
```

### setSkipRrr

```json
{ "type": "setSkipRrr", "enabled": true, "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c23" }
```

### logQso

Log the current contact in the shack logbook. OscarWatch answers only after the logbook write finishes. Success is `ok` with `loggedCall`. Failure is `error` with code `logFailed` or `blocked`.

```json
{ "type": "logQso", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c24" }
```

```json
{ "type": "ok", "version": 1, "timestampUtc": "2026-12-23T13:20:11.100Z", "requestId": "c24", "command": "logQso", "loggedCall": "G4ABC" }
```

### decodeAgain

Decode the last slot again.

```json
{ "type": "decodeAgain", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c25" }
```

### setBlockedCallsigns

Replace the blocked-callsign list.

```json
{ "type": "setBlockedCallsigns", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c26", "callsigns": ["G4ABC"] }
```

### setTxLevel

```json
{ "type": "setTxLevel", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c27", "level": 0.35 }
```

### setCallAlert

```json
{ "type": "setCallAlert", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c28", "enabled": true }
```

### clearDecodes

Clear the decode list.

```json
{ "type": "clearDecodes", "version": 1, "timestampUtc": "2026-12-23T13:20:11.000Z", "requestId": "c13" }
```

### terminalConnect

Start Terminal if it is not already running. The desktop Terminal window does not need to be open. Holding a Remote Link session does not start Terminal.

```json
{ "type": "terminalConnect", "version": 1, "timestampUtc": "2026-12-24T13:20:11.000Z", "requestId": "t1" }
```

### terminalDisconnect

Stop Terminal. Refused with `desktopWindowOpen` while the desktop Terminal window is open.

```json
{ "type": "terminalDisconnect", "version": 1, "timestampUtc": "2026-12-24T13:20:11.000Z", "requestId": "t2" }
```

### terminalSend

Send a Terminal message. `text` is at most 67 characters. `to` is the destination, for example a callsign or `CQ`. Send wait can take up to 60 seconds plus channel wait. The server does not hold later commands while that send finishes.

```json
{ "type": "terminalSend", "version": 1, "timestampUtc": "2026-12-24T13:20:11.000Z", "requestId": "t3", "to": "CQ", "text": "CQ IO85" }
```

### terminalSendMacro

Send a shack macro. `index` is 0 to 7. Optional `to` is used when the macro does not send to CQ. The shack expands `{CALL}`, `{MYCALL}`, `{MYGRID}` and `{MYGRID4}`. A `{POSITION}` macro sends position.

```json
{ "type": "terminalSendMacro", "version": 1, "timestampUtc": "2026-12-24T13:20:11.000Z", "requestId": "t4", "index": 1, "to": "G4ABC" }
```

### terminalSendPosition

Send the station APRS position.

```json
{ "type": "terminalSendPosition", "version": 1, "timestampUtc": "2026-12-24T13:20:11.000Z", "requestId": "t5" }
```

### terminalLogCall

Log a Terminal contact. Success is `ok` with `loggedCall`.

```json
{ "type": "terminalLogCall", "version": 1, "timestampUtc": "2026-12-24T13:20:11.000Z", "requestId": "t6", "call": "G4ABC" }
```

### setTerminalFormat

```json
{ "type": "setTerminalFormat", "version": 1, "timestampUtc": "2026-12-24T13:20:11.000Z", "requestId": "t7", "format": "aprs" }
```

`format` is `aprs` or `plain`.

### setTerminalTxDelay

```json
{ "type": "setTerminalTxDelay", "version": 1, "timestampUtc": "2026-12-24T13:20:11.000Z", "requestId": "t8", "seconds": 2 }
```

`seconds` is 0 to 60.

### cwStart

Start CW listening if it is not already running. The desktop CW window does not need to be open. Holding a Remote Link session does not start CW.

```json
{ "type": "cwStart", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c1" }
```

### cwStop

Stop CW listening. Refused with `desktopWindowOpen` while the desktop CW window is open.

```json
{ "type": "cwStop", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c2" }
```

### cwClear

Clear the copy.

```json
{ "type": "cwClear", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c3" }
```

### cwTune

Decode the note at `hz` on the CW waterfall. `hz` is 0 to 2000.

```json
{ "type": "cwTune", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c4", "hz": 800 }
```

### cwResetTune

Put the decode band back to 400 to 1200 Hz.

```json
{ "type": "cwResetTune", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c5" }
```

### cwSendMacro

Send keyer memory `index`, 0 for F1 and 11 for F12. The shack expands the macros from the logbook entry.

```json
{ "type": "cwSendMacro", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c6", "index": 0 }
```

### cwSendText

Type free text on the shared CW keyboard. The desktop keyboard window does not open. `text` is 200 characters or fewer.

```json
{ "type": "cwSendText", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c7", "text": "TU" }
```

### cwStopSend

Stop a macro, keyboard send, or alignment.

```json
{ "type": "cwStopSend", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c8" }
```

### cwAlign

Start automatic uplink alignment. The same safety caps as the shack Align button apply.

```json
{ "type": "cwAlign", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c9" }
```

### cwUndoAlign

Undo the last uplink alignment.

```json
{ "type": "cwUndoAlign", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c10" }
```

### cwSetWpm

Set the keyer speed. `wpm` is 5 to 60.

```json
{ "type": "cwSetWpm", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c11", "wpm": 22 }
```

### cwFill

Put a callsign or locator into the logbook entry. If the logbook is closed, OscarWatch opens it. `call` and `locator` may be sent together or alone.

```json
{ "type": "cwFill", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c12", "call": "G4ABC", "locator": "IO91" }
```

### cwLogQso

Log the current logbook entry. The `ok` includes `loggedCall` only after OscarWatch has written the contact.

```json
{ "type": "cwLogQso", "version": 1, "timestampUtc": "2026-12-25T13:20:11.000Z", "requestId": "c13" }
```

## Timing

| Mode | Slot | Burst | Early decode |
|---|---|---|---|
| FT4 | 7.5 s | 5.04 s | about 6.0 s |
| FT8 | 15 s | 12.64 s | about 13.6 s |

The modem protocol follows the transponder selected on the shack PC. The phone chooses FT4 or FT8 by selecting an FT4 or FT8 transponder with `selectTransponder`.

Waterfall rows are about 5 a second. Terminal packet waterfall rows are also about 5 a second while the built-in modem is connected. CW waterfall rows are also about 5 a second while CW is listening.

`terminalSend`, `terminalSendMacro` and `terminalSendPosition` can wait for send delay and a clear channel. The `ok` or `error` arrives when that send finishes. Other commands, including `halt` and `ping`, are still accepted meanwhile.

## Safety behaviour on the shack

- Remote Link is off by default.
- A token is required.
- If the controlling client disconnects after Remote Link armed transmit, the shack halts transmit.
- Turning Remote Link off drops clients and halts transmit that Remote Link armed.
- The shack FT4 watchdog still applies.
- Terminal keeps its below-horizon block, radio TX timeout and transmit watchdog.
- Halt unkeys Terminal and drops a queued remote Terminal send, even from a watcher.
- Halt also stops a CW macro, keyboard send, or alignment, even from a watcher.
- Halt also unkeys frequency-panel PTT, even from a watcher.
- If the controlling client disconnects after Remote Link keyed frequency-panel PTT, the shack unkeys.
- Turning Remote Link off unkeys frequency-panel PTT that Remote Link keyed.
- Frequency-panel PTT keeps its timeout (default 180 seconds, set in Settings → Radio).
- If the controlling client disconnects, or Remote Link is turned off, OscarWatch unkeys Terminal only when Remote Link started that Terminal transmit.
- If the controlling client disconnects after Remote Link started a CW send or alignment, OscarWatch stops that CW transmit.
- Closing the desktop Terminal window does not stop a Terminal session that Remote Link is holding. The last Remote Link client, or turning Remote Link off, releases that hold. If the desktop window is closed, Terminal then stops.
- Closing the desktop CW window does not stop CW listening that Remote Link is holding. The last Remote Link client, or turning Remote Link off, releases that hold. If the desktop window is closed, CW then stops.
- FT4, Terminal and CW can share the shack soundcard. Halt is the safety stop.
- Halt unkeys remote voice, even from a watcher.
- If the controlling client disconnects after it keyed voice PTT, the shack unkeys.
- Turning Remote Link off unkeys remote voice.
- Voice PTT timeout is independent of frequency-panel PTT (default 60 seconds, set in Settings → Remote Control).
- If phone TX audio stops while keyed, the shack unkeys when that safety option is on.
- Voice TX is blocked while FT4 is running, or while Terminal, CW, or SSTV is transmitting, when that safety option is on. Those transmitters are blocked while voice is keyed.
- If OscarWatch stops while remote voice is keyed, the next start unkeys once the radio connects.

## Later extensions

`capabilities.relay` stays `false` in version 1. A later relay will carry the same JSON and the same binary audio frames. Phones must ignore unknown server events.

## Sample session

Client:

```json
{"type":"auth","version":1,"timestampUtc":"2026-12-23T13:20:00.000Z","requestId":"1","token":"k3J9mQ2pL8sV4nR7tW1xYc","clientName":"OscarWatch Mobile","wantControl":true}
```

Server:

```json
{"type":"hello","version":1,"timestampUtc":"2026-12-23T13:20:00.050Z","server":"OscarWatch","clientId":"abc","role":"control","controllerClientId":"abc","capabilities":{"watch":true,"operate":true,"relay":false,"audio":false},"waterfall":{"minHz":200,"maxHz":3000,"columns":400,"historyRows":120,"encoding":"u8-db-base64","rangeDb":40}}
{"type":"station","version":1,"timestampUtc":"2026-12-23T13:20:00.060Z","satelliteName":"RS-44","noradId":"44909","modeType":"FT4","uplinkHz":145935000,"downlinkHz":435610000,"uplinkMode":"DATA-USB","downlinkMode":"DATA-USB","uplinkBand":"2m","downlinkBand":"70cm","azimuthDeg":182.4,"elevationDeg":34.1,"rangeRateKmPerSec":-1.2,"standby":false,"modemEligible":true}
{"type":"modem","version":1,"timestampUtc":"2026-12-23T13:20:00.070Z","running":false,"protocol":"FT4","slotSeconds":7.5,"burstSeconds":5.04,"earlyDecodeSeconds":6.0,"slotStartUtc":"2026-12-23T13:20:00.000Z","slotEven":true,"isTxSlot":false,"rxHz":1500,"txHz":1500,"holdTx":true,"preferEvenSlot":false,"autoReply":true,"phase":"idle","txArmed":false,"transmitting":false,"tuning":false,"txMessage":"","theirCall":"","theirGrid":"","status":"Idle","callsign":"MM9SQL","grid":"IO85","controllerClientId":"abc","youAreController":true,"txArmedByRemote":false,"desktopWindowOpen":false}
{"type":"decode","version":1,"timestampUtc":"2026-12-23T13:20:00.080Z","replace":true,"decodes":[]}
{"type":"waterfall","version":1,"timestampUtc":"2026-12-23T13:20:00.090Z","replace":true,"minHz":200,"maxHz":3000,"columns":400,"encoding":"u8-db-base64","rangeDb":40,"rows":[]}
```

Client starts the modem and calls CQ:

```json
{"type":"startSession","version":1,"timestampUtc":"2026-12-23T13:20:01.000Z","requestId":"2"}
{"type":"cq","version":1,"timestampUtc":"2026-12-23T13:20:02.000Z","requestId":"3","evenSlot":true}
```

Server:

```json
{"type":"ok","version":1,"timestampUtc":"2026-12-23T13:20:01.100Z","requestId":"2","command":"startSession"}
{"type":"ok","version":1,"timestampUtc":"2026-12-23T13:20:02.100Z","requestId":"3","command":"cq"}
```

Voice session, when remote voice is enabled:

Client:

```json
{"type":"auth","version":1,"timestampUtc":"2026-12-23T13:20:00.000Z","requestId":"1","token":"k3J9mQ2pL8sV4nR7tW1xYc","clientName":"OscarWatch Mobile","wantControl":true}
```

Server hello includes `"audio":true` and `"voiceTx":true`, plus the `audio` object, then a `voice` snapshot.

Client:

```json
{"type":"startListen","version":1,"timestampUtc":"2026-12-23T13:21:00.000Z","requestId":"v1"}
{"type":"setVoiceRxGain","version":1,"timestampUtc":"2026-12-23T13:21:02.000Z","requestId":"v1g","gain":1.25}
{"type":"setVoiceTxLevel","version":1,"timestampUtc":"2026-12-23T13:21:03.000Z","requestId":"v1t","level":0.4}
```

Server sends `ok`, then binary RX frames. Each frame is a 16-byte header with direction `1`, then one Opus packet. The next `voice` event reports the new `rxGain` and `txLevelSetting`.

Client holds to talk:

```json
{"type":"setVoicePtt","version":1,"timestampUtc":"2026-12-23T13:21:05.000Z","requestId":"v2","keyed":true}
```

Then the phone sends binary TX frames with direction `2` every 20 ms. Release:

```json
{"type":"setVoicePtt","version":1,"timestampUtc":"2026-12-23T13:21:12.000Z","requestId":"v3","keyed":false}
{"type":"halt","version":1,"timestampUtc":"2026-12-23T13:21:13.000Z","requestId":"v4"}
```
