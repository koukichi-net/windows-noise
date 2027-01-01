using static RadioNoise.Dsp.Tests.Signals;

namespace RadioNoise.Dsp.Tests;

/// <summary>追加の工夫(T28 から T32)。</summary>
public class SituationTests
{
    [Fact]
    public void T28_Scenario()
    {
        var p = Base.WithCnr(35);
        var processor = Create(p);
        Run(processor, Silence(0.5));
        processor.StartScenario(ScenarioId.Tunnel);
        double CnrAfter(double seconds)
        {
            Run(processor, Silence(seconds));
            return processor.Meters.InstantCnrDb;
        }

        Assert.InRange(CnrAfter(0.75), 35 - 13.5 - 2, 35 - 13.5 + 2);
        Assert.InRange(CnrAfter(0.85), 6, 10);
        Assert.Equal((int)ScenarioId.Tunnel, processor.Meters.Scenario);
        Assert.InRange(CnrAfter(7.8), 6, 10);
        Assert.InRange(CnrAfter(1.7), 33, 37);
        CnrAfter(1.2);
        Assert.Equal(-1, processor.Meters.Scenario);
    }

    [Fact]
    public void ScenarioOverridesSpeedAndReturns()
    {
        var processor = Create(Base);
        processor.StartScenario(ScenarioId.UrbanCanyon);
        Run(processor, Silence(2));
        Assert.Equal(22.5, processor.Situation.DopplerHz, 3);
        Assert.Equal(8, processor.Situation.ShadowSigmaDb, 3);
        processor.StopScenario();
        Run(processor, Silence(0.5));
        Assert.InRange(processor.Situation.DopplerHz, 9, 14);
        Run(processor, Silence(1));
        Assert.Equal(0, processor.Situation.DopplerHz);
        Assert.Equal(0, processor.Situation.GainDb);
    }

    [Fact]
    public void ScenarioClockRunsOnlyOnAirByDefault()
    {
        foreach (bool always in new[] { false, true })
        {
            var processor = Create(Base with { Keying = KeyingMode.PttHold, ScenarioClockAlways = always });
            processor.StartScenario(ScenarioId.MovingAway);
            Run(processor, Silence(9));
            Assert.Equal(always ? 0.1 : 0, processor.Situation.ScenarioProgress, 2);
        }
    }

    [Fact]
    public void T29_RandomEvents()
    {
        // 発生の時刻だけを見るので、音声の計算を通さずに制御部分を 10 分進める。
        static List<(int, RandomEvent)> Simulate(ulong seed, bool onAir)
        {
            var director = new SituationDirector(new Rng(seed));
            director.Apply(Base with { EventFrequency = EventFrequency.Frequent });
            var events = new List<(int, RandomEvent)>();
            for (int i = 0; i < 600 * 1500; i++)
            {
                director.Step(1 / 1500.0, onAir, 1);
                if (director.Triggered is { } e)
                    events.Add((i, e));
            }
            return events;
        }

        foreach (ulong seed in new ulong[] { 1, 2, 3 })
            Assert.InRange(Simulate(seed, true).Count, 25, 55);
        Assert.Empty(Simulate(1, false));
        Assert.Equal(Simulate(7, true), Simulate(7, true));
        Assert.Equal(5, Simulate(1, true).Select(e => e.Item2).Distinct().Count());
    }

    [Fact]
    public void EventsReachTheAudio()
    {
        var p = Base with { EventFrequency = EventFrequency.Frequent, EventBreakIn = false, EventBeat = false };
        var processor = Create(p);
        Run(processor, Silence(60));
        Assert.True(processor.Situation.EventCount > 0);
        Assert.NotEqual(Run(Base, Silence(60)), Run(p, Silence(60)));
    }

    [Fact]
    public void T30_Timeout()
    {
        var processor = Create(Base with { TimeoutEnabled = true, TimeoutSeconds = 30 });
        int timeout = -1, cut = -1, restarts = 0;
        var y = Run(processor, Silence(34), 48, n =>
        {
            var state = processor.Keying.State;
            if (timeout < 0 && state == TxState.TimeoutTone) timeout = n;
            if (timeout >= 0 && cut < 0 && state == TxState.Idle) cut = n;
            if (cut >= 0 && state != TxState.Idle) restarts++;
        });
        Assert.InRange(timeout / (double)Fs, 29.95, 30.05);
        Assert.True(Amplitude(y.Part(30.05, 30.25), 600) > 0.15);
        Assert.InRange((cut - timeout) / 48.0, 300, 360);
        Assert.True(RmsDb(y.AsSpan(cut + 480, 80 * 48)) > -30);
        Assert.Equal(0, restarts);
        // 予告音は 60 ms が 2 回、間は無音。
        Assert.True(Amplitude(y.Part(20.01, 20.05), 1400) > 0.15);
        Assert.True(Amplitude(y.Part(20.07, 20.11), 1400) < 0.05);
        Assert.True(Amplitude(y.Part(20.13, 20.17), 1400) > 0.15);
    }

