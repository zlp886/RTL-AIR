namespace RtlAir.Dsp;

/// <summary>
/// Computes the averaged power spectrum from raw IQ, for the spectrum display and the waterfall display.
/// The output is ordered from low to high frequency: index 0 is center frequency - sample rate/2, and the exact middle is the center frequency.
/// 生の IQ から平均パワースペクトルを計算する。スペクトラム表示とウォーターフォール表示用。
/// 出力は周波数の低い順に並ぶ。インデックス 0 が中心周波数 - サンプルレート/2、ちょうど真ん中が中心周波数。
/// </summary>
public sealed class SpectrumAnalyzer
{
    private readonly int _size;
    private readonly int _framesPerOutput;
    private readonly float[] _window;
    private readonly float[] _cos;
    private readonly float[] _sin;
    private readonly int[] _bitReverse;
    private readonly float[] _re;
    private readonly float[] _im;
    private readonly double[] _accumulated;
    private readonly float _scale;
    private int _frames;

    /// <param name="size">
    /// FFT size; must be a power of two.
    /// FFT の点数。2 のべき乗でなければならない。
    /// </param>
    /// <param name="framesPerOutput">
    /// How many frames are averaged per output.
    /// 何フレームを平均して 1 回出力するか。
    /// </param>
    public SpectrumAnalyzer(int size = 1024, int framesPerOutput = 6)
    {
        if (size < 8 || (size & (size - 1)) != 0)
        {
            throw new ArgumentException("Size must be a power of two.", nameof(size));
        }
        _size = size;
        _framesPerOutput = framesPerOutput;
        _re = new float[size];
        _im = new float[size];
        _accumulated = new double[size];

        // Hann window. Normalized by the window's amplitude gain, so that a full-scale single-frequency signal reads 0 dBFS.
        // ハン窓。窓の振幅ゲインで正規化しているので、フルスケールの単一周波数信号の読みは 0 dBFS になる。
        _window = new float[size];
        double windowSum = 0;
        for (int n = 0; n < size; n++)
        {
            _window[n] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * n / size));
            windowSum += _window[n];
        }
        _scale = (float)(1.0 / (windowSum * windowSum));

        _cos = new float[size / 2];
        _sin = new float[size / 2];
        for (int k = 0; k < size / 2; k++)
        {
            _cos[k] = (float)Math.Cos(-2 * Math.PI * k / size);
            _sin[k] = (float)Math.Sin(-2 * Math.PI * k / size);
        }

        int bits = int.Log2(size);
        _bitReverse = new int[size];
        for (int i = 0; i < size; i++)
        {
            int reversed = 0;
            for (int b = 0; b < bits; b++)
            {
                reversed |= ((i >> b) & 1) << (bits - 1 - b);
            }
            _bitReverse[i] = reversed;
        }
    }

    public int Size => _size;

    public void Reset()
    {
        Array.Clear(_accumulated);
        _frames = 0;
    }

    /// <summary>
    /// Feeds in a block of 8-bit unsigned interleaved IQ. One frame from the start and one from the middle of each block are taken for the FFT.
    /// Returns a new power spectrum (dBFS) once enough frames have been accumulated; otherwise returns null.
    /// 8 ビット符号なしインターリーブ IQ を 1 ブロック入力する。各ブロックの先頭と中央から 1 フレームずつ取って FFT する。
    /// 必要なフレーム数がたまったら新しいパワースペクトル（dBFS）を返し、そうでなければ null を返す。
    /// </summary>
    public float[]? Feed(ReadOnlySpan<byte> iq)
    {
        int sampleCount = iq.Length / 2;
        if (sampleCount < _size)
        {
            return null;
        }

        float[]? result = null;
        int secondStart = sampleCount / 2;
        for (int frame = 0; frame < 2; frame++)
        {
            int start = frame == 0 ? 0 : secondStart;
            if (start + _size > sampleCount)
            {
                break;
            }
            Accumulate(iq.Slice(2 * start, 2 * _size));
            if (++_frames >= _framesPerOutput)
            {
                result = Emit();
            }
        }
        return result;
    }

    private void Accumulate(ReadOnlySpan<byte> iq)
    {
        for (int n = 0; n < _size; n++)
        {
            int target = _bitReverse[n];
            float window = _window[n];
            _re[target] = (iq[2 * n] - 127.5f) / 127.5f * window;
            _im[target] = (iq[2 * n + 1] - 127.5f) / 127.5f * window;
        }

        for (int length = 2; length <= _size; length <<= 1)
        {
            int half = length / 2;
            int step = _size / length;
            for (int i = 0; i < _size; i += length)
            {
                for (int k = 0; k < half; k++)
                {
                    float cos = _cos[k * step], sin = _sin[k * step];
                    int a = i + k, b = a + half;
                    float re = _re[b] * cos - _im[b] * sin;
                    float im = _re[b] * sin + _im[b] * cos;
                    _re[b] = _re[a] - re;
                    _im[b] = _im[a] - im;
                    _re[a] += re;
                    _im[a] += im;
                }
            }
        }

        for (int n = 0; n < _size; n++)
        {
            _accumulated[n] += _re[n] * _re[n] + _im[n] * _im[n];
        }
    }

    private float[] Emit()
    {
        var output = new float[_size];
        int half = _size / 2;
        for (int n = 0; n < _size; n++)
        {
            // The second half of the FFT output is the negative frequencies; move it to the front.
            // FFT の後半は負の周波数なので、前へ移す。
            double power = _accumulated[(n + half) % _size] / _frames * _scale;
            output[n] = (float)(10 * Math.Log10(power + 1e-12));
        }
        Reset();
        return output;
    }
}
