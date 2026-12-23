using System.Globalization;
using RtlAir.Desktop.Localization;
using RtlAir.Dsp;

namespace RtlAir.Desktop.Radio;

public enum RadioMode
{
    /// <summary>
    /// FM broadcast (wideband FM).
    /// FM 放送（広帯域 FM）。
    /// </summary>
    FmBroadcast,
    /// <summary>
    /// VHF/UHF two-way radios and amateur radio (narrowband FM).
    /// VHF/UHF のトランシーバーとアマチュア無線（狭帯域 FM）。
    /// </summary>
    UhfVhf,
    /// <summary>
    /// Airband radio (AM).
    /// 航空無線（AM）。
    /// </summary>
    Airband,
}

public sealed record Station(double FrequencyMhz, string Name, int Decimals)
{
    public string FrequencyText => FrequencyMhz.ToString("F" + Decimals, CultureInfo.InvariantCulture);
}

/// <summary>
/// A named group of presets. The name is translated, so it notifies when the language changes.
/// プリセットのグループ。名前は翻訳されるので、言語が変わると通知する。
/// </summary>
/// <param name="nameKey">
/// Key of the group name in the resource file.
/// リソースファイル内のグループ名のキー。
/// </param>
public sealed class StationGroup(string nameKey, IReadOnlyList<Station> stations) : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<Station> Stations { get; } = stations;

    public string Name => L10n.Get(nameKey);

    /// <summary>
    /// Called once per group after a language change.
    /// 言語が変わった後に、グループごとに 1 回呼ばれる。
    /// </summary>
    public void RefreshName() =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Name)));
}

/// <summary>
/// All parameters of one receive mode: frequency range, step, demodulation method and preset list.
/// 1 つの受信モードの全パラメーター：周波数範囲、ステップ、復調方式、プリセットリスト。
/// </summary>
public sealed record ModeProfile(
    RadioMode Mode,
    string NameKey,
    string ModulationName,
    double MinMhz,
    double MaxMhz,
    double StepMhz,
    double SnapMhz,
    int Decimals,
    double DefaultMhz,
    double DefaultGainDb,
    bool HasSquelch,
    IReadOnlyList<StationGroup> Groups)
{
    public IDemodulator CreateDemodulator() => Mode switch
    {
        RadioMode.FmBroadcast => new FmDemodulator(),
        RadioMode.UhfVhf => new NarrowbandDemodulator(NarrowbandMode.Nfm),
        _ => new NarrowbandDemodulator(NarrowbandMode.Am),
    };

    /// <summary>
    /// Offset of the hardware center frequency relative to the tuned frequency. The exact middle of the spectrum plot is "tuned frequency + this value".
    /// 同調周波数に対するハードウェア中心周波数のオフセット。スペクトラム図の真ん中は「同調周波数 + この値」になる。
    /// </summary>
    public double HardwareOffsetMhz =>
        Mode == RadioMode.FmBroadcast ? 0 : NarrowbandDemodulator.HardwareOffset / 1e6;

    /// <summary>
    /// Receive bandwidth, used to draw the extent of the channel on the spectrum plot.
    /// 受信帯域幅。スペクトラム図でチャンネルの範囲を描くのに使う。
    /// </summary>
    public double ChannelWidthMhz => Mode switch
    {
        RadioMode.FmBroadcast => 0.2,
        RadioMode.UhfVhf => 0.015,
        _ => 0.0072,
    };

    public string FormatFrequency(double mhz) => mhz.ToString("F" + Decimals, CultureInfo.InvariantCulture);

    public double Snap(double mhz) =>
        Math.Round(Math.Round(Math.Clamp(mhz, MinMhz, MaxMhz) / SnapMhz) * SnapMhz, 4);
}

public static class ModeProfiles
{
    // The default gain for the narrowband modes is 42.1 dB rather than the maximum: measurements showed that at
    // maximum gain (49.6 dB) the receiver's own noise floor already clips the ADC, so sensitivity gets no better.
    // 狭帯域モードの既定ゲインは最大値ではなく 42.1dB にしている。実測では、ゲインを最大（49.6dB）にすると
    // 受信機自身のノイズフロアだけで ADC がクリップし、感度はそれ以上良くならない。
    public static ModeProfile FmBroadcast { get; } = new(
        RadioMode.FmBroadcast, "ModeFm", "FM",
        MinMhz: 76.0, MaxMhz: 108.0, StepMhz: 0.1, SnapMhz: 0.1, Decimals: 1,
        DefaultMhz: 80.0, DefaultGainDb: 40.2, HasSquelch: false,
        Stations.FmBroadcast);

    // Amateur radio FM uses 20 kHz spacing and specified low-power radio uses 12.5 kHz, so the button step is 12.5 kHz,
    // while manual entry can be as precise as 2.5 kHz.
    // アマチュア無線の FM は 20kHz 間隔、特定小電力は 12.5kHz 間隔なので、ボタンのステップは 12.5kHz とし、
    // 手入力では 2.5kHz 単位まで指定できる。
    public static ModeProfile UhfVhf { get; } = new(
        RadioMode.UhfVhf, "ModeUv", "NFM",
        MinMhz: 136.0, MaxMhz: 470.0, StepMhz: 0.0125, SnapMhz: 0.0025, Decimals: 4,
        DefaultMhz: 433.0, DefaultGainDb: 42.1, HasSquelch: true,
        Stations.UhfVhf);

    public static ModeProfile Airband { get; } = new(
        RadioMode.Airband, "ModeAir", "AM",
        MinMhz: 118.0, MaxMhz: 137.0, StepMhz: 0.025, SnapMhz: 0.005, Decimals: 3,
        DefaultMhz: 128.8, DefaultGainDb: 42.1, HasSquelch: true,
        Stations.Airband);

    public static ModeProfile Get(RadioMode mode) => mode switch
    {
        RadioMode.FmBroadcast => FmBroadcast,
        RadioMode.UhfVhf => UhfVhf,
        _ => Airband,
    };
}
