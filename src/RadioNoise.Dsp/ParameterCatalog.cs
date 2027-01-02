using System.Globalization;

namespace RadioNoise.Dsp;

/// <summary>数値パラメーター 1 つの範囲と読み書きの方法。</summary>
public sealed record NumericParameter(
    string Key, double Min, double Max, double Step, string Unit,
    Func<RadioParameters, double> Get, Func<RadioParameters, double, RadioParameters> Set)
{
    public double Default => Get(RadioParameters.Default);
}

/// <summary>オンとオフのパラメーター。</summary>
public sealed record ToggleParameter(
    string Key, Func<RadioParameters, bool> Get, Func<RadioParameters, bool, RadioParameters> Set);

/// <summary>選択肢のパラメーター。値は <see cref="Options"/> の番号で扱う。</summary>
public sealed record ChoiceParameter(
    string Key, IReadOnlyList<string> Options,
    Func<RadioParameters, int> Get, Func<RadioParameters, int, RadioParameters> Set);

/// <summary>パラメーターの一覧。範囲の検査、CLI の --set、詳細調整の画面で共用する。</summary>
public static class ParameterCatalog
{
    public static IReadOnlyList<NumericParameter> Numeric { get; } =
    [
        new("InputGainDb", -20, 20, 0.5, "dB", p => p.InputGainDb, (p, v) => p with { InputGainDb = v }),
        new("ModulationDepthDb", -12, 12, 0.5, "dB", p => p.ModulationDepthDb, (p, v) => p with { ModulationDepthDb = v }),
        new("CtcssHz", 67.0, 254.1, 0.1, "Hz", p => p.CtcssHz, (p, v) => p with { CtcssHz = v }),
        new("AlternatorLevelDb", -50, -15, 1, "dB", p => p.AlternatorLevelDb, (p, v) => p with { AlternatorLevelDb = v }),
        new("VoxThresholdDb", -60, -20, 1, "dBFS", p => p.VoxThresholdDb, (p, v) => p with { VoxThresholdDb = v }),
        new("VoxHoldMs", 200, 2000, 50, "ms", p => p.VoxHoldMs, (p, v) => p with { VoxHoldMs = v }),
        new("VoxLookaheadMs", 0, 100, 5, "ms", p => p.VoxLookaheadMs, (p, v) => p with { VoxLookaheadMs = v }),
        new("KeyClickOffsetHz", 0, 5000, 100, "Hz", p => p.KeyClickOffsetHz, (p, v) => p with { KeyClickOffsetHz = v }),
        new("CustomEndToneHz", 300, 3000, 10, "Hz", p => p.CustomEndToneHz, (p, v) => p with { CustomEndToneHz = v }),
        new("CustomEndToneMs", 20, 500, 10, "ms", p => p.CustomEndToneMs, (p, v) => p with { CustomEndToneMs = v }),
        new("ToneLevelPercent", 10, 80, 1, "%", p => p.ToneLevelPercent, (p, v) => p with { ToneLevelPercent = v }),
        new("CarrierHoldMs", 0, 500, 10, "ms", p => p.CarrierHoldMs, (p, v) => p with { CarrierHoldMs = v }),
        new("CustomTailMs", 0, 500, 10, "ms", p => p.CustomTailMs, (p, v) => p with { CustomTailMs = v }),
        new("TailLevelDb", -24, 0, 1, "dB", p => p.TailLevelDb, (p, v) => p with { TailLevelDb = v }),
        new("Signal", 0, 100, 1, "", p => p.Signal, (p, v) => p with { Signal = v }),
        new("DopplerHz", 0, 100, 0.5, "Hz", p => p.DopplerHz, (p, v) => p with { DopplerHz = v }),
        new("LineOfSight", 0, 100, 1, "", p => p.LineOfSight, (p, v) => p with { LineOfSight = v }),
        new("ShadowSigmaDb", 0, 10, 0.5, "dB", p => p.ShadowSigmaDb, (p, v) => p with { ShadowSigmaDb = v }),
        new("ShadowSeconds", 1, 10, 0.5, "s", p => p.ShadowSeconds, (p, v) => p with { ShadowSeconds = v }),
        new("QsbDepthDb", 0, 30, 1, "dB", p => p.QsbDepthDb, (p, v) => p with { QsbDepthDb = v }),
        new("QsbPeriodSeconds", 2, 30, 0.5, "s", p => p.QsbPeriodSeconds, (p, v) => p with { QsbPeriodSeconds = v }),
        new("MultipathLevel", 0, 1, 0.05, "", p => p.MultipathLevel, (p, v) => p with { MultipathLevel = v }),
        new("MultipathDelayMs", 0.1, 3, 0.1, "ms", p => p.MultipathDelayMs, (p, v) => p with { MultipathDelayMs = v }),
        new("MultipathDopplerHz", 0.1, 2, 0.1, "Hz", p => p.MultipathDopplerHz, (p, v) => p with { MultipathDopplerHz = v }),
        new("NoiseAmount", 0, 100, 1, "", p => p.NoiseAmount, (p, v) => p with { NoiseAmount = v }),
        new("IgnitionDb", 0, 40, 1, "dB", p => p.IgnitionDb, (p, v) => p with { IgnitionDb = v }),
        new("IgnitionRpm", 600, 7000, 100, "rpm", p => p.IgnitionRpm, (p, v) => p with { IgnitionRpm = v }),
        new("IgnitionCylinders", 1, 12, 1, "", p => p.IgnitionCylinders, (p, v) => p with { IgnitionCylinders = v }),
        new("PowerLineDb", 0, 40, 1, "dB", p => p.PowerLineDb, (p, v) => p with { PowerLineDb = v }),
        new("MainsHz", 50, 60, 10, "Hz", p => p.MainsHz, (p, v) => p with { MainsHz = v }),
        new("StaticRate", 0, 3, 0.1, "/s", p => p.StaticRate, (p, v) => p with { StaticRate = v }),
        new("StaticDb", 0, 40, 1, "dB", p => p.StaticDb, (p, v) => p with { StaticDb = v }),
        new("ContactRate", 0, 3, 0.1, "/s", p => p.ContactRate, (p, v) => p with { ContactRate = v }),
        new("ContactDb", 0, 40, 1, "dB", p => p.ContactDb, (p, v) => p with { ContactDb = v }),
        new("TimeoutSeconds", 30, 600, 10, "s", p => p.TimeoutSeconds, (p, v) => p with { TimeoutSeconds = v }),
        new("TimeoutPenaltySeconds", 0, 10, 1, "s", p => p.TimeoutPenaltySeconds, (p, v) => p with { TimeoutPenaltySeconds = v }),
        new("DoublingDuDb", -6, 10, 1, "dB", p => p.DoublingDuDb, (p, v) => p with { DoublingDuDb = v }),
        new("SquelchDepth", 0, 100, 1, "", p => p.SquelchDepth, (p, v) => p with { SquelchDepth = v }),
        new("TuningOffsetHz", -500, 500, 5, "Hz", p => p.TuningOffsetHz, (p, v) => p with { TuningOffsetHz = v }),
        new("AgcReleaseMs", 100, 2000, 50, "ms", p => p.AgcReleaseMs, (p, v) => p with { AgcReleaseMs = v }),
        new("SpeakerDriveDb", 0, 12, 0.5, "dB", p => p.SpeakerDriveDb, (p, v) => p with { SpeakerDriveDb = v }),
        new("DryMixPercent", 0, 100, 1, "%", p => p.DryMixPercent, (p, v) => p with { DryMixPercent = v }),
        new("OutputGainDb", -40, 12, 0.5, "dB", p => p.OutputGainDb, (p, v) => p with { OutputGainDb = v }),
        .. Interferer("Interferer1", p => p.Interferer1, (p, i) => p with { Interferer1 = i }),
        .. Interferer("Interferer2", p => p.Interferer2, (p, i) => p with { Interferer2 = i }),
    ];

