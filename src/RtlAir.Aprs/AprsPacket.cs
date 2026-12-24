using System.Globalization;

namespace RtlAir.Aprs;

public enum AprsPacketType
{
    Other,
    Position,
    MicE,
    Object,
    Item,
    Weather,
    Message,
    Status,
    Telemetry,
}

/// <summary>
/// One APRS packet with whatever could be read from its content.
/// APRS パケット 1 つと、その内容から読み取れたもの。
/// </summary>
public sealed class AprsPacket
{
    private const double FeetPerMetre = 3.28084;

    private AprsPacket(string source, string destination, IReadOnlyList<string> path, string info)
    {
        Source = source;
        Destination = destination;
        Path = path;
        Info = info;
        Name = source;
    }

    public string Source { get; }
    public string Destination { get; }
    public IReadOnlyList<string> Path { get; }
    public string Info { get; }

    public AprsPacketType Type { get; private set; }

    /// <summary>
    /// What the packet is about: the sender, or the name of the object or item it describes.
    /// パケットが何について述べているか：送信元、またはパケットが記述するオブジェクトやアイテムの名前。
    /// </summary>
    public string Name { get; private set; }

    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public double? CourseDegrees { get; private set; }
    public double? SpeedKnots { get; private set; }
    public double? AltitudeFeet { get; private set; }

    /// <summary>
    /// The two characters that choose the map symbol: the table and the code.
    /// 地図のシンボルを選ぶ 2 文字：テーブルとコード。
    /// </summary>
    public char? SymbolTable { get; private set; }
    public char? SymbolCode { get; private set; }

    /// <summary>
    /// Free text: the comment of a position, the text of a status or of a message.
    /// 自由な文字列：位置のコメント、ステータスやメッセージの本文。
    /// </summary>
    public string? Comment { get; private set; }

    /// <summary>
    /// For a message: who it is addressed to.
    /// メッセージの場合：宛先。
    /// </summary>
    public string? Addressee { get; private set; }

    /// <summary>
    /// The object or item no longer exists and should be removed from the map.
    /// オブジェクトやアイテムがもう存在せず、地図から消すべきである。
    /// </summary>
    public bool Killed { get; private set; }

    /// <returns>
    /// Null when the frame is not the kind APRS uses.
    /// フレームが APRS の使う種類でなければ null。
    /// </returns>
    public static AprsPacket? FromFrame(Ax25Frame frame)
    {
        if (!frame.IsUi)
        {
            return null;
        }
        var packet = new AprsPacket(frame.Source.ToString(), frame.Destination.ToString(), frame.PathText(), frame.InfoText());
        packet.ParseInfo(packet.Info, depth: 0);
        return packet;
    }

    /// <summary>
    /// Reads the usual one-line text form: SOURCE>DESTINATION,PATH:content.
    /// 一般的な 1 行の文字列形式を読む：SOURCE>DESTINATION,PATH:内容。
    /// </summary>
    public static AprsPacket? ParseText(string line) => ParseText(line, depth: 0);

    private static AprsPacket? ParseText(string line, int depth)
    {
        int colon = line.IndexOf(':');
        int arrow = line.IndexOf('>');
        if (arrow <= 0 || colon < arrow + 2)
        {
            return null;
        }
        string[] route = line[(arrow + 1)..colon].Split(',');
        var packet = new AprsPacket(line[..arrow], route[0], route[1..], line[(colon + 1)..]);
        packet.ParseInfo(packet.Info, depth);
        return packet;
    }

    public override string ToString() =>
        $"{Source}>{string.Join(',', [Destination, .. Path])}:{Info}";

    private void ParseInfo(string info, int depth)
    {
        if (info.Length == 0)
        {
            return;
        }
        switch (info[0])
        {
            case '!' or '=':
                ParsePosition(info, 1);
                break;
            // A seven-character time comes before the position.
            // 位置の前に 7 文字の時刻がある。
            case '/' or '@':
                ParsePosition(info, 8);
                break;
            case ';' when info.Length >= 18 && info[10] is '*' or '_':
                if (ParsePosition(info, 18))
                {
                    Type = AprsPacketType.Object;
                    Name = info[1..10].TrimEnd();
                    Killed = info[10] == '_';
                }
                break;
            case ')':
                int end = info.IndexOfAny(['!', '_'], 1);
                if (end is >= 4 and <= 10 && ParsePosition(info, end + 1))
                {
                    Type = AprsPacketType.Item;
                    Name = info[1..end];
                    Killed = info[end] == '_';
                }
                break;
            case '`' or '\'':
                ParseMicE(info);
                break;
            case ':' when info.Length >= 11 && info[10] == ':':
                Type = AprsPacketType.Message;
                Addressee = info[1..10].TrimEnd();
                Comment = info[11..];
                break;
            case '>':
                Type = AprsPacketType.Status;
                Comment = info[1..].Trim();
                break;
            case '_':
                Type = AprsPacketType.Weather;
                break;
            case 'T' when info.StartsWith("T#", StringComparison.Ordinal):
                Type = AprsPacketType.Telemetry;
                break;
            // A packet from somewhere else (usually the internet) carried inside this one. What matters is the inner packet.
            // 別の場所（たいていはインターネット）から来たパケットが、このパケットの中に入っている。意味があるのは中のパケット。
            case '}' when depth == 0:
                if (ParseText(info[1..], depth: 1) is { } inner)
                {
                    Type = inner.Type;
                    Name = inner.Name;
                    Latitude = inner.Latitude;
                    Longitude = inner.Longitude;
                    CourseDegrees = inner.CourseDegrees;
                    SpeedKnots = inner.SpeedKnots;
                    AltitudeFeet = inner.AltitudeFeet;
                    SymbolTable = inner.SymbolTable;
                    SymbolCode = inner.SymbolCode;
                    Comment = inner.Comment;
                    Addressee = inner.Addressee;
                    Killed = inner.Killed;
                }
                break;
        }
    }

