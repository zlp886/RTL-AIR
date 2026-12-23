using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RtlAir.Desktop.ViewModels;

namespace RtlAir.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        if (App.InitialVolumePercent is { } volume)
        {
            _viewModel.VolumePercent = volume;
        }
        if (App.InitialMode is { } mode)
        {
            _viewModel.Mode = mode;
        }
        DataContext = _viewModel;
        _viewModel.SpectrumFrame += Spectrum.Push;
        _viewModel.SpectrumCleared += Spectrum.Clear;
        Spectrum.TuneRequested += mhz => _viewModel.FrequencyMhz = mhz;
        Closed += (_, _) => _viewModel.Dispose();
        if (App.ScreenshotPath is not null)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -20000;
            Top = -20000;
            ShowInTaskbar = false;
            ShowActivated = false;
        }
        Loaded += async (_, _) =>
        {
            if (App.AutoPlay)
            {
                _viewModel.Start();
            }
            if (App.ScreenshotPath is { } path)
            {
                await Task.Delay(TimeSpan.FromSeconds(App.ScreenshotDelaySeconds));
                if (App.ScreenshotLanguage is { } language)
                {
                    Localization.L10n.SetLanguage(language, save: false);
                    await Task.Delay(500);
                }
                SaveScreenshot(path);
                Close();
            }
        };
    }

    private void SaveScreenshot(string path)
    {
        var content = (FrameworkElement)Content;
        var size = new Size(content.ActualWidth, content.ActualHeight);
        Brush background = TryFindResource("ApplicationBackgroundBrush") as Brush ?? Background ?? Brushes.Gray;

        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(background, null, new Rect(size));
            context.DrawRectangle(new VisualBrush(content), null, new Rect(size));
        }
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = System.IO.File.Create(path);
        encoder.Save(file);
    }

    // The input box normally commits only when it loses focus; this lets Enter commit as well.
    // 入力欄は通常フォーカスを失ったときにだけ確定する。ここで Enter キーでも確定できるようにする。
    private void FrequencyBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            FrequencyBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            FrequencyBox.SelectAll();
            e.Handled = true;
        }
    }

    // Each notch of the mouse wheel tunes by one step of the current mode.
    // マウスホイールの 1 ノッチで、現在のモードの 1 ステップ分動かす。
    private void FrequencyBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _viewModel.Step(Math.Sign(e.Delta));
        e.Handled = true;
    }
}
