using System.Windows;

namespace RtlAir.Desktop;

public partial class App : Application
{
    /// <summary>
    /// When the startup arguments include --play, reception starts automatically after the window opens.
    /// 起動引数に --play があると、ウィンドウが開いた後に自動で受信を開始する。
    /// </summary>
    public static bool AutoPlay { get; private set; }

    /// <summary>
    /// The initial volume given by the startup argument --volume N (0–100); null if not given.
    /// 起動引数 --volume N（0–100）で指定した初期音量。指定がなければ null。
    /// </summary>
    public static double? InitialVolumePercent { get; private set; }

    /// <summary>
    /// Development: the startup argument --screenshot path. The window opens off-screen, saves its own
    /// interface as a PNG after a few seconds and then exits.
    /// Only this window's content is rendered, so nothing else on the screen is captured.
    /// 開発用：起動引数 --screenshot パス。ウィンドウを画面外に開き、数秒後に自身の画面を PNG に保存して終了する。
    /// このウィンドウの内容だけを描画するので、画面上のほかのものは写らない。
    /// </summary>
    public static string? ScreenshotPath { get; private set; }

    /// <summary>
    /// Startup argument --screenshot-delay seconds: how long to wait after opening before saving the picture; the default is 4 seconds.
    /// 起動引数 --screenshot-delay 秒数：開いてから画像を保存するまでの待ち時間。既定は 4 秒。
    /// </summary>
    public static double ScreenshotDelaySeconds { get; private set; } = 4;

    /// <summary>
    /// Development: --screenshot-lang en|ja switches to that language just before the picture is saved,
    /// to check that a running window follows a language change. The choice is not saved.
    /// 開発用：--screenshot-lang en|ja は、画像を保存する直前にその言語へ切り替える。
    /// 実行中のウィンドウが言語の切り替えに追従するかを確認するためのもの。選択は保存しない。
    /// </summary>
    public static Localization.Language? ScreenshotLanguage { get; private set; }

    /// <summary>
    /// The initial mode given by the startup argument --mode fm|uv|air; null if not given.
    /// 起動引数 --mode fm|uv|air で指定した初期モード。指定がなければ null。
    /// </summary>
    public static Radio.RadioMode? InitialMode { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        int modeIndex = Array.IndexOf(e.Args, "--mode");
        if (modeIndex >= 0 && modeIndex + 1 < e.Args.Length)
        {
            InitialMode = e.Args[modeIndex + 1].ToLowerInvariant() switch
            {
                "fm" => Radio.RadioMode.FmBroadcast,
                "uv" => Radio.RadioMode.UhfVhf,
                "air" => Radio.RadioMode.Airband,
                _ => null,
            };
        }
        int screenshotIndex = Array.IndexOf(e.Args, "--screenshot");
        if (screenshotIndex >= 0 && screenshotIndex + 1 < e.Args.Length)
        {
            ScreenshotPath = e.Args[screenshotIndex + 1];
        }
        int delayIndex = Array.IndexOf(e.Args, "--screenshot-delay");
        if (delayIndex >= 0 && delayIndex + 1 < e.Args.Length
            && double.TryParse(e.Args[delayIndex + 1], System.Globalization.CultureInfo.InvariantCulture, out double delay))
        {
            ScreenshotDelaySeconds = delay;
        }
        AutoPlay = e.Args.Contains("--play");
        // Development: --lang en|ja shows that language for this run without saving the choice.
        // 開発用：--lang en|ja は、選択を保存せずに今回だけその言語で表示する。
        int screenshotLanguageIndex = Array.IndexOf(e.Args, "--screenshot-lang");
        if (screenshotLanguageIndex >= 0 && screenshotLanguageIndex + 1 < e.Args.Length)
        {
            ScreenshotLanguage = Localization.L10n.Find(e.Args[screenshotLanguageIndex + 1]);
        }
        int languageIndex = Array.IndexOf(e.Args, "--lang");
        if (languageIndex >= 0 && languageIndex + 1 < e.Args.Length
            && Localization.L10n.Find(e.Args[languageIndex + 1]) is { } language)
        {
            Localization.L10n.SetLanguage(language, save: false);
        }
        int volumeIndex = Array.IndexOf(e.Args, "--volume");
        if (volumeIndex >= 0 && volumeIndex + 1 < e.Args.Length
            && double.TryParse(e.Args[volumeIndex + 1], System.Globalization.CultureInfo.InvariantCulture, out double volume))
        {
            InitialVolumePercent = volume;
        }
        base.OnStartup(e);
    }
}
