using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RadioNoise.Dsp;

public enum AppTheme { System, Light, Dark }

/// <summary>キーの割り当て。Mouse は 1 = 右以外のサイドボタン 1、2 = サイドボタン 2、3 = 中ボタン。</summary>
public sealed record KeyBinding
{
    public int VirtualKey { get; init; }
    public int MouseButton { get; init; }
    public bool Control { get; init; }
    public bool Shift { get; init; }
    public bool Alt { get; init; }

    [JsonIgnore]
    public bool IsAssigned => VirtualKey != 0 || MouseButton != 0;
}

/// <summary>保存する設定(仕様 6.1 節)。</summary>
public sealed record AppSettings
{
    public const int CurrentSchema = 2;

    [JsonPropertyOrder(-1)]
    public int SchemaVersion { get; init; } = CurrentSchema;

    public RadioParameters Parameters { get; init; } = RadioParameters.Default;
    public string Preset { get; init; } = "clear";

    public string? InputDeviceId { get; init; }
    public string? OutputDeviceId { get; init; }
    public string? MonitorDeviceId { get; init; }
    public bool MonitorEnabled { get; init; }
    public double MonitorGainDb { get; init; } = -12;
    public bool RawCapture { get; init; }
    public bool LowLatency { get; init; }

    public KeyBinding PttKey { get; init; } = new();
    public KeyBinding ScenarioKey { get; init; } = new();
    public KeyBinding DoublingKey { get; init; } = new();
    public KeyBinding BatteryKey { get; init; } = new();
    public KeyBinding EngineKey { get; init; } = new();
    public ScenarioId Scenario { get; init; } = ScenarioId.Tunnel;

    public AppTheme Theme { get; init; } = AppTheme.System;
    /// <summary>空なら OS の言語。</summary>
    public string Language { get; init; } = "";
    public bool AutoStart { get; init; }
    public bool MinimizeToTray { get; init; } = true;
    public bool CloseToTray { get; init; } = true;
    public bool GuideShown { get; init; }
}

/// <summary>1 つのファイルに保存する利用者のプリセット。</summary>
public sealed record UserPreset
{
    public int SchemaVersion { get; init; } = AppSettings.CurrentSchema;
    public string Name { get; init; } = "";
    public RadioParameters Parameters { get; init; } = RadioParameters.Default;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(UserPreset))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

public static class SettingsSerializer
{
    public static string Serialize(AppSettings settings) =>
        JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings);

    public static string Serialize(UserPreset preset) =>
        JsonSerializer.Serialize(preset, SettingsJsonContext.Default.UserPreset);

    /// <summary>
    /// 読めない項目は既定値に置き換え、未知の項目は無視する。
    /// JSON として読めないときは null を返す。
    /// </summary>
    public static AppSettings? DeserializeSettings(string json)
    {
        var s = Load(json, new AppSettings(), SettingsJsonContext.Default.AppSettings);
        if (s is null)
            return null;
        var d = new AppSettings();
        // 版 1 の設定には、フレーズの分類がない。使っているプリセットの分類を入れる。
        if (s.SchemaVersion < 2 && s.Parameters is not null && Preset.BuiltIn.FirstOrDefault(p => p.Id == s.Preset) is { } preset)
            s = s with { Parameters = s.Parameters with { PresetPhrases = preset.Parameters.PresetPhrases } };
        return s with
        {
            SchemaVersion = AppSettings.CurrentSchema,
            Parameters = (s.Parameters ?? d.Parameters).Clamped(),
            Preset = s.Preset ?? d.Preset,
            Language = s.Language ?? d.Language,
            MonitorGainDb = double.IsFinite(s.MonitorGainDb) ? Math.Clamp(s.MonitorGainDb, -40, 0) : d.MonitorGainDb,
            PttKey = s.PttKey ?? d.PttKey,
            ScenarioKey = s.ScenarioKey ?? d.ScenarioKey,
            DoublingKey = s.DoublingKey ?? d.DoublingKey,
            BatteryKey = s.BatteryKey ?? d.BatteryKey,
            EngineKey = s.EngineKey ?? d.EngineKey,
            Scenario = Enum.IsDefined(s.Scenario) ? s.Scenario : d.Scenario,
            Theme = Enum.IsDefined(s.Theme) ? s.Theme : d.Theme,
        };
    }

    public static UserPreset? DeserializePreset(string json)
    {
        var p = Load(json, new UserPreset(), SettingsJsonContext.Default.UserPreset);
        return p is null ? null : p with { Name = p.Name ?? "", Parameters = (p.Parameters ?? RadioParameters.Default).Clamped() };
    }

    private static T? Load<T>(string json, T defaults, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject source)
                return null;
            // 生成コードは、JSON にない init プロパティを初期値でなく 0 や null にする。
            // そのため、既定値の JSON に読んだ項目を重ねてから変換する。
            var merged = (JsonObject)JsonSerializer.SerializeToNode(defaults, type)!;
            Merge(merged, source, () => true);
            try
            {
                return merged.Deserialize(type);
            }
            catch (JsonException)
            {
                // 壊れた項目がある。下で 1 項目ずつ確かめる。
            }

            var accepted = (JsonObject)JsonSerializer.SerializeToNode(defaults, type)!;
            Merge(accepted, source, () =>
            {
                try
                {
                    return accepted.Deserialize(type) is not null;
                }
                catch (JsonException)
                {
                    return false;
                }
            });
            return accepted.Deserialize(type);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static void Merge(JsonObject accepted, JsonObject source, Func<bool> isValid)
    {
        foreach (string key in accepted.Select(p => p.Key).ToArray())
        {
            if (!source.TryGetPropertyValue(key, out var value))
                continue;
            if (accepted[key] is JsonObject child)
            {
                if (value is JsonObject childSource)
                    Merge(child, childSource, isValid);
                continue;
            }
            var previous = accepted[key]?.DeepClone();
            accepted[key] = value?.DeepClone();
            if (!isValid())
                accepted[key] = previous;
        }
    }
}
