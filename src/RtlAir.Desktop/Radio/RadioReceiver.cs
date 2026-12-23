using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NAudio.Wave;
using RtlAir.Device;
using RtlAir.Dsp;

namespace RtlAir.Desktop.Radio;

/// <summary>
/// The audio output device could not be opened.
/// 音声出力デバイスを開けなかった。
/// </summary>
public sealed class AudioOutputException(Exception inner) : Exception(inner.Message, inner);

/// <summary>
/// A receiver that connects the device, demodulation and the sound card; the demodulation method is determined by <see cref="ModeProfile"/>.
/// Data flow: device read thread → queue → DSP thread → audio buffer → sound card.
/// デバイス、復調、サウンドカードをつなぐ受信機。復調方式は <see cref="ModeProfile"/> で決まる。
/// データの流れ：デバイス読み取りスレッド → キュー → DSP スレッド → 音声バッファ → サウンドカード。
/// </summary>
public sealed class RadioReceiver : IDisposable
{
    // At most about 0.5 seconds of data may back up in the queue; anything beyond that is dropped so the delay does not keep growing.
    // キューに溜められるのは最大で約 0.5 秒分。それを超えた分は破棄し、遅延が積み重なるのを防ぐ。
    private const int MaxQueuedBlocks = 32;
    // Report the level once every few blocks, about 10 times per second.
    // 数ブロックごとに 1 回レベルを通知する。毎秒約 10 回。
    private const int BlocksPerLevelReport = 6;

    private RtlSdrDevice? _device;
    private WaveOutEvent? _output;
    private BufferedWaveProvider? _audioBuffer;
    private BlockingCollection<(byte[] Buffer, int Length)>? _queue;
    private Thread? _dspThread;
    private volatile float _volume = 0.5f;
    private volatile bool _squelchEnabled = true;
    // Written by the UI thread, read by the DSP thread: non-null means the demodulator must be replaced (mode change) or the state cleared (frequency change).
    // UI スレッドが書き、DSP スレッドが読む。null でなければ、復調器の交換（モード変更）または状態のクリア（周波数変更）が必要という意味。
    private volatile IDemodulator? _pendingDemodulator;
    private volatile bool _resetRequested;
    private int _hardwareOffsetHz;

    /// <summary>
    /// Level update (channel power in dBFS, clipped fraction 0–1, whether the squelch is open). Raised on the DSP thread.
    /// レベルの更新（チャンネル電力 dBFS、クリップの割合 0–1、スケルチが開いているか）。DSP スレッドで発生する。
    /// </summary>
    public event Action<double, double, bool>? LevelUpdated;

    /// <summary>
    /// A new frame of the power spectrum (dBFS, frequency from low to high, with the hardware center frequency in the exact middle),
    /// about 20 frames per second. Raised on the DSP thread.
    /// 新しい 1 フレームのパワースペクトル（dBFS、周波数は低い方から高い方へ、真ん中がハードウェア中心周波数）。
    /// 毎秒約 20 フレーム。DSP スレッドで発生する。
    /// </summary>
    public event Action<float[]>? SpectrumUpdated;

    /// <summary>
    /// The bandwidth covered by the spectrum, equal to the sample rate.
    /// スペクトラムが表示する帯域幅。サンプルレートに等しい。
    /// </summary>
    public const double SpectrumSpanMhz = DemodulatorRates.InputSampleRateHz / 1e6;

    /// <summary>
    /// The device stopped responding during reception. Raised on the device read thread; the handler should switch back to the UI thread before calling <see cref="Stop"/>.
    /// 受信の途中でデバイスが応答しなくなった。デバイス読み取りスレッドで発生するので、処理側は UI スレッドに戻ってから <see cref="Stop"/> を呼ぶこと。
    /// </summary>
    public event Action? DeviceLost;

    public bool IsRunning => _device is not null;

    /// <summary>
    /// The gain steps supported by the current device. Populated only after reception starts.
    /// 現在のデバイスが対応するゲイン段階。受信を開始してから値が入る。
    /// </summary>
    public IReadOnlyList<double> SupportedGainsDb { get; private set; } = [];

    /// <summary>
    /// The model of the current device. Populated only after reception starts.
    /// 現在のデバイスの型番。受信を開始してから値が入る。
    /// </summary>
    public string DeviceModel { get; private set; } = "";

    /// <summary>
    /// The tuner model of the current device. Populated only after reception starts.
    /// 現在のデバイスのチューナーの型番。受信を開始してから値が入る。
    /// </summary>
    public string TunerName { get; private set; } = "";

    /// <summary>
    /// Volume, 0–1.
    /// 音量、0–1。
    /// </summary>
    public double Volume
    {
        get => _volume;
        set => _volume = (float)Math.Clamp(value, 0, 1);
    }

    /// <summary>
    /// Squelch switch; only takes effect in modes that have squelch.
    /// スケルチのオン／オフ。スケルチのあるモードでだけ効く。
    /// </summary>
    public bool SquelchEnabled
    {
        get => _squelchEnabled;
        set => _squelchEnabled = value;
    }

