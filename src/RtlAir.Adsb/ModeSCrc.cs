namespace RtlAir.Adsb;

/// <summary>
/// The 24-bit check of Mode S. The last 3 bytes of a 112-bit message are the check code; a remainder of 0 over the whole message means no error.
/// Mode S の 24 ビット検査。112 ビットのメッセージの末尾 3 バイトが検査符号で、メッセージ全体の剰余が 0 なら誤りなし。
/// </summary>
public static class ModeSCrc
{
    public const int LongFrameBytes = 14;
    private const int LongFrameBits = LongFrameBytes * 8;
    private const uint Generator = 0x1FFF409;

    // SingleBitSyndromes[i] is the remainder when "only bit i is in error"; it is used to correct single-bit errors.
    // SingleBitSyndromes[i] は「第 i ビットだけが誤っている」ときの剰余。1 ビットの誤りを訂正するのに使う。
    private static readonly uint[] SingleBitSyndromes = BuildSyndromes();

    public static uint Remainder(ReadOnlySpan<byte> frame)
    {
        uint crc = 0;
        foreach (byte value in frame)
        {
            crc ^= (uint)value << 16;
            for (int bit = 0; bit < 8; bit++)
            {
                crc <<= 1;
                if ((crc & 0x1000000) != 0)
                {
                    crc ^= Generator;
                }
            }
        }
        return crc & 0xFFFFFF;
    }

    /// <summary>
    /// Checks a 112-bit message; if exactly one bit is in error, corrects it in place.
    /// 112 ビットのメッセージを検査する。ちょうど 1 ビットだけ誤っている場合は、その場で訂正する。
    /// </summary>
    /// <returns>
    /// The message has no error, or has been corrected.
    /// メッセージに誤りがない、または訂正済みである。
    /// </returns>
    public static bool CheckAndFix(Span<byte> frame)
    {
        uint remainder = Remainder(frame);
        if (remainder == 0)
        {
            return true;
        }
        int bit = Array.IndexOf(SingleBitSyndromes, remainder);
        // The first 5 bits are the message type; changing them amounts to switching to a different kind of message, so such a "correction" cannot be trusted.
        // 先頭 5 ビットはメッセージの種類で、ここを変えると別の種類のメッセージに替わってしまうため、そのような「訂正」は信用できない。
        if (bit < 5)
        {
            return false;
        }
        frame[bit / 8] ^= (byte)(0x80 >> (bit % 8));
        return true;
    }

    private static uint[] BuildSyndromes()
    {
        var syndromes = new uint[LongFrameBits];
        var frame = new byte[LongFrameBytes];
        for (int bit = 0; bit < LongFrameBits; bit++)
        {
            Array.Clear(frame);
            frame[bit / 8] = (byte)(0x80 >> (bit % 8));
            syndromes[bit] = Remainder(frame);
        }
        return syndromes;
    }
}
