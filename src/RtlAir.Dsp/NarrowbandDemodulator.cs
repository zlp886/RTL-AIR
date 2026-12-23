namespace RtlAir.Dsp;

public enum NarrowbandMode
{
    /// <summary>
    /// Amplitude modulation, used for aviation voice.
    /// 振幅変調。航空無線の音声に使う。
    /// </summary>
    Am,
    /// <summary>
    /// Narrowband frequency modulation (deviation ±5kHz), used for walkie-talkies and amateur radio.
    /// 狭帯域周波数変調（周波数偏移 ±5kHz）。トランシーバーやアマチュア無線に使う。
    /// </summary>
    Nfm,
}

/// <summary>
/// Narrowband voice demodulation (AM or narrowband FM) with automatic squelch.
/// Chain: 960kHz →(frequency shift -240kHz)→(÷4)→ 240kHz →(÷5)→ 48kHz → channel filter → demodulation → audio low-pass.
/// 狭帯域音声の復調（AM または狭帯域 FM）。自動スケルチ付き。
/// チェーン：960kHz →(周波数シフト -240kHz)→(÷4)→ 240kHz →(÷5)→ 48kHz → チャンネルフィルタ → 復調 → 音声ローパス。
/// </summary>
public sealed class NarrowbandDemodulator : IDemodulator
{
    private const int SampleRateHz = DemodulatorRates.AudioSampleRateHz;
    private const double NfmDeviationHz = 5_000;
    // Effective bandwidth of the 48kHz stage (both sides combined), used when estimating the noise floor.
    // 48kHz 段の実効帯域幅（両側の合計）。ノイズフロアの推定に使う。
    private const double WideBandwidthHz = 44_000;
    // The squelch opens when the in-channel power density is this many times higher than the out-of-channel density, and closes when it falls below the close threshold.
    // チャンネル内の電力密度がチャンネル外のこの倍数を上回るとスケルチを開き、閉じる閾値を下回ると閉じる。
    private const double SquelchOpenRatio = 2.5;   // about 4dB / 約 4dB
    private const double SquelchCloseRatio = 1.6;  // about 2dB / 約 2dB
    private const double MaxSquelchRatio = 6;
    // Close only after this many consecutive blocks (about 0.1 s) below the close threshold, to avoid toggling repeatedly at the edge of a signal.
    // この数のブロック（約 0.1 秒）連続で閉じる閾値を下回ったときだけ閉じる。信号の境目で開閉を繰り返すのを避けるため。
    private const int SquelchHangBlocks = 6;

    private readonly NarrowbandMode _mode;
    private readonly double _channelBandwidthHz;
    private readonly FirDecimator _stage1I, _stage1Q, _stage2I, _stage2Q, _channelI, _channelQ, _audioFilter;
    private readonly float _deemphasisAlpha;

    private float[] _rawI = [], _rawQ = [], _midI = [], _midQ = [], _wideI = [], _wideQ = [], _chanI = [], _chanQ = [], _demod = [];

    private int _mixPhase;
    private float _previousI, _previousQ;
    private float _carrierLevel;
    private float _deemphasisState;
    // 300Hz second-order high-pass (b1 = -2·b0, b2 = b0) and its state.
    // 300Hz の 2 次ハイパス（b1 = -2·b0、b2 = b0）とその状態。
    private readonly float _highPassB0, _highPassA1, _highPassA2;
    private float _highPassX1, _highPassX2, _highPassY1, _highPassY2;
    private double _smoothedRatio;
    private int _hangRemaining;
    private bool _squelchOpen;