    public static IReadOnlyList<ToggleParameter> Toggles { get; } =
    [
        new("MicAgc", p => p.MicAgc, (p, v) => p with { MicAgc = v }),
        new("MicTone", p => p.MicTone, (p, v) => p with { MicTone = v }),
        new("Ctcss", p => p.Ctcss, (p, v) => p with { Ctcss = v }),
        new("Alternator", p => p.Alternator, (p, v) => p with { Alternator = v }),
        new("KeyClick", p => p.KeyClick, (p, v) => p with { KeyClick = v }),
        new("InterferenceEnabled", p => p.InterferenceEnabled, (p, v) => p with { InterferenceEnabled = v }),
        new("PhrasesFollowPreset", p => p.PhrasesFollowPreset, (p, v) => p with { PhrasesFollowPreset = v }),
        new("PhraseGeneral", p => p.PhraseGeneral, (p, v) => p with { PhraseGeneral = v }),
        new("PhraseAmateur", p => p.PhraseAmateur, (p, v) => p with { PhraseAmateur = v }),
        new("PhraseMilitary", p => p.PhraseMilitary, (p, v) => p with { PhraseMilitary = v }),
        new("PhraseAviation", p => p.PhraseAviation, (p, v) => p with { PhraseAviation = v }),
        new("ScenarioRepeat", p => p.ScenarioRepeat, (p, v) => p with { ScenarioRepeat = v }),
        new("ScenarioClockAlways", p => p.ScenarioClockAlways, (p, v) => p with { ScenarioClockAlways = v }),
        new("EventDropout", p => p.EventDropout, (p, v) => p with { EventDropout = v }),
        new("EventLightning", p => p.EventLightning, (p, v) => p with { EventLightning = v }),
        new("EventBreakIn", p => p.EventBreakIn, (p, v) => p with { EventBreakIn = v }),
        new("EventBeat", p => p.EventBeat, (p, v) => p with { EventBeat = v }),
        new("EventContact", p => p.EventContact, (p, v) => p with { EventContact = v }),
        new("TimeoutEnabled", p => p.TimeoutEnabled, (p, v) => p with { TimeoutEnabled = v }),
        new("TimeoutWarning", p => p.TimeoutWarning, (p, v) => p with { TimeoutWarning = v }),
        new("SquelchOpen", p => p.SquelchOpen, (p, v) => p with { SquelchOpen = v }),
        new("ToneSquelch", p => p.ToneSquelch, (p, v) => p with { ToneSquelch = v }),
        new("CtcssLeak", p => p.CtcssLeak, (p, v) => p with { CtcssLeak = v }),
        new("SpeakerTone", p => p.SpeakerTone, (p, v) => p with { SpeakerTone = v }),
        new("Interferer1.Intermittent", p => p.Interferer1.Intermittent, (p, v) => p with { Interferer1 = p.Interferer1 with { Intermittent = v } }),
        new("Interferer1.IndependentFading", p => p.Interferer1.IndependentFading, (p, v) => p with { Interferer1 = p.Interferer1 with { IndependentFading = v } }),
        new("Interferer2.Intermittent", p => p.Interferer2.Intermittent, (p, v) => p with { Interferer2 = p.Interferer2 with { Intermittent = v } }),
        new("Interferer2.IndependentFading", p => p.Interferer2.IndependentFading, (p, v) => p with { Interferer2 = p.Interferer2 with { IndependentFading = v } }),
    ];

