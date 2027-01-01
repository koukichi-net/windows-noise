namespace RadioNoise.Dsp;

public enum RadioMode { FmNarrow, FmWide, Am, Ssb }

public enum KeyingMode { Vox, PttHold, PttToggle, Always }

public enum StartTone { None, Beep, Quindar, DataBurst }

public enum EndTone { None, Beep, HighBeep, TwoToneDown, TwoToneUp, Quindar, Custom }

public enum SquelchTail { None, Short, Standard, Long, Custom }

public enum InterfererKind { None, VoiceFm, VoiceAm, Carrier, SweepingCarrier }

/// <summary>他局の声の中身(仕様 5.12 節)。</summary>
public enum OtherVoices { Phrases, Pseudo }

/// <summary>混信波 1 つ分の設定(仕様 5.6 節)。</summary>
public sealed record InterfererParameters
{
    public InterfererKind Kind { get; init; } = InterfererKind.None;
    public double DesiredToUndesiredDb { get; init; } = 15;
    public double OffsetHz { get; init; }
    public bool Intermittent { get; init; }
    public double MeanOnSeconds { get; init; } = 3;
    public double MeanOffSeconds { get; init; } = 5;
    public bool IndependentFading { get; init; }
    public double SweepRangeHz { get; init; } = 2500;
    public double SweepRateHz { get; init; } = 0.2;
}

/// <summary>
/// 仮想無線リンクの全パラメーター。不変なので、参照を差し替えて音声スレッドへ渡す。
/// 範囲は <see cref="ParameterCatalog"/> にまとめてある。
/// </summary>
public sealed record RadioParameters
{
    public static RadioParameters Default { get; } = new();

    public RadioMode Mode { get; init; } = RadioMode.FmNarrow;

    // 送信機の音声処理(5.4 節)
    public double InputGainDb { get; init; }
    public bool MicAgc { get; init; } = true;
    public bool MicTone { get; init; } = true;
    public double ModulationDepthDb { get; init; }
    public bool Ctcss { get; init; }
    public double CtcssHz { get; init; } = 88.5;
    public bool Alternator { get; init; }
    public double AlternatorLevelDb { get; init; } = -30;

    // キーイング制御(5.3 節)
    public KeyingMode Keying { get; init; } = KeyingMode.Vox;
    public double VoxThresholdDb { get; init; } = -40;
    public double VoxHoldMs { get; init; } = 600;
    public double VoxLookaheadMs { get; init; } = 20;
    public bool KeyClick { get; init; } = true;
    public double KeyClickOffsetHz { get; init; } = 1500;
    public StartTone StartTone { get; init; } = StartTone.None;
    public EndTone EndTone { get; init; } = EndTone.None;
    public double CustomEndToneHz { get; init; } = 1000;
    public double CustomEndToneMs { get; init; } = 80;
    public double ToneLevelPercent { get; init; } = 40;
    public double CarrierHoldMs { get; init; } = 30;
    public SquelchTail SquelchTail { get; init; } = SquelchTail.Standard;
    public double CustomTailMs { get; init; } = 120;
    public double TailLevelDb { get; init; } = -6;

    // 伝搬路(5.6 節)
    public double Signal { get; init; } = 70;
    public double DopplerHz { get; init; }
    public double LineOfSight { get; init; } = 30;
    public double ShadowSigmaDb { get; init; }
    public double ShadowSeconds { get; init; } = 3;
    public double QsbDepthDb { get; init; }
    public double QsbPeriodSeconds { get; init; } = 8;
    public double MultipathLevel { get; init; }
    public double MultipathDelayMs { get; init; } = 1;
    public double MultipathDopplerHz { get; init; } = 0.5;

