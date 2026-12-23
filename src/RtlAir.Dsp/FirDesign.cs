namespace RtlAir.Dsp;

public static class FirDesign
{
    /// <summary>
    /// Hamming-windowed sinc low-pass filter with a DC gain of 1.
    /// The transition bandwidth is about 3.3 × sample rate ÷ tap count, centered on the cutoff frequency.
    /// ハミング窓をかけた sinc ローパスフィルタ。直流ゲインは 1。
    /// 遷移帯域幅は約 3.3 × サンプルレート ÷ タップ数で、カットオフ周波数を中心とする。
    /// </summary>
    public static float[] LowPass(int tapCount, double cutoffHz, double sampleRateHz)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tapCount, 3);
        if (tapCount % 2 == 0)
        {
            throw new ArgumentException("Tap count must be odd.", nameof(tapCount));
        }

        var taps = new double[tapCount];
        double normalizedCutoff = cutoffHz / sampleRateHz;
        int center = tapCount / 2;
        double sum = 0;
        for (int n = 0; n < tapCount; n++)
        {
            int k = n - center;
            double sinc = k == 0
                ? 2 * normalizedCutoff
                : Math.Sin(2 * Math.PI * normalizedCutoff * k) / (Math.PI * k);
            double window = 0.54 - 0.46 * Math.Cos(2 * Math.PI * n / (tapCount - 1));
            taps[n] = sinc * window;
            sum += taps[n];
        }
        return [.. taps.Select(t => (float)(t / sum))];
    }
}
