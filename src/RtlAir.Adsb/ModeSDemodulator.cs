namespace RtlAir.Adsb;

/// <summary>
/// Finds Mode S 112-bit messages in raw IQ at 2MSPS.
/// Messages on 1090MHz use pulse position modulation: each bit takes 1 microsecond (2 samples);
/// high in the first half is 1, high in the second half is 0.
/// Each message is preceded by a fixed 8-microsecond preamble, which is used to find where a message starts.
/// 2MSPS の生の IQ から Mode S の 112 ビットメッセージを見つけ出す。
/// 1090MHz のメッセージはパルス位置変調で、1 ビットは 1 マイクロ秒（2 サンプル）。前半が高ければ 1、後半が高ければ 0。
/// 各メッセージの前には 8 マイクロ秒の固定プリアンブルがあり、これを手がかりにメッセージの先頭を見つける。
/// </summary>
public sealed class ModeSDemodulator
{
    public const int SampleRateHz = 2_000_000;

    private const int PreambleSamples = 16;
    private const int FrameBits = ModeSCrc.LongFrameBytes * 8;
    private const int FrameSamples = PreambleSamples + 2 * FrameBits;

    // A lookup table turns a pair of 8-bit I and Q values into a magnitude, saving a square root per sample.
    // 8 ビットの I、Q の組をテーブル参照で振幅に変換し、サンプルごとの平方根計算を省く。
    private static readonly ushort[] MagnitudeTable = BuildMagnitudeTable();

    private readonly byte[] _frame = new byte[ModeSCrc.LongFrameBytes];
    private ushort[] _magnitude = [];
    // Number of samples left over from the end of the previous block; a message may straddle two blocks.
    // 前のブロックの末尾から持ち越したサンプル数。メッセージが 2 つのブロックにまたがることがある。
    private int _carried;

    /// <summary>
    /// Number of preambles found (including those that then failed the check).
    /// 見つかったプリアンブルの数（その後の検査に通らなかったものを含む）。
    /// </summary>
    public long PreamblesDetected { get; private set; }

    /// <summary>
    /// Number of messages that passed the check (including those with one bit corrected).
    /// 検査に通ったメッセージの数（1 ビット訂正したものを含む）。
    /// </summary>
    public long FramesDecoded { get; private set; }

    /// <summary>
    /// Processes one block of 8-bit unsigned interleaved IQ. onFrame is called once for each message found that passes the check;
    /// the 14 bytes passed in are valid only during the callback.
    /// 8 ビット符号なしのインターリーブ IQ を 1 ブロック処理する。検査に通ったメッセージが見つかるたびに onFrame を 1 回呼び出す。
    /// 渡される 14 バイトはコールバックの間だけ有効。
    /// </summary>
    public void Process(ReadOnlySpan<byte> iq, Action<ReadOnlySpan<byte>> onFrame)
    {
        int sampleCount = iq.Length / 2;
        int total = _carried + sampleCount;
        if (_magnitude.Length < total)
        {
            Array.Resize(ref _magnitude, total);
        }
        Span<ushort> m = _magnitude.AsSpan(0, total);
        for (int n = 0; n < sampleCount; n++)
        {
            m[_carried + n] = MagnitudeTable[iq[2 * n] << 8 | iq[2 * n + 1]];
        }

        int position = 0;
        int limit = total - FrameSamples;
        while (position <= limit)
        {
            if (!IsPreamble(m.Slice(position, PreambleSamples)))
            {
                position++;
                continue;
            }
            PreamblesDetected++;

            ReadOnlySpan<ushort> data = m.Slice(position + PreambleSamples, 2 * FrameBits);
            Array.Clear(_frame);
            for (int bit = 0; bit < FrameBits; bit++)
            {
                if (data[2 * bit] > data[2 * bit + 1])
                {
                    _frame[bit / 8] |= (byte)(0x80 >> (bit % 8));
                }
            }

            // Only ADS-B (downlink formats 17 and 18) is accepted. In other formats the check code has the aircraft address mixed in and cannot be verified on its own.
            // ADS-B（ダウンリンクフォーマット 17、18）だけを受け付ける。他のフォーマットは検査符号に航空機アドレスが混ざっていて、単独では検証できない。
            int downlinkFormat = _frame[0] >> 3;
            if (downlinkFormat is 17 or 18 && ModeSCrc.CheckAndFix(_frame))
            {
                FramesDecoded++;
                onFrame(_frame);
                position += FrameSamples;
            }
            else
            {
                position++;
            }
        }

        // The tail that has not been fully checked is kept for the next block.
        // 調べ終わっていない末尾は次のブロックに持ち越す。
        int remaining = total - position;
        if (remaining > 0)
        {
            m.Slice(position, remaining).CopyTo(m);
        }
        _carried = Math.Max(remaining, 0);
    }

    /// <summary>
    /// Shape of the preamble: samples 0, 2, 7 and 9 are pulses, the rest are low level.
    /// The test follows dump1090: pulses must be higher than the adjacent low samples,
    /// and the low samples must be clearly below the average pulse level.
    /// プリアンブルの形：サンプル 0、2、7、9 がパルスで、残りは低レベル。
    /// 判定方法は dump1090 を踏襲している。パルスは隣の低レベルより高く、低レベルはパルスの平均レベルよりはっきり低くなければならない。
    /// </summary>
    private static bool IsPreamble(ReadOnlySpan<ushort> m)
    {
        if (!(m[0] > m[1] && m[1] < m[2] && m[2] > m[3] && m[3] < m[0]
            && m[4] < m[0] && m[5] < m[0] && m[6] < m[0]
            && m[7] > m[8] && m[8] < m[9] && m[9] > m[6]))
        {
            return false;
        }
        int high = (m[0] + m[2] + m[7] + m[9]) / 6;
        return m[4] < high && m[5] < high
            && m[11] < high && m[12] < high && m[13] < high && m[14] < high;
    }

    private static ushort[] BuildMagnitudeTable()
    {
        var table = new ushort[65536];
        for (int i = 0; i < 256; i++)
        {
            for (int q = 0; q < 256; q++)
            {
                double di = i - 127.5, dq = q - 127.5;
                table[i << 8 | q] = (ushort)Math.Round(Math.Sqrt(di * di + dq * dq) * 360);
            }
        }
        return table;
    }
}
