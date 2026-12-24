using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using RtlAir.Adsb;
using RtlAir.Aprs;
using RtlAir.Device;
using RtlAir.Radar.Localization;
using RtlAir.Radar.Radio;

namespace RtlAir.Radar.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    // Reference point for recovering aircraft positions: Tokyo Station. As long as it is within
    // three hundred kilometers of the actual location the result is not affected,
    // so the exact location of the receiver does not need to be known.
    // 航空機の位置を復元するための基準点。東京駅にしている。実際の位置から 300 キロメートル以内で
    // あれば結果に影響しないので、受信機の正確な位置を知る必要はない。
    private static readonly GeoPoint ReferenceLocation = new(35.681, 139.767);

    // Default gains. There are no strong signals near 1090MHz and aircraft signals are weak, so ADS-B uses the maximum.
    // The 144MHz band has strong signals nearby, so APRS starts lower.
    // 既定のゲイン。1090MHz 付近には強い信号がなく、航空機の信号は弱いので、ADS-B は最大にする。
    // 144MHz 帯は近くに強い信号があるので、APRS は低めから始める。
    private const double AdsbDefaultGainDb = 49.6;
    private const double AprsDefaultGainDb = 40.2;

    private readonly AdsbReceiver _adsb = new(ReferenceLocation);
    private readonly AprsReceiver _aprs = new();
    private SignalOption _signal = SignalOptions[0];
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    // Refreshes the aircraft list once per second.
    // 航空機のリストを 1 秒に 1 回更新する。
    private readonly DispatcherTimer _refreshTimer;
    // While not receiving, periodically checks whether the device is plugged in.
    // 受信していない間、デバイスが挿さっているかを定期的に確認する。
    private readonly DispatcherTimer _deviceTimer;
    private readonly DispatcherTimer _gainTimer;
    // Checking the device and opening the device must not happen at the same time.
    // デバイスの確認とデバイスを開く処理は同時に行えない。
    private readonly object _deviceLock = new();
    private bool _devicePollRunning;
    private DeviceState _deviceState = DeviceState.Checking;
    private string _deviceModel = "";
    private string _deviceTuner = "";

    // Gain steps of the R828D. Replaced with the steps the device actually reports once it is opened.
    // R828D のゲイン段階。デバイスを開いた後は、デバイスが実際に報告する段階に置き換える。
    private IReadOnlyList<double> _supportedGains =
    [
        0.0, 0.9, 1.4, 2.7, 3.7, 7.7, 8.7, 12.5, 14.4, 15.7, 16.6, 19.7, 20.7, 22.9, 25.4,
        28.0, 29.7, 32.8, 33.8, 36.4, 37.2, 38.6, 40.2, 42.1, 43.4, 43.9, 44.5, 48.0, 49.6,
    ];

    private double _gainDb = AdsbDefaultGainDb;
    private bool _isPlaying;
    // Kept as a function, not as text, so that the message follows a language change.
    // 文字列ではなく関数で持つ。言語を切り替えたときにメッセージも切り替わるようにするため。
    private Func<string>? _error;
    private AircraftRow? _selectedAircraft;
    private StationRow? _selectedStation;
    private long _packetCount;
    private long _lastMessageCount;
    private double _messagesPerSecond;

    public MainViewModel()
    {
        ToggleCommand = new RelayCommand(Toggle);
        L10n.LanguageChanged += OnLanguageChanged;
        _adsb.DeviceLost += () => _dispatcher.BeginInvoke(OnDeviceLost);
        _aprs.DeviceLost += () => _dispatcher.BeginInvoke(OnDeviceLost);

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _refreshTimer.Tick += (_, _) => Refresh();

        _gainTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(60) };
        _gainTimer.Tick += (_, _) =>
        {
            _gainTimer.Stop();
            Guarded(() => Receiver.SetGain(_gainDb));
        };

        _deviceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _deviceTimer.Tick += (_, _) => PollDevice();
        _deviceTimer.Start();
        PollDevice();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// The aircraft list was refreshed and the map should update with it.
    /// The argument is every aircraft whose position is known.
    /// 航空機のリストが更新されたので、地図も合わせて更新すること。
    /// 引数は位置が分かっているすべての航空機。
    /// </summary>
    public event Action<IReadOnlyList<AircraftRow>>? MapUpdateRequested;

    /// <summary>
    /// The selected aircraft changed. When the second argument is true, the map should move to it.
    /// 選択中の航空機が変わった。2 番目の引数が真なら、地図をそこへ移動すること。
    /// </summary>
    public event Action<string?, bool>? SelectionChanged;

    /// <summary>
    /// The station list was refreshed and the map should update with it.
    /// The argument is every station whose position is known.
    /// 局のリストが更新されたので、地図も合わせて更新すること。
    /// 引数は位置が分かっているすべての局。
    /// </summary>
    public event Action<IReadOnlyList<StationRow>>? StationMapUpdateRequested;

    /// <summary>
    /// The selected station changed. When the second argument is true, the map should move to it.
    /// 選択中の局が変わった。2 番目の引数が真なら、地図をそこへ移動すること。
    /// </summary>
    public event Action<string?, bool>? StationSelectionChanged;

    public ICommand ToggleCommand { get; }

    // ---- Signal / 信号 ----

    private static readonly SignalOption[] SignalOptions =
    [
        new("SignalAdsb", null),
        new("SignalAprs1200", AprsChannel.Japan1200),
        new("SignalAprs9600", AprsChannel.Japan9600),
    ];

    public IReadOnlyList<SignalOption> Signals => SignalOptions;

    /// <summary>
    /// Which kind of signal to receive. It can only be changed while reception is stopped.
    /// どの種類の信号を受信するか。受信を止めている間だけ変更できる。
    /// </summary>
    public SignalOption SelectedSignal
    {
        get => _signal;
        set
        {
            if (value is null || value == _signal || _isPlaying)
            {
                return;
            }
            bool kindChanged = value.IsAprs != _signal.IsAprs;
            _signal = value;
            // What is left in the list and on the map belongs to the previous signal.
            // リストと地図に残っているものは、前の信号のもの。
            ClearResults();
            if (kindChanged)
            {
                GainDb = value.IsAprs ? AprsDefaultGainDb : AdsbDefaultGainDb;
            }
            foreach (string property in (string[])
                [
                    nameof(SelectedSignal), nameof(IsAdsb), nameof(IsAprs), nameof(StatsCountLabel),
                    nameof(StatsRateLabel), nameof(ListLabel), nameof(ListEmptyText), nameof(StatusText),
                ])
            {
                Notify(property);
            }
        }
    }

    public bool IsAdsb => !_signal.IsAprs;

    public bool IsAprs => _signal.IsAprs;

    public bool CanChangeSignal => !_isPlaying;

    /// <summary>
    /// Development: chooses the signal from a startup argument (adsb, aprs1200 or aprs9600).
    /// 開発用：起動引数（adsb、aprs1200、aprs9600）から信号を選ぶ。
    /// </summary>
    public void SelectSignal(string? code)
    {
        SelectedSignal = code switch
        {
            "aprs" or "aprs1200" => SignalOptions[1],
            "aprs9600" => SignalOptions[2],
            _ => _signal,
        };
    }

    private IRadarReceiver Receiver => _signal.IsAprs ? _aprs : _adsb;

    private void ClearResults()
    {
        _selectedAircraft = null;
        _selectedStation = null;
        Aircraft.Clear();
        Stations.Clear();
        _messagesPerSecond = 0;
        _lastMessageCount = 0;
        _packetCount = 0;
        Notify(nameof(SelectedAircraft));
        Notify(nameof(SelectedStation));
        NotifyStats();
        MapUpdateRequested?.Invoke([]);
        StationMapUpdateRequested?.Invoke([]);
    }

    // ---- Language / 言語 ----

    public IReadOnlyList<Language> Languages => L10n.Languages;

    public Language SelectedLanguage
    {
        get => L10n.Current;
        set
        {
            if (value is not null)
            {
                L10n.SetLanguage(value);
            }
        }
    }

    // Every property that returns translated text has to be read again after a language change.
    // 言語を切り替えたら、翻訳された文字列を返すプロパティをすべて読み直させる。
    private void OnLanguageChanged()
    {
        foreach (string property in (string[])
            [
                nameof(SelectedLanguage), nameof(GainText), nameof(ToggleText), nameof(StatusText),
                nameof(DeviceStateText), nameof(DeviceModel), nameof(DeviceTuner), nameof(StatsCountLabel),
                nameof(StatsRateLabel), nameof(ListLabel), nameof(ListEmptyText),
            ])
        {
            Notify(property);
        }
        foreach (AircraftRow row in Aircraft)
        {
            row.Refresh();
        }
        foreach (StationRow row in Stations)
        {
            row.Refresh();
        }
    }

    public ObservableCollection<AircraftRow> Aircraft { get; } = [];

    public ObservableCollection<StationRow> Stations { get; } = [];

    // ---- List / リスト ----

    public AircraftRow? SelectedAircraft
    {
        get => _selectedAircraft;
        set
        {
            if (value == _selectedAircraft)
            {
                return;
            }
            _selectedAircraft = value;
            Notify();
            // Selected by clicking in the list, so move the map to it.
            // リストでクリックして選んだので、地図をそこへ移動する。
            SelectionChanged?.Invoke(value?.Icao, true);
        }
    }

    /// <summary>
    /// An aircraft was clicked on the map: the list selects it too, and the map does not move.
    /// 地図上で航空機がクリックされた：リストでも同じものを選択し、地図は動かさない。
    /// </summary>
    public void SelectFromMap(string icao)
    {
        _selectedAircraft = Aircraft.FirstOrDefault(a => a.Icao == icao);
        Notify(nameof(SelectedAircraft));
        SelectionChanged?.Invoke(_selectedAircraft?.Icao, false);
    }

    public StationRow? SelectedStation
    {
        get => _selectedStation;
        set
        {
            if (value == _selectedStation)
            {
                return;
            }
            _selectedStation = value;
            Notify();
            StationSelectionChanged?.Invoke(value?.Name, true);
        }
    }

    /// <summary>
    /// A station was clicked on the map: the list selects it too, and the map does not move.
    /// 地図上で局がクリックされた：リストでも同じものを選択し、地図は動かさない。
    /// </summary>
    public void SelectStationFromMap(string name)
    {
        _selectedStation = Stations.FirstOrDefault(s => s.Name == name);
        Notify(nameof(SelectedStation));
        StationSelectionChanged?.Invoke(_selectedStation?.Name, false);
    }

    // The three numbers on the left. Aircraft send several messages every second, so the rate is shown;
    // APRS packets are minutes apart, so the total is shown instead.
    // 左側の 3 つの数値。航空機は毎秒いくつもメッセージを送るので、毎秒の数を表示する。
    // APRS のパケットは数分おきなので、代わりに合計を表示する。
    public string StatsCountLabel => L10n.Get(IsAprs ? "StatsStations" : "StatsAircraft");

    public string StatsRateLabel => L10n.Get(IsAprs ? "StatsPackets" : "StatsMessages");

    public string CountText => (IsAprs ? Stations.Count : Aircraft.Count).ToString(CultureInfo.CurrentCulture);

    public string PositionedCountText =>
        (IsAprs ? Stations.Count(s => s.HasPosition) : Aircraft.Count(a => a.HasPosition)).ToString(CultureInfo.CurrentCulture);

    public string RateText => IsAprs
        ? _packetCount.ToString(CultureInfo.CurrentCulture)
        : _messagesPerSecond.ToString("F0", CultureInfo.CurrentCulture);

    public string ListLabel => L10n.Get(IsAprs ? "ListLabelAprs" : "ListLabel");

    public string ListEmptyText => L10n.Get(IsAprs ? "ListEmptyAprs" : "ListEmpty");

    public bool IsListEmpty => IsAprs ? Stations.Count == 0 : Aircraft.Count == 0;

    private void Refresh()
    {
        if (!_isPlaying)
        {
            return;
        }
        if (IsAprs)
        {
            RefreshStations();
        }
        else
        {
            RefreshAircraft();
        }
        NotifyStats();
    }

    private void RefreshStations()
    {
        if (_demo)
        {
            FeedDemoStations();
        }
        else
        {
            _packetCount = _aprs.MessageCount;
        }

        DateTime now = DateTime.UtcNow;
        IReadOnlyList<Station> snapshot = _aprs.Tracker.Snapshot(now);
        var present = new HashSet<string>();
        foreach (Station station in snapshot.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            present.Add(station.Name);
            StationRow? row = Stations.FirstOrDefault(r => r.Name == station.Name);
            if (row is null)
            {
                row = new StationRow(station.Name);
                Stations.Add(row);
            }
            row.Update(station, ReferenceLocation, now);
        }
        for (int i = Stations.Count - 1; i >= 0; i--)
        {
            if (!present.Contains(Stations[i].Name))
            {
                if (Stations[i] == _selectedStation)
                {
                    _selectedStation = null;
                    Notify(nameof(SelectedStation));
                }
                Stations.RemoveAt(i);
            }
        }
        StationMapUpdateRequested?.Invoke([.. Stations.Where(s => s.HasPosition)]);
    }

    private void RefreshAircraft()
    {
        if (_demo)
        {
            FeedDemo();
        }
        long count = _adsb.MessageCount;
        _messagesPerSecond = count - _lastMessageCount;
        _lastMessageCount = count;

        IReadOnlyList<Aircraft> snapshot = _adsb.Tracker.Snapshot(DateTime.UtcNow);
        var present = new HashSet<string>();
        foreach (Aircraft aircraft in snapshot.OrderBy(a => a.Icao))
        {
            present.Add(aircraft.IcaoHex);
            AircraftRow? row = Aircraft.FirstOrDefault(r => r.Icao == aircraft.IcaoHex);
            if (row is null)
            {
                row = new AircraftRow(aircraft.IcaoHex);
                Aircraft.Add(row);
            }
            row.Update(aircraft, ReferenceLocation);
        }
        for (int i = Aircraft.Count - 1; i >= 0; i--)
        {
            if (!present.Contains(Aircraft[i].Icao))
            {
                if (Aircraft[i] == _selectedAircraft)
                {
                    _selectedAircraft = null;
                    Notify(nameof(SelectedAircraft));
                }
                Aircraft.RemoveAt(i);
            }
        }
        MapUpdateRequested?.Invoke([.. Aircraft.Where(a => a.HasPosition)]);
    }

    private void NotifyStats()
    {
        Notify(nameof(CountText));
        Notify(nameof(PositionedCountText));
        Notify(nameof(RateText));
        Notify(nameof(IsListEmpty));
    }

    // ---- Demo data (development) / デモデータ（開発用） ----

    private bool _demo;
    private int _demoTick;

    /// <summary>
    /// Development: without opening the device, runs a few simulated aircraft (or, for APRS, stations) through
    /// "message → list → map", to check the interface when no real signal can be received.
    /// The callsigns all start with DEMO, and the status bar also states that the data is simulated.
    /// 開発用：デバイスを開かずに、模擬の航空機（APRS の場合は局）を数個使って「メッセージ→リスト→地図」を一通り通す。
    /// 本物の信号を受信できないときに画面を確認するためのもの。
    /// コールサインはすべて DEMO で始まり、ステータスバーにも模擬データであることを明記する。
    /// </summary>
    public void StartDemo()
    {
        if (_isPlaying)
        {
            return;
        }
        _demo = true;
        _demoTick = 0;
        _adsb.Tracker.Clear();
        _aprs.Tracker.Clear();
        ClearResults();
        SetError(null);
        IsPlaying = true;
        _refreshTimer.Start();
    }

    private void FeedDemo()
    {
        double t = _demoTick++;
        // Three aircraft: one circling, one climbing in a straight line, and one with only a position and no callsign or track.
        // 3 機：旋回するもの、直線で上昇するもの、位置だけでコールサインも進路もないもの。
        double angle = t * 3 * Math.PI / 180;
        FeedDemoAircraft(0xDE0001, "DEMO1", 35.55 + 0.10 * Math.Cos(angle), 139.78 + 0.12 * Math.Sin(angle),
            altitude: 3000, speed: 180, track: (angle * 180 / Math.PI + 90) % 360);
        FeedDemoAircraft(0xDE0002, "DEMO2", 35.30 + 0.004 * t, 139.40 + 0.006 * t,
            altitude: 12000 + (int)(t * 50), speed: 320, track: 51);
        FeedDemoAircraft(0xDE0003, null, 35.85, 140.05, altitude: 36000, speed: null, track: null);
    }

    private void FeedDemoAircraft(uint icao, string? callsign, double latitude, double longitude,
        int altitude, double? speed, double? track)
    {
        // Encodes the position in compact form using the even format, so it takes the same decoding path as real messages.
        // 位置を偶数フォーマットで圧縮符号化し、本物のメッセージと同じ復号経路を通す。
        const double LatitudeZone = 6.0;
        double longitudeZone = 360.0 / Cpr.LongitudeZoneCount(latitude);
        var position = new CprPosition(
            IsOdd: false,
            Latitude: (latitude - LatitudeZone * Math.Floor(latitude / LatitudeZone)) / LatitudeZone,
            Longitude: (longitude - longitudeZone * Math.Floor(longitude / longitudeZone)) / longitudeZone);
        _adsb.Tracker.Update(new AdsbMessage
        {
            Icao = icao,
            TypeCode = 11,
            Callsign = callsign,
            AltitudeFeet = altitude,
            Position = position,
            GroundSpeedKnots = speed,
            TrackDegrees = track,
        }, DateTime.UtcNow);
    }

    private void FeedDemoStations()
    {
        int t = _demoTick++;
        // Three stations: a car driving in a circle, a fixed station that reports every ten seconds,
        // and one that has only sent a status text and so has no position.
        // The packets are written as text and go through the same decoding as real ones.
        // 3 局：円を描いて走る車、10 秒ごとに報告する固定局、
        // ステータスの文字列だけを送っていて位置のない局。
        // パケットは文字列で書き、本物と同じ復号を通す。
        double angle = t * 4 * Math.PI / 180;
        int course = (int)((angle * 180 / Math.PI + 90) % 360) + 1;
        FeedDemoPacket($"DEMO-9>APRS,WIDE1-1:!{DemoPosition(35.66 + 0.03 * Math.Cos(angle), 139.70 + 0.04 * Math.Sin(angle), '>')}{course:000}/022Demo car");
        if (t % 10 == 0)
        {
            FeedDemoPacket($"DEMO-1>APRS:!{DemoPosition(35.71, 139.81, '-')}Demo fixed station /A=000131");
        }
        if (t == 0)
        {
            FeedDemoPacket("DEMO-5>APRS:>Demo status only, no position");
        }
    }

    private void FeedDemoPacket(string line)
    {
        if (AprsPacket.ParseText(line) is { } packet)
        {
            _packetCount++;
            _aprs.Tracker.Update(packet, DateTime.UtcNow);
        }
    }

    // Degrees and minutes, the way positions are written in a packet: 3540.50N/13945.25E followed by the symbol.
    // パケットの中での位置の書き方である度と分：3540.50N/13945.25E の後にシンボルが続く。
    private static string DemoPosition(double latitude, double longitude, char symbol) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{(int)latitude:00}{(latitude - (int)latitude) * 60:00.00}N/{(int)longitude:000}{(longitude - (int)longitude) * 60:00.00}E{symbol}");

    // ---- Gain / ゲイン ----

    public double GainDb
    {
        get => _gainDb;
        set
        {
            double snapped = _supportedGains.MinBy(g => Math.Abs(g - value));
            if (snapped == _gainDb)
            {
                return;
            }
            _gainDb = snapped;
            Notify();
            Notify(nameof(GainText));
            _gainTimer.Stop();
            if (_isPlaying)
            {
                _gainTimer.Start();
            }
        }
    }

    public double MaxGainDb => _supportedGains[^1];

    public string GainText => L10n.Format("GainValue", _gainDb);

    // ---- Reception state / 受信状態 ----

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            _isPlaying = value;
            Notify();
            Notify(nameof(CanChangeSignal));
            Notify(nameof(ToggleText));
            Notify(nameof(StatusText));
        }
    }

    public string ToggleText => L10n.Get(_isPlaying ? "Stop" : "Start");

    public bool HasProblem => _error is not null;

    public string StatusText
    {
        get
        {
            if (_error is not null)
            {
                return _error();
            }
            if (!_isPlaying)
            {
                return L10n.Get("StatusReady");
            }
            if (_demo)
            {
                return L10n.Get(IsAprs ? "StatusDemoAprs" : "StatusDemo");
            }
            return _signal.Channel is { } channel
                ? L10n.Format("StatusReceivingAprs", channel.FrequencyHz / 1e6, channel.BitsPerSecond)
                : L10n.Get("StatusReceiving");
        }
    }

    public void Start()
    {
        if (!_isPlaying)
        {
            Toggle();
        }
    }

    /// <summary>
    /// Shows an error that is unrelated to the device (for example, the map failed to load).
    /// デバイスとは関係のないエラーを表示する（地図の読み込み失敗など）。
    /// </summary>
    public void ShowError(Func<string> message) => SetError(message);

    public void Dispose()
    {
        L10n.LanguageChanged -= OnLanguageChanged;
        _deviceTimer.Stop();
        _refreshTimer.Stop();
        _gainTimer.Stop();
        _adsb.Dispose();
        _aprs.Dispose();
    }

    private void Toggle()
    {
        if (_isPlaying)
        {
            StopReceiver(error: null);
            return;
        }

        SetError(null);
        IRadarReceiver receiver = Receiver;
        if (_signal.Channel is { } channel)
        {
            _aprs.Channel = channel;
        }
        try
        {
            lock (_deviceLock)
            {
                receiver.Start(_gainDb);
            }
        }
        catch (Exception ex) when (DescribeError(ex) is { } message)
        {
            SetError(message);
            PollDevice();
            return;
        }

        SetDeviceInfo(DeviceState.Receiving, receiver.DeviceModel, receiver.TunerName);
        if (receiver.SupportedGainsDb.Count > 0)
        {
            _supportedGains = receiver.SupportedGainsDb;
            Notify(nameof(MaxGainDb));
        }
        ClearResults();
        IsPlaying = true;
        _refreshTimer.Start();
    }

    private void StopReceiver(Func<string>? error)
    {
        _refreshTimer.Stop();
        _gainTimer.Stop();
        Receiver.Stop();
        _demo = false;
        _error = error;
        _messagesPerSecond = 0;
        Notify(nameof(HasProblem));
        Notify(nameof(RateText));
        IsPlaying = false;
        // After stopping, the aircraft or stations stay in the list and on the map so they can be looked at;
        // they are cleared when reception starts the next time or another signal is chosen.
        // 停止した後も、見やすいようにリストと地図の航空機や局は残しておく。
        // 次に受信を始めるとき、または別の信号を選んだときに消去する。
        DeviceState = DeviceState.Connected;
        PollDevice();
    }

    private void OnDeviceLost()
    {
        if (_isPlaying)
        {
            StopReceiver(() => L10n.Get("ErrorDeviceLost"));
        }
    }

    private void Guarded(Action action)
    {
        if (!_isPlaying)
        {
            return;
        }
        try
        {
            action();
        }
        catch (Exception ex) when (DescribeError(ex) is { } message)
        {
            StopReceiver(message);
        }
    }

    private void SetError(Func<string>? message)
    {
        _error = message;
        Notify(nameof(HasProblem));
        Notify(nameof(StatusText));
    }

    private static Func<string>? DescribeError(Exception ex) => ex switch
    {
        RtlSdrException { Error: RtlSdrError.DeviceNotFound } => () => L10n.Get("ErrorDeviceNotFound"),
        RtlSdrException { Error: RtlSdrError.OpenFailed } => () => L10n.Get("ErrorOpenFailed"),
        RtlSdrException e => () => L10n.Format("ErrorOperationFailed", $"{e.Operation} ({e.Code})"),
        DllNotFoundException or BadImageFormatException => () => L10n.Get("ErrorDriverMissing"),
        _ => null,
    };

    // ---- Device state / デバイスの状態 ----

    public DeviceState DeviceState
    {
        get => _deviceState;
        private set
        {
            if (_deviceState != value)
            {
                _deviceState = value;
                Notify();
                Notify(nameof(DeviceStateText));
            }
        }
    }

    public string DeviceStateText => L10n.Get(_deviceState switch
    {
        DeviceState.Connected => "DeviceConnected",
        DeviceState.Receiving => "DeviceReceiving",
        DeviceState.NotConnected => "DeviceNotConnected",
        DeviceState.DriverMissing => "DeviceDriverMissing",
        _ => "DeviceChecking",
    });

    public string DeviceModel => _deviceModel.Length > 0 ? _deviceModel : L10n.Get("None");

    public string DeviceTuner => _deviceTuner.Length > 0 ? _deviceTuner : L10n.Get("None");

    private void PollDevice()
    {
        if (_isPlaying || _devicePollRunning)
        {
            return;
        }
        _devicePollRunning = true;
        Task.Run(() =>
        {
            DeviceState state;
            string model = "";
            try
            {
                lock (_deviceLock)
                {
                    string? found = RtlSdrDevice.FindFirstDeviceModel();
                    state = found is null ? DeviceState.NotConnected : DeviceState.Connected;
                    model = found ?? "";
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                state = DeviceState.DriverMissing;
            }

            _dispatcher.BeginInvoke(() =>
            {
                _devicePollRunning = false;
                if (!_isPlaying)
                {
                    SetDeviceInfo(state, model, tuner: state == DeviceState.Connected ? _deviceTuner : "");
                }
            });
        });
    }

    private void SetDeviceInfo(DeviceState state, string model, string tuner)
    {
        DeviceState = state;
        if (model != _deviceModel)
        {
            _deviceModel = model;
            Notify(nameof(DeviceModel));
        }
        if (tuner != _deviceTuner)
        {
            _deviceTuner = tuner;
            Notify(nameof(DeviceTuner));
        }
    }

    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

/// <summary>
/// One row of the list, corresponding to one aircraft.
/// リストの 1 行。航空機 1 機に対応する。
/// </summary>
public sealed class AircraftRow(string icao) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Icao { get; } = icao;
    public string? Callsign { get; private set; }
    public int? AltitudeFeet { get; private set; }
    public double? SpeedKnots { get; private set; }
    public double? TrackDegrees { get; private set; }
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public double? DistanceKm { get; private set; }

    public bool HasPosition => Latitude is not null;

    /// <summary>
    /// Shows the callsign if there is one, otherwise the address.
    /// コールサインがあればコールサインを、なければアドレスを表示する。
    /// </summary>
    public string Title => string.IsNullOrEmpty(Callsign) ? Icao : Callsign;

    public string AltitudeText => AltitudeFeet is { } feet ? L10n.Format("AltitudeValue", feet) : L10n.Get("None");

    public string SpeedText => SpeedKnots is { } knots ? L10n.Format("SpeedValue", knots) : L10n.Get("None");

    public string DistanceText => DistanceKm is { } km ? L10n.Format("DistanceValue", km) : L10n.Get("None");

    public void Update(Aircraft aircraft, GeoPoint reference)
    {
        Callsign = aircraft.Callsign;
        AltitudeFeet = aircraft.AltitudeFeet;
        SpeedKnots = aircraft.GroundSpeedKnots;
        TrackDegrees = aircraft.TrackDegrees;
        Latitude = aircraft.Position?.Latitude;
        Longitude = aircraft.Position?.Longitude;
        DistanceKm = aircraft.Position?.DistanceKmTo(reference);
        // Once per second and once per row, so simply notify all properties.
        // 1 秒に 1 回、1 行につき 1 回なので、全プロパティをまとめて通知する。
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>
    /// Makes the list re-read every text of this row, e.g. after a language change.
    /// この行の文字列をすべて読み直させる（言語を切り替えた後など）。
    /// </summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>
/// One row of the list, corresponding to one APRS station or object.
/// リストの 1 行。APRS の局またはオブジェクト 1 つに対応する。
/// </summary>
public sealed class StationRow(string name) : INotifyPropertyChanged
{
    private const double KmhPerKnot = 1.852;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; } = name;
    public string? Comment { get; private set; }
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public double? CourseDegrees { get; private set; }
    public double? SpeedKmh { get; private set; }
    public double? DistanceKm { get; private set; }
    public int SecondsSinceHeard { get; private set; }

    public bool HasPosition => Latitude is not null;

    public bool IsMoving => SpeedKmh >= 1;

    /// <summary>
    /// The second line of the row: the speed while moving, then whatever text the station sent.
    /// 行の 2 行目：移動中は速度、続いて局が送ってきた文字列。
    /// </summary>
    public string DetailText => string.Join(" · ", new[]
    {
        IsMoving ? L10n.Format("SpeedKmhValue", SpeedKmh!.Value) : null,
        string.IsNullOrWhiteSpace(Comment) ? null : Comment,
    }.Where(part => part is not null));

    public bool HasDetail => DetailText.Length > 0;

    public string DistanceText => DistanceKm is { } km ? L10n.Format("DistanceValue", km) : L10n.Get("None");

    /// <summary>
    /// How long ago the station was last heard.
    /// その局を最後に受信してからの時間。
    /// </summary>
    public string AgeText => SecondsSinceHeard < 60
        ? L10n.Format("AgeSeconds", SecondsSinceHeard)
        : L10n.Format("AgeMinutes", SecondsSinceHeard / 60);

    public void Update(Station station, GeoPoint reference, DateTime nowUtc)
    {
        Comment = station.Comment;
        Latitude = station.Latitude;
        Longitude = station.Longitude;
        CourseDegrees = station.CourseDegrees;
        SpeedKmh = station.SpeedKnots * KmhPerKnot;
        DistanceKm = station is { Latitude: { } latitude, Longitude: { } longitude }
            ? new GeoPoint(latitude, longitude).DistanceKmTo(reference)
            : null;
        SecondsSinceHeard = Math.Max(0, (int)(nowUtc - station.LastSeenUtc).TotalSeconds);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>
    /// Makes the list re-read every text of this row, e.g. after a language change.
    /// この行の文字列をすべて読み直させる（言語を切り替えた後など）。
    /// </summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>
/// One entry of the signal list: ADS-B, or APRS on one channel.
/// 信号リストの 1 項目：ADS-B、または 1 つのチャンネルの APRS。
/// </summary>
/// <param name="Channel">
/// Null for ADS-B.
/// ADS-B の場合は null。
/// </param>
public sealed record SignalOption(string Key, AprsChannel? Channel)
{
    public string Name => L10n.Get(Key);

    public bool IsAprs => Channel is not null;
}

public enum DeviceState
{
    Checking,
    NotConnected,
    Connected,
    Receiving,
    DriverMissing,
}

public sealed class RelayCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute();
}
