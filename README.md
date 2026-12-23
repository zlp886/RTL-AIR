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

### RTL-AIR Radar (ADS-B)

![RTL-AIR Radar](screenshots/radar.png)

- **Decoding**: 1090 MHz ADS-B, giving callsign, altitude, speed, heading and position.
- **Map**: aircraft are drawn on an embedded OpenStreetMap view, with a short trail. This needs an internet connection.
- **List**: selecting an aircraft in the list moves the map to it, and clicking one on the map selects it in the list.

Both apps share one RTL-SDR, so only one of them can receive at a time.

The interface is available in English and Japanese. It starts in the Windows display language, and can be switched at any time from the language list at the bottom right. The choice is remembered and shared by both apps.

## Requirements

- Windows 11 (x64)
- RTL-SDR Blog V4 with an antenna
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- WebView2 Runtime (included with Windows 11), for the map in RTL-AIR Radar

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

# ADS-B radar
dotnet run --project src/RtlAir.Radar -c Release
```

Run the tests with `dotnet test`.

ADS-B signals at 1090 MHz do not pass through walls or thick glass. Place the antenna by a window with a view of the sky.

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
| Map start position | Tokyo Bay | `setView(...)` in `src/RtlAir.Radar/Assets/map/index.html` |
| FM de-emphasis | 50 µs | `deemphasisSeconds` in `src/RtlAir.Dsp/FmDemodulator.cs` |
| Frequency ranges, steps and start frequencies | See the file | `src/RtlAir.Desktop/Radio/RadioMode.cs` |

- **ADS-B reference point**: this one must be changed. Aircraft positions are decoded relative to it, and it has to be within about 300 km of the aircraft you receive. Any point near you is enough, such as your city centre; it does not have to be your exact location. The distance column in the aircraft list is measured from this point.
- **FM de-emphasis**: 50 µs is right for Japan and Europe. The United States and South Korea use 75 µs. With the wrong value the sound is slightly too bright or too dull.
- **FM range**: 76–108 MHz already covers the 87.5–108 MHz band used in most countries.
- **Airband step**: the buttons step by 25 kHz. Typed frequencies snap to 5 kHz, which is close enough to receive 8.33 kHz channels.

## Project layout

| Path | Contents |
|---|---|
| `src/RtlAir.Device` | Wrapper around `rtlsdr.dll` |
| `src/RtlAir.Dsp` | Filters, FM / AM / narrowband FM demodulators, spectrum analyzer |
| `src/RtlAir.Adsb` | Mode S demodulator, ADS-B decoder, aircraft tracker |
| `src/RtlAir.Desktop` | The receiver app (`RtlAir.exe`) |
| `src/RtlAir.Radar` | The ADS-B app (`RtlAirRadar.exe`) |
| `src/RtlAir.Recorder` | Command-line tool for recording IQ samples and printing ADS-B aircraft |
| `tests/` | Unit tests for the DSP and ADS-B libraries |

## Status

- FM broadcast and airband reception work with real signals.
- The U/V mode has not been tested with a real signal yet.
- The ADS-B decoder has received real aircraft. The map view has only been tested with simulated aircraft so far.
- Not implemented yet: FM stereo, saving the frequency and other settings between runs, 433 MHz sensor decoding.

## Third-party components

- [librtlsdr (RTL-SDR Blog fork)](https://github.com/rtlsdrblog/rtl-sdr-blog): device driver, downloaded separately.
- [NAudio](https://github.com/naudio/NAudio): audio output.
- [Leaflet](https://leafletjs.com) 1.9.4: map display, bundled in `src/RtlAir.Radar/Assets/map/vendor/`.
- Map data © [OpenStreetMap](https://www.openstreetmap.org/copyright) contributors.

## License

[MIT](LICENSE). You are free to use, modify and redistribute this software. It is provided as is, without warranty of any kind.

The bundled Leaflet files are under their own license; see `src/RtlAir.Radar/Assets/map/vendor/LICENSE`.
