using RadioNoise.Cli;
using static RadioNoise.Dsp.Tests.Signals;

namespace RadioNoise.Dsp.Tests;

/// <summary>クロックずれの補正(T24、T25)と WAV。</summary>
public class BufferTests
{
    [Theory]
    [InlineData(48024)]
    [InlineData(47976)]
    public void T24_ClockDrift(double actualOutputRate)
    {
        const int block = 480, target = 960;
        var buffer = new DriftCompensatingBuffer(Fs, Fs, target);
        var input = new float[block];
        var output = new float[block];
        double writeTime = 0, readTime = 0.003;
        double minimum = double.MaxValue, maximum = 0;
        while (readTime < 600)
        {
            if (writeTime <= readTime)
            {
                buffer.Write(input);
                writeTime += block / (double)Fs;
            }
            else
            {
                buffer.Read(output);
                readTime += block / actualOutputRate;
                if (readTime > 1)
                {
                    minimum = Math.Min(minimum, buffer.SmoothedLevel);
                    maximum = Math.Max(maximum, buffer.SmoothedLevel);
                }
            }
        }
        Assert.Equal(0, buffer.Underruns);
        Assert.Equal(0, buffer.Overruns);
        Assert.InRange(minimum, target * 0.5, target * 1.5);
        Assert.InRange(maximum, target * 0.5, target * 1.5);
    }

    [Fact]
    public void T25_ResamplerQuality()
    {
        var x = Tone(1000, 0.5, 3);
        var y = new float[RateConverter.MaxOutput(x.Length, 1.0005, 1)];
        int n = new RateConverter(1.0005, 1).Convert(x, y);
        // 比 1.0005 で読むので、周波数は 1000.5 Hz になる。最小二乗で正弦波を引き、残りを測る。
        var part = y.AsSpan(4800, Math.Min(n - 4800, 96000));
        double w = 2 * Math.PI * 1000.5 / Fs, ss = 0, cc = 0, sc = 0, ys = 0, yc = 0;
        for (int i = 0; i < part.Length; i++)
        {
            var (s, c) = Math.SinCos(w * i);
            ss += s * s; cc += c * c; sc += s * c; ys += part[i] * s; yc += part[i] * c;
        }
        double d = ss * cc - sc * sc, a = (ys * cc - yc * sc) / d, b = (yc * ss - ys * sc) / d, error = 0, signal = 0;
        for (int i = 0; i < part.Length; i++)
        {
            var (s, c) = Math.SinCos(w * i);
            double e = part[i] - a * s - b * c;
            error += e * e;
            signal += part[i] * part[i];
        }
        Assert.True(Db.FromPower(error / signal) <= -60, $"{Db.FromPower(error / signal):F1} dB");
    }

    [Fact]
    public void UnderrunAndOverrunAreCounted()
    {
        var buffer = new DriftCompensatingBuffer(Fs, Fs, 960);
        var block = new float[480];
        buffer.Read(block);
        Assert.Equal(0, buffer.Underruns);
        for (int i = 0; i < 3; i++) buffer.Write(block);
        for (int i = 0; i < 3; i++) buffer.Read(block);
        Assert.Equal(1, buffer.Underruns);
        for (int i = 0; i < 2; i++) buffer.Write(block);
        buffer.Read(block);
        for (int i = 0; i < 9; i++) buffer.Write(block);
        buffer.Read(block);
        Assert.Equal(1, buffer.Overruns);
        Assert.InRange(buffer.Count, 400, 500);
    }

    [Fact]
    public void TargetGrowsUntilLateBlocksNoLongerCauseGaps()
    {
        // 10 ms ごとの書き込みが、0.5 秒に 1 回 30 ms 遅れて、たまった分がまとめて届く。
        var buffer = new DriftCompensatingBuffer(Fs, Fs, 960, 1920);
        var block = new float[480];
        int pending = 0, late = 0;
        for (int i = 0; i < 6000; i++)
        {
            if (i == 3000)
                late = buffer.Underruns;
            pending++;
            if (i % 50 >= 3)
                for (; pending > 0; pending--)
                    buffer.Write(block);
            buffer.Read(block);
        }
        Assert.InRange(late, 1, 4);
        Assert.Equal(late, buffer.Underruns);
        Assert.InRange(buffer.Target, 961, 1920);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(96000)]
    [InlineData(16000)]
    public void RateConversionKeepsPitch(int rate)
    {
        var x = new float[rate * 2];
        for (int i = 0; i < x.Length; i++)
            x[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * i / rate));
        var y = new float[RateConverter.MaxOutput(x.Length, rate, Fs)];
        int n = new RateConverter(rate, Fs).Convert(x, y);
        Assert.InRange(n, Fs * 2 - 3, Fs * 2 + 2);
        Assert.InRange(PeakHz(y.AsSpan(0, n), 100, 20000), 999, 1001);
    }

    [Fact]
    public void RingBufferWraps()
    {
        var ring = new SpscRingBuffer(100);
        Assert.Equal(128, ring.Capacity);
        float next = 0, expected = 0;
        for (int round = 0; round < 50; round++)
        {
            var block = Enumerable.Range(0, 90).Select(_ => next++).ToArray();
            Assert.Equal(90, ring.Write(block));
            for (int i = 0; i < 90; i++)
            {
                Assert.True(ring.TryRead(out float x));
                Assert.Equal(expected++, x);
            }
        }
        Assert.False(ring.TryRead(out _));
        Assert.Equal(128, ring.Write(new float[200]));
    }

    [Fact]
    public void WavRoundTrip()
    {
        string path = Path.GetTempFileName();
        try
        {
            var x = Voice(0.5);
            WavFile.Write(path, x);
            var (y, rate) = WavFile.Read(path);
            Assert.Equal(Fs, rate);
            Assert.Equal(x.Length, y.Length);
            Assert.All(x.Zip(y), p => Assert.Equal(p.First, p.Second, 1e-4f));
            File.WriteAllText(path, "not a wav");
            Assert.Throws<InvalidDataException>(() => WavFile.Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
