using RtlAir.Dsp;

namespace RtlAir.Aprs;

/// <summary>
/// Turns 8-bit IQ at 960kHz into the raw output of an FM discriminator at 48kHz.
/// Unlike the voice demodulator there is no de-emphasis, no audio filter and no squelch,
/// because all of them distort data signals.
/// Chain: 960kHz →(frequency shift -240kHz)→(÷4)→ 240kHz →(÷5)→ 48kHz → channel filter → discriminator.
/// 960kHz の 8 ビット IQ を、48kHz の FM 検波器の生の出力に変換する。
/// 音声用の復調器と違い、ディエンファシスも音声フィルタもスケルチもない。
/// どれもデータ信号を歪ませるため。
/// チェーン：960kHz →(周波数シフト -240kHz)→(÷4)→ 240kHz →(÷5)→ 48kHz → チャンネルフィルタ → 検波。
/// </summary>
public sealed class FmBaseband
{
    public const int InputSampleRateHz = 960_000;
    public const int OutputSampleRateHz = 48_000;

    /// <summary>
    /// The device is tuned to "target frequency + this value", which keeps the target signal away from the ADC's DC offset.
    /// デバイスは「目標周波数 + この値」に同調させる。目標信号を ADC の直流オフセットから離すため。
    /// </summary>
    public const int HardwareOffsetHz = -InputSampleRateHz / 4;

    private readonly FirDecimator _stage1I, _stage1Q, _stage2I, _stage2Q, _channelI, _channelQ;
    private readonly float _scale;
    // Effective bandwidth of the 48kHz stage before the channel filter, and of the channel filter (both sides combined).
    // チャンネルフィルタの前の 48kHz 段の実効帯域幅と、チャンネルフィルタの実効帯域幅（どちらも両側の合計）。
    private const double WideBandwidthHz = 44_000;
    private readonly double _channelBandwidthHz;
    private float[] _rawI = [], _rawQ = [], _midI = [], _midQ = [], _wideI = [], _wideQ = [], _chanI = [], _chanQ = [], _output = [];
    private int _mixPhase;
    private float _previousI, _previousQ;

    /// <param name="channelCutoffHz">
    /// Cutoff of the channel filter, measured from the carrier.
    /// チャンネルフィルタのカットオフ。搬送波からの片側の幅。
    /// </param>
    /// <param name="deviationHz">
    /// A frequency offset of this size gives an output of 1.
    /// この大きさの周波数偏移が出力 1 になる。
    /// </param>
    public FmBaseband(double channelCutoffHz, double deviationHz)
    {
        float[] stage1 = FirDesign.LowPass(31, 70_000, InputSampleRateHz);
        _stage1I = new FirDecimator(stage1, 4);
        _stage1Q = new FirDecimator(stage1, 4);
        float[] stage2 = FirDesign.LowPass(61, 22_000, 240_000);
        _stage2I = new FirDecimator(stage2, 5);
        _stage2Q = new FirDecimator(stage2, 5);
        float[] channel = FirDesign.LowPass(97, channelCutoffHz, OutputSampleRateHz);
        _channelI = new FirDecimator(channel, 1);
        _channelQ = new FirDecimator(channel, 1);
        _scale = (float)(OutputSampleRateHz / (2 * Math.PI * deviationHz));
        _channelBandwidthHz = 2 * channelCutoffHz;
    }

    /// <summary>
    /// In-channel power of the most recent block, in dBFS.
    /// 直近のブロックのチャンネル内電力。単位は dBFS。
    /// </summary>
    public double ChannelPowerDbfs { get; private set; } = double.NegativeInfinity;

    /// <summary>
    /// How much stronger the channel is than the frequencies right next to it, per hertz, in dB, for the most recent block.
    /// A transmission on the channel raises it; noise that covers the whole band does not.
    /// 直近のブロックについて、チャンネル内がすぐ隣の周波数に比べて 1 ヘルツあたりどれだけ強いか（dB）。
    /// チャンネル上の送信があると上がるが、帯域全体に広がる雑音では上がらない。
    /// </summary>
    public double ChannelExcessDb { get; private set; }

    /// <returns>
    /// The discriminator output. The memory is reused by the next call.
    /// 検波器の出力。メモリは次の呼び出しで再利用される。
    /// </returns>
    public ReadOnlySpan<float> Process(ReadOnlySpan<byte> iq)
    {
        int sampleCount = iq.Length / 2;
        if (sampleCount == 0)
        {
            return [];
        }
        EnsureCapacity(sampleCount);

        // Multiply by (-j)^n while converting, which moves the signal at +240kHz to zero frequency.
        // 変換と同時に (-j)^n を掛け、+240kHz にある信号をゼロ周波数に移す。
        int phase = _mixPhase;
        for (int n = 0; n < sampleCount; n++)
        {
            float i = (iq[2 * n] - 127.5f) / 127.5f, q = (iq[2 * n + 1] - 127.5f) / 127.5f;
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

        int midCount = _stage1I.Process(_rawI.AsSpan(0, sampleCount), _midI);
        _stage1Q.Process(_rawQ.AsSpan(0, sampleCount), _midQ);
        int count = _stage2I.Process(_midI.AsSpan(0, midCount), _wideI);
        _stage2Q.Process(_midQ.AsSpan(0, midCount), _wideQ);
        _channelI.Process(_wideI.AsSpan(0, count), _chanI);
        _channelQ.Process(_wideQ.AsSpan(0, count), _chanQ);

        float previousI = _previousI, previousQ = _previousQ;
        double power = 0, widePower = 0;
        for (int n = 0; n < count; n++)
        {
            float i = _chanI[n], q = _chanQ[n];
            power += i * i + q * q;
            widePower += _wideI[n] * _wideI[n] + _wideQ[n] * _wideQ[n];
            float re = i * previousI + q * previousQ;
            float im = q * previousI - i * previousQ;
            _output[n] = MathF.Atan2(im, re) * _scale;
            previousI = i;
            previousQ = q;
        }
        _previousI = previousI;
        _previousQ = previousQ;
        if (count > 0)
        {
            ChannelPowerDbfs = 10 * Math.Log10(power / count + 1e-12);
            double inside = power / _channelBandwidthHz;
            double outside = Math.Max(widePower - power, 1e-12 * count) / (WideBandwidthHz - _channelBandwidthHz);
            ChannelExcessDb = 10 * Math.Log10(inside / outside + 1e-12);
        }
        return _output.AsSpan(0, count);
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
        _output = new float[wideLength];
    }
}
