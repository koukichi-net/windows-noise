using static RadioNoise.Dsp.Tests.Signals;

namespace RadioNoise.Dsp.Tests;

/// <summary>送信の開始と終了、VOX(T8、T9)。</summary>
public class KeyingTests
{
    [Fact]
    public void T08_EndTone()
    {
        var processor = Create(Base with { Keying = KeyingMode.PttHold, EndTone = EndTone.Beep });
        processor.SetPttPressed(true);
        Run(processor, Silence(1));
        processor.SetPttPressed(false);
        int cut = -1, toneStart = -1, toneEnd = -1;
        var y = Run(processor, Silence(1), 1, n =>
        {
            if (processor.Keying.CarrierCut) cut = n;
            if (processor.Keying.State == TxState.EndTone)
            {
                if (toneStart < 0) toneStart = n;
                toneEnd = n;
            }
        });
        Assert.InRange((toneEnd - toneStart) / 48.0, 70, 90);
        Assert.True(cut > toneEnd);
        var tone = y.AsSpan(toneStart + 240, 70 * 48);
        Assert.InRange(PeakHz(tone.ToArray(), 300, 3000), 980, 1020);
        // 出力で 1 kHz が聞こえている長さ(2 ms ごとに判定)。
        int active = 0;
        for (int n = 0; n + 96 <= cut; n += 96)
            active += Amplitude(y.AsSpan(n, 96), 1000) > 0.15 ? 1 : 0;
        Assert.InRange(active * 2, 70, 90);
        Assert.True(RmsDb(y.AsSpan(cut + 480, 90 * 48)) > -30);
    }

    [Theory]
    [InlineData(StartTone.Beep, 80)]
    [InlineData(StartTone.Quindar, 250)]
    [InlineData(StartTone.DataBurst, 150)]
    public void StartToneDelaysVoice(StartTone tone, double ms)
    {
        var processor = Create(Base with { Keying = KeyingMode.PttHold, StartTone = tone });
        processor.SetPttPressed(true);
        int start = -1, talking = -1;
        Run(processor, Silence(1), 1, n =>
        {
            if (start < 0 && processor.Keying.State == TxState.StartTone) start = n;
            if (talking < 0 && processor.Keying.State == TxState.Talking) talking = n;
        });
        Assert.InRange((talking - start) / 48.0, ms - 2, ms + 2);
    }

    [Fact]
    public void T09_Vox()
    {
        var p = Base with { Keying = KeyingMode.Vox };
        double loud = Db.ToAmplitude(p.VoxThresholdDb + 10) * Math.Sqrt(2), quiet = Db.ToAmplitude(p.VoxThresholdDb - 10) * Math.Sqrt(2);

        var processor = Create(p);
        int started = -1, ended = -1;
        float[] input = [.. Silence(0.5), .. Tone(1000, loud, 1), .. Silence(1.5)];
        Run(processor, input, 1, n =>
        {
            var state = processor.Keying.State;
            if (started < 0 && state != TxState.Idle) started = n;
            if (ended < 0 && state == TxState.CarrierHold) ended = n;
        });
        Assert.InRange(started / 48.0, 500, 520);
        Assert.InRange(ended / 48.0 - 1500, p.VoxHoldMs - 20, p.VoxHoldMs + 20);

        processor = Create(p);
        bool transmitted = false;
        Run(processor, Tone(1000, quiet, 2), 48, _ => transmitted |= processor.Keying.State != TxState.Idle);
        Assert.False(transmitted);
    }

    [Fact]
    public void KeyingAgainDuringEndingReturnsToTalking()
    {
        var processor = Create(Base with { Keying = KeyingMode.PttHold, EndTone = EndTone.Quindar });
        processor.SetPttPressed(true);
        Run(processor, Silence(0.6));
        processor.SetPttPressed(false);
        Run(processor, Silence(0.05));
        Assert.Equal(TxState.EndTone, processor.Meters.TxState);
        processor.SetPttPressed(true);
        Run(processor, Silence(0.05));
        Assert.Equal(TxState.Talking, processor.Meters.TxState);
    }

    [Fact]
    public void ToggleFlipsOnEachPress()
    {
        var processor = Create(Base with { Keying = KeyingMode.PttToggle });
        void Tap()
        {
            processor.SetPttPressed(true);
            processor.SetPttPressed(false);
            Run(processor, Silence(0.3));
        }

        Tap();
        Assert.Equal(TxState.Talking, processor.Meters.TxState);
        Tap();
        Assert.Equal(TxState.Idle, processor.Meters.TxState);
    }

    [Fact]
    public void StopPlaysEndingThenFinishes()
    {
        var processor = Create(Base with { EndTone = EndTone.Beep });
        Run(processor, Silence(0.5));
        processor.RequestStop();
        bool sawTone = false;
        int finished = -1;
        Run(processor, Silence(1), 480, n =>
        {
            sawTone |= processor.Keying.State == TxState.EndTone;
            if (finished < 0 && processor.IsFinished) finished = n;
        });
        Assert.True(sawTone);
        Assert.InRange(finished / 48.0, 200, 400);
    }

    [Fact]
    public void TestTransmissionIsAudibleWithoutMicrophone()
    {
        var processor = Create(Base with { Keying = KeyingMode.PttHold, MicAgc = true });
        processor.StartTestTransmission(2);
        var y = Run(processor, Silence(4));
        Assert.True(RmsDb(y.Part(0.3, 1.9)) > -30);
        Assert.All(y.Part(3, 4).ToArray(), x => Assert.Equal(0, x));
    }
}