    public NarrowbandDemodulator(NarrowbandMode mode)
    {
        _mode = mode;
        // AM voice occupies only about 3kHz on each side of the carrier. The narrower the channel filter, the less noise enters the envelope detector,
        // and the audible difference is noticeable on weak signals. The passband extends to about 2.8kHz, and the stopband begins above 4.4kHz.
        // AM 音声は搬送波の両側それぞれ約 3kHz しか占めない。チャンネルフィルタが狭いほど包絡線検波に入る雑音が減り、
        // 弱い信号では聞こえ方の差がはっきり出る。通過帯域は約 2.8kHz まで、4.4kHz 以上は阻止帯域に入る。
        double channelCutoffHz = mode == NarrowbandMode.Am ? 3_600 : 7_500;
        _channelBandwidthHz = 2 * channelCutoffHz;

        // The first stage only needs to block everything above 216kHz (which would alias into ±24kHz), so the requirement is very loose.
        // 1 段目は 216kHz 以上（±24kHz に折り返してくる成分）を阻止するだけでよく、要求はかなり緩い。
        float[] stage1 = FirDesign.LowPass(31, 70_000, DemodulatorRates.InputSampleRateHz);
        _stage1I = new FirDecimator(stage1, 4);
        _stage1Q = new FirDecimator(stage1, 4);
        // The second stage has a passband up to about 15kHz, and the stopband begins above 28kHz.
        // 2 段目の通過帯域は約 15kHz まで、28kHz 以上は阻止帯域に入る。
        float[] stage2 = FirDesign.LowPass(61, 22_000, 240_000);
        _stage2I = new FirDecimator(stage2, 5);
        _stage2Q = new FirDecimator(stage2, 5);
        float[] channel = FirDesign.LowPass(97, channelCutoffHz, SampleRateHz);
        _channelI = new FirDecimator(channel, 1);
        _channelQ = new FirDecimator(channel, 1);
        // Voice passband 300Hz–3kHz: the low-pass removes high-frequency hiss, and the high-pass removes low-frequency rumble and hum.
        // 音声の通過帯域は 300Hz–3kHz。ローパスで高域のヒスノイズを、ハイパスで低域のゴロゴロ音とハム音を除去する。
        _audioFilter = new FirDecimator(FirDesign.LowPass(97, 3_000, SampleRateHz), 1);
        double w0 = 2 * Math.PI * 300 / SampleRateHz;
        double alpha = Math.Sin(w0) / (2 * Math.Sqrt(0.5));
        double a0 = 1 + alpha;
        _highPassB0 = (float)((1 + Math.Cos(w0)) / 2 / a0);
        _highPassA1 = (float)(-2 * Math.Cos(w0) / a0);
        _highPassA2 = (float)((1 - alpha) / a0);
        // The standard de-emphasis for narrowband FM is 750µs.
        // 狭帯域 FM の標準的なディエンファシスは 750µs。
        _deemphasisAlpha = (float)(1 - Math.Exp(-1.0 / (SampleRateHz * 750e-6)));
    }

    /// <summary>
    /// The target signal is placed 240kHz above the hardware center frequency (a quarter of the sample rate) and then shifted back to zero frequency digitally.
    /// 目標信号をハードウェア中心周波数の 240kHz 上（サンプルレートの 4 分の 1）に置き、デジタル処理でゼロ周波数に戻す。
    /// </summary>
    public int HardwareOffsetHz => HardwareOffset;

    /// <summary>
    /// Hardware offset (Hz) shared by all narrowband modes.
    /// すべての狭帯域モードで共通のハードウェアオフセット（Hz）。
    /// </summary>
    public const int HardwareOffset = -DemodulatorRates.InputSampleRateHz / 4;

    public double ChannelPowerDbfs { get; private set; } = double.NegativeInfinity;

    public double ClippedFraction { get; private set; }

    /// <summary>
    /// When turned off, audio is always output (including the noise when there is no signal).
    /// オフにすると常に音声を出力する（信号がないときの雑音も含む）。
    /// </summary>
    public bool SquelchEnabled { get; set; } = true;

    public bool IsSquelchOpen => !SquelchEnabled || _squelchOpen;

    public void Reset()
    {
        foreach (FirDecimator filter in (FirDecimator[])[_stage1I, _stage1Q, _stage2I, _stage2Q, _channelI, _channelQ, _audioFilter])
        {
            filter.Reset();
        }
        _previousI = _previousQ = _carrierLevel = _deemphasisState = 0;
        _highPassX1 = _highPassX2 = _highPassY1 = _highPassY2 = 0;
        _smoothedRatio = 0;
        _hangRemaining = 0;
        _squelchOpen = false;
    }

