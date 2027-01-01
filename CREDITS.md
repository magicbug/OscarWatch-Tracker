# Credits

## Earth imagery

The default `OscarWatch/Assets/Maps/world_map.jpg` is an equirectangular Blue Marble–style texture suitable for map overlay rendering. Replace with NASA Marble `world_map.jpg` from KDE Marble if you prefer that asset locally.

The optional political map `OscarWatch/Assets/Maps/world_map_political.png` is built by `tools/build_political_map.py` from Natural Earth 50m Admin 0 countries.

- NASA Blue Marble / Visible Earth imagery, public domain ([NASA Earth Observatory](https://earthobservatory.nasa.gov/))
- KDE Marble project, map tiling and `world_map.jpg` convention ([Marble](https://marble.kde.org/))
- Natural Earth, public domain country boundaries ([Natural Earth](https://www.naturalearthdata.com/))

## Audio

- [PortAudio](https://www.portaudio.com/) via PortAudioSharp2: cross-platform capture for pass recording, OscarWatch FT4 and OscarWatch SSTV
- Optional [ffmpeg](https://ffmpeg.org/) on PATH: converts finished pass recordings to MP3 with libmp3lame when File format is MP3 (not bundled)
- [ft8_lib](https://github.com/kgoba/ft8_lib) by Kārlis Goba (MIT): FT4/FT8 encode and decode, vendored under `native/ft8_lib` and shipped as `oscarwatch_ft8`

## Orbit propagation

- [OrbitTools](http://www.zeptomoby.com/satellites/) by Michael F. Henry — NORAD SGP4/SDP4 (Public Edition via NuGet for non-commercial use)

## Moon
- [Astronomy Engine](https://github.com/cosinekitty/astronomy) by Don Cross (MIT, via the `CosineKitty.AstronomyEngine` NuGet package): the Moon's position, rise and set
- [Haslam 408 MHz all-sky map](https://lambda.gsfc.nasa.gov/data/foregrounds/haslam_2014/haslam408_dsds_Remazeilles2014.fits), 2014 reprocessed version by Remazeilles, Dickinson, Banday, Bigot-Sazy and Ghosh (2015, MNRAS 451, 4311), from NASA's LAMBDA archive (public data): the galactic sky noise behind the Moon. The shipped grid is a 2 degree average built by `tools/build_haslam_grid.py`.

## TLE data

- Amateur satellite TLEs from [tle.oscarwatch.org](https://tle.oscarwatch.org/)

## UI framework

- [Avalonia UI](https://avaloniaui.net/)

## APRS symbols

The Terminal pass map, and the symbol list on the APRS tab of Terminal settings, use the [aprs.fi high-resolution symbol set](https://github.com/hessu/aprs-symbols) by Heikki Hannikainen, OH7LZB. The set is published for any APRS application to use. Individual symbols have different copyrights: original designs by OH7LZB (CC BY-SA 2.0), public-domain artwork, and vector redraws of the familiar APRS symbol table. A few symbols are product logos (Apple, Microsoft, Kenwood) and remain the property of those owners. Per-symbol notes are in `OscarWatch/Assets/AprsSymbols/COPYRIGHT.md`.

## Localisation

- **Igor Monteiro (PU4ELT)** — Brazilian Portuguese (`pt-BR`) user interface localisation
- **Carlos (EA3HAH)** — Spanish (`es`) user interface localisation (newer strings completed with AI assistance)
- **IK6GZM**: Italian (`it`) user interface localisation (newer strings completed with AI assistance)
- Thai (`th`) user interface localisation (AI-assisted; pending native-speaker review)
- Indonesian (`id`) user interface localisation (AI-assisted; pending native-speaker review)
- Russian (`ru`) user interface localisation (AI-assisted; pending native-speaker review)
- German (`de`) user interface localisation (AI-assisted; pending native-speaker review)

## Hardware testing

- **Abdel (M0NPT)** and **Joe (KE9AJ)** — Yaesu FT-847 CAT driver
