using RtlAir.Dsp;

namespace RtlAir.Aprs;

internal interface IModem
{
    /// <summary>
    /// Takes the FM discriminator output at 48kHz.
    /// 48kHz の FM 検波器の出力を受け取る。
    /// </summary>
    void Process(ReadOnlySpan<float> baseband);
}

/// <summary>
/// 1200 bit/s audio frequency-shift keying (Bell 202): two tones, 1200Hz and 2200Hz, sent over an FM voice channel.
/// 1200 bit/s の AFSK（Bell 202）：1200Hz と 2200Hz の 2 つのトーンを FM の音声チャンネルで送る。
/// </summary>
internal sealed class Afsk1200Modem : IModem
{
    private const int SampleRateHz = FmBaseband.OutputSampleRateHz;
    private const int SamplesPerBit = SampleRateHz / 1200;
    // Both tones repeat exactly after this many samples.
    // どちらのトーンも、このサンプル数でちょうど一巡する。
    private const int TableLength = 240;

    // Transmitters differ in how loud the 2200Hz tone is compared with the 1200Hz tone (some pre-emphasize, some do not).
    // Several deciders with different weights for the 2200Hz tone run side by side; whichever gets an intact frame wins.
    // 2200Hz のトーンが 1200Hz に比べてどれだけ強いかは送信機によって違う（プリエンファシスをかけるものとかけないものがある）。
    // 2200Hz 側の重みを変えた判定器を並べて動かし、壊れていないフレームを得られたものを採用する。
    private static readonly float[] SpaceWeights = [0.45f, 0.7f, 1.0f, 1.4f];

    private static readonly float[] MarkCos = Table(1200, Math.Cos), MarkSin = Table(1200, Math.Sin);
    private static readonly float[] SpaceCos = Table(2200, Math.Cos), SpaceSin = Table(2200, Math.Sin);

    // The products of the last bit period, so that the sums over one bit can be kept up to date.
    // 直近 1 ビット分の積。1 ビット分の和を更新し続けるために持っておく。
    private readonly float[] _markI = new float[SamplesPerBit], _markQ = new float[SamplesPerBit];
    private readonly float[] _spaceI = new float[SamplesPerBit], _spaceQ = new float[SamplesPerBit];
    private float _sumMarkI, _sumMarkQ, _sumSpaceI, _sumSpaceQ;
    private int _ring;
    private int _tablePhase;
    private readonly Slicer[] _slicers;

    public Afsk1200Modem(Action<byte[]> onFrame)
    {
        _slicers = [.. SpaceWeights.Select(weight => new Slicer(weight, onFrame))];
    }

    public void Process(ReadOnlySpan<float> baseband)
    {
        foreach (float sample in baseband)
        {
            int t = _tablePhase;
            _tablePhase = t + 1 == TableLength ? 0 : t + 1;
            int r = _ring;
            float markI = sample * MarkCos[t], markQ = sample * MarkSin[t];
            float spaceI = sample * SpaceCos[t], spaceQ = sample * SpaceSin[t];
            _sumMarkI += markI - _markI[r];
            _sumMarkQ += markQ - _markQ[r];
            _sumSpaceI += spaceI - _spaceI[r];
            _sumSpaceQ += spaceQ - _spaceQ[r];
            _markI[r] = markI;
            _markQ[r] = markQ;
            _spaceI[r] = spaceI;
            _spaceQ[r] = spaceQ;
            if (++r == SamplesPerBit)
            {
                r = 0;
                // Recompute the running sums from scratch now and then, so that rounding errors do not pile up.
                // 丸め誤差が溜まらないように、ときどき和を最初から計算し直す。
                _sumMarkI = _markI.Sum();
                _sumMarkQ = _markQ.Sum();
                _sumSpaceI = _spaceI.Sum();
                _sumSpaceQ = _spaceQ.Sum();
            }
            _ring = r;

            float mark = MathF.Sqrt(_sumMarkI * _sumMarkI + _sumMarkQ * _sumMarkQ);
            float space = MathF.Sqrt(_sumSpaceI * _sumSpaceI + _sumSpaceQ * _sumSpaceQ);
            foreach (Slicer slicer in _slicers)
            {
                slicer.Process(mark, space);
            }
        }
    }

    private static float[] Table(double frequencyHz, Func<double, double> function) =>
        [.. Enumerable.Range(0, TableLength).Select(n => (float)function(2 * Math.PI * frequencyHz * n / SampleRateHz))];

    private sealed class Slicer(float spaceWeight, Action<byte[]> onFrame)
    {
        private readonly BitClock _clock = new(SamplesPerBit, gain: 0.3);
        private readonly HdlcDeframer _deframer = new(onFrame);
        private bool _previousLevel;

        public void Process(float mark, float space)
        {
            if (_clock.Process(mark - spaceWeight * space, out bool level))
            {
                // NRZI: a change of tone is a 0, no change is a 1.
                // NRZI：トーンが変われば 0、変わらなければ 1。
                _deframer.Bit(level == _previousLevel);
                _previousLevel = level;
            }
        }
    }
}

/// <summary>
/// 9600 bit/s frequency-shift keying (G3RUH): the scrambled bits modulate the FM carrier directly.
/// 9600 bit/s の FSK（G3RUH）：スクランブルしたビットで FM の搬送波を直接変調する。
/// </summary>
internal sealed class Fsk9600Modem(Action<byte[]> onFrame) : IModem
{
    private const int SampleRateHz = FmBaseband.OutputSampleRateHz;

    private readonly FirDecimator _lowPass = new(FirDesign.LowPass(31, 5_800, SampleRateHz), 1);
    private readonly BitClock _clock = new(SampleRateHz / 9600.0, gain: 0.2);
    private readonly HdlcDeframer _deframer = new(onFrame);
    private float[] _filtered = [];
    // The transmitter may be slightly off frequency, which shows up as a constant offset. It is tracked slowly (about 20 ms) and removed.
    // 送信機の周波数は少しずれていることがあり、それは一定のオフセットとして現れる。ゆっくり（約 20 ミリ秒）追従して取り除く。
    private const float OffsetTracking = 1f / (SampleRateHz * 0.02f);
    private float _offset;
    private uint _shiftRegister;
    private bool _previousBit;

    public void Process(ReadOnlySpan<float> baseband)
    {
        if (_filtered.Length < baseband.Length)
        {
            _filtered = new float[baseband.Length];
        }
        int count = _lowPass.Process(baseband, _filtered);
        for (int n = 0; n < count; n++)
        {
            float sample = _filtered[n];
            _offset += OffsetTracking * (sample - _offset);
            if (!_clock.Process(sample - _offset, out bool received))
            {
                continue;
            }
            // Descrambler for the polynomial 1 + x^12 + x^17: the received bit combined with the received bits 12 and 17 places earlier.
            // 多項式 1 + x^12 + x^17 のデスクランブラ：受信ビットと、12 個前および 17 個前の受信ビットを組み合わせる。
            uint input = received ? 1u : 0u;
            bool bit = ((input ^ (_shiftRegister >> 11) ^ (_shiftRegister >> 16)) & 1) != 0;
            _shiftRegister = (_shiftRegister << 1) | input;
            // NRZI: a change is a 0, no change is a 1.
            // NRZI：変化があれば 0、なければ 1。
            _deframer.Bit(bit == _previousBit);
            _previousBit = bit;
        }
    }
}
