using RtlAir.Dsp;
using Xunit;

namespace RtlAir.Dsp.Tests;

public class NarrowbandDemodulatorTests
{
    private const int InputRate = DemodulatorRates.InputSampleRateHz;
    private const int AudioRate = DemodulatorRates.AudioSampleRateHz;
    // The demodulator requires the target signal to be 240kHz above the hardware center frequency.
    // 復調器は、目標信号がハードウェア中心周波数の 240kHz 上にあることを要求する。
    private const double SignalOffsetHz = 240_000;

    /// <summary>
    /// Generates a test signal. envelope gives the amplitude of each sample (0–1), frequencyHz gives the instantaneous frequency offset relative to the target frequency,
    /// and Gaussian noise is then added. The format is the same as the RTL-SDR output.
    /// テスト信号を生成する。envelope は各サンプルの振幅（0–1）、frequencyHz は目標周波数に対する瞬時周波数偏移を与え、
    /// さらにガウス雑音を重ねる。形式は RTL-SDR の出力と同じ。
    /// </summary>
    private static byte[] Synthesize(double seconds, Func<double, double> envelope, Func<double, double> frequencyHz, double noiseSigma = 2.0)
    {
        var random = new Random(42);
        int count = (int)(seconds * InputRate);
        var iq = new byte[count * 2];
        double phase = 0;
        for (int n = 0; n < count; n++)
        {
            double t = (double)n / InputRate;
            phase += 2 * Math.PI * (SignalOffsetHz + frequencyHz(t)) / InputRate;
            double amplitude = 40 * envelope(t);
            iq[2 * n] = ToByte(127.5 + amplitude * Math.Cos(phase) + noiseSigma * Gaussian(random));
            iq[2 * n + 1] = ToByte(127.5 + amplitude * Math.Sin(phase) + noiseSigma * Gaussian(random));
        }
        return iq;

        static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
        static double Gaussian(Random random) =>
            Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
    }

    private static float[] Demodulate(NarrowbandDemodulator demodulator, byte[] iq, int blockBytes = 32768)
    {
        var output = new List<float>();
        var buffer = new float[DemodulatorRates.MaxOutputLength(blockBytes)];
        for (int offset = 0; offset < iq.Length; offset += blockBytes)
        {
            int length = Math.Min(blockBytes, iq.Length - offset);
            int produced = demodulator.Process(iq.AsSpan(offset, length), buffer);
            output.AddRange(buffer.AsSpan(0, produced));
        }
        return [.. output];
    }

    private static double MeasureToneHz(float[] audio)
    {
        int risingCrossings = 0;
        for (int n = 1; n < audio.Length; n++)
        {
            if (audio[n - 1] < 0 && audio[n] >= 0)
            {
                risingCrossings++;
            }
        }
        return risingCrossings / ((double)audio.Length / AudioRate);
    }

    private static float[] SkipSettling(float[] audio) => audio[(AudioRate / 2)..];

    [Fact]
    public void AmRecoversToneAtModulationDepth()
    {
        var demodulator = new NarrowbandDemodulator(NarrowbandMode.Am);
        float[] audio = SkipSettling(Demodulate(demodulator,
            Synthesize(1.5, t => 1 + 0.5 * Math.Sin(2 * Math.PI * 1000 * t), _ => 0)));

        Assert.True(demodulator.IsSquelchOpen);
        Assert.Equal(1000, MeasureToneHz(audio), 10.0);
        // The output is normalized by the carrier level, so the amplitude equals the modulation depth.
        // 出力は搬送波レベルで正規化されるので、振幅は変調度に等しい。
        Assert.Equal(0.5, audio.Max(), 0.08);
    }

    [Fact]
    public void AmToleratesCarrierOffset()
    {
        // In real reception the carrier is never exactly on frequency; even with a 1kHz offset it should demodulate as usual.
        // 実際の受信では搬送波がぴったり合うことはない。1kHz ずれていても通常どおり復調できるはず。
        var demodulator = new NarrowbandDemodulator(NarrowbandMode.Am);
        float[] audio = SkipSettling(Demodulate(demodulator,
            Synthesize(1.5, t => 1 + 0.5 * Math.Sin(2 * Math.PI * 1000 * t), _ => 1000)));

        Assert.Equal(1000, MeasureToneHz(audio), 10.0);
    }

    [Fact]
    public void NfmRecoversTone()
    {
        var demodulator = new NarrowbandDemodulator(NarrowbandMode.Nfm);
        float[] audio = SkipSettling(Demodulate(demodulator,
            Synthesize(1.5, _ => 1, t => 2500 * Math.Sin(2 * Math.PI * 1000 * t))));

        Assert.True(demodulator.IsSquelchOpen);
        Assert.Equal(1000, MeasureToneHz(audio), 10.0);
        Assert.InRange(audio.Max(), 0.1f, 1.0f);
    }

    [Theory]
    [InlineData(NarrowbandMode.Am)]
    [InlineData(NarrowbandMode.Nfm)]
    public void SquelchStaysClosedOnNoise(NarrowbandMode mode)
    {
        var demodulator = new NarrowbandDemodulator(mode);
        float[] audio = Demodulate(demodulator, Synthesize(2.0, _ => 0, _ => 0));

        Assert.False(demodulator.IsSquelchOpen);
        Assert.All(audio, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void SquelchClosesAfterSignalEnds()
    {
        var demodulator = new NarrowbandDemodulator(NarrowbandMode.Am);
        // A carrier for the first 1 second, then only noise for the remaining 2 seconds.
        // 最初の 1 秒は搬送波あり、残りの 2 秒は雑音のみ。
        float[] audio = Demodulate(demodulator, Synthesize(3.0, t => t < 1.0 ? 1 : 0, _ => 0));

        Assert.False(demodulator.IsSquelchOpen);
        Assert.All(audio[^(AudioRate / 2)..], sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void DisablingSquelchPassesNoise()
    {
        var demodulator = new NarrowbandDemodulator(NarrowbandMode.Nfm) { SquelchEnabled = false };
        float[] audio = Demodulate(demodulator, Synthesize(0.5, _ => 0, _ => 0));

        Assert.True(demodulator.IsSquelchOpen);
        Assert.Contains(audio, sample => sample != 0f);
    }

    [Fact]
    public void IgnoresSignalAtHardwareCenter()
    {
        // The ADC's DC offset is equivalent to a fake carrier at the hardware center frequency, and it should not open the squelch.
        // ADC の直流オフセットはハードウェア中心周波数上の偽の搬送波に相当するが、スケルチを開いてはならない。
        var random = new Random(7);
        var iq = new byte[2 * InputRate];
        for (int n = 0; n < iq.Length; n++)
        {
            iq[n] = (byte)(130 + random.Next(-3, 4));
        }
        var demodulator = new NarrowbandDemodulator(NarrowbandMode.Am);
        Demodulate(demodulator, iq);

        Assert.False(demodulator.IsSquelchOpen);
    }
}