    public static IReadOnlyList<ChoiceParameter> Choices { get; } =
    [
        new("Mode", Enum.GetNames<RadioMode>(), p => (int)p.Mode, (p, v) => p with { Mode = (RadioMode)v }),
        new("Keying", Enum.GetNames<KeyingMode>(), p => (int)p.Keying, (p, v) => p with { Keying = (KeyingMode)v }),
        new("StartTone", Enum.GetNames<StartTone>(), p => (int)p.StartTone, (p, v) => p with { StartTone = (StartTone)v }),
        new("EndTone", Enum.GetNames<EndTone>(), p => (int)p.EndTone, (p, v) => p with { EndTone = (EndTone)v }),
        new("SquelchTail", Enum.GetNames<SquelchTail>(), p => (int)p.SquelchTail, (p, v) => p with { SquelchTail = (SquelchTail)v }),
        new("EventFrequency", Enum.GetNames<EventFrequency>(), p => (int)p.EventFrequency, (p, v) => p with { EventFrequency = (EventFrequency)v }),
        new("OtherVoices", Enum.GetNames<OtherVoices>(), p => (int)p.OtherVoices, (p, v) => p with { OtherVoices = (OtherVoices)v }),
        new("Interferer1.Kind", Enum.GetNames<InterfererKind>(), p => (int)p.Interferer1.Kind,
            (p, v) => p with { Interferer1 = p.Interferer1 with { Kind = (InterfererKind)v } }),
        new("Interferer2.Kind", Enum.GetNames<InterfererKind>(), p => (int)p.Interferer2.Kind,
            (p, v) => p with { Interferer2 = p.Interferer2 with { Kind = (InterfererKind)v } }),
    ];

    private static NumericParameter[] Interferer(
        string prefix, Func<RadioParameters, InterfererParameters> get,
        Func<RadioParameters, InterfererParameters, RadioParameters> set)
    {
        NumericParameter Make(string key, double min, double max, double step, string unit,
            Func<InterfererParameters, double> g, Func<InterfererParameters, double, InterfererParameters> s) =>
            new($"{prefix}.{key}", min, max, step, unit, p => g(get(p)), (p, v) => set(p, s(get(p), v)));

        return
        [
            Make("DesiredToUndesiredDb", -10, 40, 1, "dB", i => i.DesiredToUndesiredDb, (i, v) => i with { DesiredToUndesiredDb = v }),
            Make("OffsetHz", -15000, 15000, 50, "Hz", i => i.OffsetHz, (i, v) => i with { OffsetHz = v }),
            Make("MeanOnSeconds", 0.1, 30, 0.1, "s", i => i.MeanOnSeconds, (i, v) => i with { MeanOnSeconds = v }),
            Make("MeanOffSeconds", 0.1, 60, 0.1, "s", i => i.MeanOffSeconds, (i, v) => i with { MeanOffSeconds = v }),
            Make("SweepRangeHz", 100, 8000, 100, "Hz", i => i.SweepRangeHz, (i, v) => i with { SweepRangeHz = v }),
            Make("SweepRateHz", 0.05, 2, 0.05, "Hz", i => i.SweepRateHz, (i, v) => i with { SweepRateHz = v }),
        ];
    }

