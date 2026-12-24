using RtlAir.Aprs;
using RtlAir.Device;

namespace RtlAir.Radar.Radio;

/// <summary>
/// What the two receivers have in common, so that the interface can drive either of them.
/// 2 つの受信機に共通する部分。画面側がどちらも同じように扱えるようにする。
/// </summary>
public interface IRadarReceiver : IDisposable
{
    /// <summary>
    /// The device stopped responding in the middle of reception. Raised on the device's read thread.
    /// 受信の途中でデバイスが応答しなくなった。デバイスの読み取りスレッド上で発生する。
    /// </summary>
    event Action? DeviceLost;

    /// <summary>
    /// Number of messages or packets decoded since this reception started.
    /// 今回の受信を始めてから復号したメッセージまたはパケットの数。
    /// </summary>
    long MessageCount { get; }

    IReadOnlyList<double> SupportedGainsDb { get; }
    string DeviceModel { get; }
    string TunerName { get; }

    void Start(double gainDb);
    void Stop();
    void SetGain(double gainDb);
}

/// <summary>
/// One APRS channel: a frequency and the speed used on it.
/// APRS のチャンネル 1 つ：周波数と、そこで使われる速度。
/// </summary>
public sealed record AprsChannel(uint FrequencyHz, AprsBaud Baud)
{
    // The two frequencies used for APRS in Japan.
    // 日本で APRS に使われている 2 つの周波数。
    public static AprsChannel Japan1200 { get; } = new(144_640_000, AprsBaud.Afsk1200);
    public static AprsChannel Japan9600 { get; } = new(144_660_000, AprsBaud.Fsk9600);

    public int BitsPerSecond => Baud == AprsBaud.Afsk1200 ? 1200 : 9600;
}

/// <summary>
/// Connects the device, packet demodulation and station tracking.
/// Demodulation runs directly on the device's read thread.
/// デバイス、パケットの復調、局の追跡をつなぐ。
/// 復調はデバイスの読み取りスレッド上でそのまま行う。
/// </summary>
public sealed class AprsReceiver : IRadarReceiver
{
    private RtlSdrDevice? _device;
    private long _packets;

    public StationTracker Tracker { get; } = new();

    /// <summary>
    /// Takes effect the next time reception starts.
    /// 次に受信を始めるときに反映される。
    /// </summary>
    public AprsChannel Channel { get; set; } = AprsChannel.Japan1200;

    public event Action? DeviceLost;

    public bool IsRunning => _device is not null;

    public long MessageCount => Interlocked.Read(ref _packets);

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
            device.SampleRateHz = AprsDemodulator.SampleRateHz;
            device.CenterFrequencyHz = (uint)(Channel.FrequencyHz + AprsDemodulator.HardwareOffsetHz);
            device.SetManualGain(gainDb);
            SupportedGainsDb = device.GetSupportedGainsDb();
            TunerName = device.TunerName;

            var demodulator = new AprsDemodulator(Channel.Baud);
            Interlocked.Exchange(ref _packets, 0);
            Tracker.Clear();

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

    private void OnFrame(Ax25Frame frame)
    {
        if (AprsPacket.FromFrame(frame) is { } packet)
        {
            Interlocked.Increment(ref _packets);
            Tracker.Update(packet, DateTime.UtcNow);
        }
    }
}
