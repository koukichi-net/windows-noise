namespace RadioNoise.Dsp;

/// <summary>UI が読む表示値。音声スレッドが書き、どのスレッドからでも読める。</summary>
public sealed class RadioMeters
{
    private float _inputPeak = -100, _inputRms = -100, _outputPeak = -100, _outputRms = -100;
    private float _rssi, _sMeter, _cnr, _load;
    private float _timeout = -1, _battery = -1, _scenarioProgress;
    private int _state, _scenario = -1;
    private bool _squelchOpen, _limiter, _timedOut;

    public float InputPeakDb { get => Volatile.Read(ref _inputPeak); internal set => Volatile.Write(ref _inputPeak, value); }
    public float InputRmsDb { get => Volatile.Read(ref _inputRms); internal set => Volatile.Write(ref _inputRms, value); }
    public float OutputPeakDb { get => Volatile.Read(ref _outputPeak); internal set => Volatile.Write(ref _outputPeak, value); }
    public float OutputRmsDb { get => Volatile.Read(ref _outputRms); internal set => Volatile.Write(ref _outputRms, value); }

    /// <summary>無信号の雑音に対する受信強度(dB)。</summary>
    public float RssiDb { get => Volatile.Read(ref _rssi); internal set => Volatile.Write(ref _rssi, value); }

    /// <summary>S メーターの値。9 までは S 単位、9 を超える分は 1 につき 10 dB。</summary>
    public float SMeter { get => Volatile.Read(ref _sMeter); internal set => Volatile.Write(ref _sMeter, value); }

    public float InstantCnrDb { get => Volatile.Read(ref _cnr); internal set => Volatile.Write(ref _cnr, value); }

    /// <summary>信号処理に使った時間の、実時間に対する割合(%)。平滑化した値。</summary>
    public float LoadPercent { get => Volatile.Read(ref _load); internal set => Volatile.Write(ref _load, value); }

    /// <summary>送信時間の残り(秒)。制限がオフなら負の値。</summary>
    public float TimeoutRemainingSeconds { get => Volatile.Read(ref _timeout); internal set => Volatile.Write(ref _timeout, value); }

    /// <summary>送信時間の制限で強制終了し、キーが離されるのを待っているか。</summary>
    public bool TimedOut { get => Volatile.Read(ref _timedOut); internal set => Volatile.Write(ref _timedOut, value); }

    /// <summary>電池残量(0 から 1)。演出がオフなら負の値。</summary>
    public float Battery { get => Volatile.Read(ref _battery); internal set => Volatile.Write(ref _battery, value); }

    /// <summary>実行中のシナリオの番号。なければ -1。</summary>
    public int Scenario { get => Volatile.Read(ref _scenario); internal set => Volatile.Write(ref _scenario, value); }

    public float ScenarioProgress { get => Volatile.Read(ref _scenarioProgress); internal set => Volatile.Write(ref _scenarioProgress, value); }

    public TxState TxState { get => (TxState)Volatile.Read(ref _state); internal set => Volatile.Write(ref _state, (int)value); }
    public bool SquelchOpen { get => Volatile.Read(ref _squelchOpen); internal set => Volatile.Write(ref _squelchOpen, value); }
    public bool LimiterActive { get => Volatile.Read(ref _limiter); internal set => Volatile.Write(ref _limiter, value); }

    /// <summary>S メーターの値を「S7」「S9+20」の形にする。</summary>
    public static string FormatSMeter(float value) =>
        value <= 9.05f ? $"S{Math.Max(0, (int)Math.Round(value))}" : $"S9+{(int)Math.Round((value - 9) * 10)}";

    /// <summary>雑音から 30 dB 上を S9 とし、それより上は 10 dB を 20 dB 分に広げて表示する。</summary>
    internal static float SMeterFromDb(double db) =>
        (float)(db <= 30 ? Math.Max(0, db * 0.3) : 9 + Math.Min(4, (db - 30) * 0.2));
}