    public void Start(ModeProfile profile, double frequencyMhz, double gainDb)
    {
        if (IsRunning)
        {
            return;
        }

        var format = WaveFormat.CreateIeeeFloatWaveFormat(DemodulatorRates.AudioSampleRateHz, 1);
        var audioBuffer = new BufferedWaveProvider(format)
        {
            BufferDuration = TimeSpan.FromMilliseconds(500),
            DiscardOnBufferOverflow = true,
        };
        WaveOutEvent output;
        try
        {
            output = new WaveOutEvent { DesiredLatency = 100 };
            output.Init(audioBuffer);
        }
        catch (Exception ex)
        {
            throw new AudioOutputException(ex);
        }

        RtlSdrDevice device;
        try
        {
            DeviceModel = RtlSdrDevice.FindFirstDeviceModel() ?? "";
            device = RtlSdrDevice.Open();
        }
        catch
        {
            output.Dispose();
            throw;
        }

        try
        {
            IDemodulator demodulator = profile.CreateDemodulator();
            _hardwareOffsetHz = demodulator.HardwareOffsetHz;

            device.SampleRateHz = DemodulatorRates.InputSampleRateHz;
            device.CenterFrequencyHz = ToHardwareHz(frequencyMhz);
            device.SetManualGain(gainDb);
            SupportedGainsDb = device.GetSupportedGainsDb();
            TunerName = device.TunerName;

            var queue = new BlockingCollection<(byte[], int)>(MaxQueuedBlocks);
            _queue = queue;
            _audioBuffer = audioBuffer;
            _output = output;
            _device = device;
            _pendingDemodulator = null;
            _resetRequested = false;

            _dspThread = new Thread(() => RunDsp(queue, audioBuffer, demodulator)) { IsBackground = true, Name = "DSP" };
            _dspThread.Start();

            device.StreamFailed += () => DeviceLost?.Invoke();
            device.Start(iq =>
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(iq.Length);
                iq.CopyTo(buffer);
                if (queue.IsAddingCompleted || !queue.TryAdd((buffer, iq.Length)))
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            });
            output.Play();
        }
        catch
        {
            _device = device;
            _output = output;
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        _device?.Dispose();
        _device = null;

        _queue?.CompleteAdding();
        _dspThread?.Join();
        _dspThread = null;
        _queue?.Dispose();
        _queue = null;

        _output?.Dispose();
        _output = null;
        _audioBuffer = null;
    }

    /// <summary>
    /// Changes the frequency; the mode stays the same.
    /// 周波数を変える。モードはそのまま。
    /// </summary>
    public void SetFrequency(double frequencyMhz)
    {
        if (_device is { } device)
        {
            device.CenterFrequencyHz = ToHardwareHz(frequencyMhz);
            _resetRequested = true;
        }
    }

    /// <summary>
    /// Changes the mode, switching to the new mode's frequency and gain at the same time.
    /// モードを変え、同時に新しいモードの周波数とゲインに切り替える。
    /// </summary>
    public void SetMode(ModeProfile profile, double frequencyMhz, double gainDb)
    {
        if (_device is { } device)
        {
            IDemodulator demodulator = profile.CreateDemodulator();
            _hardwareOffsetHz = demodulator.HardwareOffsetHz;
            device.CenterFrequencyHz = ToHardwareHz(frequencyMhz);
            device.SetManualGain(gainDb);
            _pendingDemodulator = demodulator;
        }
    }

    public void SetGain(double gainDb) => _device?.SetManualGain(gainDb);

    public void Dispose() => Stop();

    private uint ToHardwareHz(double frequencyMhz) => (uint)(Math.Round(frequencyMhz * 1e6) + _hardwareOffsetHz);

    private void RunDsp(
        BlockingCollection<(byte[] Buffer, int Length)> queue, BufferedWaveProvider audioBuffer, IDemodulator demodulator)
    {
        var audio = new float[DemodulatorRates.MaxOutputLength(RtlSdrDevice.BlockLength)];
        var audioBytes = new byte[audio.Length * sizeof(float)];
        int blocksSinceReport = 0;
        var spectrum = new SpectrumAnalyzer();

        foreach ((byte[] buffer, int length) in queue.GetConsumingEnumerable())
        {
            if (_pendingDemodulator is { } pending)
            {
                _pendingDemodulator = null;
                demodulator = pending;
                audioBuffer.ClearBuffer();
                spectrum.Reset();
            }
            if (_resetRequested)
            {
                _resetRequested = false;
                demodulator.Reset();
                audioBuffer.ClearBuffer();
                spectrum.Reset();
            }
            if (spectrum.Feed(buffer.AsSpan(0, length)) is { } frame)
            {
                SpectrumUpdated?.Invoke(frame);
            }
            if (demodulator is NarrowbandDemodulator narrowband)
            {
                narrowband.SquelchEnabled = _squelchEnabled;
            }

            int count = demodulator.Process(buffer.AsSpan(0, length), audio);
            ArrayPool<byte>.Shared.Return(buffer);

            float volume = _volume;
            Span<float> samples = audio.AsSpan(0, count);
            for (int n = 0; n < samples.Length; n++)
            {
                samples[n] = Math.Clamp(samples[n] * volume, -1f, 1f);
            }
            MemoryMarshal.AsBytes(samples).CopyTo(audioBytes);
            audioBuffer.AddSamples(audioBytes, 0, count * sizeof(float));

            if (++blocksSinceReport >= BlocksPerLevelReport)
            {
                blocksSinceReport = 0;
                LevelUpdated?.Invoke(demodulator.ChannelPowerDbfs, demodulator.ClippedFraction, demodulator.IsSquelchOpen);
            }
        }
    }
}
