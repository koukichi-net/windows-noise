using System.Text.Json.Nodes;

namespace RadioNoise.Dsp.Tests;

/// <summary>設定の読み書き(T23)とプリセット。</summary>
public class SettingsTests
{
    private static RadioParameters AllChanged()
    {
        var p = RadioParameters.Default;
        foreach (var n in ParameterCatalog.Numeric)
            p = n.Set(p, n.Min + (n.Max - n.Min) * 0.37);
        foreach (var t in ParameterCatalog.Toggles)
            p = t.Set(p, !t.Get(p));
        foreach (var c in ParameterCatalog.Choices)
            p = c.Set(p, c.Options.Count - 1 - (c.Get(p) == c.Options.Count - 1 ? 1 : 0));
        return p with { PresetPhrases = PhraseCategories.Amateur | PhraseCategories.Aviation };
    }

    [Fact]
    public void T23_RoundTrip()
    {
        var settings = new AppSettings
        {
            Parameters = AllChanged(), Preset = "cb", InputDeviceId = "a", OutputDeviceId = "b", MonitorDeviceId = "c",
            MonitorEnabled = true, MonitorGainDb = -20, PttKey = new() { VirtualKey = 0x56, Control = true },
            DoublingKey = new() { MouseButton = 2 }, Scenario = ScenarioId.Mountains, Theme = AppTheme.Dark, Language = "en-US",
        };
        var loaded = SettingsSerializer.DeserializeSettings(SettingsSerializer.Serialize(settings));
        Assert.Equal(settings, loaded);

        var json = JsonNode.Parse(SettingsSerializer.Serialize(settings))!.AsObject();
        Assert.Equal("schemaVersion", json.First().Key);
        // すべての項目が既定値と違うこと(保存し忘れた項目があれば、上の比較で見つかる)。
        var changed = (JsonObject)json["parameters"]!;
        var defaults = (JsonObject)JsonNode.Parse(SettingsSerializer.Serialize(new AppSettings()))!["parameters"]!;
        foreach (var (key, value) in changed)
            Assert.False(JsonNode.DeepEquals(value, defaults[key]), key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\u0000garbage")]
    public void T23_BrokenJson(string json) => Assert.Null(SettingsSerializer.DeserializeSettings(json));

    [Fact]
    public void T23_BadItemsFallBack()
    {
        var s = SettingsSerializer.DeserializeSettings("""
            {
              "schemaVersion": 1, "unknown": {"x": 1}, "theme": "dark", "monitorGainDb": "loud", "preset": null,
              "parameters": {
                "mode": "telepathy", "signal": 20, "voxHoldMs": 1e9, "ctcss": "maybe",
                "interferer1": {"kind": "carrier", "offsetHz": []}, "interferer2": null, "future": true
              }
            }
            """)!;
        Assert.Equal(AppTheme.Dark, s.Theme);
        Assert.Equal(-12, s.MonitorGainDb);
        Assert.Equal("clear", s.Preset);
        Assert.Equal(RadioParameters.Default.Mode, s.Parameters.Mode);
        Assert.Equal(20, s.Parameters.Signal);
        Assert.Equal(2000, s.Parameters.VoxHoldMs);
        Assert.False(s.Parameters.Ctcss);
        Assert.Equal(InterfererKind.Carrier, s.Parameters.Interferer1.Kind);
        Assert.Equal(0, s.Parameters.Interferer1.OffsetHz);
        Assert.NotNull(s.Parameters.Interferer2);
    }

    [Fact]
    public void UserPresetRoundTrip()
    {
        var preset = new UserPreset { Name = "自作 \"1\"", Parameters = AllChanged() };
        Assert.Equal(preset, SettingsSerializer.DeserializePreset(SettingsSerializer.Serialize(preset)));
    }

    [Fact]
    public void BuiltInPresetsAreWithinRange()
    {
        Assert.Equal(11, Preset.BuiltIn.Count);
        foreach (var p in Preset.BuiltIn)
        {
            Assert.Equal(p.Parameters, p.Parameters.Clamped());
            Assert.Same(p, Preset.Find(p.NameJa));
        }
    }

    [Fact]
    public void PresetKeepsUserEnvironment()
    {
        var mine = AllChanged();
        var applied = Preset.Apply(Preset.BuiltIn[3].Parameters, mine);
        Assert.Equal(mine.VoxThresholdDb, applied.VoxThresholdDb);
        Assert.Equal(mine.Keying, applied.Keying);
        Assert.Equal(22, applied.Signal);
    }

    [Fact]
    public void SimpleControlsMapToParameters()
    {
        var p = SimpleControls.SetSpeed(RadioParameters.Default, 50);
        Assert.Equal(25, p.DopplerHz);
        Assert.Equal(0, SimpleControls.GetInterference(p));

        p = SimpleControls.SetInterference(p, 50);
        Assert.NotEqual(InterfererKind.None, p.Interferer1.Kind);
        Assert.Equal(15, p.Interferer1.DesiredToUndesiredDb, 6);
        Assert.Equal(50, SimpleControls.GetInterference(p), 6);

        var crowded = SimpleControls.SetInterference(Preset.Find("crowded")!.Parameters, 100);
        Assert.Equal(0, crowded.Interferer2.DesiredToUndesiredDb, 6);
        Assert.Equal(16, crowded.Interferer1.DesiredToUndesiredDb, 6);
        Assert.Equal(0, SimpleControls.GetInterference(SimpleControls.SetInterference(crowded, 0)));
    }

    [Fact]
    public void ApplyRejectsBadValues()
    {
        Assert.Equal(40, ParameterCatalog.Apply(RadioParameters.Default, "signal", "40").Signal);
        Assert.Throws<ArgumentException>(() => ParameterCatalog.Apply(RadioParameters.Default, "nothing", "1"));
        Assert.Throws<ArgumentException>(() => ParameterCatalog.Apply(RadioParameters.Default, "mode", "9"));
        Assert.Throws<ArgumentException>(() => ParameterCatalog.Apply(RadioParameters.Default, "signal", "x"));
    }

    [Fact]
    public void MissingItemsGetTheirDefaults()
    {
        var s = SettingsSerializer.DeserializeSettings("""{"theme":"Dark","parameters":{"keying":"PttHold"}}""")!;
        Assert.Equal(new AppSettings
        {
            Theme = AppTheme.Dark,
            Parameters = RadioParameters.Default with { Keying = KeyingMode.PttHold },
        }, s);
        Assert.Equal(new UserPreset { Name = "a" }, SettingsSerializer.DeserializePreset("""{"name":"a"}"""));
    }
}
