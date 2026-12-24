using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace DiskHashWatch;

public static class L
{
    const string DefaultLanguage = "zh-Hans";
    static readonly Dictionary<string, (string Chinese, string English, string Japanese)> strings = BuildStrings();
    static ResourceDictionary? currentResources;
    static string? home;
    public static string Language { get; private set; } = DefaultLanguage;
    public static event Action? Changed;

    static Dictionary<string, (string, string, string)> BuildStrings()
    {
        var items = new Dictionary<string, (string, string, string)>(StringComparer.Ordinal);
        void Add(string key, string zh, string en, string ja) => items.Add(key, (zh, en, ja));
        StaticUiStrings.Add(Add);
        DynamicUiStrings.Add(Add);
        ReviewStrings.Add(Add);
        ChangeStrings.Add(Add);
        ShellStrings.Add(Add);
        Add("Tray.Title", "DiskHashWatch · 文件完整性监控", "DiskHashWatch · File integrity monitor", "DiskHashWatch · ファイル整合性監視");
        Add("Tray.Open", "打开 DiskHashWatch", "Open DiskHashWatch", "DiskHashWatch を開く");
        Add("Tray.Pause", "暂停 / 继续", "Pause / Resume", "一時停止 / 再開");
        Add("Tray.Exit", "退出后台监控", "Exit monitor", "監視を終了");
        Add("Tray.Alert", "DiskHashWatch · 监控通知", "DiskHashWatch · Monitor notification", "DiskHashWatch · 監視通知");
        Add("Tray.StartFailed", "DiskHashWatch 启动失败", "DiskHashWatch could not start", "DiskHashWatch を起動できません");
        return items;
    }

    static bool Supported(string? value) => value is "zh-Hans" or "en" or "ja";

    public static void Initialize(string stateHome)
    {
        var app = Application.Current;
        app.Dispatcher.VerifyAccess();
        if (string.Equals(home, stateHome, StringComparison.OrdinalIgnoreCase)
            && currentResources != null && app.Resources.MergedDictionaries.Contains(currentResources))
            return;
        var path = Path.Combine(stateHome, "language.json");
        string? saved = null;
        try
        {
            if (File.Exists(path)) saved = JsonSerializer.Deserialize<string>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.TraceWarning("Could not load language preference: " + e.Message);
        }
        home = stateHome;
        Apply(Supported(saved) ? saved! : DefaultLanguage);
    }

    public static void SetLanguage(string code)
    {
        Application.Current.Dispatcher.VerifyAccess();
        if (!Supported(code)) throw new ArgumentOutOfRangeException(nameof(code));
        if (code == Language) return;
        var folder = home ?? throw new InvalidOperationException("Language resources are not initialized.");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "language.json");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(code));
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        Apply(code);
        Changed?.Invoke();
    }

    static void Apply(string code)
    {
        Language = code;
        CoreText.Language = code;
        var culture = CultureInfo.GetCultureInfo(code switch { "en" => "en-US", "ja" => "ja-JP", _ => "zh-CN" });
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
        var resources = new ResourceDictionary();
        foreach (var item in strings)
            resources.Add(item.Key, Select(item.Value));
        resources.Add("UI.XmlLanguage", XmlLanguage.GetLanguage(culture.IetfLanguageTag));
        resources.Add("UI.FontFamily", new FontFamily(code switch {
            "ja" => "Segoe UI, Yu Gothic UI, Meiryo UI",
            "en" => "Segoe UI",
            _ => "Segoe UI, Microsoft YaHei UI"
        }));
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        int index = currentResources == null ? -1 : dictionaries.IndexOf(currentResources);
        if (index >= 0) dictionaries[index] = resources;
        else dictionaries.Add(resources);
        currentResources = resources;
    }

    static string Select((string Chinese, string English, string Japanese) item) =>
        Language switch { "en" => item.English, "ja" => item.Japanese, _ => item.Chinese };

    public static string T(string key, params object?[] args)
    {
        var text = Select(strings[key]);
        return args.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, args);
    }
}
