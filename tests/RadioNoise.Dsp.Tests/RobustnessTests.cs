using System.Diagnostics;
using static RadioNoise.Dsp.Tests.Signals;

namespace RadioNoise.Dsp.Tests;

/// <summary>決定性、メモリ確保、安全性、速度(T18 から T22、T26、T27、T33)。</summary>
[Collection("Timing")]
public class RobustnessTests
{
    private static readonly RadioParameters Everything = Base with
    {
        Mode = RadioMode.Am, Keying = KeyingMode.Vox, MicAgc = true, MicTone = true, SpeakerTone = true,
        DopplerHz = 10, ShadowSigmaDb = 3, QsbDepthDb = 6, MultipathLevel = 0.5,
        IgnitionDb = 20, PowerLineDb = 15, StaticRate = 1, ContactRate = 1, EndTone = EndTone.TwoToneDown,
        EventFrequency = EventFrequency.Frequent, TimeoutEnabled = true, DryMixPercent = 10,
        Interferer1 = new() { Kind = InterfererKind.VoiceFm, Intermittent = true, IndependentFading = true },
        Interferer2 = new() { Kind = InterfererKind.SweepingCarrier, DesiredToUndesiredDb = 20 },
    };

    [Fact]
    public void T18_DeterministicForAnyBlockSize()
    {
        float[] input = [.. Voice(3), .. Silence(1.5), .. Voice(1)];
        foreach (var p in new[] { Everything, Everything with { Mode = RadioMode.FmNarrow }, Base with { Keying = KeyingMode.Vox } })
        {
            var expected = Run(Create(p), input, 480);
            Assert.Contains(expected, x => x != 0);
            Assert.Equal(expected, Run(Create(p), input, 64));
            Assert.Equal(expected, Run(Create(p), input, 1024));

            var processor = Create(p);
            var actual = new float[input.Length];
            var sizes = new Random(5);
            for (int n = 0; n < input.Length;)
            {
                int length = Math.Min(sizes.Next(1, 2000), input.Length - n);
                processor.Process(input.AsSpan(n, length), actual.AsSpan(n, length));
                n += length;
            }
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void T19_NoAllocation()
    {
        foreach (var mode in Enum.GetValues<RadioMode>())
        {
            var processor = Create(Everything with { Mode = mode });
            processor.SetPhraseBank(PhraseTests.ToneBank(5, 0.1));
            var voice = Voice(1);
            var output = new float[480];
            void Process(int count)
            {
                for (int i = 0; i < count; i++)
                    processor.Process(voice.AsSpan(i % 100 * 480, 480), output);
            }

            Process(300);
            processor.StartScenario(ScenarioId.UrbanCanyon);
            processor.SetBatteryLow(true);
            processor.TriggerDoubling();
            processor.SetParameters(Everything with { Mode = mode, Signal = 30 });
            long before = GC.GetAllocatedBytesForCurrentThread();
            Process(1000);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    private static double Seconds(RadioParameters p, float[] input, int repeats = 3)
    {
        // ほかの処理に邪魔された回を除くため、最も速い回を採る。
        double best = double.MaxValue;
        var output = new float[480];
        for (int r = 0; r < repeats; r++)
        {
            var processor = Create(p);
            long start = Stopwatch.GetTimestamp();
            for (int n = 0; n + 480 <= input.Length; n += 480)
                processor.Process(input.AsSpan(n, 480), output);
            best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalSeconds);
        }
        return best;
    }

    [Fact]
    public void T20_Speed()
    {
        var input = Voice(60);
        Assert.InRange(Seconds(Base with { MicAgc = true, MicTone = true, SpeakerTone = true }, input), 0, 1.2);
    }

    [Fact]
    public void T26_IdleIsCheap()
    {
        var p = Base with { Keying = KeyingMode.Vox };
        double talking = Seconds(p with { Keying = KeyingMode.Always }, Silence(60)), idle = Seconds(p, Silence(60));
        Assert.True(idle <= talking / 5, $"{idle:F3} / {talking:F3}");
        Assert.All(Run(p, Silence(5)), x => Assert.Equal(0, x));
    }

    [Fact]
    public void T33_IdleFeaturesAreFree()
    {
        // 送信は 10 秒なので、タイムアウトは起こらない。イベントは種類をすべてオフにして発生だけ止める。
        var p = Base with { MicAgc = true };
        var with = p with
        {
            TimeoutEnabled = true, EventFrequency = EventFrequency.Frequent,
            EventDropout = false, EventLightning = false, EventBreakIn = false, EventBeat = false, EventContact = false,
        };
        var input = Voice(10);
        double a = double.MaxValue, b = double.MaxValue;
        for (int i = 0; i < 12 && (i < 4 || b > a * 1.05); i++)
        {
            a = Math.Min(a, Seconds(p, input, 1));
            b = Math.Min(b, Seconds(with, input, 1));
        }
        Assert.True(b <= a * 1.05, $"{b:F4} / {a:F4}");
    }

    [Fact]
    public void T21_AlwaysFiniteAndBounded()
    {
        var random = new Random(1);
        var loud = new float[Fs * 2];
        for (int i = 0; i < loud.Length; i++)
            loud[i] = (float)(random.NextDouble() * 2 - 1);
        var broken = (float[])loud.Clone();
        for (int i = 0; i < broken.Length; i += 777)
            broken[i] = (i % 3) switch { 0 => float.NaN, 1 => float.PositiveInfinity, _ => float.MinValue };

        foreach (var preset in Preset.BuiltIn)
        {
            foreach (var keying in new[] { KeyingMode.Vox, KeyingMode.Always })
            {
                var p = preset.Parameters with { Keying = keying, OutputGainDb = 12, InputGainDb = 20 };
                foreach (var input in new[] { Silence(2), loud, broken })
                    Assert.All(Run(p, input), x => Assert.True(float.IsFinite(x) && Math.Abs(x) <= 1));
            }
        }
    }

    private static double LargestStep(ReadOnlySpan<float> x)
    {
        double largest = 0;
        for (int i = 1; i < x.Length; i++)
            largest = Math.Max(largest, Math.Abs(x[i] - x[i - 1]));
        return largest;
    }

    [Fact]
    public void T22_ParameterChangeIsSmooth()
    {
        var processor = Create(Base.WithCnr(40) with { Signal = 90 });
        Run(processor, Silence(0.5));
        processor.SetParameters(Base with { Signal = 20 });
        Assert.True(LargestStep(Run(processor, Silence(0.5))) <= 0.5);
    }

    [Fact]
    public void ModeChangeIsSmooth()
    {
        var processor = Create(Base with { Signal = 100 });
        foreach (var mode in new[] { RadioMode.Am, RadioMode.Ssb, RadioMode.FmNarrow, RadioMode.FmWide })
        {
            processor.SetParameters(Base with { Mode = mode, Signal = 100 });
            var y = Run(processor, Tone(700, 0.3, 1));
            Assert.True(LargestStep(y) <= 0.3);
            Assert.True(RmsDb(y.Part(0.5, 1)) > -30);
        }
    }

    [Fact]
    public void T27_ResumeAfterIdle()
    {
        var processor = Create(Base with { Keying = KeyingMode.PttHold });
        Run(processor, Silence(3));
        processor.SetPttPressed(true);
        var y = Run(processor, Tone(1000, 0.6, 4));
        Assert.True(SnrDb(y.Part(1, 4)) >= 38);
        Assert.True(LargestStep(y) <= 0.5);
    }
}

[CollectionDefinition("Timing", DisableParallelization = true)]
public class TimingCollection;
