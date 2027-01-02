namespace RadioNoise.Dsp;

/// <summary>組み込みプリセット(仕様 6.3 節)。</summary>
public sealed record Preset(string Id, string NameJa, string NameEn, RadioParameters Parameters)
{
    public static IReadOnlyList<Preset> BuiltIn { get; } =
    [
        new("clear", "クリア(業務無線)", "Clear (business radio)", new()
        {
            Mode = RadioMode.FmNarrow, Signal = 90,
        }),
        new("handheld", "ハンディ機(弱い電波)", "Handheld (weak signal)", new()
        {
            Mode = RadioMode.FmNarrow, Signal = 38, DopplerHz = 4, LineOfSight = 75, ShadowSigmaDb = 4,
        }),
        new("vehicle", "車載(走行中)", "Vehicle (driving)", new()
        {
            Mode = RadioMode.FmWide, Signal = 50, DopplerHz = 25, LineOfSight = 20,
            IgnitionDb = 22, IgnitionRpm = 2600, Alternator = true, AlternatorLevelDb = -34,
        }),
        new("edge", "圏外ぎりぎり", "Edge of coverage", new()
        {
            Mode = RadioMode.FmNarrow, Signal = 22, DopplerHz = 10, LineOfSight = 30, ShadowSigmaDb = 7,
            ShadowSeconds = 1.5, SquelchDepth = 15, SquelchTail = SquelchTail.Short,
        }),
        new("crowded", "混み合ったチャネル", "Crowded channel", new()
        {
            Mode = RadioMode.FmWide, Signal = 65, DopplerHz = 5, LineOfSight = 60,
            Interferer1 = new()
            {
                Kind = InterfererKind.VoiceFm, DesiredToUndesiredDb = 8, OffsetHz = 600,
                Intermittent = true, MeanOnSeconds = 2.5, MeanOffSeconds = 5, IndependentFading = true,
            },
            Interferer2 = new()
            {
                Kind = InterfererKind.VoiceFm, DesiredToUndesiredDb = -8, OffsetHz = 12500,
                Intermittent = true, MeanOnSeconds = 4, MeanOffSeconds = 4,
            },
        }),
        new("aviation", "航空無線", "Aviation", new()
        {
            Mode = RadioMode.Am, Signal = 60, IgnitionDb = 16, IgnitionRpm = 2400,
            Interferer1 = new()
            {
                Kind = InterfererKind.Carrier, DesiredToUndesiredDb = 14, OffsetHz = 1200,
                Intermittent = true, MeanOnSeconds = 1.2, MeanOffSeconds = 12,
            },
            PresetPhrases = PhraseCategories.Aviation,
        }),
        new("cb", "市民バンド(CB)", "Citizens band (CB)", new()
        {
            Mode = RadioMode.Am, Signal = 45, DopplerHz = 7.5, LineOfSight = 60,
            PowerLineDb = 13, StaticRate = 0.2, StaticDb = 14, SquelchDepth = 35, EndTone = EndTone.Beep,
            ModulationDepthDb = 6,
            PresetPhrases = PhraseCategories.General | PhraseCategories.Amateur,
        }),
        new("shortwave", "短波(遠距離)", "Shortwave (long distance)", new()
        {
            Mode = RadioMode.Ssb, Signal = 50, QsbDepthDb = 15, MultipathLevel = 0.6,
            StaticRate = 0.5, StaticDb = 16, TuningOffsetHz = 40, SquelchOpen = true,
            PresetPhrases = PhraseCategories.Amateur,
        }),
        new("thunder", "短波(雷雨)", "Shortwave (thunderstorm)", new()
        {
            Mode = RadioMode.Ssb, Signal = 40, QsbDepthDb = 20, MultipathLevel = 0.5,
            StaticRate = 2, StaticDb = 24, TuningOffsetHz = -30, SquelchOpen = true,
            PresetPhrases = PhraseCategories.Amateur,
        }),
        new("space", "宇宙通信風", "Space link", new()
        {
            Mode = RadioMode.FmWide, Signal = 75, EndTone = EndTone.Quindar, StartTone = StartTone.Quindar,
            SquelchTail = SquelchTail.None,
            PresetPhrases = PhraseCategories.Aviation,
        }),
        new("military", "軍用無線風", "Military style", new()
        {
            Mode = RadioMode.FmWide, Signal = 55, DopplerHz = 12.5, LineOfSight = 55, ModulationDepthDb = 8,
            SpeakerDriveDb = 9, StartTone = StartTone.DataBurst, SquelchTail = SquelchTail.Long,
            PresetPhrases = PhraseCategories.Military,
        }),
    ];

    public static Preset? Find(string text) => BuiltIn.FirstOrDefault(p =>
        p.Id.Equals(text, StringComparison.OrdinalIgnoreCase) || p.NameJa == text ||
        p.NameEn.Equals(text, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// プリセットを今の設定に適用する。マイクやキーの使い方など、利用者の環境に合わせた値は変えない。
    /// </summary>
    public static RadioParameters Apply(RadioParameters preset, RadioParameters current) => preset with
    {
        InputGainDb = current.InputGainDb,
        MicAgc = current.MicAgc,
        Keying = current.Keying,
        VoxThresholdDb = current.VoxThresholdDb,
        VoxHoldMs = current.VoxHoldMs,
        VoxLookaheadMs = current.VoxLookaheadMs,
        MainsHz = current.MainsHz,
        OutputGainDb = current.OutputGainDb,
        ScenarioRepeat = current.ScenarioRepeat,
        ScenarioClockAlways = current.ScenarioClockAlways,
        EventFrequency = current.EventFrequency,
        EventDropout = current.EventDropout,
        EventLightning = current.EventLightning,
        EventBreakIn = current.EventBreakIn,
        EventBeat = current.EventBeat,
        EventContact = current.EventContact,
        TimeoutEnabled = current.TimeoutEnabled,
        TimeoutSeconds = current.TimeoutSeconds,
        TimeoutWarning = current.TimeoutWarning,
        TimeoutPenaltySeconds = current.TimeoutPenaltySeconds,
        DoublingDuDb = current.DoublingDuDb,
        OtherVoices = current.OtherVoices,
        PhrasesFollowPreset = current.PhrasesFollowPreset,
        PhraseGeneral = current.PhraseGeneral,
        PhraseAmateur = current.PhraseAmateur,
        PhraseMilitary = current.PhraseMilitary,
        PhraseAviation = current.PhraseAviation,
    };
}
