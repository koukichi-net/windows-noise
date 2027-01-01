namespace RadioNoise.Dsp;

public enum ScenarioId { MovingAway, Approaching, Tunnel, UrbanCanyon, Mountains }

/// <summary>シナリオの 1 時点の目標値。null は利用者の設定値のまま。</summary>
public readonly record struct ScenarioKeyframe(
    double Seconds, double SignalOffset, double? Speed = null, double? ShadowSigmaDb = null);

/// <summary>状況の自動変化(仕様 7.1 節)。</summary>
public sealed record Scenario(ScenarioId Id, bool HoldsAtEnd, IReadOnlyList<ScenarioKeyframe> Keyframes)
{
    public double Duration => Keyframes[^1].Seconds;

    public static IReadOnlyList<Scenario> All { get; } =
    [
        new(ScenarioId.MovingAway, true, [new(0, 0), new(90, -55)]),
        new(ScenarioId.Approaching, false, [new(0, -50), new(60, 0)]),
        new(ScenarioId.Tunnel, false, [new(0, 0), new(1.5, -60), new(9.5, -60), new(11, 0)]),
        new(ScenarioId.UrbanCanyon, false, [new(0, 0), new(1, -15, 45, 8), new(40, -15, 45, 8)]),
        new(ScenarioId.Mountains, false,
        [
            new(0, 0), new(3, -35), new(6, 0), new(9, -35), new(12, 0), new(15, -35), new(18, 0),
            new(21, -35), new(24, 0), new(27, -35), new(30, 0),
        ]),
    ];

    public static Scenario Get(ScenarioId id) => All[(int)id];
}