    public static NumericParameter Get(string key) =>
        Numeric.FirstOrDefault(n => n.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown parameter: {key}");

    internal static RadioParameters Clamp(RadioParameters p)
    {
        if (p.Interferer1 is null) p = p with { Interferer1 = new() };
        if (p.Interferer2 is null) p = p with { Interferer2 = new() };
        if (p.PresetPhrases == PhraseCategories.None || (p.PresetPhrases & ~PhraseCategories.All) != 0)
            p = p with { PresetPhrases = RadioParameters.Default.PresetPhrases };
        foreach (var n in Numeric)
        {
            double v = n.Get(p);
            double fixedValue = double.IsFinite(v) ? Math.Clamp(v, n.Min, n.Max) : n.Default;
            if (fixedValue != v)
                p = n.Set(p, fixedValue);
        }
        foreach (var c in Choices)
        {
            int v = c.Get(p);
            if (v < 0 || v >= c.Options.Count)
                p = c.Set(p, c.Get(RadioParameters.Default));
        }
        return p;
    }

    /// <summary>「名前=値」の形の指定を反映する(CLI 用)。大文字と小文字は区別しない。</summary>
    public static RadioParameters Apply(RadioParameters p, string key, string value)
    {
        bool Matches(string name, string text) => name.Equals(text, StringComparison.OrdinalIgnoreCase);

        if (Choices.FirstOrDefault(c => Matches(c.Key, key)) is { } choice)
        {
            int index = choice.Options.ToList().FindIndex(o => Matches(o, value));
            return index >= 0
                ? choice.Set(p, index)
                : throw new ArgumentException($"{key}: {string.Join(", ", choice.Options)}");
        }
        if (Toggles.FirstOrDefault(t => Matches(t.Key, key)) is { } toggle)
        {
            return value.ToLowerInvariant() switch
            {
                "1" or "true" or "on" => toggle.Set(p, true),
                "0" or "false" or "off" => toggle.Set(p, false),
                _ => throw new ArgumentException($"{key}: on / off"),
            };
        }

        var n = Get(key);
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            throw new ArgumentException($"{key}: number expected");
        return n.Set(p, number).Clamped();
    }
}

/// <summary>ホーム画面の簡易調整と内部パラメーターの対応(仕様 6.2 節)。</summary>
public static class SimpleControls
{
    private const double MaxSpeedDopplerHz = 50;

    public static NumericParameter Speed { get; } = new("Speed", 0, 100, 1, "", GetSpeed, SetSpeed);

    public static NumericParameter Interference { get; } = new("Interference", 0, 100, 1, "", GetInterference, SetInterference);

    public static double GetSpeed(RadioParameters p) => Math.Min(100, p.DopplerHz / MaxSpeedDopplerHz * 100);

    public static RadioParameters SetSpeed(RadioParameters p, double value) =>
        p with { DopplerHz = Math.Clamp(value, 0, 100) / 100 * MaxSpeedDopplerHz };

    public static double GetInterference(RadioParameters p)
    {
        if (!p.InterferenceEnabled || StrongestDu(p) is not { } du)
            return 0;
        return Math.Clamp((30 - du) / 0.3, 1, 100);
    }

    /// <summary>最も強い混信波の D/U 比を 30 から 0 dB で動かす。もう一方は差を保つ。</summary>
    public static RadioParameters SetInterference(RadioParameters p, double value)
    {
        if (value <= 0)
            return p with { InterferenceEnabled = false };
        if (StrongestDu(p) is null)
        {
            p = p with
            {
                Interferer1 = new InterfererParameters
                {
                    Kind = p.Mode is RadioMode.Am or RadioMode.Ssb ? InterfererKind.VoiceAm : InterfererKind.VoiceFm,
                    OffsetHz = 400,
                    Intermittent = true,
                },
            };
        }
        double shift = 30 - 0.3 * Math.Min(value, 100) - StrongestDu(p)!.Value;
        InterfererParameters Move(InterfererParameters i) => i.Kind == InterfererKind.None
            ? i
            : i with { DesiredToUndesiredDb = Math.Clamp(i.DesiredToUndesiredDb + shift, -10, 40) };
        return p with { InterferenceEnabled = true, Interferer1 = Move(p.Interferer1), Interferer2 = Move(p.Interferer2) };
    }

    private static double? StrongestDu(RadioParameters p)
    {
        double? a = p.Interferer1.Kind == InterfererKind.None ? null : p.Interferer1.DesiredToUndesiredDb;
        double? b = p.Interferer2.Kind == InterfererKind.None ? null : p.Interferer2.DesiredToUndesiredDb;
        return a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);
    }
}
