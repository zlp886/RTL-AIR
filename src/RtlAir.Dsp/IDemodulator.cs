namespace RtlAir.Dsp;

/// <summary>
/// Demodulates 8-bit unsigned interleaved IQ at 960kHz into 48kHz mono audio.
/// 960kHz の 8 ビット符号なしインターリーブ IQ を 48kHz のモノラル音声に復調する。
/// </summary>
public interface IDemodulator
{
    /// <summary>
    /// Offset of the hardware center frequency relative to the target frequency. The device should be tuned to "target frequency + this value".
    /// Narrowband modes use it to move the target signal away from zero frequency, avoiding the ADC's DC offset.
    /// 目標周波数に対するハードウェア中心周波数のオフセット。デバイスは「目標周波数 + この値」に同調させる。
    /// 狭帯域モードではこれを使って目標信号をゼロ周波数から離し、ADC の直流オフセットを避ける。
    /// </summary>
    int HardwareOffsetHz { get; }

    /// <summary>
    /// In-channel power of the most recent block, in dBFS.
    /// 直近のブロックのチャンネル内電力。単位は dBFS。
    /// </summary>
    double ChannelPowerDbfs { get; }

    /// <summary>
    /// Fraction of samples in the most recent block that hit the ADC's upper or lower limit, 0–1.
    /// 直近のブロックで ADC の上限または下限に達したサンプルの割合（0–1）。
    /// </summary>
    double ClippedFraction { get; }

    /// <summary>
    /// Whether the squelch is open (audio is being output). Always true for modes without squelch.
    /// スケルチが開いているか（音声が出力されているか）。スケルチのないモードでは常に true。
    /// </summary>
    bool IsSquelchOpen { get; }

    /// <summary>
    /// Clears the internal state; call it after changing frequency.
    /// 内部状態をクリアする。周波数を変えた後に呼び出す。
    /// </summary>
    void Reset();

    /// <returns>
    /// The number of samples written to audio.
    /// audio に書き込んだサンプル数。
    /// </returns>
    int Process(ReadOnlySpan<byte> iq, Span<float> audio);
}

public static class DemodulatorRates
{
    public const int InputSampleRateHz = 960_000;
    public const int AudioSampleRateHz = 48_000;

    /// <summary>
    /// The maximum number of audio output samples for a given number of input bytes.
    /// 入力バイト数が与えられたときの、音声出力サンプル数の上限。
    /// </summary>
    public static int MaxOutputLength(int iqByteCount) => iqByteCount / 2 / 20 + 2;
}
