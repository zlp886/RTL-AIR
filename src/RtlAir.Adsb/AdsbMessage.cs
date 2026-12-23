namespace RtlAir.Adsb;

/// <summary>
/// A single decoded ADS-B message. Fields the message does not carry are null.
/// デコード済みの ADS-B メッセージ 1 件。メッセージに含まれないフィールドは null。
/// </summary>
public sealed record AdsbMessage
{
    /// <summary>
    /// The aircraft's 24-bit ICAO address, globally unique.
    /// 航空機の 24 ビット ICAO アドレス。全世界で一意。
    /// </summary>
    public required uint Icao { get; init; }

    /// <summary>
    /// The message type code (1–31), which determines what the message carries.
    /// メッセージのタイプコード（1–31）。メッセージに何が入っているかはこれで決まる。
    /// </summary>
    public required int TypeCode { get; init; }

    /// <summary>
    /// Flight number or registration, up to 8 characters.
    /// 便名または登録記号。最大 8 文字。
    /// </summary>
    public string? Callsign { get; init; }

    /// <summary>
    /// Altitude in feet.
    /// 高度（フィート）。
    /// </summary>
    public int? AltitudeFeet { get; init; }

    /// <summary>
    /// Position in compact encoding (CPR); it has to be combined with a reference point to recover latitude and longitude.
    /// 圧縮符号化（CPR）された位置。緯度経度に戻すには基準点と組み合わせる必要がある。
    /// </summary>
    public CprPosition? Position { get; init; }

    /// <summary>
    /// Ground speed in knots.
    /// 対地速度（ノット）。
    /// </summary>
    public double? GroundSpeedKnots { get; init; }

    /// <summary>
    /// Track direction in degrees, 0 at due north, clockwise.
    /// 航跡の方位（度）。北が 0 で時計回り。
    /// </summary>
    public double? TrackDegrees { get; init; }

    /// <summary>
    /// Vertical rate in feet per minute; positive means climbing.
    /// 昇降率（フィート/分）。正の値は上昇。
    /// </summary>
    public int? VerticalRateFpm { get; init; }

    public string IcaoHex => Icao.ToString("X6");
}

/// <param name="IsOdd">
/// Odd/even flag; the two encodings use slightly different grids.
/// 奇数/偶数フラグ。2 種類の符号化ではグリッドがわずかに異なる。
/// </param>
/// <param name="Latitude">
/// 17-bit encoded latitude, already divided by 2^17, range 0–1.
/// 緯度の 17 ビット符号。2^17 で割ってあり、範囲は 0–1。
/// </param>
/// <param name="Longitude">
/// 17-bit encoded longitude, already divided by 2^17, range 0–1.
/// 経度の 17 ビット符号。2^17 で割ってあり、範囲は 0–1。
/// </param>
public readonly record struct CprPosition(bool IsOdd, double Latitude, double Longitude);

public static class AdsbDecoder
{
    private const string CallsignCharacters = "#ABCDEFGHIJKLMNOPQRSTUVWXYZ##### ###############0123456789######";

