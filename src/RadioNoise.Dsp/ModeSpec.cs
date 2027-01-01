namespace RadioNoise.Dsp;

/// <summary>方式ごとの定数(仕様 5.9 節)。</summary>
internal readonly record struct ModeSpec(
    bool IsFm, double DeviationHz, double IfCutoffHz, double NoiseBandwidthHz, double AudioHighHz,
    double ReferenceLevel, double SquelchLowHz = 0, double SquelchHighHz = 0)
{
    public static ModeSpec For(RadioMode mode) => mode switch
    {
        RadioMode.FmNarrow => new(true, 2500, 4500, 9000, 3000, 1.0, 3400, 4400),
        RadioMode.FmWide => new(true, 5000, 7500, 15000, 3000, 1.0, 4500, 6500),
        // ReferenceLevel は送信信号の平均的な振幅。AM は無変調の搬送波、SSB は話し声の実効値。
        // CNR と D/U 比は、この振幅を基準にする(FM 以外は包絡線の最大値と平均の差が大きいため)。
        RadioMode.Am => new(false, 2500, 4000, 8000, 2800, 1.0 / 1.9),
        _ => new(false, 2500, 1500, 3000, 2700, 0.35),
    };
}
