using RadioNoise.Dsp;

namespace RadioNoise.App.Services;

/// <summary>設定と利用者のプリセットのファイル(仕様 6.1 節)。</summary>
internal sealed class SettingsStore : IDisposable
{
    private const int SaveDelayMs = 500;

    private readonly string _settingsPath, _presetDirectory;
    private readonly Timer _timer;
    private readonly AppLog _log;
    private readonly object _sync = new();
    private AppSettings? _pending;

    public SettingsStore(string root, AppLog log)
    {
        _log = log;
        _settingsPath = Path.Combine(root, "settings.json");
        _presetDirectory = Path.Combine(root, "presets");
        _timer = new Timer(_ => Flush());
    }

    public static string Root { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowsNoise");

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();
            if (SettingsSerializer.DeserializeSettings(File.ReadAllText(_settingsPath)) is { } settings)
                return settings;
            File.Move(_settingsPath, _settingsPath + ".bak", overwrite: true);
            _log.Write("settings.json was broken and moved to settings.json.bak");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Cannot read settings: {e.Message}");
        }
        return new AppSettings();
    }

    /// <summary>続けて変わる設定を、0.5 秒後にまとめて保存する。</summary>
    public void Save(AppSettings settings)
    {
        lock (_sync)
            _pending = settings;
        _timer.Change(SaveDelayMs, Timeout.Infinite);
    }

    public void Flush()
    {
        lock (_sync)
        {
            if (_pending is null)
                return;
            try
            {
                WriteAtomically(_settingsPath, SettingsSerializer.Serialize(_pending));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.Write($"Cannot save settings: {e.Message}");
            }
            _pending = null;
        }
    }

    public IReadOnlyList<UserPreset> LoadPresets()
    {
        var result = new List<UserPreset>();
        try
        {
            if (Directory.Exists(_presetDirectory))
                foreach (string file in Directory.GetFiles(_presetDirectory, "*.json"))
                    if (ReadPreset(file) is { } preset)
                        result.Add(preset);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Cannot read presets: {e.Message}");
        }
        return result;
    }

    /// <summary>プリセットのファイルを読む。プリセットとして読めなければ null。</summary>
    public static UserPreset? ReadPreset(string path)
    {
        try
        {
            var preset = SettingsSerializer.DeserializePreset(File.ReadAllText(path));
            return preset is null || preset.Name.Trim().Length > 0
                ? preset
                : preset with { Name = Path.GetFileNameWithoutExtension(path) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void SavePreset(UserPreset preset) => WritePreset(PresetPath(preset.Name), preset);

    public static void WritePreset(string path, UserPreset preset) => WriteAtomically(path, SettingsSerializer.Serialize(preset));

    public void DeletePreset(string name) => File.Delete(PresetPath(name));

    private string PresetPath(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string safe = string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        return Path.Combine(_presetDirectory, $"preset-{safe}.json");
    }

    private static void WriteAtomically(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, path, overwrite: true);
    }

    public void Dispose()
    {
        _timer.Dispose();
        Flush();
    }
}