    // 外来雑音。強さ 0 はオフ
    /// <summary>簡易調整「雑音の量」。0 はすべてオフ、それ以外は -20 から +10 dB の倍率。</summary>
    public double NoiseAmount { get; init; } = 67;
    public double IgnitionDb { get; init; }
    public double IgnitionRpm { get; init; } = 2500;
    public double IgnitionCylinders { get; init; } = 4;
    public double PowerLineDb { get; init; }
    public double MainsHz { get; init; } = 50;
    public double StaticRate { get; init; }
    public double StaticDb { get; init; } = 20;
    public double ContactRate { get; init; }
    public double ContactDb { get; init; } = 25;

    // 混信
    public bool InterferenceEnabled { get; init; } = true;
    public InterfererParameters Interferer1 { get; init; } = new();
    public InterfererParameters Interferer2 { get; init; } = new();

    // 他局の声(5.12 節)
    public OtherVoices OtherVoices { get; init; } = OtherVoices.Phrases;
    /// <summary>true ならプリセットの分類、false なら利用者が選んだ分類を使う。</summary>
    public bool PhrasesFollowPreset { get; init; } = true;
    public PhraseCategories PresetPhrases { get; init; } = PhraseCategories.General;
    public bool PhraseGeneral { get; init; } = true;
    public bool PhraseAmateur { get; init; } = true;
    public bool PhraseMilitary { get; init; } = true;
    public bool PhraseAviation { get; init; } = true;

    // 追加の工夫(7 章)
    public bool ScenarioRepeat { get; init; }
    /// <summary>シナリオの時計を待機中も進めるか。既定では送信中だけ進む。</summary>
    public bool ScenarioClockAlways { get; init; }
    public EventFrequency EventFrequency { get; init; } = EventFrequency.None;
    public bool EventDropout { get; init; } = true;
    public bool EventLightning { get; init; } = true;
    public bool EventBreakIn { get; init; } = true;
    public bool EventBeat { get; init; } = true;
    public bool EventContact { get; init; } = true;
    public bool TimeoutEnabled { get; init; }
    public double TimeoutSeconds { get; init; } = 180;
    public bool TimeoutWarning { get; init; } = true;
    public double TimeoutPenaltySeconds { get; init; }
    public double DoublingDuDb { get; init; }

    // 受信機(5.7 節)
    /// <summary>「スケルチの深さ」。開くしきい値の CNR 3 から 20 dB に対応する。</summary>
    public double SquelchDepth { get; init; } = 29;
    public bool SquelchOpen { get; init; }
    public bool ToneSquelch { get; init; }
    public bool CtcssLeak { get; init; }
    public double TuningOffsetHz { get; init; }
    public double AgcReleaseMs { get; init; } = 500;

    // 出力段(5.8 節)
    public bool SpeakerTone { get; init; } = true;
    public double SpeakerDriveDb { get; init; } = 3;
    public double DryMixPercent { get; init; }
    public double OutputGainDb { get; init; }

    /// <summary>実際に流すフレーズの分類。None なら疑似音声を使う。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PhraseCategories ActivePhrases =>
        OtherVoices != OtherVoices.Phrases ? PhraseCategories.None
        : PhrasesFollowPreset ? PresetPhrases
        : (PhraseGeneral ? PhraseCategories.General : 0) | (PhraseAmateur ? PhraseCategories.Amateur : 0) |
          (PhraseMilitary ? PhraseCategories.Military : 0) | (PhraseAviation ? PhraseCategories.Aviation : 0);

    /// <summary>信号の強さに対応する CNR(dB)。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double CnrDb => CnrFromSignal(Signal);

    public static double CnrFromSignal(double signal) => -5 + 0.45 * signal;

    public static double SignalFromCnr(double cnrDb) => (cnrDb + 5) / 0.45;

    /// <summary>スケルチテールの長さ(ミリ秒)。0 はテールなし。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double TailMs => SquelchTail switch
    {
        SquelchTail.None => 0,
        SquelchTail.Short => 40,
        SquelchTail.Standard => 120,
        SquelchTail.Long => 250,
        _ => CustomTailMs,
    };

    /// <summary>範囲外や非数の値を直した写しを返す。</summary>
    public RadioParameters Clamped() => ParameterCatalog.Clamp(this);
}
