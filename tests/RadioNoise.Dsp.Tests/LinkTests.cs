using static RadioNoise.Dsp.Tests.Signals;

namespace RadioNoise.Dsp.Tests;

/// <summary>FM のリンク、スケルチ、フェージング、混信(T1 から T17)。</summary>
public class LinkTests
{
    private static float[] FmTone(double cnr, double seconds = 4) =>
        Run(Base.WithCnr(cnr) with { SquelchOpen = true }, Tone(1000, 0.6, seconds));

    [Fact]
    public void T01_SnrAtHighCnr() => Assert.InRange(SnrDb(FmTone(30).Part(1, 4)), 38, 80);

    [Fact]
    public void T02_SnrFollowsCnr() => Assert.InRange(SnrDb(FmTone(20).Part(1, 4)), 28, 40);

    [Fact]
    public void T03_ThresholdEffect()
    {
        Assert.InRange(SnrDb(FmTone(6).Part(1, 4)), 5, 20);
        Assert.InRange(SnrDb(FmTone(0).Part(1, 4)), -40, 3);
    }

    [Theory]
    [InlineData(15, 0, 0)]
    [InlineData(20, 0, 0)]
    [InlineData(6, 500, int.MaxValue)]
    public void T04_Clicks(double cnr, int min, int max)
    {
        var processor = Create(Base.WithCnr(cnr));
        var input = Tone(1000, 0.6, 10.5);
        int clicks = 0;
        double previous = 0;
        Run(processor, input, 1, n =>
        {
            double d = processor.Receiver.Detected;
            if (n > Fs / 2 && previous <= 2 && d > 2)
                clicks++;
            previous = d;
        });
        Assert.InRange(clicks, min, max);
    }

    [Fact]
    public void T05_Quieting()
    {
        var quiet = Run(Base.WithCnr(30) with { SquelchOpen = true }, Silence(2));
        var noise = Run(Base with { Keying = KeyingMode.PttHold, SquelchOpen = true }, Silence(2));
        Assert.True(RmsDb(noise.Part(1, 2)) - RmsDb(quiet.Part(1, 2)) >= 30);
    }

    [Theory]
    [InlineData(RadioMode.FmWide)]
    [InlineData(RadioMode.FmNarrow)]
    public void T06_Squelch(RadioMode mode)
    {
        float OpenRatio(double cnr)
        {
            var processor = Create(Base.WithCnr(cnr) with { Mode = mode });
            int open = 0, total = 0;
            Run(processor, Silence(4), 48, n =>
            {
                if (n <= Fs)
                    return;
                total++;
                open += processor.Receiver.SquelchOpen ? 1 : 0;
            });
            return open / (float)total;
        }

        Assert.Equal(1, OpenRatio(12));
        Assert.Equal(1, OpenRatio(30));
        Assert.Equal(0, OpenRatio(2));
        Assert.Equal(0, OpenRatio(-2));
        Assert.All(Run(Base.WithCnr(2) with { Mode = mode }, Silence(2)), x => Assert.Equal(0, x));
        Assert.All(Run(Base with { Mode = mode, Keying = KeyingMode.PttHold }, Silence(1)), x => Assert.Equal(0, x));
    }

    /// <summary>大きな声で変調しても、スケルチがノイズと間違えて閉じないこと。</summary>
    [Theory]
    [InlineData(RadioMode.FmWide)]
    [InlineData(RadioMode.FmNarrow)]
    public void SquelchStaysOpenWithLoudVoice(RadioMode mode)
    {
        var processor = Create(Base.WithCnr(30) with { Mode = mode, MicAgc = true, MicTone = true, ModulationDepthDb = 8 });
        int closed = 0;
        Run(processor, Voice(10), 48, n => closed += n > Fs && !processor.Receiver.SquelchOpen ? 1 : 0);
        Assert.Equal(0, closed);
    }

