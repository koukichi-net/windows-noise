using System.Numerics;
using System.Runtime.InteropServices;

namespace RadioNoise.Dsp;

internal static class Db
{
    public static double ToAmplitude(double db) => Math.Pow(10.0, db / 20.0);
    public static double ToPower(double db) => Math.Pow(10.0, db / 10.0);
    public static double FromPower(double power) => 10.0 * Math.Log10(Math.Max(power, 1e-20));
    public static double FromAmplitude(double amplitude) => 20.0 * Math.Log10(Math.Max(amplitude, 1e-10));
}

/// <summary>2 次(または 1 次)の IIR 節。転置直接形 II。</summary>
internal struct Biquad
{
    private double _b0, _b1, _b2, _a1, _a2, _z1, _z2;

    public double Process(double x)
    {
        double y = _b0 * x + _z1;
        _z1 = Flush(_b1 * x - _a1 * y + _z2);
        _z2 = Flush(_b2 * x - _a2 * y);
        return y;
    }

    // 無音が続いたときに非正規化数で遅くならないよう、ごく小さい値は 0 にする。
    private static double Flush(double v) => Math.Abs(v) < 1e-20 ? 0.0 : v;

    public void Reset() => _z1 = _z2 = 0.0;

    private void Set(double b0, double b1, double b2, double a0, double a1, double a2)
    {
        _b0 = b0 / a0;
        _b1 = b1 / a0;
        _b2 = b2 / a0;
        _a1 = a1 / a0;
        _a2 = a2 / a0;
    }

