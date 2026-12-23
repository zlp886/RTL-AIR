namespace RtlAir.Dsp;

/// <summary>
/// Wideband FM broadcast demodulation (mono).
/// Input: 8-bit unsigned interleaved IQ at 960kHz. Output: mono floating-point audio at 48kHz, where full deviation corresponds to ±1.
/// Chain: 960kHz →(low-pass 100kHz, ÷4)→ 240kHz → discriminator →(low-pass 16kHz, ÷5)→ 48kHz → de-emphasis.
/// 広帯域 FM 放送の復調（モノラル）。
/// 入力：960kHz の 8 ビット符号なしインターリーブ IQ。出力：48kHz のモノラル浮動小数点音声で、最大周波数偏移が ±1 に対応する。
/// チェーン：960kHz →(ローパス 100kHz、÷4)→ 240kHz → 周波数弁別 →(ローパス 16kHz、÷5)→ 48kHz → ディエンファシス。
/// </summary>
public sealed class FmDemodulator : IDemodulator
{
    public int HardwareOffsetHz => 0;

    public bool IsSquelchOpen => true;

    public const int InputSampleRateHz = 960_000;
    public const int AudioSampleRateHz = 48_000;

    private const int ChannelDecimation = 4;
    private const int AudioDecimation = 5;
    private const int IfSampleRateHz = InputSampleRateHz / ChannelDecimation;
    private const double MaxDeviationHz = 75_000;

    // The discriminator output is the phase difference between adjacent samples (radians); dividing it by the phase difference at full deviation normalizes it to ±1.
    // 弁別器の出力は隣接サンプル間の位相差（ラジアン）。最大周波数偏移に対応する位相差で割って ±1 に正規化する。
    private static readonly float DiscriminatorScale = (float)(IfSampleRateHz / (2 * Math.PI * MaxDeviationHz));

    private readonly FirDecimator _channelI;
    private readonly FirDecimator _channelQ;
    private readonly FirDecimator _audio;
    private readonly float _deemphasisAlpha;

    private float[] _rawI = [];
    private float[] _rawQ = [];
    private float[] _ifI = [];
    private float[] _ifQ = [];
    private float[] _baseband = [];

    private float _previousI;
    private float _previousQ;
    private float _deemphasisState;

    /// <param name="deemphasisSeconds">
    /// De-emphasis time constant. 50µs in Japan and Europe, 75µs in the United States and South Korea.
    /// ディエンファシスの時定数。日本と欧州は 50µs、米国と韓国は 75µs。
    /// </param>
    public FmDemodulator(double deemphasisSeconds = 50e-6)
    {
        // Transition band 80–120kHz. Aliasing after decimation starts at 140kHz, which falls inside the stopband.
        // 遷移帯域は 80–120kHz。間引き後のエイリアシングは 140kHz から始まり、阻止帯域内に収まる。
        float[] channelTaps = FirDesign.LowPass(81, 100_000, InputSampleRateHz);
        _channelI = new FirDecimator(channelTaps, ChannelDecimation);
        _channelQ = new FirDecimator(channelTaps, ChannelDecimation);
        // Transition band of about 14–18kHz, which filters out the 19kHz stereo pilot.
        // 遷移帯域は約 14–18kHz で、19kHz のステレオパイロット信号を除去する。
        _audio = new FirDecimator(FirDesign.LowPass(201, 16_000, IfSampleRateHz), AudioDecimation);
        _deemphasisAlpha = (float)(1 - Math.Exp(-1.0 / (AudioSampleRateHz * deemphasisSeconds)));
    }

    /// <summary>
    /// In-channel power of the most recent block, in dBFS (0 means ADC full scale).
    /// 直近のブロックのチャンネル内電力。単位は dBFS（0 は ADC のフルスケール）。
    /// </summary>
    public double ChannelPowerDbfs { get; private set; } = double.NegativeInfinity;

    /// <summary>
    /// Fraction of samples in the most recent block that hit the ADC's upper or lower limit, 0–1. A high value means the gain is too high.
    /// 直近のブロックで ADC の上限または下限に達したサンプルの割合（0–1）。高めの値はゲインが大きすぎることを示す。
    /// </summary>
    public double ClippedFraction { get; private set; }

    public static int MaxOutputLength(int iqByteCount) =>
        iqByteCount / 2 / (ChannelDecimation * AudioDecimation) + 2;

    /// <summary>
    /// Clears the internal state. Call it after changing frequency to avoid residue from the old signal.
    /// 内部状態をクリアする。周波数を変えた後に呼び出し、前の信号の残りを避ける。
    /// </summary>
    public void Reset()
    {
        _channelI.Reset();
        _channelQ.Reset();
        _audio.Reset();
        _previousI = _previousQ = _deemphasisState = 0;
    }

    /// <returns>
    /// The number of samples written to audio.
    /// audio に書き込んだサンプル数。
    /// </returns>
    public int Process(ReadOnlySpan<byte> iq, Span<float> audio)
    {
        int sampleCount = iq.Length / 2;
        if (sampleCount == 0)
        {
            return 0;
        }
        EnsureCapacity(sampleCount);

        int clipped = 0;
        for (int n = 0; n < sampleCount; n++)
        {
            byte rawI = iq[2 * n], rawQ = iq[2 * n + 1];
            _rawI[n] = (rawI - 127.5f) / 127.5f;
            _rawQ[n] = (rawQ - 127.5f) / 127.5f;
            if (rawI is 0 or 255 || rawQ is 0 or 255)
            {
                clipped++;
            }
        }
        ClippedFraction = (double)clipped / sampleCount;

        int ifCount = _channelI.Process(_rawI.AsSpan(0, sampleCount), _ifI);
        _channelQ.Process(_rawQ.AsSpan(0, sampleCount), _ifQ);

        double power = 0;
        float previousI = _previousI, previousQ = _previousQ;
        for (int n = 0; n < ifCount; n++)
        {
            float i = _ifI[n], q = _ifQ[n];
            power += i * i + q * q;
            // Multiply the current sample by the conjugate of the previous sample; the argument of the result is the phase difference.
            // 現在のサンプルに 1 つ前のサンプルの共役を掛けると、結果の偏角が位相差になる。
            float re = i * previousI + q * previousQ;
            float im = q * previousI - i * previousQ;
            _baseband[n] = MathF.Atan2(im, re) * DiscriminatorScale;
            previousI = i;
            previousQ = q;
        }
        _previousI = previousI;
        _previousQ = previousQ;
        if (ifCount > 0)
        {
            ChannelPowerDbfs = 10 * Math.Log10(power / ifCount + 1e-12);
        }

        int audioCount = _audio.Process(_baseband.AsSpan(0, ifCount), audio);

        float state = _deemphasisState;
        for (int n = 0; n < audioCount; n++)
        {
            state += _deemphasisAlpha * (audio[n] - state);
            audio[n] = state;
        }
        _deemphasisState = state;

        return audioCount;
    }

    private void EnsureCapacity(int sampleCount)
    {
        if (_rawI.Length >= sampleCount)
        {
            return;
        }
        _rawI = new float[sampleCount];
        _rawQ = new float[sampleCount];
        int ifLength = _channelI.MaxOutputLength(sampleCount);
        _ifI = new float[ifLength];
        _ifQ = new float[ifLength];
        _baseband = new float[ifLength];
    }
}
