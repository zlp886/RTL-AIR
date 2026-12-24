# RTL-AIR

English | [日本語](README.ja.md)

Two Windows 11 desktop apps for the RTL-SDR Blog V4, written in C# and WPF. The device driver is the stock `librtlsdr`; the demodulation and decoding are written from scratch.

This is a personal learning project. The presets and a few defaults are for Japan; see [Using it outside Japan](#using-it-outside-japan) to adapt them.

## Apps

### RTL-AIR (receiver)

![RTL-AIR receiver](screenshots/receiver.png)

- **FM broadcast**: 76–108 MHz, mono.
- **Airband**: 118–137 MHz, AM.
- **U/V**: 136–470 MHz, narrowband FM.
- **Squelch**: opens and closes automatically in the airband and U/V modes.
- **Spectrum and waterfall**: click anywhere on it to tune.
- **Presets**: one click to tune to an FM station or an airport frequency.

### RTL-AIR Radar (ADS-B and APRS)

![RTL-AIR Radar](screenshots/radar.png)

- **ADS-B**: decodes 1090 MHz ADS-B, giving callsign, altitude, speed, heading and position.
- **APRS**: decodes amateur radio position packets at 1200 bps (144.64 MHz) or 9600 bps (144.66 MHz), giving callsign, position, speed, course and comment. Receive only.
- **Signal list**: the list at the top left chooses between ADS-B, APRS 1200 bps and APRS 9600 bps. It can be changed while reception is stopped.
- **Map**: aircraft and stations are drawn on an embedded OpenStreetMap view, with a short trail. This needs an internet connection.
- **List**: selecting an aircraft or station in the list moves the map to it, and clicking one on the map selects it in the list.

Both apps share one RTL-SDR, so only one of them can receive at a time.

The interface is available in English and Japanese. It starts in the Windows display language, and can be switched at any time from the language list at the bottom right. The choice is remembered and shared by both apps.

## Requirements

- Windows 11 (x64)
- RTL-SDR Blog V4 with an antenna (see [Antenna](#antenna))
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- WebView2 Runtime (included with Windows 11), for the map in RTL-AIR Radar

## Antenna

Any antenna that covers the band you want to receive will work. The apps have no antenna-specific settings.

Development and testing were done with a [Diamond SRH805S](https://www.diamond-ant.co.jp/), a passive whip about 4.5 cm long, designed for 144 / 430 / 1200 MHz. It needs no power, so the bias tee is left off; the apps never turn it on.

How that small antenna did in each band, indoors in Tokyo:

| Band | Result |
|---|---|
| FM broadcast (around 80 MHz) | Far too short for this band, but strong local stations still came in about 25 dB above the noise floor. |
| Airband (118–137 MHz) | Tower and ATIS of a nearby airport were clearly readable with the antenna by a window. |
| U/V and APRS (144 / 430 MHz) | This is the band it is designed for. Not yet tested with a real signal. |
| ADS-B (1090 MHz) | Close to its 1200 MHz design band. Behind thick glass only a few aircraft were received, and at times none. |

Placement matters more than the antenna itself. Airband and ADS-B signals are line-of-sight, so put the antenna by a window or outdoors with a view of the sky. For better FM broadcast reception, a longer antenna such as the telescopic dipole sold with the RTL-SDR Blog V4 kit is a better match.

## Setup

### 1. Install the WinUSB driver

1. Plug in the V4 and run [Zadig](https://zadig.akeo.ie).
2. Turn on **Options → List All Devices**.
3. Select **Bulk-In, Interface (Interface 0)**. The USB ID should be `0BDA 2838`.
4. Make sure the target driver is **WinUSB**, then click **Install Driver**.

Select only that entry. Choosing another device replaces its driver, which can stop a keyboard, mouse or Bluetooth adapter from working.

### 2. Download the driver library

The V4 needs the RTL-SDR Blog fork of `librtlsdr`. It is not included in this repository.

1. Download `Release.zip` from <https://github.com/rtlsdrblog/rtl-sdr-blog/releases/tag/V1.4.1>.
2. Extract it to `tools/rtl-sdr-blog-V1.4.1/`, so that `tools/rtl-sdr-blog-V1.4.1/x64/rtlsdr.dll` exists.

To check the hardware, run `.\tools\rtl-sdr-blog-V1.4.1\x64\rtl_test.exe`. It should print `RTL-SDR Blog V4 Detected`.

## Run

From the repository root:

```powershell
# Receiver
dotnet run --project src/RtlAir.Desktop -c Release

# ADS-B and APRS radar
dotnet run --project src/RtlAir.Radar -c Release
```

Run the tests with `dotnet test`.

## Using it outside Japan

The presets and a few defaults are set for the Tokyo area. There is no settings screen for them yet, so they are changed in the source code. After a change, run the app again with the commands above.

### Presets

The preset lists are in [`src/RtlAir.Desktop/Radio/Stations.cs`](src/RtlAir.Desktop/Radio/Stations.cs).

To add an entry, add one line to a group. The position of the line is its position in the list.

```csharp
Fm(98.5, "Station name"),      // FM broadcast, shown with 1 decimal
Air(118.700, "Tower"),         // Airband, shown with 3 decimals
Uv(446.0062, "PMR446 ch 1"),   // U/V, shown with 4 decimals
```

To add a group, for example for your own city:

1. Add the group to the list for that mode in `Stations.cs`:

   ```csharp
   new("RegionMyCity",
   [
       Fm(98.5, "Station name"),
       Fm(101.1, "Another station"),
   ]),
   ```

2. Add the group's name, under the same key, to both resource files in `src/RtlAir.Desktop/Resources/`:

   ```xml
   <!-- Strings.resx -->
   <data name="RegionMyCity" xml:space="preserve"><value>My city</value></data>
   <!-- Strings.ja.resx -->
   <data name="RegionMyCity" xml:space="preserve"><value>My city</value></data>
   ```

   If the key is missing, the group is shown as `[RegionMyCity]`.

You can also tune to any frequency by typing it, without a preset.

### Other things that depend on the region

| What | Default | Where to change it |
|---|---|---|
| ADS-B reference point | Tokyo Station | `ReferenceLocation` in `src/RtlAir.Radar/ViewModels/MainViewModel.cs` |
| APRS frequencies | 144.64 MHz (1200 bps), 144.66 MHz (9600 bps) | `AprsChannel` in `src/RtlAir.Radar/Radio/AprsReceiver.cs` |
| Map start position | Tokyo Bay | `setView(...)` in `src/RtlAir.Radar/Assets/map/index.html` |
| FM de-emphasis | 50 µs | `deemphasisSeconds` in `src/RtlAir.Dsp/FmDemodulator.cs` |
| Frequency ranges, steps and start frequencies | See the file | `src/RtlAir.Desktop/Radio/RadioMode.cs` |

- **ADS-B reference point**: this one must be changed. Aircraft positions are decoded relative to it, and it has to be within about 300 km of the aircraft you receive. Any point near you is enough, such as your city centre; it does not have to be your exact location. The distance column in the aircraft list is measured from this point, and so is the distance in the APRS station list.
- **APRS frequencies**: the defaults are the ones used in Japan. Most of Europe uses 144.80 MHz and North America 144.39 MHz, both at 1200 bps.
- **FM de-emphasis**: 50 µs is right for Japan and Europe. The United States and South Korea use 75 µs. With the wrong value the sound is slightly too bright or too dull.
- **FM range**: 76–108 MHz already covers the 87.5–108 MHz band used in most countries.
- **Airband step**: the buttons step by 25 kHz. Typed frequencies snap to 5 kHz, which is close enough to receive 8.33 kHz channels.

## Project layout

| Path | Contents |
|---|---|
| `src/RtlAir.Device` | Wrapper around `rtlsdr.dll` |
| `src/RtlAir.Dsp` | Filters, FM / AM / narrowband FM demodulators, spectrum analyzer |
| `src/RtlAir.Adsb` | Mode S demodulator, ADS-B decoder, aircraft tracker |
| `src/RtlAir.Aprs` | 1200 and 9600 bps packet demodulators, AX.25 frames, APRS decoder, station tracker |
| `src/RtlAir.Desktop` | The receiver app (`RtlAir.exe`) |
| `src/RtlAir.Radar` | The ADS-B and APRS app (`RtlAirRadar.exe`) |
| `src/RtlAir.Recorder` | Command-line tool for recording IQ samples and printing ADS-B aircraft or APRS packets |
| `tests/` | Unit tests for the DSP, ADS-B and APRS libraries |

## Status

- FM broadcast and airband reception work with real signals.
- The U/V mode has not been tested with a real signal yet.
- The ADS-B decoder has received real aircraft. The map view has only been tested with simulated aircraft so far.
- APRS has only been tested with synthesized signals and simulated stations, not with a real signal yet.
- Not implemented yet: FM stereo, saving the frequency and other settings between runs, 433 MHz sensor decoding.

## Third-party components

- [librtlsdr (RTL-SDR Blog fork)](https://github.com/rtlsdrblog/rtl-sdr-blog): device driver, downloaded separately.
- [NAudio](https://github.com/naudio/NAudio): audio output.
- [Leaflet](https://leafletjs.com) 1.9.4: map display, bundled in `src/RtlAir.Radar/Assets/map/vendor/`.
- Map data © [OpenStreetMap](https://www.openstreetmap.org/copyright) contributors.

## License

[MIT](LICENSE). You are free to use, modify and redistribute this software. It is provided as is, without warranty of any kind.

The bundled Leaflet files are under their own license; see `src/RtlAir.Radar/Assets/map/vendor/LICENSE`.
