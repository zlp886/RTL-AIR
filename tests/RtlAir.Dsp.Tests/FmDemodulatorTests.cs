using RtlAir.Dsp;
using Xunit;

namespace RtlAir.Dsp.Tests;

public class FmDemodulatorTests
{
    /// <summary>
    /// Generates an FM signal modulated by a single tone, in the same format as the RTL-SDR output.
    /// 単一トーンで変調した FM 信号を生成する。形式は RTL-SDR の出力と同じ。
    /// </summary>
    private static byte[] SynthesizeFm(double toneHz, double deviationHz, double seconds, double carrierOffsetHz = 0)
    {
        int count = (int)(seconds * FmDemodulator.InputSampleRateHz);
        var iq = new byte[count * 2];
        double phase = 0;
        for (int n = 0; n < count; n++)
        {
            double t = (double)n / FmDemodulator.InputSampleRateHz;
            double frequency = carrierOffsetHz + deviationHz * Math.Sin(2 * Math.PI * toneHz * t);
            phase += 2 * Math.PI * frequency / FmDemodulator.InputSampleRateHz;
            iq[2 * n] = (byte)Math.Round(127.5 + 60 * Math.Cos(phase));
            iq[2 * n + 1] = (byte)Math.Round(127.5 + 60 * Math.Sin(phase));
        }
        return iq;
    }

    private static float[] Demodulate(byte[] iq, int blockBytes)
    {
        var demodulator = new FmDemodulator();
        var output = new List<float>();
        var buffer = new float[FmDemodulator.MaxOutputLength(blockBytes)];
        for (int offset = 0; offset < iq.Length; offset += blockBytes)
        {
            int length = Math.Min(blockBytes, iq.Length - offset);
            int produced = demodulator.Process(iq.AsSpan(offset, length), buffer);
            output.AddRange(buffer.AsSpan(0, produced));
        }
        return [.. output];
    }

    [Fact]
    public void RecoversToneWithExpectedFrequencyAndAmplitude()
    {
        const double ToneHz = 1000;
        float[] audio = Demodulate(SynthesizeFm(ToneHz, 37_500, 0.5), 32768);

        // Discard the filter settling time at the beginning.
        // 先頭のフィルタ立ち上がり時間の分を捨てる。
        float[] settled = audio[(FmDemodulator.AudioSampleRateHz / 10)..];

        // Half deviation corresponds to an amplitude of 0.5, which is then multiplied by the gain of the 50µs de-emphasis at 1kHz.
        // 半分の周波数偏移は振幅 0.5 に対応し、これに 50µs ディエンファシスの 1kHz でのゲインを掛ける。
        double deemphasisGain = 1 / Math.Sqrt(1 + Math.Pow(2 * Math.PI * ToneHz * 50e-6, 2));
        Assert.Equal(0.5 * deemphasisGain, settled.Max(), 0.02);
        Assert.Equal(-0.5 * deemphasisGain, settled.Min(), 0.02);

        int risingCrossings = 0;
        for (int n = 1; n < settled.Length; n++)
        {
            if (settled[n - 1] < 0 && settled[n] >= 0)
            {
                risingCrossings++;
            }
        }
        double measuredHz = risingCrossings / ((double)settled.Length / FmDemodulator.AudioSampleRateHz);
        Assert.Equal(ToneHz, measuredHz, 5.0);
    }

    [Fact]
    public void OutputRateIsOneTwentiethOfInput()
    {
        float[] audio = Demodulate(SynthesizeFm(1000, 37_500, 0.5), 32768);
        Assert.InRange(audio.Length, 24_000 - 20, 24_000);
    }

    [Fact]
    public void SplittingIntoOddBlocksDoesNotChangeOutput()
    {
        byte[] iq = SynthesizeFm(3000, 50_000, 0.2);
        float[] whole = Demodulate(iq, iq.Length);
        // The block length is not a multiple of the decimation factor, which checks that state carries over between blocks.
        // ブロック長が間引き率の整数倍ではないので、ブロック間の状態の引き継ぎを検証できる。
        float[] chunked = Demodulate(iq, 2 * 1237);

        Assert.Equal(whole.Length, chunked.Length);
        for (int n = 0; n < whole.Length; n++)
        {
            Assert.Equal(whole[n], chunked[n], 1e-5f);
        }
    }

    [Fact]
    public void RemovesStereoPilot()
    {
        // The 19kHz pilot has a deviation of 7.5kHz; after demodulation it should be filtered out by the audio low-pass.
        // 19kHz パイロット信号の周波数偏移は 7.5kHz。復調後は音声ローパスで除去されるはず。
        float[] audio = Demodulate(SynthesizeFm(19_000, 7_500, 0.3), 32768);
        float[] settled = audio[(FmDemodulator.AudioSampleRateHz / 10)..];
        Assert.True(settled.Max(MathF.Abs) < 0.002f, $"pilot residue {settled.Max(MathF.Abs)}");
    }

    [Fact]
    public void ReportsChannelPowerAndClipping()
    {
        var demodulator = new FmDemodulator();
        byte[] iq = SynthesizeFm(1000, 37_500, 0.1);
        demodulator.Process(iq, new float[FmDemodulator.MaxOutputLength(iq.Length)]);

        // Constant-envelope signal with an amplitude of 60/127.5.
        // 振幅 60/127.5 の定包絡線信号。
        Assert.Equal(20 * Math.Log10(60 / 127.5), demodulator.ChannelPowerDbfs, 0.5);
        Assert.Equal(0, demodulator.ClippedFraction);
    }
}
