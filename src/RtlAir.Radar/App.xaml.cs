using System.Globalization;
using System.Windows;

namespace RtlAir.Radar;

public partial class App : Application
{
    /// <summary>
    /// When the startup arguments include --play, reception starts automatically after the window opens.
    /// 起動引数に --play があると、ウィンドウが開いた後に自動で受信を始める。
    /// </summary>
    public static bool AutoPlay { get; private set; }

    /// <summary>
    /// Development: startup argument --demo. Shows a few simulated aircraft without opening the device,
    /// to check the list and the map.
    /// 開発用：起動引数 --demo。デバイスを開かずに模擬の航空機を数機表示する。
    /// リストと地図の確認に使う。
    /// </summary>
    public static bool Demo { get; private set; }

    /// <summary>
    /// Development: startup argument --signal adsb|aprs1200|aprs9600 chooses what to receive.
    /// 開発用：起動引数 --signal adsb|aprs1200|aprs9600 で受信する信号を選ぶ。
    /// </summary>
    public static string? Signal { get; private set; }

    /// <summary>
    /// Development: startup argument --screenshot path. The window opens off-screen, and after a while
    /// saves its own interface as a PNG and exits. The map is drawn by the embedded browser, so it is saved
    /// as a separate picture with the same name plus a -map suffix. Only this window's content is rendered.
    /// 開発用：起動引数 --screenshot パス。ウィンドウを画面の外で開き、しばらくしてから自分の画面を
    /// PNG に保存して終了する。地図は埋め込みブラウザーが描いているので、同じ名前に -map を付けた
    /// 別の画像として保存する。描画するのはこのウィンドウの内容だけ。
    /// </summary>
    public static string? ScreenshotPath { get; private set; }

    /// <summary>
    /// Startup argument --screenshot-delay seconds: how long to wait after opening before saving the picture.
    /// The default is 8 seconds.
    /// 起動引数 --screenshot-delay 秒数：開いてから画像を保存するまでの待ち時間。既定は 8 秒。
    /// </summary>
    public static double ScreenshotDelaySeconds { get; private set; } = 8;

    /// <summary>
    /// Development: --screenshot-lang en|ja switches to that language just before the picture is saved,
    /// to check that a running window follows a language change. The choice is not saved.
    /// 開発用：--screenshot-lang en|ja は、画像を保存する直前にその言語へ切り替える。
    /// 実行中のウィンドウが言語の切り替えに追従するかを確認するためのもの。選択は保存しない。
    /// </summary>
    public static Localization.Language? ScreenshotLanguage { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        AutoPlay = e.Args.Contains("--play");
        Demo = e.Args.Contains("--demo");
        Signal = ValueOf(e.Args, "--signal");
        // Development: --lang en|ja shows that language for this run without saving the choice.
        // 開発用：--lang en|ja は、選択を保存せずに今回だけその言語で表示する。
        ScreenshotLanguage = Localization.L10n.Find(ValueOf(e.Args, "--screenshot-lang"));
        if (Localization.L10n.Find(ValueOf(e.Args, "--lang")) is { } language)
        {
            Localization.L10n.SetLanguage(language, save: false);
        }
        ScreenshotPath = ValueOf(e.Args, "--screenshot");
        if (double.TryParse(ValueOf(e.Args, "--screenshot-delay"), CultureInfo.InvariantCulture, out double delay))
        {
            ScreenshotDelaySeconds = delay;
        }
        base.OnStartup(e);
    }

    private static string? ValueOf(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
