# RTL-AIR

[English](README.md) | 日本語

RTL-SDR Blog V4 用の Windows 11 デスクトップアプリ 2 本です。C# と WPF で書いています。デバイスドライバーは既存の `librtlsdr` を使い、復調とデコードは自作です。

個人の学習用プロジェクトです。放送局や周波数のプリセットは日本向けです。

## アプリ

### RTL-AIR（受信機）

- **FM 放送**：76–108 MHz、モノラル。
- **航空無線**：118–137 MHz、AM。
- **U/V**：136–470 MHz、ナロー FM。
- **スケルチ**：航空無線と U/V のモードで自動的に開閉します。
- **スペクトラムとウォーターフォール**：クリックした周波数に同調します。
- **プリセット**：FM 局や空港の周波数をワンクリックで選べます。

### RTL-AIR Radar（ADS-B）

- **デコード**：1090 MHz の ADS-B から、コールサイン、高度、速度、進行方向、位置を取り出します。
- **地図**：内蔵の OpenStreetMap 上に航空機と航跡を表示します。インターネット接続が必要です。
- **リスト**：リストで航空機を選ぶと地図がそこへ移動し、地図上の航空機をクリックするとリスト側も選択されます。

2 本のアプリは 1 台の RTL-SDR を共用するため、同時には受信できません。

画面の言語は英語と日本語に対応しています。初回は Windows の表示言語で起動し、右下の言語リストからいつでも切り替えられます。選択は保存され、2 本のアプリで共有されます。

## 必要なもの

- Windows 11（x64）
- RTL-SDR Blog V4 とアンテナ
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- WebView2 ランタイム（Windows 11 に標準で入っています）。RTL-AIR Radar の地図に使います

## セットアップ

### 1. WinUSB ドライバーを入れる

1. V4 を接続し、[Zadig](https://zadig.akeo.ie) を起動します。
2. **Options → List All Devices** をオンにします。
3. **Bulk-In, Interface (Interface 0)** を選びます。USB ID は `0BDA 2838` です。
4. 右側のドライバーが **WinUSB** であることを確認し、**Install Driver** を押します。

選ぶのはこの 1 項目だけにしてください。別のデバイスを選ぶとそのドライバーが置き換わり、キーボード、マウス、Bluetooth などが動かなくなることがあります。

### 2. ドライバーライブラリをダウンロードする

V4 には RTL-SDR Blog 版の `librtlsdr` が必要です。このリポジトリには含まれていません。

1. <https://github.com/rtlsdrblog/rtl-sdr-blog/releases/tag/V1.4.1> から `Release.zip` をダウンロードします。
2. `tools/rtl-sdr-blog-V1.4.1/` に展開します。`tools/rtl-sdr-blog-V1.4.1/x64/rtlsdr.dll` がある状態にしてください。

ハードウェアの確認は `.\tools\rtl-sdr-blog-V1.4.1\x64\rtl_test.exe` で行えます。`RTL-SDR Blog V4 Detected` と表示されれば正常です。

## 実行

リポジトリのルートで実行します。

```powershell
# 受信機
dotnet run --project src/RtlAir.Desktop -c Release

# ADS-B レーダー
dotnet run --project src/RtlAir.Radar -c Release
```

テストは `dotnet test` で実行できます。

1090 MHz の ADS-B 信号は壁や厚いガラスを通りません。アンテナは空が見える窓際に置いてください。

## 構成

| パス | 内容 |
|---|---|
| `src/RtlAir.Device` | `rtlsdr.dll` のラッパー |
| `src/RtlAir.Dsp` | フィルター、FM / AM / ナロー FM の復調器、スペクトラム解析 |
| `src/RtlAir.Adsb` | Mode S 復調器、ADS-B デコーダー、航空機の追跡 |
| `src/RtlAir.Desktop` | 受信機アプリ（`RtlAir.exe`） |
| `src/RtlAir.Radar` | ADS-B アプリ（`RtlAirRadar.exe`） |
| `src/RtlAir.Recorder` | IQ データの録音と ADS-B 航空機の表示を行うコマンドラインツール |
| `tests/` | DSP と ADS-B ライブラリの単体テスト |

## 現在の状態

- FM 放送と航空無線は実際の信号で受信できています。
- U/V モードは実際の信号でまだ確認していません。
- ADS-B デコーダーは実際の航空機を受信できています。地図の表示は、今のところ模擬の航空機でしか確認していません。
- 未実装：FM ステレオ、周波数などの設定の保存、433 MHz のセンサー信号のデコード。

## サードパーティ

- [librtlsdr（RTL-SDR Blog 版）](https://github.com/rtlsdrblog/rtl-sdr-blog)：デバイスドライバー。別途ダウンロードします。
- [NAudio](https://github.com/naudio/NAudio)：音声出力。
- [Leaflet](https://leafletjs.com) 1.9.4：地図表示。`src/RtlAir.Radar/Assets/map/vendor/` に同梱しています。
- 地図データ © [OpenStreetMap](https://www.openstreetmap.org/copyright) contributors。
