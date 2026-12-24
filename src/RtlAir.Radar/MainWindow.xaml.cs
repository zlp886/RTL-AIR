using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using RtlAir.Radar.Localization;
using RtlAir.Radar.ViewModels;

namespace RtlAir.Radar;

public partial class MainWindow : Window
{
    // The map page is a local file and is loaded through this virtual host name, so that the page has
    // a normal origin; only then does the map tile service respond.
    // 地図のページはローカルファイルで、この仮想ホスト名を通して読み込む。こうするとページが
    // 通常のオリジンを持ち、地図タイルのサービスが応答するようになる。
    private const string MapHost = "rtlair-radar.local";

    private readonly MainViewModel _viewModel = new();
    private bool _mapReady;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _viewModel.MapUpdateRequested += UpdateMap;
        _viewModel.SelectionChanged += (icao, moveMap) =>
            RunScript($"selectAircraft({JsonSerializer.Serialize(icao)}, {(moveMap ? "true" : "false")})");
        _viewModel.StationMapUpdateRequested += UpdateStationMap;
        _viewModel.StationSelectionChanged += (name, moveMap) =>
            RunScript($"selectStation({JsonSerializer.Serialize(name)}, {(moveMap ? "true" : "false")})");
        _viewModel.SelectSignal(App.Signal);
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
            await InitializeMapAsync();
            if (App.Demo)
            {
                _viewModel.StartDemo();
            }
            else if (App.AutoPlay)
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
                await SaveScreenshotAsync(path);
                Close();
            }
        };
    }

    private async Task InitializeMapAsync()
    {
        try
        {
            // The browser cache goes into the user's local data folder, not into the program folder.
            // ブラウザーのキャッシュはユーザーのローカルデータフォルダーに置き、プログラムのフォルダーには置かない。
            string dataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RtlAirRadar", "WebView2");
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, dataFolder);
            await Map.EnsureCoreWebView2Async(environment);

            CoreWebView2 core = Map.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(
                MapHost, Path.Combine(AppContext.BaseDirectory, "Assets", "map"),
                CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += OnMapMessage;
            // Links on the map (the copyright notice) open in the system browser instead of navigating inside the embedded window.
            // 地図上のリンク（著作権表示）はシステムのブラウザーで開き、埋め込みウィンドウの中では遷移しない。
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenInBrowser(e.Uri);
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith($"https://{MapHost}/", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    OpenInBrowser(e.Uri);
                }
            };
            core.NavigationCompleted += (_, e) => _mapReady = e.IsSuccess;
            core.Navigate($"https://{MapHost}/index.html");
        }
        catch (Exception ex)
        {
            string detail = ex.Message;
            _viewModel.ShowError(() => L10n.Format("ErrorMap", detail));
        }
    }

    private void UpdateMap(IReadOnlyList<AircraftRow> aircraft)
    {
        var payload = aircraft.Select(a => new
        {
            icao = a.Icao,
            callsign = a.Callsign,
            lat = a.Latitude,
            lon = a.Longitude,
            alt = a.AltitudeFeet,
            track = a.TrackDegrees,
        });
        RunScript($"updateAircraft({JsonSerializer.Serialize(payload)})");
    }

    private void UpdateStationMap(IReadOnlyList<StationRow> stations)
    {
        var payload = stations.Select(s => new
        {
            name = s.Name,
            lat = s.Latitude,
            lon = s.Longitude,
            // Only a moving station gets an arrow; a course left over from before it stopped would mislead.
            // 矢印にするのは移動中の局だけ。止まる前の進路が残っていると誤解を招く。
            course = s.IsMoving ? s.CourseDegrees : null,
        });
        RunScript($"updateStations({JsonSerializer.Serialize(payload)})");
    }

    private void RunScript(string script)
    {
        if (_mapReady)
        {
            _ = Map.CoreWebView2.ExecuteScriptAsync(script);
        }
    }

    private void OnMapMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using JsonDocument document = JsonDocument.Parse(e.WebMessageAsJson);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement type))
        {
            return;
        }
        if (type.GetString() == "select"
            && root.TryGetProperty("icao", out JsonElement icao) && icao.GetString() is { } value)
        {
            _viewModel.SelectFromMap(value);
        }
        else if (type.GetString() == "selectStation"
            && root.TryGetProperty("name", out JsonElement name) && name.GetString() is { } station)
        {
            _viewModel.SelectStationFromMap(station);
        }
    }

    private static void OpenInBrowser(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) && parsed.Scheme == Uri.UriSchemeHttps)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
        }
    }

    private async Task SaveScreenshotAsync(string path)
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
        using (FileStream file = File.Create(path))
        {
            encoder.Save(file);
        }

        // The map is drawn by the embedded browser and the method above cannot capture it,
        // so the browser exports a picture itself.
        // 地図は埋め込みブラウザーが描画しており、上の方法では写らないので、
        // ブラウザー自身に画像を 1 枚書き出させる。
        if (_mapReady)
        {
            string mapPath = Path.Combine(
                Path.GetDirectoryName(path) ?? "",
                string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(path)}-map.png"));
            using FileStream mapFile = File.Create(mapPath);
            await Map.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, mapFile);
        }
    }
}
