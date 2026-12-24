# RTL-AIR

[English](README.md) | 日本語

RTL-SDR Blog V4 用の Windows 11 デスクトップアプリ 2 本です。C# と WPF で書いています。デバイスドライバーは既存の `librtlsdr` を使い、復調とデコードは自作です。

個人の学習用プロジェクトです。プリセットといくつかの既定値は日本向けです。ほかの国で使う場合は[日本以外で使う場合](#日本以外で使う場合)を参照してください。

## アプリ

### RTL-AIR（受信機）

![RTL-AIR 受信機](screenshots/receiver.png)

- **FM 放送**：76–108 MHz、モノラル。
- **航空無線**：118–137 MHz、AM。
- **U/V**：136–470 MHz、ナロー FM。
- **スケルチ**：航空無線と U/V のモードで自動的に開閉します。
- **スペクトラムとウォーターフォール**：クリックした周波数に同調します。
- **プリセット**：FM 局や空港の周波数をワンクリックで選べます。

### RTL-AIR Radar（ADS-B と APRS）

![RTL-AIR Radar](screenshots/radar.png)

- **ADS-B**：1090 MHz の ADS-B から、コールサイン、高度、速度、進行方向、位置を取り出します。
- **APRS**：アマチュア無線の位置情報パケットを 1200 bps（144.64 MHz）または 9600 bps（144.66 MHz）でデコードし、コールサイン、位置、速度、進行方向、コメントを取り出します。受信専用です。
- **信号リスト**：左上のリストで ADS-B、APRS 1200 bps、APRS 9600 bps を選びます。受信を止めている間に変更できます。
- **地図**：内蔵の OpenStreetMap 上に航空機や局と、その航跡を表示します。インターネット接続が必要です。
- **リスト**：リストで航空機や局を選ぶと地図がそこへ移動し、地図上でクリックするとリスト側も選択されます。

2 本のアプリは 1 台の RTL-SDR を共用するため、同時には受信できません。

画面の言語は英語と日本語に対応しています。初回は Windows の表示言語で起動し、右下の言語リストからいつでも切り替えられます。選択は保存され、2 本のアプリで共有されます。

## 必要なもの

- Windows 11（x64）
- RTL-SDR Blog V4 とアンテナ（[アンテナ](#アンテナ)を参照）
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- WebView2 ランタイム（Windows 11 に標準で入っています）。RTL-AIR Radar の地図に使います

## アンテナ

受信したい周波数帯に対応したアンテナであれば、どれでも使えます。アプリ側にアンテナごとの設定はありません。

開発と動作確認には [Diamond SRH805S](https://www.diamond-ant.co.jp/) を使いました。長さ約 4.5 cm のパッシブなホイップアンテナで、144 / 430 / 1200 MHz 用です。給電は不要なので、バイアスティーはオフのままです。アプリがオンにすることはありません。

この小さなアンテナを東京の屋内で使ったときの、周波数帯ごとの結果です。

| 周波数帯 | 結果 |
|---|---|
| FM 放送（80 MHz 付近） | この帯域には短すぎますが、近くの強い局はノイズフロアより約 25 dB 高く受信できました。 |
| 航空無線（118–137 MHz） | アンテナを窓際に置くと、近くの空港のタワーと ATIS をはっきり聞き取れました。 |
| U/V と APRS（144 / 430 MHz） | このアンテナの設計帯域です。実際の信号ではまだ確認していません。 |
| ADS-B（1090 MHz） | 設計帯域の 1200 MHz に近い周波数です。厚いガラス越しでは受信できた航空機は数機で、まったく受信できないこともありました。 |

アンテナの種類よりも、置き場所のほうが影響します。航空無線と ADS-B の電波は見通し内でしか届かないので、空が見える窓際か屋外にアンテナを置いてください。FM 放送をよりよく受信したい場合は、RTL-SDR Blog V4 のキットに付属する伸縮式ダイポールのような長いアンテナが向いています。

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

# ADS-B と APRS のレーダー
dotnet run --project src/RtlAir.Radar -c Release
```

テストは `dotnet test` で実行できます。

## 日本以外で使う場合

プリセットといくつかの既定値は東京周辺に合わせてあります。設定画面はまだないので、ソースコードを直接変更します。変更後は、上のコマンドでアプリを起動し直してください。

### プリセット

プリセットのリストは [`src/RtlAir.Desktop/Radio/Stations.cs`](src/RtlAir.Desktop/Radio/Stations.cs) にあります。

項目を追加するには、グループの中に 1 行足します。行の位置がそのままリスト内の順番になります。

```csharp
Fm(98.5, "Station name"),      // FM 放送、小数 1 桁で表示
Air(118.700, "Tower"),         // 航空無線、小数 3 桁で表示
Uv(446.0062, "PMR446 ch 1"),   // U/V、小数 4 桁で表示
```

グループを追加する場合（自分の街など）：

1. `Stations.cs` の該当モードのリストにグループを追加します。

   ```csharp
   new("RegionMyCity",
   [
       Fm(98.5, "Station name"),
       Fm(101.1, "Another station"),
   ]),
   ```

2. `src/RtlAir.Desktop/Resources/` の 2 つのリソースファイルに、同じキーでグループ名を追加します。

   ```xml
   <!-- Strings.resx -->
   <data name="RegionMyCity" xml:space="preserve"><value>My city</value></data>
   <!-- Strings.ja.resx -->
   <data name="RegionMyCity" xml:space="preserve"><value>My city</value></data>
   ```

   キーがないと、グループ名は `[RegionMyCity]` と表示されます。

プリセットがなくても、周波数を直接入力すれば受信できます。

### そのほか地域によって変わるもの

| 項目 | 既定値 | 変更する場所 |
|---|---|---|
| ADS-B の基準点 | 東京駅 | `src/RtlAir.Radar/ViewModels/MainViewModel.cs` の `ReferenceLocation` |
| APRS の周波数 | 144.64 MHz（1200 bps）、144.66 MHz（9600 bps） | `src/RtlAir.Radar/Radio/AprsReceiver.cs` の `AprsChannel` |
| 地図の初期位置 | 東京湾 | `src/RtlAir.Radar/Assets/map/index.html` の `setView(...)` |
| FM のディエンファシス | 50 µs | `src/RtlAir.Dsp/FmDemodulator.cs` の `deemphasisSeconds` |
| 周波数の範囲、ステップ、初期周波数 | ファイルを参照 | `src/RtlAir.Desktop/Radio/RadioMode.cs` |

- **ADS-B の基準点**：これは必ず変更してください。航空機の位置はこの点を基準にデコードするため、受信する航空機から約 300 km 以内にある必要があります。市の中心など、近くの地点であれば十分で、正確な現在地である必要はありません。航空機リストの距離は、この点からの距離です。APRS の局リストの距離も同じです。
- **APRS の周波数**：既定値は日本で使われている周波数です。欧州の多くは 144.80 MHz、北米は 144.39 MHz で、どちらも 1200 bps です。
- **FM のディエンファシス**：日本と欧州は 50 µs です。米国と韓国は 75 µs です。値が合っていないと、音が少し明るすぎたり、こもったりします。
- **FM の範囲**：76–108 MHz なので、多くの国で使われている 87.5–108 MHz はそのまま受信できます。
- **航空無線のステップ**：ボタンは 25 kHz ずつ動きます。直接入力した周波数は 5 kHz 単位に丸められ、8.33 kHz チャンネルも受信できる程度に合います。

## 構成

| パス | 内容 |
|---|---|
| `src/RtlAir.Device` | `rtlsdr.dll` のラッパー |
| `src/RtlAir.Dsp` | フィルター、FM / AM / ナロー FM の復調器、スペクトラム解析 |
| `src/RtlAir.Adsb` | Mode S 復調器、ADS-B デコーダー、航空機の追跡 |
| `src/RtlAir.Aprs` | 1200 bps と 9600 bps のパケット復調器、AX.25 フレーム、APRS デコーダー、局の追跡 |
| `src/RtlAir.Desktop` | 受信機アプリ（`RtlAir.exe`） |
| `src/RtlAir.Radar` | ADS-B と APRS のアプリ（`RtlAirRadar.exe`） |
| `src/RtlAir.Recorder` | IQ データの録音と、ADS-B 航空機や APRS パケットの表示を行うコマンドラインツール |
| `tests/` | DSP、ADS-B、APRS ライブラリの単体テスト |

## 現在の状態

- FM 放送と航空無線は実際の信号で受信できています。
- U/V モードは実際の信号でまだ確認していません。
- ADS-B デコーダーは実際の航空機を受信できています。地図の表示は、今のところ模擬の航空機でしか確認していません。
- APRS は合成した信号と模擬の局でしか確認しておらず、実際の信号ではまだ確認していません。
- 未実装：FM ステレオ、周波数などの設定の保存、433 MHz のセンサー信号のデコード。

## サードパーティ

- [librtlsdr（RTL-SDR Blog 版）](https://github.com/rtlsdrblog/rtl-sdr-blog)：デバイスドライバー。別途ダウンロードします。
- [NAudio](https://github.com/naudio/NAudio)：音声出力。
- [Leaflet](https://leafletjs.com) 1.9.4：地図表示。`src/RtlAir.Radar/Assets/map/vendor/` に同梱しています。
- 地図データ © [OpenStreetMap](https://www.openstreetmap.org/copyright) contributors。

## ライセンス

[MIT](LICENSE)。このソフトウェアは自由に使用、改変、再配布できます。現状のまま提供され、いかなる保証もありません。

同梱している Leaflet のファイルは、それ自身のライセンスに従います。`src/RtlAir.Radar/Assets/map/vendor/LICENSE` を参照してください。
