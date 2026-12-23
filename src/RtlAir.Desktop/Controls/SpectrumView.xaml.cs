using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RtlAir.Desktop.Controls;

/// <summary>
/// Spectrum plot (top) and waterfall (bottom). Both write pixels directly into a bitmap that WPF then
/// stretches for display, so even 20 refreshes per second use almost no CPU.
/// Clicking anywhere on the plot requests tuning to that frequency.
/// スペクトラム図（上）とウォーターフォール図（下）。どちらもビットマップに直接ピクセルを書き込み、WPF が引き伸ばして表示するので、
/// 毎秒 20 回更新しても CPU をほとんど使わない。図の任意の位置をクリックすると、その周波数への同調を要求する。
/// </summary>
public partial class SpectrumView : UserControl
{
    private const int SpectrumHeight = 96;
    private const int WaterfallHeight = 160;
    // Displayed dynamic range: from 8 dB below the noise floor to 52 dB above it.
    // 表示するダイナミックレンジ：ノイズフロアの 8dB 下から 52dB 上まで。
    private const float FloorMarginDb = 8;
    private const float RangeDb = 60;

    private const int BackgroundColor = unchecked((int)0xFF0B1220);
    private const int LineColor = unchecked((int)0xFF7FD4FF);
    private const int FillColor = unchecked((int)0xFF14507A);
    private const int GridColor = unchecked((int)0xFF1C2A42);

    private static readonly int[] Palette = BuildPalette();

    private WriteableBitmap? _spectrumBitmap;
    private WriteableBitmap? _waterfallBitmap;
    private int[] _spectrumPixels = [];
    private int[] _waterfallPixels = [];
    private float[] _smoothed = [];
    private float[] _sorted = [];
    private int _width;
    private float _floorDb = float.NaN;

    public SpectrumView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// The user clicked a frequency (MHz) on the plot.
    /// ユーザーが図上のある周波数（MHz）をクリックした。
    /// </summary>
    public event Action<double>? TuneRequested;

    /// <summary>
    /// The frequency at the left edge of the plot.
    /// 図の左端に対応する周波数。
    /// </summary>
    public double StartMhz
    {
        get => (double)GetValue(StartMhzProperty);
        set => SetValue(StartMhzProperty, value);
    }

    public static readonly DependencyProperty StartMhzProperty = DependencyProperty.Register(
        nameof(StartMhz), typeof(double), typeof(SpectrumView), new PropertyMetadata(0.0, OnLayoutPropertyChanged));

    /// <summary>
    /// The bandwidth covered by the plot.
    /// 図が表示する帯域幅。
    /// </summary>
    public double SpanMhz
    {
        get => (double)GetValue(SpanMhzProperty);
        set => SetValue(SpanMhzProperty, value);
    }

    public static readonly DependencyProperty SpanMhzProperty = DependencyProperty.Register(
        nameof(SpanMhz), typeof(double), typeof(SpectrumView), new PropertyMetadata(0.96, OnLayoutPropertyChanged));

    /// <summary>
    /// The currently tuned frequency, marked on the plot with a red line.
    /// 現在同調している周波数。図上に赤い線で示す。
    /// </summary>
    public double TunedMhz
    {
        get => (double)GetValue(TunedMhzProperty);
        set => SetValue(TunedMhzProperty, value);
    }

    public static readonly DependencyProperty TunedMhzProperty = DependencyProperty.Register(
        nameof(TunedMhz), typeof(double), typeof(SpectrumView), new PropertyMetadata(0.0, OnLayoutPropertyChanged));

    /// <summary>
    /// The receive bandwidth of the current mode, marked on the plot with a translucent band.
    /// 現在のモードの受信帯域幅。図上に半透明の帯で示す。
    /// </summary>
    public double ChannelWidthMhz
    {
        get => (double)GetValue(ChannelWidthMhzProperty);
        set => SetValue(ChannelWidthMhzProperty, value);
    }

    public static readonly DependencyProperty ChannelWidthMhzProperty = DependencyProperty.Register(
        nameof(ChannelWidthMhz), typeof(double), typeof(SpectrumView), new PropertyMetadata(0.0, OnLayoutPropertyChanged));

