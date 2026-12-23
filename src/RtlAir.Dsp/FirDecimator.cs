using System.Numerics;

namespace RtlAir.Dsp;

/// <summary>
/// FIR filtering followed by decimation by an integer factor; consecutive blocks can be processed. The taps must be symmetric.
/// FIR フィルタを通した後に整数倍で間引く。ブロック単位で連続処理できる。タップは対称でなければならない。
/// </summary>
public sealed class FirDecimator(float[] taps, int factor)
{
    private readonly float[] _taps = taps;
    private readonly int _factor = factor;
    // The first taps-1 entries are the history left over from the previous block; the input of the current block follows.
    // 先頭の taps-1 個は前のブロックから残した履歴で、その後ろに今回のブロックの入力が続く。
    private float[] _work = new float[taps.Length - 1];
    // Start position in _work of the window for the next output.
    // 次の出力に対応する窓の、_work 内での開始位置。
    private int _phase;

    /// <summary>
    /// The maximum number of output samples for a given input length.
    /// 入力長が与えられたときの、出力サンプル数の上限。
    /// </summary>
    public int MaxOutputLength(int inputLength) => inputLength / _factor + 1;

    public void Reset()
    {
        Array.Clear(_work);
        _phase = 0;
    }

    /// <returns>
    /// The number of samples written to output.
    /// output に書き込んだサンプル数。
    /// </returns>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        int history = _taps.Length - 1;
        int total = history + input.Length;
        if (_work.Length < total)
        {
            Array.Resize(ref _work, total);
        }
        input.CopyTo(_work.AsSpan(history));

        ReadOnlySpan<float> taps = _taps;
        int count = 0;
        int start = _phase;
        for (; start + taps.Length <= total; start += _factor)
        {
            output[count++] = Dot(taps, _work.AsSpan(start, taps.Length));
        }

        // Keep the last taps-1 samples as the history for the next block.
        // 最後の taps-1 サンプルを次のブロックの履歴として残す。
        _work.AsSpan(input.Length, history).CopyTo(_work);
        _phase = start - input.Length;
        return count;
    }

    // This is the most time-consuming part of the whole chain, so SIMD is used to compute several multiply-adds at once.
    // チェーン全体で最も時間がかかる箇所なので、SIMD で複数の積和を一度に計算する。
    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int width = Vector<float>.Count;
        Vector<float> accumulator = Vector<float>.Zero;
        int j = 0;
        for (; j <= a.Length - width; j += width)
        {
            accumulator += new Vector<float>(a[j..]) * new Vector<float>(b[j..]);
        }
        float sum = Vector.Sum(accumulator);
        for (; j < a.Length; j++)
        {
            sum += a[j] * b[j];
        }
        return sum;
    }
}