    [Theory]
    [InlineData(RadioMode.FmWide)]
    [InlineData(RadioMode.FmNarrow)]
    public void T07_SquelchTail(RadioMode mode)
    {
        foreach (var tail in new[] { SquelchTail.Standard, SquelchTail.None })
        {
            var processor = Create(Base with { Mode = mode, Keying = KeyingMode.PttHold, SquelchTail = tail });
            processor.SetPttPressed(true);
            Run(processor, Silence(1));
            processor.SetPttPressed(false);
            int cut = -1;
            var y = Run(processor, Silence(1), 1, n => cut = processor.Keying.CarrierCut ? n : cut);
            Assert.True(cut > 0);
            if (tail == SquelchTail.None)
            {
                Assert.All(y[(cut + Fs * 5 / 1000)..], x => Assert.Equal(0, x));
                continue;
            }
            int last = Array.FindLastIndex(y, x => x != 0);
            Assert.InRange((last - cut) * 1000.0 / Fs, 105, 135);
            // 5 ms ごとの実効値が、テールの間ずっと保たれる。
            for (int n = cut + 5 * 48; n + 480 <= cut + 105 * 48; n += 480)
                Assert.True(RmsDb(y.AsSpan(n, 480)) >= -30, $"{(n - cut) / 48} ms");
        }
    }

    [Fact]
    public void T10_TransmitAudioBand()
    {
        double Response(double hz)
        {
            var processor = Create(Base);
            double i = 0, q = 0;
            var input = Tone(hz, 0.05, 1);
            Run(processor, input, 1, n =>
            {
                if (n <= Fs / 2)
                    return;
                var (sin, cos) = Math.SinCos(2 * Math.PI * hz * n / Fs);
                i += processor.Transmitter.ModulatorInput * cos;
                q += processor.Transmitter.ModulatorInput * sin;
            });
            return Db.FromPower(i * i + q * q);
        }

        double reference = Response(1000);
        Assert.True(Response(100) - reference <= -20);
        Assert.True(Response(5000) - reference <= -10);
        Assert.True(Response(8000) - reference <= -30);
    }

    [Fact]
    public void T11_OverallResponse()
    {
        double Response(double hz) =>
            Db.FromAmplitude(Amplitude(Run(Base.WithCnr(40), Tone(hz, 0.2, 2)).Part(1, 2), hz));

        double reference = Response(1000);
        foreach (double hz in new double[] { 500, 700, 1500, 2000 })
            Assert.InRange(Response(hz) - reference, -3, 3);
        Assert.True(Response(2500) - reference >= -6);
    }

    [Fact]
    public void T12_LimiterBoundsModulatorInput()
    {
        var p = Base with { InputGainDb = 20, ModulationDepthDb = 12, Ctcss = true, Alternator = true, AlternatorLevelDb = -15 };
        var processor = Create(p);
        double peak = 0;
        Run(processor, Voice(2), 1, _ => peak = Math.Max(peak, Math.Abs(processor.Transmitter.ModulatorInput)));
        Assert.InRange(peak, 0.8, 1.0);
    }

