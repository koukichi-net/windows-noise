namespace RadioNoise.Dsp;

public enum EventFrequency { None, Rare, Normal, Frequent }

internal enum RandomEvent { Dropout, Lightning, BreakIn, Beat, Contact }

/// <summary>
/// シナリオ(P4)、偶発イベント(P5)、電池切れ(P7)を 32 サンプルごとに計算する(仕様 7 章)。
/// 乱数は専用の生成器を使い、ほかの処理の乱数の並びに影響しない。
/// </summary>
internal sealed class SituationDirector
{
    private const double ReturnSeconds = 1;
    private const double DrainPerSecond = 0.02, RecoverPerSecond = 0.005, RecoverLimit = 0.15;
    private const double LowBattery = 0.3, LowBatteryBeepSeconds = 8;
    private static readonly int[] Weights = [3, 2, 2, 1, 2];

    private readonly Rng _rng;
    private readonly bool[] _eventEnabled = new bool[Weights.Length];
    private double _eventMeanSeconds, _eventCountdown, _dropoutRemaining;

    private Scenario? _scenario;
    private double _scenarioTime, _scenarioWeight;
    private bool _scenarioReturning, _clockAlways, _repeat;
    private double _userDoppler, _userSigma;
    private double _signalOffset;
    private double? _speed, _sigma;

    private double _battery = 1, _batteryMinimum = 1, _beepCountdown;
    private bool _batteryLow;
    private double _gainDb;

    public SituationDirector(Rng rng)
    {
        _rng = rng;
        _eventCountdown = rng.NextExponential();
    }

    /// <summary>CNR に加える値(dB)。</summary>
    public double GainDb => _gainDb;

    public double DopplerHz { get; private set; }

    public double ShadowSigmaDb { get; private set; }

    public double CarrierOffsetHz { get; private set; }

    /// <summary>変調の深さに掛ける倍率。</summary>
    public double DepthGain { get; private set; } = 1;

    public bool BatteryDead { get; private set; }

    public bool BatteryActive => _batteryLow;

    public double Battery => _battery;

    public Scenario? ActiveScenario => _scenarioReturning ? null : _scenario;

    public double ScenarioProgress => _scenario is { } s ? Math.Min(1, _scenarioTime / s.Duration) : 0;

    /// <summary>このステップで起こった偶発イベント。</summary>
    public RandomEvent? Triggered { get; private set; }

    public int EventCount { get; private set; }

    /// <summary>このステップで電池警告音を送るか。</summary>
    public bool BatteryBeep { get; private set; }

    public void Apply(RadioParameters p)
    {
        _userDoppler = p.DopplerHz;
        _userSigma = p.ShadowSigmaDb;
        _clockAlways = p.ScenarioClockAlways;
        _repeat = p.ScenarioRepeat;
        _eventMeanSeconds = p.EventFrequency switch
        {
            EventFrequency.Rare => 120,
            EventFrequency.Normal => 45,
            EventFrequency.Frequent => 15,
            _ => 0,
        };
        _eventEnabled[(int)RandomEvent.Dropout] = p.EventDropout;
        _eventEnabled[(int)RandomEvent.Lightning] = p.EventLightning;
        _eventEnabled[(int)RandomEvent.BreakIn] = p.EventBreakIn;
        _eventEnabled[(int)RandomEvent.Beat] = p.EventBeat;
        _eventEnabled[(int)RandomEvent.Contact] = p.EventContact;
        UpdateOverrides();
    }

    public void Reset()
    {
        _scenario = null;
        _scenarioReturning = false;
        _signalOffset = _scenarioWeight = _dropoutRemaining = _gainDb = 0;
        _speed = _sigma = null;
        SetBatteryLow(false);
        UpdateOverrides();
    }

    public void StartScenario(ScenarioId id)
    {
        _scenario = Scenario.Get(id);
        _scenarioTime = 0;
        _scenarioReturning = false;
        _scenarioWeight = 1;
    }

    public void StopScenario()
    {
        if (_scenario is not null)
            _scenarioReturning = true;
    }

    public void SetBatteryLow(bool active)
    {
        if (active == _batteryLow)
            return;
        _batteryLow = active;
        _battery = _batteryMinimum = 1;
        _beepCountdown = 0;
        BatteryDead = false;
        CarrierOffsetHz = 0;
        DepthGain = 1;
    }

