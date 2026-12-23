using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using RtlAir.Adsb;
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

    private readonly AdsbReceiver _receiver = new(ReferenceLocation);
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

    // There are no strong broadcast signals near 1090MHz and aircraft signals are weak, so the default is maximum gain.
    // 1090MHz 付近には強い放送信号がなく、航空機の信号は弱いので、既定は最大ゲインにしている。
    private double _gainDb = 49.6;
    private bool _isPlaying;
    // Kept as a function, not as text, so that the message follows a language change.
    // 文字列ではなく関数で持つ。言語を切り替えたときにメッセージも切り替わるようにするため。
    private Func<string>? _error;
    private AircraftRow? _selectedAircraft;
    private long _lastMessageCount;
    private double _messagesPerSecond;

    public MainViewModel()
    {
        ToggleCommand = new RelayCommand(Toggle);
        L10n.LanguageChanged += OnLanguageChanged;
        _receiver.DeviceLost += () => _dispatcher.BeginInvoke(OnDeviceLost);

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _refreshTimer.Tick += (_, _) => Refresh();

        _gainTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(60) };
        _gainTimer.Tick += (_, _) =>
        {
            _gainTimer.Stop();
            Guarded(() => _receiver.SetGain(_gainDb));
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

    public ICommand ToggleCommand { get; }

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
                nameof(DeviceStateText), nameof(DeviceModel), nameof(DeviceTuner),
            ])
        {
            Notify(property);
        }
        foreach (AircraftRow row in Aircraft)
        {
            row.Refresh();
        }
    }

    public ObservableCollection<AircraftRow> Aircraft { get; } = [];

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

    public string AircraftCountText => Aircraft.Count.ToString(CultureInfo.CurrentCulture);

    public string PositionedCountText =>
        Aircraft.Count(a => a.HasPosition).ToString(CultureInfo.CurrentCulture);

    public string MessageRateText => _messagesPerSecond.ToString("F0", CultureInfo.CurrentCulture);

    public bool IsListEmpty => Aircraft.Count == 0;

    private void Refresh()
    {
        if (!_isPlaying)
        {
            return;
        }
        if (_demo)
        {
            FeedDemo();
        }
        long count = _receiver.MessageCount;
        _messagesPerSecond = count - _lastMessageCount;
        _lastMessageCount = count;

        IReadOnlyList<Aircraft> snapshot = _receiver.Tracker.Snapshot(DateTime.UtcNow);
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

        NotifyStats();
        MapUpdateRequested?.Invoke([.. Aircraft.Where(a => a.HasPosition)]);
    }

    private void NotifyStats()
    {
        Notify(nameof(AircraftCountText));
        Notify(nameof(PositionedCountText));
        Notify(nameof(MessageRateText));
        Notify(nameof(IsListEmpty));
    }

    // ---- Demo data (development) / デモデータ（開発用） ----

    private bool _demo;
    private int _demoTick;

    /// <summary>
    /// Development: without opening the device, runs a few simulated aircraft through
    /// "message → list → map", to check the interface when no real signal can be received.
    /// The callsigns all start with DEMO, and the status bar also states that the data is simulated.
    /// 開発用：デバイスを開かずに、模擬の航空機を数機使って「メッセージ→リスト→地図」を一通り通す。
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
        _receiver.Tracker.Clear();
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
        _receiver.Tracker.Update(new AdsbMessage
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
            Notify(nameof(ToggleText));
            Notify(nameof(StatusText));
        }
    }

    public string ToggleText => L10n.Get(_isPlaying ? "Stop" : "Start");

    public bool HasProblem => _error is not null;

    public string StatusText =>
        _error?.Invoke() ?? L10n.Get(!_isPlaying ? "StatusReady" : _demo ? "StatusDemo" : "StatusReceiving");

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
        _receiver.Dispose();
    }

    private void Toggle()
    {
        if (_isPlaying)
        {
            StopReceiver(error: null);
            return;
        }

        SetError(null);
        try
        {
            lock (_deviceLock)
            {
                _receiver.Start(_gainDb);
            }
        }
        catch (Exception ex) when (DescribeError(ex) is { } message)
        {
            SetError(message);
            PollDevice();
            return;
        }

        SetDeviceInfo(DeviceState.Receiving, _receiver.DeviceModel, _receiver.TunerName);
        if (_receiver.SupportedGainsDb.Count > 0)
        {
            _supportedGains = _receiver.SupportedGainsDb;
            Notify(nameof(MaxGainDb));
        }
        _lastMessageCount = 0;
        _messagesPerSecond = 0;
        IsPlaying = true;
        _refreshTimer.Start();
    }

    private void StopReceiver(Func<string>? error)
    {
        _refreshTimer.Stop();
        _gainTimer.Stop();
        _receiver.Stop();
        _demo = false;
        _error = error;
        _messagesPerSecond = 0;
        Notify(nameof(HasProblem));
        Notify(nameof(MessageRateText));
        IsPlaying = false;
        // After stopping, the aircraft stay in the list and on the map so they can be looked at;
        // they are cleared when reception starts the next time.
        // 停止した後も、見やすいようにリストと地図の航空機は残しておく。
        // 次に受信を始めるときに消去する。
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