    [Fact]
    public void T13_RayleighStatistics()
    {
        const double doppler = 20;
        // 1 回の 60 秒は正弦波の配置の偏りを受けるので、複数の seed で平均を見る。
        double below = 0, crossings = 0;
        const int seeds = 8;
        for (ulong seed = 1; seed <= seeds; seed++)
        {
            var rng = new Rng(seed);
            var situation = new SituationDirector(rng);
            var p = Base with { DopplerHz = doppler, LineOfSight = 0 };
            situation.Apply(p);
            var fading = new Fading(rng);
            fading.Apply(p);
            const double dt = 32.0 / Fs;
            int steps = (int)(60 / dt);
            var power = new double[steps];
            for (int i = 0; i < 60; i++)
                fading.Step(dt, situation);
            for (int i = 0; i < steps; i++)
            {
                var g = fading.Step(dt, situation);
                power[i] = g.I * g.I + g.Q * g.Q;
            }
            double level = power.Average() * 0.1;
            below += power.Count(x => x < level) / (double)steps;
            for (int i = 1; i < steps; i++)
                crossings += power[i - 1] < level && power[i] >= level ? 1 / 60.0 : 0;
        }
        Assert.InRange(below / seeds * 100, 7, 12);
        Assert.InRange(crossings / seeds, 0.717 * doppler * 0.75, 0.717 * doppler * 1.25);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(-10)]
    public void T14_CaptureEffect(double du)
    {
        var processor = Create(Base with
        {
            SquelchOpen = true,
            Interferer1 = new() { Kind = InterfererKind.VoiceFm, DesiredToUndesiredDb = du },
        });
        processor.Channel.Interferer1.TestToneHz = 1700;
        var y = Run(processor, Tone(1000, 0.6, 4));
        double difference = Db.FromAmplitude(Amplitude(y.Part(1, 4), 1000)) - Db.FromAmplitude(Amplitude(y.Part(1, 4), 1700));
        Assert.True(du > 0 ? difference >= 15 : difference <= -15, $"{difference:F1} dB");
    }

    [Fact]
    public void T15_AmHeterodyne()
    {
        var y = Run(Base with
        {
            Mode = RadioMode.Am,
            Interferer1 = new() { Kind = InterfererKind.Carrier, DesiredToUndesiredDb = 10, OffsetHz = 1200 },
        }, Silence(3));
        Assert.InRange(PeakHz(y.Part(1, 3), 300, 3000), 1180, 1220);
    }

    [Fact]
    public void T16_SsbTuningOffset()
    {
        // 受信周波数が +100 Hz ずれると、復調した音は 100 Hz 低くなる。
        var y = Run(Base with { Mode = RadioMode.Ssb, TuningOffsetHz = 100, SquelchOpen = true }, Tone(1000, 0.6, 3));
        Assert.InRange(PeakHz(y.Part(1, 3), 300, 3000), 895, 905);
    }

    [Fact]
    public void T17_IgnitionPeriod()
    {
        var y = Run(Base with
        {
            Mode = RadioMode.Am, Keying = KeyingMode.PttHold, SquelchOpen = true,
            IgnitionDb = 40, IgnitionRpm = 2400, IgnitionCylinders = 4,
        }, Silence(6));
        var envelope = y.Part(1, 6).ToArray().Select(v => v * v).ToArray();
        float mean = envelope.Average();
        Assert.InRange(PeakHz(envelope.Select(v => v - mean).ToArray(), 30, 120), 76, 84);
    }

    [Theory]
    [InlineData(RadioMode.Am)]
    [InlineData(RadioMode.Ssb)]
    public void AmplitudeModesCarryVoice(RadioMode mode)
    {
        var y = Run(Base.WithCnr(40) with { Mode = mode }, Tone(1000, 0.6, 3));
        Assert.True(SnrDb(y.Part(1, 3)) > 25);
        Assert.InRange(RmsDb(y.Part(1, 3)), -20, -2);
    }

    [Theory]
    [InlineData(RadioMode.Am)]
    [InlineData(RadioMode.Ssb)]
    public void CarrierSquelchHasTail(RadioMode mode)
    {
        var processor = Create(Base with { Mode = mode, Keying = KeyingMode.PttHold });
        processor.SetPttPressed(true);
        Run(processor, Tone(1000, 0.5, 1));
        Assert.True(processor.Meters.SquelchOpen);
        processor.SetPttPressed(false);
        int cut = -1;
        var y = Run(processor, Silence(1), 1, n => cut = processor.Keying.CarrierCut ? n : cut);
        int last = Array.FindLastIndex(y, x => x != 0);
        Assert.InRange((last - cut) / 48.0, 105, 135);
        Assert.True(RmsDb(y.AsSpan(cut + 20 * 48, 80 * 48)) > -40);
    }
}
