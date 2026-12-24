namespace RtlAir.Aprs;

/// <summary>
/// What is currently known about one station (or object), pieced together from its packets.
/// 1 つの局（またはオブジェクト）について現在分かっていること。その局のパケットをつなぎ合わせて作る。
/// </summary>
public sealed class Station(string name)
{
    public string Name { get; } = name;
    public double? Latitude { get; internal set; }
    public double? Longitude { get; internal set; }
    public double? CourseDegrees { get; internal set; }
    public double? SpeedKnots { get; internal set; }
    public double? AltitudeFeet { get; internal set; }
    public char? SymbolTable { get; internal set; }
    public char? SymbolCode { get; internal set; }
    public string? Comment { get; internal set; }
    public AprsPacketType LastType { get; internal set; }
    public DateTime LastSeenUtc { get; internal set; }
    public long PacketCount { get; internal set; }

    public Station Clone() => (Station)MemberwiseClone();
}

/// <summary>
/// Aggregates individual packets into a list of stations. Thread-safe.
/// パケットを 1 件ずつ集約して局の一覧にする。スレッドセーフ。
/// </summary>
public sealed class StationTracker
{
    private readonly Dictionary<string, Station> _stations = [];
    private readonly object _lock = new();

    /// <summary>
    /// How long without a packet before a station is removed from the list.
    /// Fixed stations announce themselves only every ten to thirty minutes.
    /// パケットを受信しない状態がどれだけ続いたら局を一覧から外すか。
    /// 固定局は 10 分から 30 分に 1 回しか自分の存在を知らせない。
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(60);

    public void Update(AprsPacket packet, DateTime nowUtc)
    {
        lock (_lock)
        {
            if (packet.Killed)
            {
                _stations.Remove(packet.Name);
                return;
            }
            if (!_stations.TryGetValue(packet.Name, out Station? station))
            {
                station = new Station(packet.Name);
                _stations.Add(packet.Name, station);
            }
            station.LastSeenUtc = nowUtc;
            station.LastType = packet.Type;
            station.PacketCount++;
            if (packet.Latitude is not null)
            {
                station.Latitude = packet.Latitude;
                station.Longitude = packet.Longitude;
                // These belong to the position: a new position without a course means the station is no longer reporting one.
                // これらは位置に付随する：進路のない新しい位置が来たら、その局はもう進路を報告していないということ。
                station.CourseDegrees = packet.CourseDegrees;
                station.SpeedKnots = packet.SpeedKnots;
                station.AltitudeFeet = packet.AltitudeFeet ?? station.AltitudeFeet;
                station.SymbolTable = packet.SymbolTable;
                station.SymbolCode = packet.SymbolCode;
            }
            // The text of a message is meant for someone else and says nothing about the station itself.
            // メッセージの本文は他の誰かに宛てたもので、その局自身については何も述べていない。
            if (packet.Type != AprsPacketType.Message && !string.IsNullOrEmpty(packet.Comment))
            {
                station.Comment = packet.Comment;
            }
        }
    }

    /// <summary>
    /// Removes stations that have timed out and returns a copy of the current list.
    /// タイムアウトした局を取り除き、現在の一覧のコピーを返す。
    /// </summary>
    public IReadOnlyList<Station> Snapshot(DateTime nowUtc)
    {
        lock (_lock)
        {
            foreach (string name in _stations.Where(p => nowUtc - p.Value.LastSeenUtc > Timeout).Select(p => p.Key).ToList())
            {
                _stations.Remove(name);
            }
            return [.. _stations.Values.Select(s => s.Clone())];
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _stations.Clear();
        }
    }
}
