using System.Runtime.InteropServices;

namespace RtlAir.Device;

/// <summary>
/// Raw interface to rtlsdr.dll (librtlsdr from the RTL-SDR Blog fork).
/// rtlsdr.dll（RTL-SDR Blog フォークの librtlsdr）の生のインターフェース。
/// </summary>
internal static unsafe class NativeMethods
{
    private const string Lib = "rtlsdr";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void ReadAsyncCallback(byte* buffer, uint length, IntPtr context);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint rtlsdr_get_device_count();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr rtlsdr_get_device_name(uint index);

    /// <summary>
    /// Each of the three buffers needs 256 bytes.
    /// 3 つのバッファはそれぞれ 256 バイト必要。
    /// </summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_get_device_usb_strings(uint index, byte[] manufacturer, byte[] product, byte[] serial);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_get_tuner_type(IntPtr device);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_open(out IntPtr device, uint index);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_close(IntPtr device);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_set_center_freq(IntPtr device, uint frequencyHz);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint rtlsdr_get_center_freq(IntPtr device);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_set_sample_rate(IntPtr device, uint sampleRateHz);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint rtlsdr_get_sample_rate(IntPtr device);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_set_tuner_gain_mode(IntPtr device, int manual);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_set_tuner_gain(IntPtr device, int gainTenthsDb);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_get_tuner_gain(IntPtr device);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_get_tuner_gains(IntPtr device, int[]? gains);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_set_agc_mode(IntPtr device, int on);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_reset_buffer(IntPtr device);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_read_async(
        IntPtr device, ReadAsyncCallback callback, IntPtr context, uint bufferCount, uint bufferLength);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rtlsdr_cancel_async(IntPtr device);
}