    /// <summary>
    /// Decodes a 112-bit message that has passed the check. Only ADS-B (downlink formats 17 and 18) is handled; anything else returns null.
    /// 検査に通った 112 ビットのメッセージをデコードする。ADS-B（ダウンリンクフォーマット 17 と 18）だけを扱い、それ以外は null を返す。
    /// </summary>
    public static AdsbMessage? Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != ModeSCrc.LongFrameBytes)
        {
            return null;
        }
        int downlinkFormat = frame[0] >> 3;
        if (downlinkFormat is not (17 or 18))
        {
            return null;
        }

        uint icao = (uint)(frame[1] << 16 | frame[2] << 8 | frame[3]);
        // The message body is 56 bits and starts at the 5th byte.
        // メッセージ本体は 56 ビットで、5 バイト目から始まる。
        ReadOnlySpan<byte> body = frame.Slice(4, 7);
        int typeCode = body[0] >> 3;
        var message = new AdsbMessage { Icao = icao, TypeCode = typeCode };

        return typeCode switch
        {
            >= 1 and <= 4 => message with { Callsign = DecodeCallsign(body) },
            (>= 9 and <= 18) or (>= 20 and <= 22) => message with
            {
                AltitudeFeet = typeCode <= 18 ? DecodeBarometricAltitude(body) : null,
                Position = new CprPosition(
                    IsOdd: Bits(body, 21, 1) == 1,
                    Latitude: Bits(body, 22, 17) / 131072.0,
                    Longitude: Bits(body, 39, 17) / 131072.0),
            },
            19 => DecodeVelocity(message, body),
            _ => message,
        };
    }

    private static string DecodeCallsign(ReadOnlySpan<byte> body)
    {
        Span<char> characters = stackalloc char[8];
        for (int i = 0; i < 8; i++)
        {
            characters[i] = CallsignCharacters[(int)Bits(body, 8 + 6 * i, 6)];
        }
        return new string(characters).Replace("#", "").Trim();
    }

    private static int? DecodeBarometricAltitude(ReadOnlySpan<byte> body)
    {
        uint raw = Bits(body, 8, 12);
        if (raw == 0)
        {
            return null;
        }
        // The 8th bit (the Q bit) being 1 means the encoding with 25-foot steps, which practically all aircraft use today.
        // 第 8 ビット（Q ビット）が 1 なら 25 フィート刻みの符号化で、現在の航空機はほぼすべてこれを使う。
        if ((raw & 0x10) == 0)
        {
            return null;
        }
        uint value = (raw & 0xFE0) >> 1 | (raw & 0x00F);
        return (int)value * 25 - 1000;
    }

    private static AdsbMessage DecodeVelocity(AdsbMessage message, ReadOnlySpan<byte> body)
    {
        int subtype = body[0] & 0x07;
        // Subtypes 1 and 2 are ground speed (2 is supersonic, with the unit scaled up 4 times); 3 and 4 are airspeed, which is not handled here.
        // サブタイプ 1、2 は対地速度（2 は超音速用で、単位が 4 倍になる）。3、4 は対気速度で、ここでは扱わない。
        if (subtype is not (1 or 2))
        {
            return message;
        }
        int scale = subtype == 2 ? 4 : 1;
        uint eastWest = Bits(body, 14, 10), northSouth = Bits(body, 25, 10);
        uint verticalRate = Bits(body, 37, 9);
        int? verticalRateFpm = verticalRate == 0
            ? null
            : ((int)verticalRate - 1) * 64 * (Bits(body, 36, 1) == 1 ? -1 : 1);
        if (eastWest == 0 || northSouth == 0)
        {
            return message with { VerticalRateFpm = verticalRateFpm };
        }

        // A direction bit of 1 means westward or southward.
        // 方向ビットが 1 なら西向き、南向き。
        double east = ((int)eastWest - 1) * scale * (Bits(body, 13, 1) == 1 ? -1 : 1);
        double north = ((int)northSouth - 1) * scale * (Bits(body, 24, 1) == 1 ? -1 : 1);
        double track = Math.Atan2(east, north) * 180 / Math.PI;
        return message with
        {
            GroundSpeedKnots = Math.Sqrt(east * east + north * north),
            TrackDegrees = track < 0 ? track + 360 : track,
            VerticalRateFpm = verticalRateFpm,
        };
    }

    /// <summary>
    /// Extracts a run of consecutive bits from the body; start counts from 0, most significant bit first.
    /// 本体から連続したビット列を取り出す。start は 0 から数え、上位ビットが先。
    /// </summary>
    private static uint Bits(ReadOnlySpan<byte> body, int start, int count)
    {
        uint value = 0;
        for (int i = start; i < start + count; i++)
        {
            value = value << 1 | (uint)(body[i / 8] >> (7 - i % 8) & 1);
        }
        return value;
    }
}
