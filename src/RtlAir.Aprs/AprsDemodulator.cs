namespace RtlAir.Aprs;

public enum AprsBaud
{
    /// <summary>
    /// 1200 bit/s, two audio tones. The most common kind worldwide.
    /// 1200 bit/s、2 つの音声トーン。世界的に最も一般的な方式。
    /// </summary>
    Afsk1200,
    /// <summary>
    /// 9600 bit/s, direct frequency-shift keying.
    /// 9600 bit/s、直接 FSK。
    /// </summary>
    Fsk9600,
}

/// <summary>
/// Finds AX.25 frames in 8-bit IQ sampled at 960kHz.
/// The device must be tuned to the channel frequency plus <see cref="HardwareOffsetHz"/>.
/// 960kHz でサンプリングした 8 ビット IQ から AX.25 フレームを見つける。
/// デバイスはチャンネルの周波数に <see cref="HardwareOffsetHz"/> を足した周波数に同調させること。
/// </summary>
public sealed class AprsDemodulator
{
    public const uint SampleRateHz = FmBaseband.InputSampleRateHz;
    public const int HardwareOffsetHz = FmBaseband.HardwareOffsetHz;

    // The same frame found again within this time is the same transmission seen by another decider.
    // この時間内に同じフレームがもう一度見つかったら、同じ送信を別の判定器が拾ったもの。
    private const long DuplicateWindowSamples = FmBaseband.OutputSampleRateHz / 4;

    private readonly FmBaseband _baseband;
    private readonly IModem _modem;
    private readonly List<byte[]> _pending = [];
    private readonly List<(byte[] Frame, long Time)> _recent = [];
    private long _time;

    public AprsDemodulator(AprsBaud baud)
    {
        Baud = baud;
        if (baud == AprsBaud.Afsk1200)
        {
            _baseband = new FmBaseband(channelCutoffHz: 7_500, deviationHz: 3_000);
            _modem = new Afsk1200Modem(_pending.Add);
        }
        else
        {
            _baseband = new FmBaseband(channelCutoffHz: 9_000, deviationHz: 3_000);
            _modem = new Fsk9600Modem(_pending.Add);
        }
    }

    public AprsBaud Baud { get; }

    /// <summary>
    /// Number of intact frames found so far.
    /// これまでに見つけた、壊れていないフレームの数。
    /// </summary>
    public long FramesDecoded { get; private set; }

    /// <summary>
    /// In-channel power of the most recent block, in dBFS. Shows whether anything is on the air, decoded or not.
    /// 直近のブロックのチャンネル内電力。単位は dBFS。復号できたかどうかに関係なく、電波が出ているかが分かる。
    /// </summary>
    public double ChannelPowerDbfs => _baseband.ChannelPowerDbfs;

    /// <summary>
    /// How much stronger the channel is than the frequencies right next to it, in dB, for the most recent block.
    /// 直近のブロックについて、チャンネル内がすぐ隣の周波数に比べてどれだけ強いか（dB）。
    /// </summary>
    public double ChannelExcessDb => _baseband.ChannelExcessDb;

    public void Process(ReadOnlySpan<byte> iq, Action<Ax25Frame> onFrame)
    {
        ReadOnlySpan<float> baseband = _baseband.Process(iq);
        _modem.Process(baseband);
        _time += baseband.Length;
        if (_pending.Count == 0)
        {
            return;
        }

        _recent.RemoveAll(r => _time - r.Time > DuplicateWindowSamples);
        foreach (byte[] bytes in _pending)
        {
            if (_recent.Any(r => r.Frame.AsSpan().SequenceEqual(bytes)))
            {
                continue;
            }
            _recent.Add((bytes, _time));
            if (Ax25Frame.Parse(bytes) is { } frame)
            {
                FramesDecoded++;
                onFrame(frame);
            }
        }
        _pending.Clear();
    }
}
