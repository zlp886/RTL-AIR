using System.Text;

namespace RtlAir.Aprs;

/// <param name="Repeated">
/// For a digipeater: the frame has already passed through it.
/// 中継局の場合：フレームがすでにそこを通過している。
/// </param>
public readonly record struct Ax25Address(string Callsign, int Ssid, bool Repeated)
{
    public override string ToString() => Ssid == 0 ? Callsign : $"{Callsign}-{Ssid}";
}

/// <summary>
/// One AX.25 frame: who sent it, to whom, through which digipeaters, and the content.
/// AX.25 フレーム 1 つ：送信元、宛先、経由した中継局、内容。
/// </summary>
public sealed class Ax25Frame
{
    private const int AddressLength = 7;
    private const int MaxDigipeaters = 8;

    public required Ax25Address Destination { get; init; }
    public required Ax25Address Source { get; init; }
    public required IReadOnlyList<Ax25Address> Digipeaters { get; init; }

    /// <summary>
    /// True for an unnumbered information frame without a layer 3 protocol, the only kind APRS uses.
    /// レイヤ 3 プロトコルなしの非番号制情報フレームなら true。APRS が使うのはこの種類だけ。
    /// </summary>
    public required bool IsUi { get; init; }

    /// <summary>
    /// The content. Empty when <see cref="IsUi"/> is false.
    /// 内容。<see cref="IsUi"/> が false のときは空。
    /// </summary>
    public required byte[] Info { get; init; }

    /// <param name="data">
    /// The frame without flags and without the check sequence.
    /// フラグとチェックシーケンスを除いたフレーム。
    /// </param>
    /// <returns>
    /// Null when the addresses are not valid.
    /// アドレスが正しくなければ null。
    /// </returns>
    public static Ax25Frame? Parse(ReadOnlySpan<byte> data)
    {
        var addresses = new List<Ax25Address>();
        int offset = 0;
        bool last = false;
        while (!last)
        {
            if (addresses.Count == 2 + MaxDigipeaters || data.Length < offset + AddressLength
                || !TryReadAddress(data.Slice(offset, AddressLength), out Ax25Address address, out last))
            {
                return null;
            }
            addresses.Add(address);
            offset += AddressLength;
        }
        if (addresses.Count < 2 || data.Length <= offset)
        {
            return null;
        }

        bool isUi = data.Length >= offset + 2 && data[offset] == 0x03 && data[offset + 1] == 0xF0;
        return new Ax25Frame
        {
            Destination = addresses[0],
            Source = addresses[1],
            Digipeaters = addresses.GetRange(2, addresses.Count - 2),
            IsUi = isUi,
            Info = isUi ? data[(offset + 2)..].ToArray() : [],
        };
    }

    // Six characters, each shifted left by one bit, then a byte holding the number after the dash,
    // the "already repeated" bit and the bit that marks the last address.
    // 1 ビット左にシフトした文字が 6 個、続いて 1 バイト。この 1 バイトにはハイフンの後の番号、
    // 「中継済み」ビット、最後のアドレスを示すビットが入っている。
    private static bool TryReadAddress(ReadOnlySpan<byte> bytes, out Ax25Address address, out bool last)
    {
        address = default;
        last = false;
        Span<char> text = stackalloc char[6];
        for (int n = 0; n < 6; n++)
        {
            char c = (char)(bytes[n] >> 1);
            if ((bytes[n] & 1) != 0 || !(c is ' ' or (>= 'A' and <= 'Z') or (>= '0' and <= '9')))
            {
                return false;
            }
            text[n] = c;
        }
        string callsign = new string(text).TrimEnd();
        if (callsign.Length == 0 || callsign.Contains(' '))
        {
            return false;
        }
        address = new Ax25Address(callsign, (bytes[6] >> 1) & 0x0F, (bytes[6] & 0x80) != 0);
        last = (bytes[6] & 1) != 0;
        return true;
    }

    /// <summary>
    /// The digipeater path as text. A star marks the last digipeater the frame has passed through.
    /// 中継経路を文字列にしたもの。星印は、フレームが最後に通過した中継局を示す。
    /// </summary>
    public IReadOnlyList<string> PathText()
    {
        int lastRepeated = -1;
        for (int n = 0; n < Digipeaters.Count; n++)
        {
            if (Digipeaters[n].Repeated)
            {
                lastRepeated = n;
            }
        }
        return [.. Digipeaters.Select((d, n) => n == lastRepeated ? $"{d}*" : d.ToString())];
    }

    /// <summary>
    /// The content as text. Comments are free text; in Japan they are sometimes written in UTF-8 and sometimes in Shift_JIS.
    /// 内容を文字列にしたもの。コメントは自由な文字列で、日本では UTF-8 のことも Shift_JIS のこともある。
    /// </summary>
    public string InfoText() => TextDecoding.Decode(Info);
}

internal static class TextDecoding
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding? StrictShiftJis = CreateShiftJis();

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        foreach (Encoding? encoding in (Encoding?[])[StrictUtf8, StrictShiftJis])
        {
            try
            {
                if (encoding is not null)
                {
                    return encoding.GetString(bytes);
                }
            }
            catch (DecoderFallbackException)
            {
            }
        }
        return Encoding.Latin1.GetString(bytes);
    }

    private static Encoding? CreateShiftJis()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException)
        {
            return null;
        }
    }
}