    /// <summary>
    /// Draws a new frame of the power spectrum (dBFS, frequency from low to high). Must be called on the UI thread.
    /// 新しい 1 フレームのパワースペクトル（dBFS、周波数は低い方から高い方へ）を描く。UI スレッドで呼び出すこと。
    /// </summary>
    public void Push(float[] spectrumDb)
    {
        EnsureBitmaps(spectrumDb.Length);

        // Estimate the noise floor from a low quantile and track it slowly; the display range floats with it.
        // 低めの分位数でノイズフロアを推定してゆっくり追従し、表示範囲もそれに合わせて動かす。
        spectrumDb.CopyTo(_sorted, 0);
        Array.Sort(_sorted);
        float floor = _sorted[_width / 4];
        _floorDb = float.IsNaN(_floorDb) ? floor : _floorDb + 0.05f * (floor - _floorDb);
        float bottom = _floorDb - FloorMarginDb;

        // Shift the whole waterfall down one row and write the new row at the top.
        // ウォーターフォール全体を 1 行下へずらし、新しい行を一番上に書く。
        Array.Copy(_waterfallPixels, 0, _waterfallPixels, _width, _width * (WaterfallHeight - 1));
        for (int x = 0; x < _width; x++)
        {
            float level = Math.Clamp((spectrumDb[x] - bottom) / RangeDb, 0f, 1f);
            _waterfallPixels[x] = Palette[(int)(level * 255)];
            // Smooth the spectrum curve a little over time so it looks less jittery.
            // スペクトルの曲線に少し時間方向の平滑化をかけ、ちらつきを抑える。
            _smoothed[x] = float.IsNaN(_smoothed[x]) ? spectrumDb[x] : _smoothed[x] + 0.45f * (spectrumDb[x] - _smoothed[x]);
        }

        DrawSpectrum(bottom);

        var area = new Int32Rect(0, 0, _width, WaterfallHeight);
        _waterfallBitmap!.WritePixels(area, _waterfallPixels, _width * 4, 0);
        _spectrumBitmap!.WritePixels(new Int32Rect(0, 0, _width, SpectrumHeight), _spectrumPixels, _width * 4, 0);
    }

    /// <summary>
    /// Clears both plots (when reception stops or the mode changes).
    /// 2 つの図を消去する（受信停止時やモード切り替え時）。
    /// </summary>
    public void Clear()
    {
        if (_width == 0)
        {
            return;
        }
        Array.Fill(_waterfallPixels, BackgroundColor);
        Array.Fill(_spectrumPixels, BackgroundColor);
        Array.Fill(_smoothed, float.NaN);
        _floorDb = float.NaN;
        _waterfallBitmap!.WritePixels(new Int32Rect(0, 0, _width, WaterfallHeight), _waterfallPixels, _width * 4, 0);
        _spectrumBitmap!.WritePixels(new Int32Rect(0, 0, _width, SpectrumHeight), _spectrumPixels, _width * 4, 0);
    }

    private void DrawSpectrum(float bottom)
    {
        Array.Fill(_spectrumPixels, BackgroundColor);
        // One horizontal grid line every 20 dB.
        // 20dB ごとに横方向のグリッド線を 1 本。
        for (float db = 20; db < RangeDb; db += 20)
        {
            int y = (int)((1 - db / RangeDb) * (SpectrumHeight - 1));
            Array.Fill(_spectrumPixels, GridColor, y * _width, _width);
        }

        int previousY = -1;
        for (int x = 0; x < _width; x++)
        {
            float level = Math.Clamp((_smoothed[x] - bottom) / RangeDb, 0f, 1f);
            int y = (int)((1 - level) * (SpectrumHeight - 1));
            for (int row = y + 1; row < SpectrumHeight; row++)
            {
                _spectrumPixels[row * _width + x] = FillColor;
            }
            // Join adjacent columns vertically, otherwise the curve would have gaps.
            // 隣り合う 2 列の間を縦につなぐ。そうしないと曲線が途切れる。
            int from = previousY < 0 ? y : Math.Min(previousY, y);
            int to = previousY < 0 ? y : Math.Max(previousY, y);
            for (int row = from; row <= to; row++)
            {
                _spectrumPixels[row * _width + x] = LineColor;
            }
            previousY = y;
        }
    }

