# RTL-AIR

English | [日本語](README.ja.md)

Two Windows 11 desktop apps for the RTL-SDR Blog V4, written in C# and WPF. The device driver is the stock `librtlsdr`; the demodulation and decoding are written from scratch.

This is a personal learning project. Station and frequency presets are for Japan.

## Apps

### RTL-AIR (receiver)

- **FM broadcast**: 76–108 MHz, mono.
- **Airband**: 118–137 MHz, AM.
- **U/V**: 136–470 MHz, narrowband FM.
- **Squelch**: opens and closes automatically in the airband and U/V modes.
- **Spectrum and waterfall**: click anywhere on it to tune.
- **Presets**: one click to tune to an FM station or an airport frequency.

### RTL-AIR Radar (ADS-B)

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
