using RtlAir.Adsb;
using RtlAir.Device;

namespace RtlAir.Radar.Radio;

/// <summary>
/// Connects the device, message demodulation and aircraft tracking.
/// Demodulation runs directly on the device's read thread.
/// デバイス、メッセージの復調、航空機の追跡をつなぐ。
/// 復調はデバイスの読み取りスレッド上でそのまま行う。
/// </summary>
public sealed class AdsbReceiver : IRadarReceiver
{
    private const uint FrequencyHz = 1_090_000_000;

    private RtlSdrDevice? _device;
    private ModeSDemodulator _demodulator = new();
    private long _messages;

    /// <param name="receiverLocation">
    /// Approximate location of the receiver, used to recover the latitude and longitude of aircraft.
    /// 受信機のおおよその位置。航空機の緯度と経度を復元するのに使う。
    /// </param>
    public AdsbReceiver(GeoPoint receiverLocation)
    {
        Tracker = new AircraftTracker(receiverLocation);
    }

    public AircraftTracker Tracker { get; }

    /// <summary>
    /// The device stopped responding in the middle of reception. Raised on the device's read thread;
    /// the handler should switch back to the UI thread before calling <see cref="Stop"/>.
    /// 受信の途中でデバイスが応答しなくなった。デバイスの読み取りスレッド上で発生するので、
    /// ハンドラー側は UI スレッドに戻ってから <see cref="Stop"/> を呼ぶこと。
    /// </summary>
    public event Action? DeviceLost;

    public bool IsRunning => _device is not null;

    /// <summary>
    /// Number of ADS-B messages decoded since this reception started.
    /// 今回の受信を始めてから復号した ADS-B メッセージの数。
    /// </summary>
    public long MessageCount => Interlocked.Read(ref _messages);

    public IReadOnlyList<double> SupportedGainsDb { get; private set; } = [];
    public string DeviceModel { get; private set; } = "";
    public string TunerName { get; private set; } = "";

    public void Start(double gainDb)
    {
        if (IsRunning)
        {
            return;
        }
        DeviceModel = RtlSdrDevice.FindFirstDeviceModel() ?? "";
        RtlSdrDevice device = RtlSdrDevice.Open();
        try
        {
            device.SampleRateHz = ModeSDemodulator.SampleRateHz;
            device.CenterFrequencyHz = FrequencyHz;
            device.SetManualGain(gainDb);
            SupportedGainsDb = device.GetSupportedGainsDb();
            TunerName = device.TunerName;

            _demodulator = new ModeSDemodulator();
            Interlocked.Exchange(ref _messages, 0);
            Tracker.Clear();
            ModeSDemodulator demodulator = _demodulator;

            device.StreamFailed += () => DeviceLost?.Invoke();
            device.Start(iq => demodulator.Process(iq, OnFrame));
            _device = device;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public void Stop()
    {
        _device?.Dispose();
        _device = null;
    }

    public void SetGain(double gainDb) => _device?.SetManualGain(gainDb);

    public void Dispose() => Stop();

    private void OnFrame(ReadOnlySpan<byte> frame)
    {
        if (AdsbDecoder.Decode(frame) is { } message)
        {
            Interlocked.Increment(ref _messages);
            Tracker.Update(message, DateTime.UtcNow);
        }
    }
}
