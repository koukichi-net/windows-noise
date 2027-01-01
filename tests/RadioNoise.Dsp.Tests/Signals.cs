namespace RadioNoise.Dsp.Tests;

/// <summary>試験信号の生成と解析。</summary>
internal static class Signals
{
    public const int Fs = 48000;

    /// <summary>仕様 11.1 節の既定の条件。</summary>
    public static RadioParameters Base { get; } = new()
    {
        Mode = RadioMode.FmWide,
        Keying = KeyingMode.Always,
        MicAgc = false,
        MicTone = false,
        SpeakerTone = false,
        KeyClick = false,
        Signal = RadioParameters.SignalFromCnr(30),
    };

    public static RadioParameters WithCnr(this RadioParameters p, double cnr) =>
        p with { Signal = RadioParameters.SignalFromCnr(cnr) };

    public static RadioProcessor Create(RadioParameters p, ulong seed = 1)
    {
        var processor = new RadioProcessor(Fs, seed);
        processor.SetParameters(p);
        processor.Reset();
        return processor;
    }

    public static float[] Tone(double hz, double amplitude, double seconds)
    {
        var x = new float[(int)(seconds * Fs)];
        for (int i = 0; i < x.Length; i++)
            x[i] = (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / Fs));
        return x;
    }

    public static float[] Silence(double seconds) => new float[(int)(seconds * Fs)];

    public static float[] Voice(double seconds, ulong seed = 3)
    {
        var x = new float[(int)(seconds * Fs)];
        new PseudoVoice(Fs, seed).Fill(x);
        return x;
    }

    public static float[] Run(RadioProcessor processor, float[] input, int block = 480, Action<int>? after = null)
    {
        var output = new float[input.Length];
        for (int n = 0; n < input.Length; n += block)
        {
            int length = Math.Min(block, input.Length - n);
            processor.Process(input.AsSpan(n, length), output.AsSpan(n, length));
            after?.Invoke(n + length);
        }
        return output;
    }

    public static float[] Run(RadioParameters p, float[] input, ulong seed = 1) => Run(Create(p, seed), input);

    public static ReadOnlySpan<float> Part(this float[] x, double from, double to) =>
        x.AsSpan((int)(from * Fs), (int)((to - from) * Fs));

    public static double RmsDb(ReadOnlySpan<float> x)
    {
        double sum = 0;
        foreach (float v in x)
            sum += (double)v * v;
        return Db.FromPower(sum / x.Length);
    }

    /// <summary>ハン窓を掛けたパワースペクトル。長さは 2 のべき乗に切り詰める。</summary>
    public static double[] Spectrum(ReadOnlySpan<float> x, out double binHz)
    {
        int n = 1;
        while (n * 2 <= x.Length)
            n *= 2;
        var re = new double[n];
        var im = new double[n];
        for (int i = 0; i < n; i++)
            re[i] = x[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n));
        Fft(re, im);
        var power = new double[n / 2];
        for (int i = 0; i < power.Length; i++)
            power[i] = re[i] * re[i] + im[i] * im[i];
        binHz = (double)Fs / n;
        return power;
    }

    private static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int length = 2; length <= n; length <<= 1)
        {
            for (int k = 0; k < length / 2; k++)
            {
                var (ws, wc) = Math.SinCos(-2 * Math.PI * k / length);
                for (int i = k; i < n; i += length)
                {
                    int j = i + length / 2;
                    double tr = re[j] * wc - im[j] * ws, ti = re[j] * ws + im[j] * wc;
                    re[j] = re[i] - tr;
                    im[j] = im[i] - ti;
                    re[i] += tr;
                    im[i] += ti;
                }
            }
        }
    }

    public static double BandPower(ReadOnlySpan<float> x, double low, double high)
    {
        var s = Spectrum(x, out double bin);
        double sum = 0;
        for (int i = (int)Math.Ceiling(low / bin); i <= high / bin && i < s.Length; i++)
            sum += s[i];
        return sum;
    }

    /// <summary>300 から 3000 Hz での、指定した周波数とそれ以外の電力比(dB)。</summary>
    public static double SnrDb(ReadOnlySpan<float> x, double hz = 1000)
    {
        double tone = BandPower(x, hz - 8, hz + 8), all = BandPower(x, 300, 3000);
        return Db.FromPower(tone / Math.Max(all - tone, 1e-20));
    }

    public static double PeakHz(ReadOnlySpan<float> x, double low, double high)
    {
        var s = Spectrum(x, out double bin);
        int best = (int)(low / bin);
        for (int i = best; i <= high / bin; i++)
            if (s[i] > s[best])
                best = i;
        return best * bin;
    }

    /// <summary>ゲルツェル法による、短い区間の 1 周波数の振幅。</summary>
    public static double Amplitude(ReadOnlySpan<float> x, double hz)
    {
        double i = 0, q = 0;
        for (int n = 0; n < x.Length; n++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * hz * n / Fs);
            i += x[n] * cos;
            q += x[n] * sin;
        }
        return 2 * Math.Sqrt(i * i + q * q) / x.Length;
    }
}
