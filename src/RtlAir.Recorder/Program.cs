// Records a stretch of IQ data to a file and roughly checks whether there is a signal on the channel.
// Usage: RtlAir.Recorder [frequency_MHz=80.0] [seconds=5] [gain_dB|auto=auto]
// IQ データを一定時間ファイルに記録し、チャンネルに信号があるかを大まかに確認する。
// 使い方：RtlAir.Recorder [周波数MHz=80.0] [秒数=5] [ゲインdB|auto=auto]

using System.Globalization;
using System.Numerics;
using RtlAir.Device;

const uint SampleRateHz = 960_000;

if (args.Length > 0 && args[0] is "adsb" or "aprs" or "aprs-file")
{
    try
    {
        return args[0] switch
        {
            "adsb" => RtlAir.Recorder.AdsbCommand.Run(args),
            "aprs" => RtlAir.Recorder.AprsCommand.Run(args),
            _ => RtlAir.Recorder.AprsCommand.RunFile(args),
        };
    }
    catch (Exception ex) when (ex is RtlSdrException or DllNotFoundException)
    {
        Console.Error.WriteLine($"Error: {ex.Message}");
        return 1;
    }
}

double frequencyMhz = args.Length > 0 ? double.Parse(args[0], CultureInfo.InvariantCulture) : 80.0;
double seconds = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 5.0;
string gainArg = args.Length > 2 ? args[2] : "auto";

