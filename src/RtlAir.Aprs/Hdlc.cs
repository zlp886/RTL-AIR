namespace RtlAir.Aprs;

/// <summary>
/// The 16-bit frame check sequence of AX.25 (CRC-16/X-25).
/// AX.25 の 16 ビットのフレームチェックシーケンス（CRC-16/X-25）。
/// </summary>
public static class Fcs
{
    /// <summary>
    /// Value of the register after running over a frame together with its check sequence, when the frame is intact.
    /// フレームとそのチェックシーケンスを通した後のレジスタの値。フレームが壊れていなければこの値になる。
    /// </summary>
    public const ushort GoodResidue = 0xF0B8;

    /// <summary>
    /// The raw register. The check sequence appended to a frame is the complement of it, low byte first.
    /// レジスタの生の値。フレームに付けるチェックシーケンスはこれを反転したもので、下位バイトが先。
    /// </summary>
    public static ushort Register(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0x8408) : (ushort)(crc >> 1);
            }
        }
        return crc;
    }
}

/// <summary>
/// Finds frames in a stream of bits: looks for the flag 01111110, removes the stuffed zeros and checks the frame check sequence.
/// The bits are the data bits, after NRZI decoding.
/// ビット列からフレームを見つける：フラグ 01111110 を探し、挿入された 0 を取り除き、フレームチェックシーケンスを確認する。
/// 入力は NRZI を復号した後のデータビット。
/// </summary>
/// <param name="onFrame">
/// Called with each intact frame, without the check sequence.
/// 壊れていないフレームごとに呼ばれる。チェックシーケンスは含まない。
/// </param>
public sealed class HdlcDeframer(Action<byte[]> onFrame)
{
    private const int MaxFrameBytes = 400;
    // Two addresses, the control byte and the check sequence.
    // アドレス 2 つ、制御バイト、チェックシーケンス。
    private const int MinFrameBytes = 17;
    // By the time a flag is recognized, its leading 0 and five of its 1s have already been stored as data.
    // フラグだと分かった時点で、その先頭の 0 と 1 のうち 5 個は、すでにデータとして格納されている。
    private const int FlagBitsStored = 6;

    private readonly byte[] _buffer = new byte[MaxFrameBytes];
    private int _bitCount;
    private int _ones;
    private bool _inFrame;

    public void Bit(bool bit)
    {
        if (bit)
        {
            _ones++;
            if (_ones >= 7)
            {
                // Seven 1s in a row never occur inside a frame: the frame is aborted.
                // フレームの中で 1 が 7 個続くことはない。フレームは中断された。
                _inFrame = false;
            }
            else if (_ones <= 5)
            {
                Append(true);
            }
            return;
        }

        if (_ones == 6)
        {
            if (_inFrame)
            {
                EndFrame();
            }
            _inFrame = true;
            _bitCount = 0;
        }
        else if (_ones != 5)
        {
            // A 0 after exactly five 1s was inserted by the sender and is dropped.
            // 1 がちょうど 5 個続いた後の 0 は送信側が挿入したものなので捨てる。
            Append(false);
        }
        _ones = 0;
    }

    private void Append(bool bit)
    {
        if (!_inFrame)
        {
            return;
        }
        if (_bitCount >= MaxFrameBytes * 8)
        {
            _inFrame = false;
            return;
        }
        // Bytes are sent least significant bit first.
        // バイトは最下位ビットから送られる。
        int index = _bitCount >> 3, position = _bitCount & 7;
        if (position == 0)
        {
            _buffer[index] = 0;
        }
        if (bit)
        {
            _buffer[index] |= (byte)(1 << position);
        }
        _bitCount++;
    }

    private void EndFrame()
    {
        int bits = _bitCount - FlagBitsStored;
        if (bits < MinFrameBytes * 8 || bits % 8 != 0)
        {
            return;
        }
        int length = bits / 8;
        if (Fcs.Register(_buffer.AsSpan(0, length)) == Fcs.GoodResidue)
        {
            onFrame(_buffer.AsSpan(0, length - 2).ToArray());
        }
    }
}
