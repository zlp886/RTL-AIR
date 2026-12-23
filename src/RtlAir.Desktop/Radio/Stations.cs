namespace RtlAir.Desktop.Radio;

/// <summary>
/// Preset frequency lists for each mode. Station names and ATC position call signs are proper names and are not translated.
/// Haneda's ATIS, Tower, Ground and Delivery were checked against a frequency table (2026-12-23).
/// The other frequencies were compiled from memory and have not been verified against official sources
/// (AIP, Ministry of Internal Affairs and Communications notices); they may be wrong or may have changed.
/// 各モードのプリセット周波数リスト。放送局名と管制席のコールサインは固有名詞なので翻訳しない。
/// 羽田の ATIS、Tower、Ground、Delivery は周波数表と照合済み（2026-12-23）。
/// それ以外の周波数は記憶をもとにまとめたもので、公式資料（AIP、総務省告示）とは照合していない。誤りや変更の可能性がある。
/// </summary>
public static class Stations
{
    private static Station Fm(double mhz, string name) => new(mhz, name, 1);
    private static Station Air(double mhz, string name) => new(mhz, name, 3);
    private static Station Uv(double mhz, string name) => new(mhz, name, 4);

    /// <summary>
    /// FM broadcasting in Japan; the frequencies are those of each region's main transmitter. Above 90 MHz are the FM complementary broadcasts of AM stations (Wide FM).
    /// 日本の FM 放送。周波数は各地域の親局のもの。90MHz 以上は AM 局の FM 補完放送（ワイドFM）。
    /// </summary>
    public static IReadOnlyList<StationGroup> FmBroadcast { get; } =
    [
        new("RegionKanto",
        [
            Fm(78.0, "bayfm"),
            Fm(78.6, "FM FUJI"),
            Fm(79.5, "NACK5"),
            Fm(80.0, "TOKYO FM"),
            Fm(80.7, "NHK-FM 千葉"),
            Fm(81.3, "J-WAVE"),
            Fm(81.9, "NHK-FM 横浜"),
            Fm(82.5, "NHK-FM 東京"),
            Fm(84.7, "FMヨコハマ"),
            Fm(85.1, "NHK-FM さいたま"),
            Fm(89.7, "interfm"),
            Fm(90.5, "TBSラジオ"),
            Fm(91.6, "文化放送"),
            Fm(92.4, "ラジオ日本"),
            Fm(93.0, "ニッポン放送"),
        ]),
        new("RegionKansai",
        [
            Fm(76.5, "FM COCOLO"),
            Fm(80.2, "FM802"),
            Fm(85.1, "FM大阪"),
            Fm(88.1, "NHK-FM 大阪"),
            Fm(89.4, "α-STATION"),
            Fm(89.9, "Kiss FM KOBE"),
            Fm(90.6, "MBSラジオ"),
            Fm(91.9, "ラジオ大阪"),
            Fm(93.3, "ABCラジオ"),
        ]),
        new("RegionChukyo",
        [
            Fm(77.8, "ZIP-FM"),
            Fm(80.7, "FM AICHI"),
            Fm(82.5, "NHK-FM 名古屋"),
            Fm(92.9, "東海ラジオ"),
            Fm(93.7, "CBCラジオ"),
        ]),
    ];

    /// <summary>
    /// Airband radio (AM).
    /// 航空無線（AM）。
    /// </summary>
    public static IReadOnlyList<StationGroup> Airband { get; } =
    [
        new("RegionHaneda",
        [
            Air(128.800, "ATIS"),
            Air(118.100, "Tokyo Tower"),
            Air(118.575, "Tokyo Tower"),
            Air(118.725, "Tokyo Tower"),
            Air(124.350, "Tokyo Tower"),
            Air(118.225, "Tokyo Ground"),
            Air(121.625, "Tokyo Ground"),
            Air(121.700, "Tokyo Ground"),
            Air(121.975, "Tokyo Ground"),
            Air(121.825, "Tokyo Delivery"),
            // The approach, departure and TCA frequencies below have not been verified.
            // 以下のアプローチ、ディパーチャー、TCA の周波数は未確認。
            Air(119.100, "Tokyo Approach"),
            Air(126.000, "Tokyo Departure"),
            Air(120.800, "Tokyo Departure"),
            Air(124.750, "Tokyo TCA"),
        ]),
        new("RegionNarita",
        [
            Air(128.250, "ATIS"),
            Air(118.200, "Narita Tower"),
            Air(118.350, "Narita Tower"),
            Air(121.850, "Narita Ground"),
            Air(121.950, "Narita Ground"),
            Air(121.900, "Narita Delivery"),
            Air(124.400, "Narita Approach"),
            Air(125.800, "Narita Approach"),
            Air(124.200, "Narita Departure"),
        ]),
        new("RegionAirCommon",
        [
            Air(121.500, "Emergency"),
            Air(123.450, "Air-to-air"),
        ]),
    ];

    /// <summary>
    /// VHF/UHF (narrowband FM).
    /// VHF/UHF（狭帯域 FM）。
    /// </summary>
    public static IReadOnlyList<StationGroup> UhfVhf { get; } =
    [
        new("RegionAmateur",
        [
            Uv(145.0000, "144MHz FM 呼出"),
            Uv(145.5000, "144MHz 非常通信"),
            Uv(433.0000, "430MHz FM 呼出"),
            Uv(433.5000, "430MHz 非常通信"),
        ]),
        new("RegionTokusho",
        [
            Uv(422.2000, "レジャー 1ch"),
            Uv(422.2125, "レジャー 2ch"),
            Uv(422.2250, "レジャー 3ch"),
            Uv(422.2375, "レジャー 4ch"),
            Uv(422.2500, "レジャー 5ch"),
            Uv(422.2625, "レジャー 6ch"),
            Uv(422.2750, "レジャー 7ch"),
            Uv(422.2875, "レジャー 8ch"),
            Uv(422.3000, "レジャー 9ch"),
            Uv(422.0500, "業務 1ch"),
            Uv(422.0625, "業務 2ch"),
            Uv(422.0750, "業務 3ch"),
            Uv(422.0875, "業務 4ch"),
            Uv(422.1000, "業務 5ch"),
            Uv(422.1125, "業務 6ch"),
            Uv(422.1250, "業務 7ch"),
            Uv(422.1375, "業務 8ch"),
            Uv(422.1500, "業務 9ch"),
            Uv(422.1625, "業務 10ch"),
            Uv(422.1750, "業務 11ch"),
        ]),
    ];
}
