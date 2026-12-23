using System.Runtime.InteropServices;

namespace RtlAir.Device;

/// <summary>
/// Callback invoked when a block of IQ data is received. The data is interleaved 8-bit unsigned I and Q, and is valid only during the callback.
/// IQ データを 1 ブロック受信したときのコールバック。データはインターリーブされた 8 ビット符号なしの I、Q で、コールバックの間だけ有効。
/// </summary>
public delegate void IqDataHandler(ReadOnlySpan<byte> iq);

public enum RtlSdrError
{
    /// <summary>
    /// No device was found (not plugged in, or the WinUSB driver is not installed).
    /// デバイスが見つからない（接続されていないか、WinUSB ドライバが入っていない）。
    /// </summary>
    DeviceNotFound,
    /// <summary>
    /// The device exists but cannot be opened (usually because another program is using it).
    /// デバイスはあるが開けない（通常は他のプログラムが使用中）。
    /// </summary>
    OpenFailed,
    /// <summary>
    /// A setting or read operation failed.
    /// 設定または読み取りの操作が失敗した。
    /// </summary>
    OperationFailed,
}

/// <summary>
/// Device-layer error. Message is English text meant for logs; the UI should show localized text according to <see cref="Error"/>.
/// デバイス層のエラー。Message はログ用の英語で、UI は <see cref="Error"/> に応じてローカライズした文言を表示する。
/// </summary>
public sealed class RtlSdrException(RtlSdrError error, string operation, int code)
    : Exception($"RTL-SDR {error}: {operation} (code {code})")
{
    public RtlSdrError Error { get; } = error;
    public string Operation { get; } = operation;
    public int Code { get; } = code;
}

/// <summary>
/// A single RTL-SDR device.
/// 1 台の RTL-SDR デバイス。
/// </summary>
public sealed unsafe class RtlSdrDevice : IDisposable
{
    /// <summary>
    /// Number of bytes per block; must be a multiple of 512. About 17ms@960kHz.
    /// 1 ブロックあたりのバイト数。512 の整数倍でなければならない。約 17ms@960kHz。
    /// </summary>
    public const int BlockLength = 32768;

    private IntPtr _handle;
    private Thread? _readThread;
    private IqDataHandler? _handler;
    // The delegate reference must be kept; otherwise it would be garbage-collected after being passed to native code.
    // デリゲートの参照を保持しておく必要がある。そうしないとネイティブコードに渡した後でガベージコレクションされてしまう。
    private NativeMethods.ReadAsyncCallback? _nativeCallback;
    private volatile bool _stopRequested;

    private RtlSdrDevice(IntPtr handle) => _handle = handle;

    /// <summary>
    /// Reception was interrupted without <see cref="Stop"/> being called (for example, the device was unplugged). Raised on the read thread.
    /// <see cref="Stop"/> を呼んでいないのに受信が中断した（デバイスが抜かれた場合など）。読み取りスレッド上で発生する。
    /// </summary>
    public event Action? StreamFailed;

    public static IReadOnlyList<string> ListDevices()
    {
        uint count = NativeMethods.rtlsdr_get_device_count();
        var names = new string[count];
        for (uint i = 0; i < count; i++)
        {
            names[i] = Marshal.PtrToStringAnsi(NativeMethods.rtlsdr_get_device_name(i)) ?? "";
        }
        return names;
    }

    /// <summary>
    /// Queries the model of the first connected device (e.g. "RTLSDRBlog Blog V4") without opening the device. Returns null when there is no device.
    /// 接続されている最初のデバイスの型番（例："RTLSDRBlog Blog V4"）を、デバイスを開かずに取得する。デバイスがないときは null を返す。
    /// </summary>
    public static string? FindFirstDeviceModel()
    {
        if (NativeMethods.rtlsdr_get_device_count() == 0)
        {
            return null;
        }
        byte[] manufacturer = new byte[256], product = new byte[256], serial = new byte[256];
        if (NativeMethods.rtlsdr_get_device_usb_strings(0, manufacturer, product, serial) == 0)
        {
            string model = $"{ToText(manufacturer)} {ToText(product)}".Trim();
            if (model.Length > 0)
            {
                return model;
            }
        }
        return Marshal.PtrToStringAnsi(NativeMethods.rtlsdr_get_device_name(0)) ?? "";

        static string ToText(byte[] buffer)
        {
            int length = Array.IndexOf(buffer, (byte)0);
            return System.Text.Encoding.ASCII.GetString(buffer, 0, length < 0 ? buffer.Length : length);
        }
    }

    public static RtlSdrDevice Open(uint index = 0)
    {
        if (NativeMethods.rtlsdr_get_device_count() <= index)
        {
            throw new RtlSdrException(RtlSdrError.DeviceNotFound, "open", 0);
        }
        int result = NativeMethods.rtlsdr_open(out IntPtr handle, index);
        if (result != 0 || handle == IntPtr.Zero)
        {
            throw new RtlSdrException(RtlSdrError.OpenFailed, "open", result);
        }
        return new RtlSdrDevice(handle);
    }

    public bool IsStreaming => _readThread is not null;