    /// <param name="dt">前回からの秒数。</param>
    /// <param name="onAir">送信中か。</param>
    /// <param name="onAirSeconds">この送信を始めてからの秒数。</param>
    public void Step(double dt, bool onAir, double onAirSeconds)
    {
        StepScenario(dt, onAir);
        StepEvents(dt, onAir);
        double batteryDb = StepBattery(dt, onAir, onAirSeconds);

        double target = _signalOffset * 0.45 + batteryDb;
        if (_dropoutRemaining > 0)
        {
            _dropoutRemaining -= dt;
            target -= 40;
        }
        // 段差でクリック音が出ないよう、時定数 3 ms で追従させる。
        double diff = target - _gainDb;
        _gainDb = Math.Abs(diff) < 1e-4 ? target : _gainDb + diff * Math.Min(1, dt / 0.003);
    }

    private void StepScenario(double dt, bool onAir)
    {
        if (_scenario is not { } scenario)
            return;
        if (_scenarioReturning)
        {
            _scenarioWeight -= dt / ReturnSeconds;
            if (_scenarioWeight <= 0)
            {
                _scenario = null;
                _scenarioReturning = false;
                _signalOffset = 0;
                _speed = _sigma = null;
                UpdateOverrides();
                return;
            }
        }
        else if (_clockAlways || onAir)
        {
            _scenarioTime += dt;
            if (_scenarioTime >= scenario.Duration)
            {
                if (_repeat)
                    _scenarioTime -= scenario.Duration;
                else if (!scenario.HoldsAtEnd)
                    _scenarioReturning = true;
            }
        }

        var frames = scenario.Keyframes;
        double t = Math.Min(_scenarioTime, scenario.Duration);
        int next = 1;
        while (next < frames.Count - 1 && frames[next].Seconds < t)
            next++;
        var a = frames[next - 1];
        var b = frames[next];
        double u = Math.Clamp((t - a.Seconds) / (b.Seconds - a.Seconds), 0, 1);
        double w = _scenarioWeight;
        _signalOffset = w * (a.SignalOffset + (b.SignalOffset - a.SignalOffset) * u);
        _speed = Blend(a.Speed * 0.5, b.Speed * 0.5, _userDoppler, u, w);
        _sigma = Blend(a.ShadowSigmaDb, b.ShadowSigmaDb, _userSigma, u, w);
        UpdateOverrides();
    }

    private static double? Blend(double? a, double? b, double user, double u, double weight)
    {
        if (a is null && b is null)
            return null;
        double value = (a ?? user) + ((b ?? user) - (a ?? user)) * u;
        return user + (value - user) * weight;
    }

    private void UpdateOverrides()
    {
        DopplerHz = _speed ?? _userDoppler;
        ShadowSigmaDb = _sigma ?? _userSigma;
    }

    private void StepEvents(double dt, bool onAir)
    {
        Triggered = null;
        if (_eventMeanSeconds == 0 || !onAir)
            return;
        _eventCountdown -= dt / _eventMeanSeconds;
        if (_eventCountdown > 0)
            return;
        _eventCountdown = _rng.NextExponential();

        int total = 0;
        for (int i = 0; i < Weights.Length; i++)
            total += _eventEnabled[i] ? Weights[i] : 0;
        if (total == 0)
            return;
        double pick = _rng.NextDouble() * total;
        for (int i = 0; i < Weights.Length; i++)
        {
            if (!_eventEnabled[i])
                continue;
            pick -= Weights[i];
            if (pick < 0)
            {
                Triggered = (RandomEvent)i;
                break;
            }
        }
        if (Triggered == RandomEvent.Dropout)
            _dropoutRemaining = _rng.Range(0.08, 0.4);
        EventCount++;
    }

    private double StepBattery(double dt, bool onAir, double onAirSeconds)
    {
        BatteryBeep = false;
        if (!_batteryLow)
            return 0;
        if (!BatteryDead)
        {
            if (onAir)
            {
                _battery = Math.Max(0, _battery - DrainPerSecond * dt);
                _batteryMinimum = Math.Min(_batteryMinimum, _battery);
                if (_battery == 0)
                    BatteryDead = true;
                if (_battery < LowBattery && (_beepCountdown -= dt) <= 0)
                {
                    _beepCountdown = LowBatteryBeepSeconds;
                    BatteryBeep = true;
                }
            }
            else
            {
                _battery = Math.Min(Math.Min(1, _batteryMinimum + RecoverLimit), _battery + RecoverPerSecond * dt);
            }
        }
        double used = 1 - _battery;
        CarrierOffsetHz = 600 * used * used;
        DepthGain = Db.ToAmplitude(-6 * used);
        double droop = onAir ? used * 6 * Math.Min(onAirSeconds, 3) / 3 : 0;
        return -30 * used * used - droop;
    }
}