    public void SetLowPass(double fs, double f, double q)
    {
        var (sin, cos) = Math.SinCos(2 * Math.PI * f / fs);
        double alpha = sin / (2 * q);
        Set((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
    }

    public void SetHighPass(double fs, double f, double q)
    {
        var (sin, cos) = Math.SinCos(2 * Math.PI * f / fs);
        double alpha = sin / (2 * q);
        Set((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
    }

    public void SetPeaking(double fs, double f, double q, double gainDb)
    {
        var (sin, cos) = Math.SinCos(2 * Math.PI * f / fs);
        double a = Math.Pow(10.0, gainDb / 40.0);
        double alpha = sin / (2 * q);
        Set(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
    }

    /// <summary>中心周波数での利得が 1 の共振器。</summary>
    public void SetResonator(double fs, double f, double q)
    {
        var (sin, cos) = Math.SinCos(2 * Math.PI * f / fs);
        double alpha = sin / (2 * q);
        Set(alpha, 0, -alpha, 1 + alpha, -2 * cos, 1 - alpha);
    }

    /// <summary>(1 + s/wz) / (1 + s/wp) を 1 kHz で 0 dB に正規化した 1 次の節。</summary>
    public void SetEmphasis(double fs, double zeroHz, double poleHz)
    {
        static double Warp(double fs, double f) => 1.0 / Math.Tan(Math.PI * f / fs);
        double kz = double.IsPositiveInfinity(zeroHz) ? 0 : Warp(fs, zeroHz);
        double kp = Warp(fs, poleHz);
        double b0 = 1 + kz, b1 = 1 - kz, a0 = 1 + kp, a1 = 1 - kp;
        var z = Complex.FromPolarCoordinates(1.0, -2 * Math.PI * 1000.0 / fs);
        double gain = ((a0 + a1 * z) / (b0 + b1 * z)).Magnitude;
        Set(b0 * gain, b1 * gain, 0, a0, a1, 0);
    }

    public void SetFirstOrderLowPass(double fs, double f)
    {
        double k = Math.Tan(Math.PI * f / fs);
        Set(k, k, 0, k + 1, k - 1, 0);
    }

    public void SetFirstOrderHighPass(double fs, double f)
    {
        double k = Math.Tan(Math.PI * f / fs);
        Set(1, -1, 0, k + 1, k - 1, 0);
    }
}

/// <summary>任意次数のバターワースフィルター。</summary>
internal sealed class Butterworth
{
    private readonly Biquad[] _sections;

    private Butterworth(int order) => _sections = new Biquad[(order + 1) / 2];

    public static Butterworth LowPass(double fs, double f, int order)
    {
        var filter = new Butterworth(order);
        for (int i = 0; i < order / 2; i++)
            filter._sections[i].SetLowPass(fs, f, SectionQ(order, i));
        if (order % 2 == 1)
            filter._sections[order / 2].SetFirstOrderLowPass(fs, f);
        return filter;
    }

    public static Butterworth HighPass(double fs, double f, int order)
    {
        var filter = new Butterworth(order);
        for (int i = 0; i < order / 2; i++)
            filter._sections[i].SetHighPass(fs, f, SectionQ(order, i));
        if (order % 2 == 1)
            filter._sections[order / 2].SetFirstOrderHighPass(fs, f);
        return filter;
    }

    private static double SectionQ(int order, int index) =>
        1.0 / (2.0 * Math.Sin(Math.PI * (2 * index + 1) / (2.0 * order)));

    public double Process(double x)
    {
        var sections = _sections;
        for (int i = 0; i < sections.Length; i++)
            x = sections[i].Process(x);
        return x;
    }

    public void Reset()
    {
        for (int i = 0; i < _sections.Length; i++)
            _sections[i].Reset();
    }
}

/// <summary>目標値へ滑らかに近づく値(約 20 ms で収束)。</summary>
internal struct Smoothed
{
    private double _coefficient;
    private double _target;

    public double Value { get; private set; }

    public Smoothed(double fs, double initial, double timeConstantMs = 5.0)
    {
        _coefficient = 1.0 - Math.Exp(-1000.0 / (timeConstantMs * fs));
        _target = initial;
        Value = initial;
    }

    public void SetTarget(double target) => _target = target;

    public void Snap() => Value = _target;

    public double Next()
    {
        double diff = _target - Value;
        Value = Math.Abs(diff) < 1e-7 ? _target : Value + diff * _coefficient;
        return Value;
    }
}

/// <summary>履歴を鏡像で持つ FIR 用の遅延線。SIMD で積和を取る。</summary>
internal sealed class FirHistory
{
    private readonly float[] _buffer;
    private readonly int _length;
    private int _position;

    public FirHistory(int length)
    {
        _length = length;
        _buffer = new float[length * 2];
    }

    public void Push(double x)
    {
        _position = _position == 0 ? _length - 1 : _position - 1;
        float value = Math.Abs(x) < 1e-20 ? 0f : (float)x;
        _buffer[_position] = value;
        _buffer[_position + _length] = value;
    }

    /// <summary>k サンプル前の値。</summary>
    public float this[int k] => _buffer[_position + k];

    public double Dot(float[] taps)
    {
        var history = _buffer.AsSpan(_position, taps.Length);
        var h = MemoryMarshal.Cast<float, Vector<float>>(history);
        var t = MemoryMarshal.Cast<float, Vector<float>>(taps);
        var sum = Vector<float>.Zero;
        for (int i = 0; i < t.Length; i++)
            sum += h[i] * t[i];
        float total = Vector.Sum(sum);
        for (int i = t.Length * Vector<float>.Count; i < taps.Length; i++)
            total += history[i] * taps[i];
        return total;
    }

    public void Reset() => Array.Clear(_buffer);
}

internal static class FirDesign
{
    public const int IfTaps = 95;
    public const int HilbertTaps = 193;
    private const double KaiserBeta = 5.653; // 阻止域 60 dB

    public static double[] LowPass(double fs, double cutoff, int taps)
    {
        var h = new double[taps];
        double center = (taps - 1) / 2.0, sum = 0;
        for (int i = 0; i < taps; i++)
        {
            double t = i - center;
            double x = 2 * cutoff / fs;
            double sinc = t == 0 ? x : Math.Sin(Math.PI * x * t) / (Math.PI * t);
            double r = t / center;
            h[i] = sinc * Bessel0(KaiserBeta * Math.Sqrt(Math.Max(0, 1 - r * r))) / Bessel0(KaiserBeta);
            sum += h[i];
        }
        for (int i = 0; i < taps; i++)
            h[i] /= sum;
        return h;
    }

    public static float[] Hilbert()
    {
        var h = new float[HilbertTaps];
        int center = HilbertTaps / 2;
        for (int i = 0; i < HilbertTaps; i++)
        {
            int t = i - center;
            if (t % 2 == 0)
                continue;
            double window = 0.54 + 0.46 * Math.Cos(Math.PI * t / center);
            h[i] = (float)(2.0 / (Math.PI * t) * window);
        }
        return h;
    }

    private static double Bessel0(double x)
    {
        double sum = 1, term = 1;
        for (int k = 1; k < 40; k++)
        {
            term *= x / (2 * k) * (x / (2 * k));
            sum += term;
        }
        return sum;
    }
}