    [Fact]
    public void TimeoutUnlocksAfterReleaseAndPenalty()
    {
        var processor = Create(Base with { Keying = KeyingMode.PttHold, TimeoutEnabled = true, TimeoutSeconds = 30, TimeoutPenaltySeconds = 2 });
        processor.SetPttPressed(true);
        Run(processor, Silence(32));
        Assert.True(processor.Meters.TimedOut);
        processor.SetPttPressed(false);
        Run(processor, Silence(0.1));
        processor.SetPttPressed(true);
        Run(processor, Silence(1));
        Assert.Equal(TxState.Idle, processor.Meters.TxState);
        Run(processor, Silence(1.2));
        Assert.Equal(TxState.Talking, processor.Meters.TxState);
    }

    [Fact]
    public void T31_Battery()
    {
        var processor = Create(Base.WithCnr(38));
        Run(processor, Silence(4));
        double normal = processor.Meters.InstantCnrDb, previous = double.MaxValue;
        processor.SetBatteryLow(true);
        int cut = -1;
        bool monotonic = true;
        var y = Run(processor, Silence(56), 480, n =>
        {
            if (processor.Keying.State == TxState.Idle)
            {
                if (cut < 0) cut = n;
                return;
            }
            double cnr = processor.Meters.InstantCnrDb;
            monotonic &= cnr <= previous + 0.01;
            previous = cnr;
        });
        Assert.True(monotonic);
        Assert.InRange(cut / (double)Fs, 45, 55);
        Assert.Equal(0, processor.Meters.Battery);

        // b が 0.3 を下回る 35 秒から、8 秒ごとに警告音。
        foreach (double t in new[] { 35.0, 43.0 })
        {
            double best = 0, before = 0;
            for (double u = t - 0.05; u < t + 0.1; u += 0.01)
                best = Math.Max(best, Amplitude(y.Part(u, u + 0.03), 1800));
            for (double u = t - 1; u < t - 0.5; u += 0.01)
                before = Math.Max(before, Amplitude(y.Part(u, u + 0.03), 1800));
            Assert.True(best > 0.1 && best > before * 3, $"{t} s: {best:F3} / {before:F3}");
        }

        processor.SetBatteryLow(false);
        Run(processor, Silence(0.5));
        Assert.Equal(TxState.Talking, processor.Meters.TxState);
        Assert.InRange(processor.Meters.InstantCnrDb, normal - 0.5, normal + 0.5);
    }

    [Fact]
    public void T32_DoublingInFm()
    {
        var processor = Create(Base);
        Run(processor, Tone(1000, 0.6, 1));
        processor.SetDoublingPressed(true);
        var during = Run(processor, Tone(1000, 0.6, 2));
        processor.SetDoublingPressed(false);
        var after = Run(processor, Tone(1000, 0.6, 3));
        Assert.True(SnrDb(during.Part(0.3, 2)) < 10);
        Assert.True(SnrDb(after.Part(0.05, 2.9)) >= 38);
    }

    [Fact]
    public void T32_DoublingInAm()
    {
        var processor = Create(Base with { Mode = RadioMode.Am });
        processor.SetDoublingPressed(true);
        var y = Run(processor, Silence(4));
        double offset = Math.Abs(processor.Channel.DoublingInterferer.OffsetHz);
        Assert.InRange(offset, 300, 1500);
        Assert.InRange(PeakHz(y.Part(1, 4), 280, 2000), offset - 10, offset + 10);
    }

    [Fact]
    public void DoublingAloneOpensSquelch()
    {
        var processor = Create(Base with { Keying = KeyingMode.PttHold });
        processor.TriggerDoubling();
        var y = Run(processor, Silence(4));
        Assert.Contains(y.Part(0, 1.5).ToArray(), x => x != 0);
        Assert.All(y.Part(2.5, 4).ToArray(), x => Assert.Equal(0, x));
    }
}