    private void EnsureBitmaps(int width)
    {
        if (_width == width)
        {
            return;
        }
        _width = width;
        _spectrumBitmap = new WriteableBitmap(width, SpectrumHeight, 96, 96, PixelFormats.Bgr32, null);
        _waterfallBitmap = new WriteableBitmap(width, WaterfallHeight, 96, 96, PixelFormats.Bgr32, null);
        _spectrumPixels = new int[width * SpectrumHeight];
        _waterfallPixels = new int[width * WaterfallHeight];
        _smoothed = new float[width];
        _sorted = new float[width];
        SpectrumImage.Source = _spectrumBitmap;
        WaterfallImage.Source = _waterfallBitmap;
        Clear();
    }

    private void Surface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Surface.ActualWidth <= 0 || SpanMhz <= 0)
        {
            return;
        }
        double fraction = Math.Clamp(e.GetPosition(Surface).X / Surface.ActualWidth, 0, 1);
        TuneRequested?.Invoke(StartMhz + fraction * SpanMhz);
    }

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateOverlay();

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SpectrumView)d).UpdateOverlay();

    private void UpdateOverlay()
    {
        double width = Surface.ActualWidth;
        // Use the heights of the two rows, not the height of the images themselves: an image has height 0 while it has no content yet.
        // 画像自体の高さではなく 2 つの行の高さを使う。画像は内容がまだないと高さが 0 になる。
        double height = Surface.RowDefinitions[0].ActualHeight + Surface.RowDefinitions[1].ActualHeight;
        bool visible = width > 0 && SpanMhz > 0 && TunedMhz >= StartMhz && TunedMhz <= StartMhz + SpanMhz;

        TunedMarker.Visibility = ChannelBand.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            double x = (TunedMhz - StartMhz) / SpanMhz * width;
            double bandWidth = Math.Max(ChannelWidthMhz / SpanMhz * width, 3);
            Canvas.SetLeft(TunedMarker, x);
            TunedMarker.Height = height;
            Canvas.SetLeft(ChannelBand, x - bandWidth / 2);
            ChannelBand.Width = bandWidth;
            ChannelBand.Height = height;
        }

        StartLabel.Text = Format(StartMhz);
        CenterLabel.Text = Format(StartMhz + SpanMhz / 2);
        EndLabel.Text = Format(StartMhz + SpanMhz);

        static string Format(double mhz) => mhz.ToString("F3", CultureInfo.InvariantCulture);
    }

    // Waterfall palette: dark blue (weak) → cyan → yellow → red (strong).
    // ウォーターフォールの配色：濃い青（弱）→ シアン → 黄 → 赤（強）。
    private static int[] BuildPalette()
    {
        (double Position, int R, int G, int B)[] stops =
        [
            (0.00, 0x0B, 0x12, 0x20),
            (0.25, 0x12, 0x3A, 0x8C),
            (0.50, 0x1F, 0xB8, 0xD0),
            (0.75, 0xF2, 0xD0, 0x3C),
            (1.00, 0xE8, 0x3A, 0x2E),
        ];
        var palette = new int[256];
        for (int i = 0; i < 256; i++)
        {
            double t = i / 255.0;
            int segment = 0;
            while (segment < stops.Length - 2 && t > stops[segment + 1].Position)
            {
                segment++;
            }
            var (p0, r0, g0, b0) = stops[segment];
            var (p1, r1, g1, b1) = stops[segment + 1];
            double f = (t - p0) / (p1 - p0);
            int r = (int)(r0 + f * (r1 - r0)), g = (int)(g0 + f * (g1 - g0)), b = (int)(b0 + f * (b1 - b0));
            palette[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
        }
        return palette;
    }
}
