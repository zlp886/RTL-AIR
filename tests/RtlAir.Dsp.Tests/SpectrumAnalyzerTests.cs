using RtlAir.Dsp;
using Xunit;

namespace RtlAir.Dsp.Tests;

public class SpectrumAnalyzerTests
{
    private const int SampleRate = DemodulatorRates.InputSampleRateHz;

    private static byte[] Tone(double offsetHz, double amplitude, int samples)
    {
        var iq = new byte[samples * 2];
        for (int n = 0; n < samples; n++)
        {
            double phase = 2 * Math.PI * offsetHz * n / SampleRate;
            iq[2 * n] = (byte)Math.Round(127.5 + 127.5 * amplitude * Math.Cos(phase));
            iq[2 * n + 1] = (byte)Math.Round(127.5 + 127.5 * amplitude * Math.Sin(phase));
        }
        return iq;
    }

    private static float[] Analyze(byte[] iq)
    {
        var analyzer = new SpectrumAnalyzer(1024, framesPerOutput: 2);
        float[]? spectrum = analyzer.Feed(iq);
        Assert.NotNull(spectrum);
        return spectrum;
    }

    [Theory]
    // 1/4 of the sample rate → at the 3/4 position
    // サンプルレートの 1/4 → 3/4 の位置
    [InlineData(240_000, 768)]
    // Negative frequencies are in the left half
    // 負の周波数は左半分
    [InlineData(-240_000, 256)]
    // The center frequency is in the exact middle
    // 中心周波数はちょうど真ん中
    [InlineData(0, 512)]
    public void PeakAppearsAtExpectedBin(double offsetHz, int expectedBin)
    {
        float[] spectrum = Analyze(Tone(offsetHz, 0.5, 16384));
        int peak = Array.IndexOf(spectrum, spectrum.Max());
        Assert.Equal(expectedBin, peak);
    }

    [Fact]
    public void PeakLevelMatchesAmplitudeInDbfs()
    {
        float[] spectrum = Analyze(Tone(240_000, 0.5, 16384));
        Assert.Equal(20 * Math.Log10(0.5), spectrum.Max(), 0.5);
    }

    [Fact]
    public void ReturnsNullUntilEnoughFrames()
    {
        var analyzer = new SpectrumAnalyzer(1024, framesPerOutput: 6);
        byte[] block = Tone(100_000, 0.3, 16384);
        Assert.Null(analyzer.Feed(block));
        Assert.Null(analyzer.Feed(block));
        Assert.NotNull(analyzer.Feed(block));
    }
}