    public int Process(ReadOnlySpan<byte> iq, Span<float> audio)
    {
        int sampleCount = iq.Length / 2;
        if (sampleCount == 0)
        {
            return 0;
        }
        EnsureCapacity(sampleCount);

        // Convert to floating point and at the same time multiply by (-j)^n, shifting the signal at +240kHz to zero frequency.
        // The rotation corresponding to a quarter of the sample rate takes only four values, so no trigonometric functions need to be computed.
        // 浮動小数点に変換すると同時に (-j)^n を掛け、+240kHz にある信号をゼロ周波数に移す。
        // サンプルレートの 4 分の 1 に対応する回転は 4 通りの値しか取らないので、三角関数を計算する必要がない。
        int clipped = 0;
        int phase = _mixPhase;
        for (int n = 0; n < sampleCount; n++)
        {
            byte rawI = iq[2 * n], rawQ = iq[2 * n + 1];
            if (rawI is 0 or 255 || rawQ is 0 or 255)
            {
                clipped++;
            }
            float i = (rawI - 127.5f) / 127.5f, q = (rawQ - 127.5f) / 127.5f;
            switch (phase)
            {
                case 0: _rawI[n] = i; _rawQ[n] = q; break;
                case 1: _rawI[n] = q; _rawQ[n] = -i; break;
                case 2: _rawI[n] = -i; _rawQ[n] = -q; break;
                default: _rawI[n] = -q; _rawQ[n] = i; break;
            }
            phase = (phase + 1) & 3;
        }
        _mixPhase = phase;
        ClippedFraction = (double)clipped / sampleCount;

        int midCount = _stage1I.Process(_rawI.AsSpan(0, sampleCount), _midI);
        _stage1Q.Process(_rawQ.AsSpan(0, sampleCount), _midQ);
        int count = _stage2I.Process(_midI.AsSpan(0, midCount), _wideI);
        _stage2Q.Process(_midQ.AsSpan(0, midCount), _wideQ);
        _channelI.Process(_wideI.AsSpan(0, count), _chanI);
        _channelQ.Process(_wideQ.AsSpan(0, count), _chanQ);
        if (count == 0)
        {
            return 0;
        }

        double widePower = 0, channelPower = 0;
        for (int n = 0; n < count; n++)
        {
            widePower += _wideI[n] * _wideI[n] + _wideQ[n] * _wideQ[n];
            channelPower += _chanI[n] * _chanI[n] + _chanQ[n] * _chanQ[n];
        }
        widePower /= count;
        channelPower /= count;
        ChannelPowerDbfs = 10 * Math.Log10(channelPower + 1e-12);
        UpdateSquelch(widePower, channelPower);

        if (_mode == NarrowbandMode.Am)
        {
            DemodulateAm(count);
        }
        else
        {
            DemodulateNfm(count);
        }

        _audioFilter.Process(_demod.AsSpan(0, count), audio);
        float x1 = _highPassX1, x2 = _highPassX2, y1 = _highPassY1, y2 = _highPassY2;
        for (int n = 0; n < count; n++)
        {
            float x = audio[n];
            float y = _highPassB0 * (x - 2 * x1 + x2) - _highPassA1 * y1 - _highPassA2 * y2;
            x2 = x1;
            x1 = x;
            y2 = y1;
            y1 = y;
            audio[n] = y;
        }
        _highPassX1 = x1;
        _highPassX2 = x2;
        _highPassY1 = y1;
        _highPassY2 = y2;
        if (!IsSquelchOpen)
        {
            audio[..count].Clear();
        }
        return count;
    }

