using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Windows.Data;
using System.Windows.Markup;

namespace RtlAir.Desktop.Localization;

/// <summary>
/// A language the interface can be shown in.
/// 画面に表示できる言語。
/// </summary>
/// <param name="Code">
/// Culture name used to pick the resource file, e.g. "ja".
/// リソースファイルの選択に使うカルチャ名（例："ja"）。
/// </param>
/// <param name="NativeName">
/// The language's name written in that language, shown in the language list.
/// その言語自身での名称。言語リストに表示する。
/// </param>
public sealed record Language(string Code, string NativeName)
{
    public CultureInfo Culture { get; } = CultureInfo.GetCultureInfo(Code);
}

/// <summary>
/// The single source of interface text. The text lives in Resources/Strings*.resx.
/// To add a language, add Strings.&lt;code&gt;.resx and one entry to <see cref="Languages"/>.
/// 画面の文字列の唯一の取得元。文字列は Resources/Strings*.resx にある。
/// 言語を追加するには、Strings.&lt;コード&gt;.resx を追加し、<see cref="Languages"/> に 1 行足す。
/// </summary>
public static class L10n
{
    private static readonly ResourceManager Resources =
        new("RtlAir.Desktop.Resources.Strings", typeof(L10n).Assembly);

    // The choice is stored in a file shared by both apps, so they always start in the same language.
    // 選択は 2 つのアプリで共有するファイルに保存するので、どちらも同じ言語で起動する。
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RtlAir", "language.txt");

    /// <summary>
    /// Languages offered in the interface. The first one is the fallback.
    /// 画面で選べる言語。先頭が既定の言語。
    /// </summary>
    public static IReadOnlyList<Language> Languages { get; } =
    [
        new("en", "English"),
        new("ja", "日本語"),
    ];

    public static Language Current { get; private set; } = LoadInitial();

    /// <summary>
    /// Raised on the calling thread after the language changes.
    /// 言語が変わった後に、呼び出したスレッドで発生する。
    /// </summary>
    public static event Action? LanguageChanged;

    public static string Get(string key) => Resources.GetString(key, Current.Culture) ?? $"[{key}]";

    // Numbers keep following the Windows regional format; only the text follows the chosen language.
    // 数値の書式は Windows の地域設定のまま。選んだ言語に従うのは文字列だけ。
    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>
    /// Switches the interface language and, unless <paramref name="save"/> is false, remembers it for the next start.
    /// 画面の言語を切り替える。<paramref name="save"/> が false でなければ、次回の起動用に保存する。
    /// </summary>
    public static void SetLanguage(Language language, bool save = true)
    {
        if (language == Current)
        {
            return;
        }
        Current = language;
        if (save)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                File.WriteAllText(SettingsPath, language.Code);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not being able to save only means the choice is not remembered.
                // 保存できなくても、選択が次回に残らないだけ。
            }
        }
        LanguageChanged?.Invoke();
    }

    /// <summary>
    /// Finds a language by code, e.g. from a command-line argument.
    /// コードから言語を探す（コマンドライン引数などで使う）。
    /// </summary>
    public static Language? Find(string? code) =>
        Languages.FirstOrDefault(l => string.Equals(l.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    // Order of preference: the saved choice, then the Windows display language, then the fallback.
    // 優先順位：保存された選択、Windows の表示言語、既定の言語。
    private static Language LoadInitial()
    {
        try
        {
            if (File.Exists(SettingsPath) && Find(File.ReadAllText(SettingsPath)) is { } saved)
            {
                return saved;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return Find(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? Languages[0];
    }
}

/// <summary>
/// Binding source for interface text: <c>Strings[Key]</c>. Bindings refresh when the language changes.
/// 画面の文字列のバインディング元：<c>Strings[Key]</c>。言語が変わるとバインディングが更新される。
/// </summary>
public sealed class LocalizedStrings : INotifyPropertyChanged
{
    public static LocalizedStrings Instance { get; } = new();

    private LocalizedStrings()
    {
        L10n.LanguageChanged += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => L10n.Get(key);
}

/// <summary>
/// Gets text in XAML: <c>{loc:Loc Start}</c>. The text follows language changes at run time.
/// XAML で文字列を取得する：<c>{loc:Loc Start}</c>。実行中に言語を変えると表示も変わる。
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")]
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay }
            .ProvideValue(serviceProvider);
}