try
{
    IReadOnlyList<string> devices = RtlSdrDevice.ListDevices();
    Console.WriteLine($"Device count: {devices.Count}");
    for (int i = 0; i < devices.Count; i++)
    {
        Console.WriteLine($"  {i}: {devices[i]}");
    }

    using RtlSdrDevice device = RtlSdrDevice.Open();
    device.SampleRateHz = SampleRateHz;
    device.CenterFrequencyHz = (uint)Math.Round(frequencyMhz * 1e6);
    if (gainArg == "auto")
    {
        device.SetAutoGain();
    }
    else
    {
        device.SetManualGain(double.Parse(gainArg, CultureInfo.InvariantCulture));
    }

    Console.WriteLine($"Frequency: {device.CenterFrequencyHz / 1e6:F3} MHz");
    Console.WriteLine($"Sample rate: {device.SampleRateHz} Hz");
    Console.WriteLine($"Gain: {(gainArg == "auto" ? "auto" : $"{device.TunerGainDb:F1} dB")}");
    Console.WriteLine($"Supported gain steps: {string.Join(" ", device.GetSupportedGainsDb().Select(g => g.ToString("F1", CultureInfo.InvariantCulture)))}");

    Directory.CreateDirectory("recordings");
    string path = Path.Combine(
        "recordings",
        string.Create(CultureInfo.InvariantCulture, $"iq_{frequencyMhz:F1}MHz_{SampleRateHz / 1000}k_{DateTime.Now:yyyyMMdd_HHmmss}.cu8"));

    long targetBytes = (long)(seconds * SampleRateHz) * 2;
    long written = 0;
    using var done = new ManualResetEventSlim();
    var clock = System.Diagnostics.Stopwatch.StartNew();

    using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
    {
        device.Start(iq =>
        {
            long remaining = targetBytes - written;
            if (remaining <= 0)
            {
                return;
            }
            int take = (int)Math.Min(remaining, iq.Length);
            file.Write(iq[..take]);
            written += take;
            if (written >= targetBytes)
            {
                done.Set();
            }
        });

        bool finished = done.Wait(TimeSpan.FromSeconds(seconds + 5));
        clock.Stop();
        device.Stop();
        if (!finished)
        {
            Console.WriteLine("Warning: timed out; the device did not deliver enough data.");
        }
    }

    Console.WriteLine();
    Console.WriteLine($"Written: {path}");
    Console.WriteLine($"Bytes: {written} (target {targetBytes}), elapsed {clock.Elapsed.TotalSeconds:F2} s");
    Console.WriteLine($"Measured rate: {written / 2 / clock.Elapsed.TotalSeconds:F0} samples/s (includes startup delay; slightly below the nominal value is normal)");

    Analyze(path);
    return 0;
}
catch (Exception ex) when (ex is RtlSdrException or DllNotFoundException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

// Gathers level statistics and compares the power inside the channel (±100kHz) with the power outside it to judge whether there is a station at the center frequency.
// レベルを集計し、チャンネル内（±100kHz）とチャンネル外の電力を比べて、中心周波数に放送局があるかを判断する。
static void Analyze(string path)
{
    const int FftSize = 1024;
    byte[] data = File.ReadAllBytes(path);
    int sampleCount = data.Length / 2;
    if (sampleCount < FftSize)
    {
        Console.WriteLine("Too little data to analyze.");
        return;
    }

    double sumI = 0, sumQ = 0, sumPower = 0;
    long clipped = 0;
    for (int n = 0; n < sampleCount; n++)
    {
        byte rawI = data[2 * n], rawQ = data[2 * n + 1];
        double i = (rawI - 127.5) / 127.5, q = (rawQ - 127.5) / 127.5;
        sumI += i;
        sumQ += q;
        sumPower += i * i + q * q;
        if (rawI is 0 or 255 || rawQ is 0 or 255)
        {
            clipped++;
        }
    }

    Console.WriteLine();
    Console.WriteLine("Levels:");
    Console.WriteLine($"  Average power: {10 * Math.Log10(sumPower / sampleCount):F1} dBFS");
    Console.WriteLine($"  DC offset: I {sumI / sampleCount:+0.000;-0.000}, Q {sumQ / sampleCount:+0.000;-0.000}");
    Console.WriteLine($"  Clipped samples: {100.0 * clipped / sampleCount:F2}%");

    // Averaged power spectrum
    // 平均パワースペクトル
    var window = new double[FftSize];
    for (int k = 0; k < FftSize; k++)
    {
        window[k] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * k / FftSize);
    }
    var spectrum = new double[FftSize];
    var frame = new Complex[FftSize];
    int frames = Math.Min(sampleCount / FftSize, 2000);
    int stride = sampleCount / frames;
    for (int f = 0; f < frames; f++)
    {
        int start = f * stride;
        for (int k = 0; k < FftSize; k++)
        {
            int n = start + k;
            frame[k] = new Complex((data[2 * n] - 127.5) * window[k], (data[2 * n + 1] - 127.5) * window[k]);
        }
        Fft(frame);
        for (int k = 0; k < FftSize; k++)
        {
            spectrum[k] += frame[k].Real * frame[k].Real + frame[k].Imaginary * frame[k].Imaginary;
        }
    }

    double binHz = (double)SampleRateHz / FftSize;
    var inBand = new List<double>();
    var outOfBand = new List<double>();
    for (int k = 0; k < FftSize; k++)
    {
        double offsetHz = Math.Abs((k < FftSize / 2 ? k : k - FftSize) * binHz);
        if (offsetHz is > 2_000 and <= 100_000)
        {
            inBand.Add(spectrum[k]);
        }
        else if (offsetHz > 150_000)
        {
            outOfBand.Add(spectrum[k]);
        }
    }
    // There may be adjacent stations outside the channel, so a lower quantile is used as the noise floor.
    // チャンネル外には隣接局があるかもしれないので、低めの分位点をノイズフロアとする。
    outOfBand.Sort();
    double noiseFloor = outOfBand[outOfBand.Count / 5];
    double channelToNoiseDb = 10 * Math.Log10(inBand.Average() / noiseFloor);

    Console.WriteLine();
    Console.WriteLine($"In channel (±100kHz) above noise floor: {channelToNoiseDb:F1} dB");
    Console.WriteLine(channelToNoiseDb switch
    {
        >= 20 => "Verdict: there is a clear signal at the center frequency.",
        >= 8 => "Verdict: there is a signal at the center frequency, but it is weak.",
        _ => "Verdict: no clear signal seen at the center frequency.",
    });
}

// In-place radix-2 FFT; the length must be a power of 2.
// インプレースの基数 2 FFT。長さは 2 のべき乗でなければならない。
static void Fft(Complex[] x)
{
    int n = x.Length;
    for (int i = 1, j = 0; i < n; i++)
    {
        int bit = n >> 1;
        for (; (j & bit) != 0; bit >>= 1)
        {
            j ^= bit;
        }
        j ^= bit;
        if (i < j)
        {
            (x[i], x[j]) = (x[j], x[i]);
        }
    }
    for (int len = 2; len <= n; len <<= 1)
    {
        Complex step = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
        for (int i = 0; i < n; i += len)
        {
            Complex w = Complex.One;
            for (int k = 0; k < len / 2; k++)
            {
                Complex u = x[i + k], v = x[i + k + len / 2] * w;
                x[i + k] = u + v;
                x[i + k + len / 2] = u - v;
                w *= step;
            }
        }
    }
}
