namespace RtlAir.Adsb;

/// <summary>
/// A point on the Earth; latitude and longitude are in degrees.
/// 地球上の 1 点。緯度と経度の単位は度。
/// </summary>
public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    /// <summary>
    /// Great-circle distance to another point, in kilometres.
    /// 別の点までの大圏距離（キロメートル）。
    /// </summary>
    public double DistanceKmTo(GeoPoint other)
    {
        const double EarthRadiusKm = 6371;
        double lat1 = Latitude * Math.PI / 180, lat2 = other.Latitude * Math.PI / 180;
        double dLat = lat2 - lat1, dLon = (other.Longitude - Longitude) * Math.PI / 180;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}

/// <summary>
/// The compact encoding used for ADS-B positions (Compact Position Reporting).
/// The encoding gives only the aircraft's relative position inside one grid cell, not which cell it is,
/// so a reference point is needed to determine it.
/// ADS-B の位置に使われる圧縮符号化（Compact Position Reporting）。
/// 符号はグリッドの 1 マス内での相対位置しか示さず、どのマスかは示さないので、確定するには基準点が必要になる。
/// </summary>
public static class Cpr
{
    // When decoding with a reference point, the aircraft must be no more than half a grid cell (about 180 nautical miles)
    // from the reference point; otherwise the result lands in a neighbouring cell.
    // 基準点を使ってデコードする場合、航空機は基準点からグリッド半マス（約 180 海里）以内になければならない。
    // 超えると隣のマスとして計算されてしまう。
    public const double MaxReferenceDistanceKm = 330;

    /// <summary>
    /// Recovers latitude and longitude using a reference point known to be near the aircraft
    /// (the receiver's location, or this aircraft's previous position).
    /// Only a single position message is needed.
    /// 航空機の近くにあると分かっている基準点（受信機の位置、またはこの航空機の前回の位置）を使って緯度経度を復元する。
    /// 位置メッセージは 1 件だけで足りる。
    /// </summary>
    public static GeoPoint DecodeWithReference(CprPosition position, GeoPoint reference)
    {
        int odd = position.IsOdd ? 1 : 0;

        double latitudeZone = 360.0 / (60 - odd);
        double latitudeIndex = Math.Floor(reference.Latitude / latitudeZone)
            + Math.Floor(0.5 + Modulo(reference.Latitude, latitudeZone) / latitudeZone - position.Latitude);
        double latitude = latitudeZone * (latitudeIndex + position.Latitude);

        double longitudeZone = 360.0 / Math.Max(LongitudeZoneCount(latitude) - odd, 1);
        double longitudeIndex = Math.Floor(reference.Longitude / longitudeZone)
            + Math.Floor(0.5 + Modulo(reference.Longitude, longitudeZone) / longitudeZone - position.Longitude);
        double longitude = longitudeZone * (longitudeIndex + position.Longitude);

        return new GeoPoint(latitude, longitude);
    }

    /// <summary>
    /// The number of zones the longitude direction is divided into at a given latitude (the NL function in the standard); fewer toward the poles.
    /// ある緯度で経度方向がいくつのゾーンに分かれるか（規格の NL 関数）。極に近いほど少ない。
    /// </summary>
    public static int LongitudeZoneCount(double latitude)
    {
        const int LatitudeZones = 15;
        double absolute = Math.Abs(latitude);
        if (absolute < 1e-9)
        {
            return 59;
        }
        if (absolute > 87)
        {
            return 1;
        }
        double a = 1 - Math.Cos(Math.PI / (2 * LatitudeZones));
        double b = Math.Pow(Math.Cos(Math.PI / 180 * absolute), 2);
        return (int)Math.Floor(2 * Math.PI / Math.Acos(1 - a / b));
    }

    private static double Modulo(double value, double divisor) => value - divisor * Math.Floor(value / divisor);
}
