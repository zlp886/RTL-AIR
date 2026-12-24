using System.Text;
using RtlAir.Aprs;

namespace RtlAir.Aprs.Tests;

/// <summary>
/// Builds what a transmitter would send, so that the receiving side can be tested without a radio.
/// 送信機が送るはずのものを組み立てる。無線機なしで受信側をテストするためのもの。
/// </summary>
internal static class TestSignal
{
    private const int SampleRateHz = 960_000;
    private const double DeviationHz = 3_000;
    // The receiver expects the channel a quarter of the sample rate above the center.
    // 受信側は、チャンネルが中心からサンプルレートの 4 分の 1 だけ上にあることを前提にしている。
    private const double CarrierHz = SampleRateHz / 4.0;

    public static byte[] Frame(string source, string destination, string[] path, string info, bool[]? repeated = null)
    {
        var bytes = new List<byte>();
        string[] addresses = [destination, source, .. path];
        for (int n = 0; n < addresses.Length; n++)
        {
            string[] parts = addresses[n].Split('-');
            foreach (char c in parts[0].PadRight(6))
            {
                bytes.Add((byte)(c << 1));
            }
            int ssid = parts.Length > 1 ? int.Parse(parts[1]) : 0;
            bool isRepeated = n >= 2 && repeated is not null && repeated[n - 2];
            bytes.Add((byte)(0x60 | (ssid << 1) | (isRepeated ? 0x80 : 0) | (n == addresses.Length - 1 ? 1 : 0)));
        }
        bytes.Add(0x03);
        bytes.Add(0xF0);
        bytes.AddRange(Encoding.UTF8.GetBytes(info));
        return [.. bytes];
    }

    /// <summary>
    /// The data bits of a transmission: flags, the frame with its check sequence and stuffed zeros, flags.
    /// 送信 1 回分のデータビット：フラグ、チェックシーケンスと挿入された 0 を含むフレーム、フラグ。
    /// </summary>
    public static List<bool> DataBits(byte[] frame, int leadingFlags = 30, int trailingFlags = 3)
    {
        var bits = new List<bool>();
        void Flag()
        {
            for (int n = 0; n < 8; n++)
            {
                bits.Add((0x7E >> n & 1) != 0);
            }
        }

        for (int n = 0; n < leadingFlags; n++)
        {
            Flag();
        }
        ushort fcs = (ushort)~Fcs.Register(frame);
        int ones = 0;
        foreach (byte value in (byte[])[.. frame, (byte)fcs, (byte)(fcs >> 8)])
        {
            for (int n = 0; n < 8; n++)
            {
                bool bit = (value >> n & 1) != 0;
                bits.Add(bit);
                ones = bit ? ones + 1 : 0;
                if (ones == 5)
                {
                    bits.Add(false);
                    ones = 0;
                }
            }
        }
        for (int n = 0; n < trailingFlags; n++)
        {
            Flag();
        }
        return bits;
    }

    // A 0 changes the level, a 1 keeps it.
    // 0 でレベルが変わり、1 では変わらない。
    public static List<bool> Nrzi(List<bool> bits)
    {
        var levels = new List<bool>();
        bool level = false;
        foreach (bool bit in bits)
        {
            if (!bit)
            {
                level = !level;
            }
            levels.Add(level);
        }
        return levels;
    }

    public static List<bool> Scramble(List<bool> bits)
    {
        var output = new List<bool>();
        uint register = 0;
        foreach (bool bit in bits)
        {
            uint scrambled = ((bit ? 1u : 0u) ^ (register >> 11) ^ (register >> 16)) & 1;
            register = (register << 1) | scrambled;
            output.Add(scrambled != 0);
        }
        return output;
    }

    /// <param name="spaceGain">
    /// Loudness of the 2200Hz tone compared with the 1200Hz tone.
    /// 1200Hz のトーンに対する 2200Hz のトーンの大きさ。
    /// </param>
    public static double[] Afsk1200Audio(byte[] frame, double spaceGain = 1)
    {
        List<bool> levels = Nrzi(DataBits(frame));
        const int SamplesPerBit = SampleRateHz / 1200;
        var audio = new double[levels.Count * SamplesPerBit];
        double phase = 0;
        for (int n = 0; n < audio.Length; n++)
        {
            bool mark = levels[n / SamplesPerBit];
            phase += 2 * Math.PI * (mark ? 1200 : 2200) / SampleRateHz;
            audio[n] = Math.Cos(phase) * (mark ? 1 : spaceGain);
        }
        return audio;
    }

    public static double[] Fsk9600Audio(byte[] frame)
    {
        List<bool> levels = Scramble(Nrzi(DataBits(frame, leadingFlags: 60)));
        const int SamplesPerBit = SampleRateHz / 9600;
        var square = new double[levels.Count * SamplesPerBit];
        for (int n = 0; n < square.Length; n++)
        {
            square[n] = levels[n / SamplesPerBit] ? 1 : -1;
        }
        // Round the edges the way a transmitter's filter does: two passes of a moving average.
        // 送信機のフィルタと同じように角を丸める：移動平均を 2 回かける。
        return Smooth(Smooth(square, 60), 60);
    }

    private static double[] Smooth(double[] input, int width)
    {
        var output = new double[input.Length];
        double sum = 0;
        for (int n = 0; n < input.Length; n++)
        {
            sum += input[n];
            if (n >= width)
            {
                sum -= input[n - width];
            }
            output[n] = sum / width;
        }
        return output;
    }

    /// <summary>
    /// Frequency-modulates the audio and returns 8-bit IQ, with silence (noise only) before and after.
    /// 音声で周波数変調し、8 ビットの IQ を返す。前後には無信号（雑音だけ）の区間を付ける。
    /// </summary>
    public static byte[] ToIq(double[] audio, double amplitude = 40, double noise = 8, double offsetHz = 0, int seed = 1)
    {
        const int Padding = SampleRateHz / 20;
        var random = new Random(seed);
        var iq = new byte[2 * (audio.Length + 2 * Padding)];
        double phase = 0;
        for (int n = 0; n < iq.Length / 2; n++)
        {
            int k = n - Padding;
            double i = 0, q = 0;
            if (k >= 0 && k < audio.Length)
            {
                phase += 2 * Math.PI * (CarrierHz + offsetHz + DeviationHz * audio[k]) / SampleRateHz;
                i = amplitude * Math.Cos(phase);
                q = amplitude * Math.Sin(phase);
            }
            iq[2 * n] = (byte)Math.Clamp(Math.Round(127.5 + i + noise * Gaussian(random)), 0, 255);
            iq[2 * n + 1] = (byte)Math.Clamp(Math.Round(127.5 + q + noise * Gaussian(random)), 0, 255);
        }
        return iq;
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

    /// <summary>
    /// Feeds the IQ to a demodulator in blocks the size the device delivers, and returns the frames it found.
    /// デバイスが渡すのと同じ大きさのブロックで IQ を復調器に与え、見つかったフレームを返す。
    /// </summary>
    public static List<Ax25Frame> Receive(AprsBaud baud, byte[] iq)
    {
        var demodulator = new AprsDemodulator(baud);
        var frames = new List<Ax25Frame>();
        const int Block = 32768;
        for (int offset = 0; offset < iq.Length; offset += Block)
        {
            demodulator.Process(iq.AsSpan(offset, Math.Min(Block, iq.Length - offset)), frames.Add);
        }
        return frames;
    }
}
