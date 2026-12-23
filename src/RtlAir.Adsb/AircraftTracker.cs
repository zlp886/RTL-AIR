namespace RtlAir.Adsb;

/// <summary>
/// The currently known state of one aircraft, pieced together from multiple messages.
/// 1 機の航空機について現在分かっている状態。複数のメッセージをつなぎ合わせて作る。
/// </summary>
public sealed class Aircraft(uint icao)
{
    public uint Icao { get; } = icao;
    public string IcaoHex => Icao.ToString("X6");
    public string? Callsign { get; internal set; }
    public int? AltitudeFeet { get; internal set; }
    public GeoPoint? Position { get; internal set; }
    public double? GroundSpeedKnots { get; internal set; }
    public double? TrackDegrees { get; internal set; }
    public int? VerticalRateFpm { get; internal set; }
    public DateTime LastSeenUtc { get; internal set; }
    public DateTime? PositionSeenUtc { get; internal set; }
    public long MessageCount { get; internal set; }

    public Aircraft Clone() => (Aircraft)MemberwiseClone();
}

/// <summary>
/// Aggregates individual messages into a list of aircraft. Thread-safe.
/// メッセージを 1 件ずつ集約して航空機の一覧にする。スレッドセーフ。
/// </summary>
public sealed class AircraftTracker(GeoPoint receiverLocation)
{
    private readonly Dictionary<uint, Aircraft> _aircraft = [];
    private readonly object _lock = new();

    /// <summary>
    /// Approximate location of the receiver, used to recover aircraft latitude and longitude. Being off by a few tens of kilometres is fine.
    /// 受信機のおおよその位置。航空機の緯度経度を復元するのに使う。数十キロずれていても問題ない。
    /// </summary>
    public GeoPoint ReceiverLocation { get; set; } = receiverLocation;

    /// <summary>
    /// How long without a message before an aircraft is removed from the list.
    /// メッセージを受信しない状態がどれだけ続いたら航空機を一覧から外すか。
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    public void Update(AdsbMessage message, DateTime nowUtc)
    {
        lock (_lock)
        {
            if (!_aircraft.TryGetValue(message.Icao, out Aircraft? aircraft))
            {
                aircraft = new Aircraft(message.Icao);
                _aircraft.Add(message.Icao, aircraft);
            }
            aircraft.LastSeenUtc = nowUtc;
            aircraft.MessageCount++;
            aircraft.Callsign = message.Callsign ?? aircraft.Callsign;
            aircraft.AltitudeFeet = message.AltitudeFeet ?? aircraft.AltitudeFeet;
            aircraft.GroundSpeedKnots = message.GroundSpeedKnots ?? aircraft.GroundSpeedKnots;
            aircraft.TrackDegrees = message.TrackDegrees ?? aircraft.TrackDegrees;
            aircraft.VerticalRateFpm = message.VerticalRateFpm ?? aircraft.VerticalRateFpm;

            if (message.Position is { } cpr)
            {
                // Prefer this aircraft's previous position as the reference point; if there is none, use the receiver's location.
                // この航空機の前回の位置を優先して基準点にし、なければ受信機の位置を使う。
                GeoPoint reference = aircraft.Position ?? ReceiverLocation;
                GeoPoint decoded = Cpr.DecodeWithReference(cpr, reference);
                // A result too far from the receiver means the reference point was wrong or the message has an error, so discard it.
                // 計算結果が受信機から遠すぎる場合は、基準点が間違っているかメッセージに誤りがあるということなので捨てる。
                if (decoded.DistanceKmTo(ReceiverLocation) <= Cpr.MaxReferenceDistanceKm)
                {
                    aircraft.Position = decoded;
                    aircraft.PositionSeenUtc = nowUtc;
                }
            }
        }
    }

    /// <summary>
    /// Removes aircraft that have timed out and returns a copy of the current list.
    /// タイムアウトした航空機を取り除き、現在の一覧のコピーを返す。
    /// </summary>
    public IReadOnlyList<Aircraft> Snapshot(DateTime nowUtc)
    {
        lock (_lock)
        {
            foreach (uint icao in _aircraft.Where(p => nowUtc - p.Value.LastSeenUtc > Timeout).Select(p => p.Key).ToList())
            {
                _aircraft.Remove(icao);
            }
            return [.. _aircraft.Values.Select(a => a.Clone())];
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _aircraft.Clear();
        }
    }
}