    public uint CenterFrequencyHz
    {
        get => NativeMethods.rtlsdr_get_center_freq(Handle);
        set => Check(NativeMethods.rtlsdr_set_center_freq(Handle, value), "set_center_freq");
    }

    public uint SampleRateHz
    {
        get => NativeMethods.rtlsdr_get_sample_rate(Handle);
        set => Check(NativeMethods.rtlsdr_set_sample_rate(Handle, value), "set_sample_rate");
    }

    /// <summary>
    /// Model of the tuner chip.
    /// チューナーチップの型番。
    /// </summary>
    public string TunerName => NativeMethods.rtlsdr_get_tuner_type(Handle) switch
    {
        1 => "E4000",
        2 => "FC0012",
        3 => "FC0013",
        4 => "FC2580",
        5 => "R820T",
        6 => "R828D",
        _ => "?",
    };

    /// <summary>
    /// Current tuner gain, in dB.
    /// チューナーの現在のゲイン。単位は dB。
    /// </summary>
    public double TunerGainDb => NativeMethods.rtlsdr_get_tuner_gain(Handle) / 10.0;

    /// <summary>
    /// Manual gain steps supported by the tuner, in dB.
    /// チューナーが対応する手動ゲインの段階。単位は dB。
    /// </summary>
    public IReadOnlyList<double> GetSupportedGainsDb()
    {
        int count = NativeMethods.rtlsdr_get_tuner_gains(Handle, null);
        if (count <= 0)
        {
            return [];
        }
        var tenths = new int[count];
        NativeMethods.rtlsdr_get_tuner_gains(Handle, tenths);
        return [.. tenths.Select(g => g / 10.0)];
    }

    /// <summary>
    /// Lets the tuner control the gain automatically. It overloads easily on strong signals.
    /// チューナーにゲインを自動制御させる。強い信号では過負荷になりやすい。
    /// </summary>
    public void SetAutoGain()
    {
        Check(NativeMethods.rtlsdr_set_tuner_gain_mode(Handle, 0), "set_tuner_gain_mode");
    }

    /// <summary>
    /// Sets the gain manually, using the nearest supported step.
    /// ゲインを手動で設定する。対応する段階のうち最も近いものを使う。
    /// </summary>
    public void SetManualGain(double gainDb)
    {
        IReadOnlyList<double> supported = GetSupportedGainsDb();
        double nearest = supported.Count == 0 ? gainDb : supported.MinBy(g => Math.Abs(g - gainDb));
        Check(NativeMethods.rtlsdr_set_tuner_gain_mode(Handle, 1), "set_tuner_gain_mode");
        Check(NativeMethods.rtlsdr_set_tuner_gain(Handle, (int)Math.Round(nearest * 10)), "set_tuner_gain");
    }

    /// <summary>
    /// Starts receiving. The callback runs on a dedicated read thread and should return as quickly as possible.
    /// 受信を開始する。コールバックは専用の読み取りスレッド上で実行されるので、できるだけ早く戻ること。
    /// </summary>
    public void Start(IqDataHandler handler)
    {
        if (IsStreaming)
        {
            throw new InvalidOperationException("Already streaming.");
        }
        Check(NativeMethods.rtlsdr_reset_buffer(Handle), "reset_buffer");

        _handler = handler;
        _nativeCallback = OnNativeData;
        _stopRequested = false;
        IntPtr handle = Handle;
        _readThread = new Thread(() =>
        {
            // This call blocks until rtlsdr_cancel_async is called or the device fails.
            // この呼び出しは、rtlsdr_cancel_async が呼ばれるかデバイスでエラーが起きるまでブロックし続ける。
            NativeMethods.rtlsdr_read_async(handle, _nativeCallback, IntPtr.Zero, 0, BlockLength);
            if (!_stopRequested)
            {
                StreamFailed?.Invoke();
            }
        })
        {
            IsBackground = true,
            Name = "RTL-SDR read",
            Priority = ThreadPriority.AboveNormal,
        };
        _readThread.Start();
    }

    /// <summary>
    /// Stops receiving. Do not call it from <see cref="StreamFailed"/> or from the data callback.
    /// 受信を停止する。<see cref="StreamFailed"/> やデータコールバックの中から呼び出さないこと。
    /// </summary>
    public void Stop()
    {
        Thread? thread = _readThread;
        if (thread is null)
        {
            return;
        }
        _stopRequested = true;
        NativeMethods.rtlsdr_cancel_async(Handle);
        thread.Join();
        _readThread = null;
        _handler = null;
        _nativeCallback = null;
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }
        Stop();
        NativeMethods.rtlsdr_close(_handle);
        _handle = IntPtr.Zero;
    }

    private IntPtr Handle =>
        _handle != IntPtr.Zero ? _handle : throw new ObjectDisposedException(nameof(RtlSdrDevice));

    private void OnNativeData(byte* buffer, uint length, IntPtr context)
    {
        _handler?.Invoke(new ReadOnlySpan<byte>(buffer, (int)length));
    }

    private static void Check(int result, string operation)
    {
        if (result != 0)
        {
            throw new RtlSdrException(RtlSdrError.OperationFailed, operation, result);
        }
    }
}
