using System.IO;
using System.Text.Json;
using System.Windows;

namespace DiskHashWatch;

public static class Theme
{
    const string DefaultMode = "system";
    static string? home;
    public static string Mode { get; private set; } = DefaultMode;

    static bool Supported(string? value) => value is "system" or "light" or "dark";

    public static void Initialize(string stateHome)
    {
        var app = Application.Current;
        app.Dispatcher.VerifyAccess();
        if (string.Equals(home, stateHome, StringComparison.OrdinalIgnoreCase))
        {
            Apply(Mode);
            return;
        }
        var path = Path.Combine(stateHome, "theme.json");
        string? saved = null;
        try
        {
            if (File.Exists(path))
                saved = JsonSerializer.Deserialize<string>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.TraceWarning("Could not load theme preference: " + e.Message);
        }
        home = stateHome;
        Apply(Supported(saved) ? saved! : DefaultMode);
    }

    public static void SetMode(string mode)
    {
        Application.Current.Dispatcher.VerifyAccess();
        if (!Supported(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (mode == Mode)
            return;
        var folder = home ?? throw new InvalidOperationException("Theme resources are not initialized.");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "theme.json");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(mode));
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        Apply(mode);
    }

    static void Apply(string mode)
    {
        Mode = mode;
#pragma warning disable WPF0001
        Application.Current.ThemeMode = mode switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
#pragma warning restore WPF0001
    }
}
