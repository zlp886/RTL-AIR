using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using RtlAir.Desktop.Localization;
using RtlAir.Desktop.Radio;
using RtlAir.Device;

namespace RtlAir.Desktop.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    // Display range of the signal strength bar (dBFS).
    // 信号強度バーの表示範囲（dBFS）。
    private const double MeterFloorDbfs = -60;
    // Warn about overload when clipped samples exceed this fraction.
    // クリップしたサンプルがこの割合を超えたら過負荷を知らせる。
    private const double OverloadThreshold = 0.01;

    private readonly RadioReceiver _receiver = new();
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    // Dragging a slider changes the value continuously; wait a moment before sending it to the device so it does not retune at every step.
    // スライダーをドラッグすると値が連続して変わる。少し待ってからデバイスに送り、1 目盛りごとに同調し直すのを避ける。
    private readonly DispatcherTimer _frequencyTimer;
    private readonly DispatcherTimer _gainTimer;
    // While not receiving, periodically check whether the device is plugged in.
    // 受信していない間は、デバイスが接続されているかを定期的に確認する。
    private readonly DispatcherTimer _deviceTimer;
    // Querying the device and opening the device must not happen at the same time.
    // デバイスの確認とデバイスのオープンを同時に行ってはならない。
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

    // Each mode remembers its own frequency, gain and selected group, and restores them when switched back to.
    // モードごとに周波数、ゲイン、選択中のグループを覚えておき、戻ってきたときに復元する。
    private readonly Dictionary<RadioMode, ModeMemory> _memory = new()
    {
        [RadioMode.FmBroadcast] = new(ModeProfiles.FmBroadcast),
        [RadioMode.UhfVhf] = new(ModeProfiles.UhfVhf),
        [RadioMode.Airband] = new(ModeProfiles.Airband),
    };

    private ModeProfile _profile = ModeProfiles.FmBroadcast;
    private StationGroup _selectedGroup;
    private Station? _selectedStation;
    private double _frequencyMhz;
    private double _gainDb;
    private double _volumePercent = 50;
    private bool _squelchEnabled = true;
    private bool _isPlaying;
    private double? _signalDbfs;
    private bool _isOverloaded;
    private bool _isSquelchOpen = true;
    // Kept as a function, not as text, so that the message follows a language change.
    // 文字列ではなく関数で持つ。言語を切り替えたときにメッセージも切り替わるようにするため。
    private Func<string>? _error;
    // While the mode is being switched the slider's range changes and it may write back a clamped value; such writes are ignored during that time.
    // モード切り替え中はスライダーの範囲が変わり、切り詰められた値が書き戻されることがある。その間の書き込みは無視する。
    private bool _switchingMode;
    private bool _groupDetached;
    private int _spectrumPending;

    public MainViewModel()
    {
        ModeMemory memory = _memory[_profile.Mode];
        _frequencyMhz = memory.FrequencyMhz;
        _gainDb = memory.GainDb;
        _selectedGroup = memory.Group;
        _selectedStation = FindStation();

        _frequencyTimer = CreateDebounceTimer(() => Guarded(() => _receiver.SetFrequency(_frequencyMhz)));
        _gainTimer = CreateDebounceTimer(() => Guarded(() => _receiver.SetGain(_gainDb)));

        ToggleCommand = new RelayCommand(Toggle);
        L10n.LanguageChanged += OnLanguageChanged;
        StepDownCommand = new RelayCommand(() => Step(-1));
        StepUpCommand = new RelayCommand(() => Step(+1));

        _receiver.Volume = _volumePercent / 100;
        _receiver.LevelUpdated += (dbfs, clipped, open) => _dispatcher.BeginInvoke(() => OnLevel(dbfs, clipped, open));
        _receiver.DeviceLost += () => _dispatcher.BeginInvoke(OnDeviceLost);
        _receiver.SpectrumUpdated += frame =>
        {
            // Drop this frame if the UI has not finished drawing the previous one, so pending frames do not pile up.
            // UI が前のフレームを描き終えていなければこのフレームは捨て、未処理のフレームが溜まらないようにする。
            if (Interlocked.Exchange(ref _spectrumPending, 1) == 0)
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    _spectrumPending = 0;
                    if (_isPlaying)
                    {
                        SpectrumFrame?.Invoke(frame);
                    }
                });
            }
        };

        _deviceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _deviceTimer.Tick += (_, _) => PollDevice();
        _deviceTimer.Start();
        PollDevice();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand ToggleCommand { get; }
    public ICommand StepDownCommand { get; }
    public ICommand StepUpCommand { get; }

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
                nameof(SelectedLanguage), nameof(GainText), nameof(VolumeText), nameof(ToggleText), nameof(SignalText),
                nameof(StatusText), nameof(DeviceStateText), nameof(DeviceModel), nameof(DeviceTuner),
            ])
        {
            Notify(property);
        }
        foreach (StationGroup group in _memory.Keys.SelectMany(mode => ModeProfiles.Get(mode).Groups))
        {
            group.RefreshName();
        }
    }

    // ---- Spectrum / スペクトラム ----

    /// <summary>
    /// A new frame of the power spectrum. Raised on the UI thread.
    /// 新しい 1 フレームのパワースペクトル。UI スレッドで発生する。
    /// </summary>
    public event Action<float[]>? SpectrumFrame;

    /// <summary>
    /// The spectrum plot should be cleared (reception stopped, or the frequency range changed). Raised on the UI thread.
    /// スペクトラム図を消去すべきとき（受信停止、または周波数範囲の変化）。UI スレッドで発生する。
    /// </summary>
    public event Action? SpectrumCleared;

    public double SpectrumSpanMhz => RadioReceiver.SpectrumSpanMhz;

    /// <summary>
    /// The frequency at the left edge of the spectrum plot.
    /// スペクトラム図の左端の周波数。
    /// </summary>
    public double SpectrumStartMhz => _frequencyMhz + _profile.HardwareOffsetMhz - SpectrumSpanMhz / 2;

    public double ChannelWidthMhz => _profile.ChannelWidthMhz;

    // ---- Mode / モード ----

    public RadioMode Mode
    {
        get => _profile.Mode;
        set
        {
            if (value == _profile.Mode)
            {
                return;
            }

            // Save the current mode's state and fetch the new mode's state from last time.
            // 現在のモードの状態を記録し、新しいモードの前回の状態を取り出す。
            _memory[_profile.Mode] = new ModeMemory(_frequencyMhz, _gainDb, _selectedGroup);
            ModeMemory memory = _memory[value];

            _switchingMode = true;
            // Take the selection out of the group box before its list is replaced. If the box still has a
            // selection at that moment, it clears it itself and then ignores the new one, and is left blank.
            // グループのリストを差し替える前に、ボックスの選択を外しておく。選択が残ったまま差し替えると、
            // ボックスが自分で選択を消したうえで新しい選択を無視し、空白のままになる。
            _groupDetached = true;
            Notify(nameof(SelectedGroup));
            _groupDetached = false;
            _profile = ModeProfiles.Get(value);
            _frequencyMhz = memory.FrequencyMhz;
            _gainDb = memory.GainDb;
            _selectedGroup = memory.Group;
            _selectedStation = FindStation();
            _signalDbfs = null;
            _isOverloaded = false;
            _isSquelchOpen = !_profile.HasSquelch;

            foreach (string property in (string[])
                [
                    nameof(Mode), nameof(IsFmMode), nameof(IsUvMode), nameof(IsAirMode),
                    nameof(MinFrequencyMhz), nameof(MaxFrequencyMhz), nameof(FrequencyStepMhz), nameof(HasSquelch),
                    nameof(Groups), nameof(SelectedGroup), nameof(SelectedStation),
                    nameof(GainDb), nameof(GainText), nameof(SignalFraction), nameof(SignalText),
                ])
            {
                Notify(property);
            }
            _switchingMode = false;
            // The range has finished updating; notify the frequency last so the slider lands in the right position.
            // 範囲の更新が終わってから最後に周波数を通知する。そうしないとスライダーが正しい位置に来ない。
            Notify(nameof(FrequencyMhz));
            Notify(nameof(FrequencyText));
            Notify(nameof(HasProblem));
            Notify(nameof(StatusText));
            Notify(nameof(ChannelWidthMhz));
            Notify(nameof(SpectrumStartMhz));
            SpectrumCleared?.Invoke();

            _frequencyTimer.Stop();
            _gainTimer.Stop();
            Guarded(() => _receiver.SetMode(_profile, _frequencyMhz, _gainDb));
        }
    }

    // One bound to each of the three radio buttons. Nothing happens on uncheck; the one that gets checked does the switching.
    // 3 つのラジオボタンにそれぞれ 1 つずつバインドする。選択解除時は何もせず、選択された側が切り替えを行う。
    public bool IsFmMode { get => Mode == RadioMode.FmBroadcast; set { if (value) Mode = RadioMode.FmBroadcast; } }
    public bool IsUvMode { get => Mode == RadioMode.UhfVhf; set { if (value) Mode = RadioMode.UhfVhf; } }
    public bool IsAirMode { get => Mode == RadioMode.Airband; set { if (value) Mode = RadioMode.Airband; } }

    // ---- Frequency / 周波数 ----

    public double MinFrequencyMhz => _profile.MinMhz;
    public double MaxFrequencyMhz => _profile.MaxMhz;
    public double FrequencyStepMhz => _profile.StepMhz;

    public double FrequencyMhz
    {
        get => _frequencyMhz;
        set
        {
            if (_switchingMode)
            {
                return;
            }
            double snapped = _profile.Snap(value);
            if (snapped == _frequencyMhz)
            {
                // When the input is corrected back to the original value, the input box must still refresh its display.
                // 入力が元の値に補正された場合も、入力欄の表示を更新させる。
                Notify(nameof(FrequencyText));
                return;
            }
            _frequencyMhz = snapped;
            Notify();
            Notify(nameof(FrequencyText));
            Notify(nameof(StatusText));
            Notify(nameof(SpectrumStartMhz));
            // After a frequency change the plot's content belongs to the old frequency; clear it and redraw.
            // 周波数を変えると図の内容は古い周波数のものになるので、消して描き直す。
            SpectrumCleared?.Invoke();
            _selectedStation = FindStation();
            Notify(nameof(SelectedStation));
            Restart(_frequencyTimer);
        }
    }

    /// <summary>
    /// The text in the frequency input box. The number of decimal places varies with the mode.
    /// 周波数入力欄の文字列。小数点以下の桁数はモードによって変わる。
    /// </summary>
    public string FrequencyText
    {
        get => _profile.FormatFrequency(_frequencyMhz);
        set
        {
            string text = (value ?? "").Trim().Replace(',', '.');
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double mhz))
            {
                FrequencyMhz = mhz;
            }
            else
            {
                Notify();
            }
        }
    }

    /// <summary>
    /// Tunes the frequency by steps; a positive steps value goes up.
    /// ステップ単位で周波数を動かす。steps が正なら上方向。
    /// </summary>
    public void Step(int steps) => FrequencyMhz = _frequencyMhz + steps * _profile.StepMhz;

    // ---- Gain, volume, squelch / ゲイン、音量、スケルチ ----

    public double GainDb
    {
        get => _gainDb;
        set
        {
            if (_switchingMode)
            {
                return;
            }
            double snapped = _supportedGains.MinBy(g => Math.Abs(g - value));
            if (snapped == _gainDb)
            {
                return;
            }
            _gainDb = snapped;
            Notify();
            Notify(nameof(GainText));
            Restart(_gainTimer);
        }
    }

    public double MaxGainDb => _supportedGains[^1];

    public string GainText => L10n.Format("GainValue", _gainDb);

    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            _volumePercent = Math.Clamp(value, 0, 100);
            _receiver.Volume = _volumePercent / 100;
            Notify();
            Notify(nameof(VolumeText));
        }
    }

    public string VolumeText => L10n.Format("VolumeValue", _volumePercent);

    /// <summary>
    /// Whether the current mode has squelch. FM broadcast always has a signal, so it is not needed.
    /// 現在のモードにスケルチがあるか。FM 放送は常に信号があるので不要。
    /// </summary>
    public bool HasSquelch => _profile.HasSquelch;

    public bool SquelchEnabled
    {
        get => _squelchEnabled;
        set
        {
            _squelchEnabled = value;
            _receiver.SquelchEnabled = value;
            Notify();
        }
    }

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

    /// <summary>
    /// The fill fraction of the signal strength bar, 0–1.
    /// 信号強度バーの塗りつぶしの割合、0–1。
    /// </summary>
    public double SignalFraction =>
        _signalDbfs is { } dbfs ? Math.Clamp((dbfs - MeterFloorDbfs) / -MeterFloorDbfs, 0, 1) : 0;

    public string SignalText =>
        _signalDbfs is { } dbfs ? L10n.Format("SignalValue", dbfs) : L10n.Get("SignalNone");

    public bool HasProblem => _error is not null || (_isPlaying && _isOverloaded);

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
            if (_isOverloaded)
            {
                return L10n.Get("StatusOverload");
            }
            string key = _isSquelchOpen ? "StatusPlaying" : "StatusWaiting";
            return L10n.Format(key, FrequencyText, _profile.ModulationName);
        }
    }

    public void Start()
    {
        if (!_isPlaying)
        {
            Toggle();
        }
    }

    public void Dispose()
    {
        L10n.LanguageChanged -= OnLanguageChanged;
        _deviceTimer.Stop();
        _frequencyTimer.Stop();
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
                _receiver.SquelchEnabled = _squelchEnabled;
                _receiver.Start(_profile, _frequencyMhz, _gainDb);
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
        _isSquelchOpen = !_profile.HasSquelch;
        IsPlaying = true;
    }

    private void StopReceiver(Func<string>? error)
    {
        _frequencyTimer.Stop();
        _gainTimer.Stop();
        _receiver.Stop();
        _signalDbfs = null;
        _isOverloaded = false;
        _error = error;
        SpectrumCleared?.Invoke();
        Notify(nameof(SignalFraction));
        Notify(nameof(SignalText));
        Notify(nameof(HasProblem));
        IsPlaying = false;
        // Assume the device is still there for now; the query that follows gives the real state.
        // まずデバイスはまだあるものとしておく。続く確認で実際の状態が分かる。
        DeviceState = DeviceState.Connected;
        PollDevice();
    }

    private void OnLevel(double dbfs, double clippedFraction, bool squelchOpen)
    {
        if (!_isPlaying)
        {
            return;
        }
        // Displayed in whole dB; the UI is not refreshed if the value has not changed.
        // 整数 dB で表示する。値が変わらなければ画面を更新しない。
        double rounded = Math.Round(dbfs);
        if (rounded != _signalDbfs)
        {
            _signalDbfs = rounded;
            Notify(nameof(SignalFraction));
            Notify(nameof(SignalText));
        }

        bool overloaded = clippedFraction > OverloadThreshold;
        if (overloaded != _isOverloaded || squelchOpen != _isSquelchOpen)
        {
            _isOverloaded = overloaded;
            _isSquelchOpen = squelchOpen;
            Notify(nameof(HasProblem));
            Notify(nameof(StatusText));
        }
    }

    private void OnDeviceLost()
    {
        if (_isPlaying)
        {
            StopReceiver(() => L10n.Get("ErrorDeviceLost"));
        }
    }

    /// <summary>
    /// When a device call fails during reception, stops and shows the reason.
    /// 受信中にデバイスの操作でエラーが起きたら、停止して原因を表示する。
    /// </summary>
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
        AudioOutputException e => () => L10n.Format("ErrorAudio", e.Message),
        _ => null,
    };

    // ---- Device status / デバイスの状態 ----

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

    /// <summary>
    /// The device model; "—" when there is no device.
    /// デバイスの型番。デバイスがないときは "—"。
    /// </summary>
    public string DeviceModel => _deviceModel.Length > 0 ? _deviceModel : L10n.Get("SignalNone");

    /// <summary>
    /// The tuner model; known only after the device is opened.
    /// チューナーの型番。デバイスを開くまで分からない。
    /// </summary>
    public string DeviceTuner => _deviceTuner.Length > 0 ? _deviceTuner : L10n.Get("SignalNone");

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
                // If reception has already started during the query, do not overwrite the "receiving" state.
                // 確認中にすでに受信が始まっていた場合は、「受信中」の状態を上書きしない。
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

    // ---- Preset list / プリセットリスト ----

    public IReadOnlyList<StationGroup> Groups => _profile.Groups;

    public StationGroup? SelectedGroup
    {
        get => _groupDetached ? null : _selectedGroup;
        set
        {
            if (_switchingMode || value is null || value == _selectedGroup)
            {
                return;
            }
            _selectedGroup = value;
            Notify();
            _selectedStation = FindStation();
            Notify(nameof(SelectedStation));
        }
    }

    /// <summary>
    /// The item selected in the list. Clicking an item jumps to its frequency; manually tuning to an item's frequency also selects it automatically.
    /// リストで選択中の項目。クリックするとその周波数に移動する。手動である項目の周波数に合わせた場合も自動的に選択される。
    /// </summary>
    public Station? SelectedStation
    {
        get => _selectedStation;
        set
        {
            if (_switchingMode || value is null || value == _selectedStation)
            {
                return;
            }
            FrequencyMhz = value.FrequencyMhz;
        }
    }

    private Station? FindStation() =>
        _selectedGroup.Stations.FirstOrDefault(s => Math.Abs(s.FrequencyMhz - _frequencyMhz) < _profile.SnapMhz / 2);

    private DispatcherTimer CreateDebounceTimer(Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(60),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        return timer;
    }

    private void Restart(DispatcherTimer timer)
    {
        timer.Stop();
        if (_isPlaying)
        {
            timer.Start();
        }
    }

    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    private readonly record struct ModeMemory(double FrequencyMhz, double GainDb, StationGroup Group)
    {
        public ModeMemory(ModeProfile profile) : this(profile.DefaultMhz, profile.DefaultGainDb, profile.Groups[0])
        {
        }
    }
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