    private bool ParsePosition(string info, int start)
    {
        if (info.Length <= start)
        {
            return false;
        }
        string rest;
        char first = info[start];
        if (char.IsAsciiDigit(first))
        {
            // Plain text: 4903.50N/07201.75W- (latitude, symbol table, longitude, symbol code).
            // 平文：4903.50N/07201.75W-（緯度、シンボルテーブル、経度、シンボルコード）。
            if (info.Length < start + 19
                || ParseDegrees(info.AsSpan(start, 8), 2, 'N', 'S') is not { } latitude
                || ParseDegrees(info.AsSpan(start + 9, 9), 3, 'E', 'W') is not { } longitude)
            {
                return false;
            }
            Latitude = latitude;
            Longitude = longitude;
            SymbolTable = info[start + 8];
            SymbolCode = info[start + 18];
            rest = info[(start + 19)..];
            // Optional course and speed, written as 088/036. With the weather symbol the same place holds the wind instead.
            // 省略可能な進路と速度。088/036 のように書く。気象のシンボルのときは、同じ場所に風向と風速が入る。
            if (SymbolCode != '_' && rest.Length >= 7 && rest[3] == '/'
                && int.TryParse(rest.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int course)
                && int.TryParse(rest.AsSpan(4, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int speed))
            {
                SetCourseAndSpeed(course, speed);
                rest = rest[7..];
            }
        }
        else if (first is '/' or '\\' or (>= 'A' and <= 'Z') or (>= 'a' and <= 'j'))
        {
            // Compressed: the symbol table, four characters of latitude, four of longitude, the symbol code,
            // and three more characters for course and speed or altitude. The numbers are written in base 91.
            // 圧縮形式：シンボルテーブル、緯度 4 文字、経度 4 文字、シンボルコード、
            // さらに進路と速度または高度のための 3 文字。数値は 91 進数で書かれている。
            if (info.Length < start + 13
                || Base91(info.AsSpan(start + 1, 4)) is not { } y || Base91(info.AsSpan(start + 5, 4)) is not { } x)
            {
                return false;
            }
            double latitude = 90 - y / 380926.0, longitude = -180 + x / 190463.0;
            if (Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180)
            {
                return false;
            }
            Latitude = latitude;
            Longitude = longitude;
            SymbolTable = first;
            SymbolCode = info[start + 9];
            int c = info[start + 10] - 33, s = info[start + 11] - 33, t = info[start + 12] - 33;
            if (info[start + 10] != ' ' && c >= 0 && s is >= 0 and <= 90)
            {
                if ((t & 0x18) == 0x10)
                {
                    AltitudeFeet = Math.Pow(1.002, c * 91 + s);
                }
                else if (c <= 89)
                {
                    CourseDegrees = c * 4;
                    SpeedKnots = Math.Pow(1.08, s) - 1;
                }
            }
            rest = info[(start + 13)..];
        }
        else
        {
            return false;
        }

        // The altitude in feet can appear anywhere in the comment as /A=001234.
        // フィート単位の高度は、コメントのどこにでも /A=001234 の形で書かれることがある。
        int marker = rest.IndexOf("/A=", StringComparison.Ordinal);
        if (marker >= 0 && rest.Length >= marker + 9
            && int.TryParse(rest.AsSpan(marker + 3, 6), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int feet))
        {
            AltitudeFeet = feet;
            rest = rest.Remove(marker, 9);
        }
        Comment = rest.Trim();
        Type = SymbolCode == '_' ? AprsPacketType.Weather : AprsPacketType.Position;
        return true;
    }

    // Degrees and minutes with hundredths, then the hemisphere: 4903.50N or 07201.75W.
    // Senders may replace digits on the right with spaces to make the position less exact; those are read as zero.
    // 度と、100 分の 1 までの分、続いて半球：4903.50N や 07201.75W。
    // 送信側は位置をぼかすために右側の数字を空白にすることがある。その場合は 0 として読む。
    private static double? ParseDegrees(ReadOnlySpan<char> text, int degreeDigits, char positive, char negative)
    {
        Span<int> digits = stackalloc int[degreeDigits + 4];
        int count = 0;
        for (int n = 0; n < text.Length - 1; n++)
        {
            char c = text[n];
            if (n == degreeDigits + 2)
            {
                if (c != '.')
                {
                    return null;
                }
            }
            else if (char.IsAsciiDigit(c) || c == ' ')
            {
                digits[count++] = c == ' ' ? 0 : c - '0';
            }
            else
            {
                return null;
            }
        }
        int degrees = 0;
        for (int n = 0; n < degreeDigits; n++)
        {
            degrees = degrees * 10 + digits[n];
        }
        double minutes = digits[degreeDigits] * 10 + digits[degreeDigits + 1]
            + (digits[degreeDigits + 2] * 10 + digits[degreeDigits + 3]) / 100.0;
        char hemisphere = text[^1];
        if (minutes >= 60 || degrees > (degreeDigits == 2 ? 90 : 180) || (hemisphere != positive && hemisphere != negative))
        {
            return null;
        }
        double value = degrees + minutes / 60;
        return hemisphere == positive ? value : -value;
    }

    private static int? Base91(ReadOnlySpan<char> text)
    {
        int value = 0;
        foreach (char c in text)
        {
            if (c is < '!' or > '{')
            {
                return null;
            }
            value = value * 91 + (c - 33);
        }
        return value;
    }

    // Mic-E packs a position into very few bytes: the latitude hides in the destination address,
    // and the longitude, speed and course are in the first bytes of the content.
    // Mic-E は位置をごく少ないバイト数に詰め込む：緯度は宛先アドレスの中に隠れており、
    // 経度、速度、進路は内容の最初の数バイトに入っている。
    private void ParseMicE(string info)
    {
        string destination = Destination.Split('-')[0];
        if (info.Length < 9 || destination.Length != 6)
        {
            return;
        }
        Span<int> digits = stackalloc int[6];
        Span<bool> upper = stackalloc bool[6];
        for (int n = 0; n < 6; n++)
        {
            char c = destination[n];
            switch (c)
            {
                case >= '0' and <= '9': digits[n] = c - '0'; break;
                case >= 'A' and <= 'J' when n < 3: digits[n] = c - 'A'; break;
                case >= 'P' and <= 'Y': digits[n] = c - 'P'; upper[n] = true; break;
                // These three stand for a digit left out to make the position less exact.
                // この 3 つは、位置をぼかすために省かれた数字を表す。
                case 'K' when n < 3: break;
                case 'L': break;
                case 'Z': upper[n] = true; break;
                default: return;
            }
        }
        for (int n = 1; n <= 6; n++)
        {
            if (info[n] is < (char)28 or > (char)127)
            {
                return;
            }
        }

        double latitude = digits[0] * 10 + digits[1] + (digits[2] * 10 + digits[3] + (digits[4] * 10 + digits[5]) / 100.0) / 60;
        int longitudeDegrees = info[1] - 28 + (upper[4] ? 100 : 0);
        if (longitudeDegrees is >= 180 and <= 189)
        {
            longitudeDegrees -= 80;
        }
        else if (longitudeDegrees is >= 190 and <= 199)
        {
            longitudeDegrees -= 190;
        }
        int longitudeMinutes = info[2] - 28;
        if (longitudeMinutes >= 60)
        {
            longitudeMinutes -= 60;
        }
        double longitude = longitudeDegrees + (longitudeMinutes + (info[3] - 28) / 100.0) / 60;
        if (latitude > 90 || longitude > 180)
        {
            return;
        }
        Latitude = upper[3] ? latitude : -latitude;
        Longitude = upper[5] ? -longitude : longitude;

        int sp = info[4] - 28, dc = info[5] - 28, se = info[6] - 28;
        int speed = sp * 10 + dc / 10, course = dc % 10 * 100 + se;
        SetCourseAndSpeed(course >= 400 ? course - 400 : course, speed >= 800 ? speed - 800 : speed);
        SymbolCode = info[7];
        SymbolTable = info[8];

        // Optional altitude: three base-91 characters followed by a closing brace, in metres above -10000.
        // It may come after one character that identifies the kind of radio.
        // 省略可能な高度：91 進数 3 文字と閉じ波括弧。-10000 を基準としたメートル単位。
        // 無線機の種類を示す 1 文字の後に来ることもある。
        string rest = info[9..];
        int skip = rest.Length >= 5 && rest[4] == '}' && rest[0] is '>' or ']' or '`' or '\'' ? 1 : 0;
        if (rest.Length >= skip + 4 && rest[skip + 3] == '}' && Base91(rest.AsSpan(skip, 3)) is { } metres)
        {
            AltitudeFeet = (metres - 10000) * FeetPerMetre;
            rest = rest[(skip + 4)..];
        }
        Comment = rest.Trim();
        Type = AprsPacketType.MicE;
    }

    // A course of 0 means "not known"; north is written as 360.
    // 進路 0 は「不明」を意味する。北は 360 と書く。
    private void SetCourseAndSpeed(int course, int speedKnots)
    {
        if (course is >= 1 and <= 360)
        {
            CourseDegrees = course % 360;
        }
        SpeedKnots = speedKnots;
    }
}