    // Estimate the noise floor from the out-of-channel power, then see how much higher the in-channel power density is. The user does not need to set a threshold manually.
    // チャンネル外の電力からノイズフロアを推定し、チャンネル内の電力密度がどれだけ上回っているかを見る。ユーザーが閾値を手動で設定する必要はない。
    private void UpdateSquelch(double widePower, double channelPower)
    {
        double noiseDensity = Math.Max(widePower - channelPower, 1e-12) / (WideBandwidthHz - _channelBandwidthHz);
        // The ratio for a strong signal can reach tens of thousands, so cap it first; otherwise the smoothed value would take a long time to come down after the signal disappears.
        // 強い信号では比が数万に達することがあるので、先に上限で頭打ちにする。そうしないと信号が消えた後、平滑値が下がるまでに長い時間がかかる。
        double ratio = Math.Min(channelPower / _channelBandwidthHz / noiseDensity, MaxSquelchRatio);
        _smoothedRatio += 0.3 * (ratio - _smoothedRatio);

        if (_smoothedRatio >= SquelchOpenRatio)
        {
            _squelchOpen = true;
            _hangRemaining = SquelchHangBlocks;
        }
        else if (_smoothedRatio >= SquelchCloseRatio)
        {
            _hangRemaining = SquelchHangBlocks;
        }
        else if (_squelchOpen && --_hangRemaining <= 0)
        {
            _squelchOpen = false;
        }
    }

    private void DemodulateAm(int count)
    {
        // Subtracting the carrier level from the envelope gives the audio; dividing by the carrier level then makes the volume the same for strong and weak signals.
        // 包絡線から搬送波レベルを引くと音声が得られる。さらに搬送波レベルで割ることで、信号の強弱によらず音量が揃う。
        float carrier = _carrierLevel;
        const float Tracking = 1f / (SampleRateHz * 0.1f); // about 0.1 s / 約 0.1 秒
        for (int n = 0; n < count; n++)
        {
            float envelope = MathF.Sqrt(_chanI[n] * _chanI[n] + _chanQ[n] * _chanQ[n]);
            if (envelope > 2.2f * carrier)
            {
                // The modulation depth is at most 100%, so the envelope never exceeds twice the carrier. Exceeding it means a new signal has appeared,
                // so jump straight to the current level; otherwise a loud bang would be output while the tracking slowly catches up.
                // 変調度は最大 100% なので、包絡線が搬送波の 2 倍を超えることはない。超えた場合は新しい信号が現れたということなので、
                // 現在のレベルへ直接飛ぶ。そうしないと、ゆっくり追従している間に大きな破裂音が出てしまう。
                carrier = envelope;
            }
            carrier += Tracking * (envelope - carrier);
            _demod[n] = Math.Clamp((envelope - carrier) / (carrier + 1e-6f), -1.5f, 1.5f);
        }
        _carrierLevel = carrier;
    }

    private void DemodulateNfm(int count)
    {
        float scale = (float)(SampleRateHz / (2 * Math.PI * NfmDeviationHz));
        float previousI = _previousI, previousQ = _previousQ, state = _deemphasisState;
        for (int n = 0; n < count; n++)
        {
            float i = _chanI[n], q = _chanQ[n];
            float re = i * previousI + q * previousQ;
            float im = q * previousI - i * previousQ;
            float sample = MathF.Atan2(im, re) * scale;
            previousI = i;
            previousQ = q;
            state += _deemphasisAlpha * (sample - state);
            // De-emphasis lowers the overall volume, so make up for it.
            // ディエンファシスで全体の音量が下がるので、その分を補う。
            _demod[n] = state * 3f;
        }
        _previousI = previousI;
        _previousQ = previousQ;
        _deemphasisState = state;
    }

    private void EnsureCapacity(int sampleCount)
    {
        if (_rawI.Length >= sampleCount)
        {
            return;
        }
        _rawI = new float[sampleCount];
        _rawQ = new float[sampleCount];
        int midLength = sampleCount / 4 + 2;
        _midI = new float[midLength];
        _midQ = new float[midLength];
        int wideLength = midLength / 5 + 2;
        _wideI = new float[wideLength];
        _wideQ = new float[wideLength];
        _chanI = new float[wideLength];
        _chanQ = new float[wideLength];
        _demod = new float[wideLength];
    }
}
