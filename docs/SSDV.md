# SSDV image reception

OscarWatch includes a pure-C# SSDV (Slow Scan Digital Video) decoder under **Tools → SSDV**. It decodes standard 256-byte SSDV packets (`0x66` Normal FEC with CCSDS RS(255,223) and `0x67` No-FEC), supports `daniestevez/ssdv-fec` GF(2^16) erasure recovery, and reconstructs partial or complete JPEG images progressively.

## 1. Try SSDV offline with sample files

You do not need to wait for a satellite pass to verify your setup. Reference packet and audio fixtures are published at **https://sstv.org.uk/docs/samples/**:

1. Open **Tools → SSDV**.
2. **Packet file import:** Click **Import .ssdv...** and open either `ssdv-normal/packets.ssdv` (63 Normal-FEC packets) or `ssdv-nofec/packets.ssdv` (54 No-FEC packets). The `320×256` test card appears immediately in the preview and gallery.
3. **WAV demodulation:** Select the **IO-86 / 1k2 AFSK (IL2P / AX.25)** profile, click **Decode WAV...**, and open `ssdv-normal/sample.wav` or `ssdv-nofec/sample.wav` (48 kHz mono 1200-baud AX.25/SSDV).
4. **On-orbit HADES-SA I/Q replay:** Select **HADES (FSK 0xBF35)**, click **Decode WAV...**, and open a 50 kHz stereo I/Q capture (for example from `N6RFM/HADESx-Decoder`).

Offline file and WAV imports leave the satellite attribution blank rather than tagging the sample with whichever satellite happens to be focused in the tracker.

## 2. Profiles and off-air verification

| Profile | Framing / modulation | Off-air / fixture verification |
| :--- | :--- | :--- |
| **Raw Packet Stream / UDP** | 256-byte `0x66` / `0x67` SSDV packets over UDP (default port `12345`) or `.ssdv` / `.bin` files | Cross-verified byte-for-byte against `fsphil/ssdv` and `sstv.org.uk` reference JPEGs (`ssdv-normal`, `ssdv-nofec`). Use this profile for external demodulators (`gr-satellites`, SatDump, LoRa gateways), including 9k6 BPSK/GFSK/GMSK satellites. |
| **IO-86 / 1k2 AFSK (IL2P / AX.25)** | 1200-baud Bell 202 AFSK carrying IL2P frames or AX.25 UI frames | Verified on `sstv.org.uk` 1k2 AX.25/SSDV WAV fixtures (`ssdv-normal`, `ssdv-nofec`) and the `il2p-bell202` IL2P fixture, plus synthetic loopback tests. |
| **HADES (FSK 0xBF35)** | 200 / 800 baud 2-FSK with `0xBF35` sync word (plain and Genesis-scrambled) | Verified on an on-orbit HADES-SA 50 kHz stereo I/Q recording (`N6RFM/HADESx-Decoder`) and on real-audio mono FSK loopback tests. |
| **Auto (from satellite)** | Maps the focused satellite's database mode to `IO-86`, `HADES`, or `Raw Packet Stream / UDP` (9k6 modes resolve to UDP packet stream) | — |

## 3. Mono audio vs. Stereo I/Q

Open **Settings** inside the SSDV window to choose the audio input device and channel mode. Live capture honours the selected mode directly:

- **Mono audio / discriminator:** Use for normal FM/SSB receiver audio, virtual audio cables from an SDR receiver's demodulated audio output, or discriminator audio. Both the **IO-86 / 1k2 AFSK** and **HADES** profiles accept mono audio (HADES supports both baseband discriminator audio and SSB/audio-band FSK centred around 1500 Hz).
- **Stereo I/Q (SDR baseband):** Use when feeding a two-channel quadrature I/Q stream from an SDR (for example a 48–50 kHz stereo I/Q capture for HADES-SA). WAV replay automatically follows the WAV file's channel count (1 channel → mono, 2 channels → complex I/Q).

## 4. Live reception and saving

- At least one live input must be active before **Start** is enabled: either select an audio profile (`IO-86` or `HADES`) or enable **Listen for raw SSDV packets over UDP** in **Settings**. File import and WAV decoding remain available even when live reception is stopped.
- The focused satellite name is pinned once per live image session so switching tracker focus during or after a pass never relabels an existing gallery entry or saved file.
- Decoded JPEGs (and optional `.ssdv` packet archives) are saved under `%APPDATA%\OscarWatch\ssdv\` (or your configured output folder) using atomic temp-file replacement so an interrupted write preserves the last good image on disk.
