using System.Numerics;

namespace RadioNoise.Dsp;

/// <summary>単一生産者、単一消費者のロックフリーリングバッファー。</summary>
public sealed class SpscRingBuffer
{
    private readonly float[] _buffer;
    private readonly int _mask;
    private long _written, _read;

    public SpscRingBuffer(int minimumCapacity)
    {
        _buffer = new float[BitOperations.RoundUpToPowerOf2((uint)minimumCapacity)];
        _mask = _buffer.Length - 1;
    }

    public int Capacity => _buffer.Length;

    public int Count => (int)(Volatile.Read(ref _written) - Volatile.Read(ref _read));

    /// <summary>入る分だけ書き、書いた数を返す。</summary>
    public int Write(ReadOnlySpan<float> source)
    {
        long written = _written;
        int count = Math.Min(source.Length, _buffer.Length - (int)(written - Volatile.Read(ref _read)));
        int start = (int)written & _mask;
        int first = Math.Min(count, _buffer.Length - start);
        source[..first].CopyTo(_buffer.AsSpan(start));
        source[first..count].CopyTo(_buffer);
        Volatile.Write(ref _written, written + count);
        return count;
    }

    public bool TryRead(out float value)
    {
        long read = _read;
        if (read == Volatile.Read(ref _written))
        {
            value = 0;
            return false;
        }
        value = _buffer[(int)read & _mask];
        Volatile.Write(ref _read, read + 1);
        return true;
    }

    public void Skip(int count) => Volatile.Write(ref _read, _read + Math.Min(count, Count));
}

/// <summary>4 点 3 次(ラグランジュ)補間。</summary>
internal struct CubicInterpolator
{
    private double _x0, _x1, _x2, _x3;

    public void Push(float x)
    {
        _x0 = _x1;
        _x1 = _x2;
        _x2 = _x3;
        _x3 = x;
    }

    /// <param name="t">中央 2 点の間の位置(0 以上 1 未満)。</param>
    public readonly float At(double t)
    {
        double c1 = _x2 - _x0 / 3 - _x1 / 2 - _x3 / 6;
        double c2 = (_x0 + _x2) / 2 - _x1;
        double c3 = (_x3 - _x0) / 6 + (_x1 - _x2) / 2;
        return (float)(((c3 * t + c2) * t + c1) * t + _x1);
    }

    public void Reset() => _x0 = _x1 = _x2 = _x3 = 0;
}

/// <summary>入力側のサンプリング周波数変換。固定の比で変換する。</summary>
public sealed class RateConverter(double inputRate, double outputRate)
{
    private readonly double _step = inputRate / outputRate;
    private CubicInterpolator _interpolator;
    private double _position;

    public static int MaxOutput(int input, double inputRate, double outputRate) =>
        (int)Math.Ceiling(input * outputRate / inputRate) + 2;

    /// <summary>入力をすべて使い、出力した数を返す。</summary>
    public int Convert(ReadOnlySpan<float> input, Span<float> output)
    {
        int n = 0;
        foreach (float x in input)
        {
            _interpolator.Push(x);
            while (_position < 1)
            {
                output[n++] = _interpolator.At(_position);
                _position += _step;
            }
            _position -= 1;
        }
        return n;
    }
}

/// <summary>
/// 入力と出力のクロックのずれを、再サンプリング比の微調整で吸収するバッファー(仕様 4.5 節)。
/// 書き込みと読み出しは別のスレッドから呼べる。
/// </summary>
public sealed class DriftCompensatingBuffer
{
    private const double MaxCorrection = 0.005;
    private const double SmoothingSeconds = 2;
    private const double TargetStepSeconds = 0.005;

    private readonly SpscRingBuffer _ring;
    private readonly double _outputRate, _baseStep;
    private readonly int _targetStep, _maxTarget;
    private CubicInterpolator _interpolator;
    private double _position, _level, _ratio = 1;
    private bool _primed;
    private int _underruns, _overruns, _target;

    /// <param name="inputRate">書き込む側の名目の周波数。</param>
    /// <param name="outputRate">読み出す側の名目の周波数。</param>
    /// <param name="targetSamples">残量の目標(入力側のサンプル数)。</param>
    /// <param name="maxTargetSamples">
    /// 目標の上限。音が途切れるたびに、5 ms ずつここまで増やす。0 なら増やさない。
    /// </param>
    public DriftCompensatingBuffer(double inputRate, double outputRate, int targetSamples, int maxTargetSamples = 0)
    {
        _outputRate = outputRate;
        _baseStep = inputRate / outputRate;
        _target = targetSamples;
        _maxTarget = Math.Max(targetSamples, maxTargetSamples);
        _targetStep = (int)(inputRate * TargetStepSeconds);
        _level = targetSamples;
        _ring = new SpscRingBuffer(_maxTarget * 8);
    }

    public int Target => Volatile.Read(ref _target);

    public int Count => _ring.Count;

    public int Underruns => Volatile.Read(ref _underruns);

    public int Overruns => Volatile.Read(ref _overruns);

    /// <summary>平滑化した残量(サンプル)。</summary>
    public double SmoothedLevel => Volatile.Read(ref _level);

    public void Write(ReadOnlySpan<float> samples)
    {
        if (_ring.Write(samples) < samples.Length)
            Interlocked.Increment(ref _overruns);
    }

    public void Read(Span<float> output)
    {
        int count = _ring.Count;
        if (!_primed)
        {
            // 目標までたまるのを待ってから出し始める。
            if (count < Target)
            {
                output.Clear();
                return;
            }
            _ring.Skip(count - Target);
            _primed = true;
            Volatile.Write(ref _level, Target);
            count = Target;
        }
        else if (count > Target * 4)
        {
            _ring.Skip(count - Target);
            Interlocked.Increment(ref _overruns);
            Volatile.Write(ref _level, Target);
            count = Target;
        }

        double alpha = 1 - Math.Exp(-output.Length / _outputRate / SmoothingSeconds);
        double level = _level + (count - _level) * alpha;
        Volatile.Write(ref _level, level);
        _ratio = 1 + Math.Clamp((level - Target) / Target, -1, 1) * MaxCorrection;
        double step = _baseStep * _ratio;

        for (int i = 0; i < output.Length; i++)
        {
            while (_position >= 1)
            {
                if (!_ring.TryRead(out float x))
                {
                    output[i..].Clear();
                    Interlocked.Increment(ref _underruns);
                    // この PC では今の量だと足りない。ゲームで CPU が混んでいるときなどに起きる。
                    Volatile.Write(ref _target, Math.Min(_target + _targetStep, _maxTarget));
                    _primed = false;
                    _position = 1;
                    _interpolator.Reset();
                    return;
                }
                _interpolator.Push(x);
                _position -= 1;
            }
            output[i] = _interpolator.At(_position);
            _position += step;
        }
    }
}
