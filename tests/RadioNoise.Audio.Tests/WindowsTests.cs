using System.Diagnostics;
using RadioNoise.Dsp;
using Xunit.Abstractions;

namespace RadioNoise.Audio.Tests;

/// <summary>Windows の API を実際に呼ぶテスト。音声デバイスがなくても動く。</summary>
public class WindowsTests
{
    [Fact]
    public void DevicesCanBeListed()
    {
        using var devices = new AudioDevices();
        Assert.All(devices.Render().Concat(devices.Capture()), d => Assert.NotEmpty(d.Id));
    }

    [Fact]
    public async Task EngineWaitsWhenThereIsNoOutput()
    {
        using var devices = new AudioDevices();
        using var engine = new RadioEngine(devices);
        await engine.ConfigureAsync(new EngineConfig("missing", "missing", null, false, false));
        await engine.StartAsync();
        Assert.Equal(EngineState.WaitingForDevice, engine.Status.State);
        Assert.Equal(EngineError.NoInput, engine.Status.Error);
        await engine.StopAsync();
        Assert.Equal(EngineState.Stopped, engine.Status.State);
    }

    [Fact]
    public void HotkeyListenerStartsAndStops()
    {
        using var listener = new HotkeyListener((_, _) => { });
        listener.SetBindings([(HotkeyAction.Ptt, new() { VirtualKey = 0x56 }), (HotkeyAction.Doubling, new() { MouseButton = 1 })]);
        listener.SetBindings([(HotkeyAction.Doubling, new())]);
        Thread.Sleep(100);
    }

    [Fact]
    public void TrayIconStartsAndStops()
    {
        using var tray = new TrayIcon("missing.ico", "test", () => { }, () => []);
        tray.Update("missing2.ico", "test 2");
        Thread.Sleep(100);
    }
}

/// <summary>
/// VB-CABLE を通した往復のテスト。加工後の音を CABLE Input へ書き、CABLE Output から読む。
/// VB-CABLE が入っていない環境では何もしない。RADIONOISE_REQUIRE_CABLE を設定すると、ないときに失敗させる。
/// </summary>
public class CableTests(ITestOutputHelper log)
{
    private const int Rate = 48000;

    [Fact]
    public async Task ProcessedVoiceComesOutOfTheCable()
    {
        using var devices = new AudioDevices();
        var output = devices.FindVirtualCable();
        var input = devices.Capture().FirstOrDefault(d => d.Name.Contains("CABLE Output"));
        if (output is null || input is null)
        {
            Assert.True(Environment.GetEnvironmentVariable("RADIONOISE_REQUIRE_CABLE") is null, "VB-CABLE が見つかりません。");
            log.WriteLine("VB-CABLE がないので省略しました。");
            return;
        }

        using var engine = new RadioEngine(devices);
        engine.Processor.SetParameters(RadioParameters.Default with { Keying = KeyingMode.PttHold, EndTone = EndTone.Beep });
        // ケーブルの出口をマイクとしても使う。テスト送信中はマイクの音を使わないので、音は回り込まない。
        await engine.ConfigureAsync(new EngineConfig(input.Id, output.Id, null, false, false));

        var recorded = new List<float>();
        using var recorder = new CaptureStream(devices, input.Id, false, false, x =>
        {
            lock (recorded)
                recorded.AddRange(x);
        });
        recorder.Start();
        await engine.StartAsync();
        Assert.True(engine.Status.State == EngineState.Running, engine.Status.ToString());

        await Task.Delay(1000);
        int underruns = engine.Underruns, overruns = engine.Overruns;
        int before;
        lock (recorded)
            before = recorded.Count;
        var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        engine.Processor.StartTestTransmission(5);
        await Task.Delay(7000);
        process.Refresh();
        log.WriteLine($"CPU {(process.TotalProcessorTime - cpu) / watch.Elapsed * 100:F2} % (1 コア比)、処理 {engine.Processor.Meters.LoadPercent:F2} %");
        log.WriteLine($"遅延 {engine.LatencyMs:F1} ms、空 {engine.Underruns - underruns}、溢れ {engine.Overruns - overruns}");
        double latency = engine.LatencyMs;
        int gaps = engine.Underruns - underruns + engine.Overruns - overruns;
        await engine.StopAsync();
        recorder.Stop();

        float[] x = [.. recorded.Skip(before)];
        double Rms(double from, double to) =>
            20 * Math.Log10(Math.Sqrt(x[(int)(from * Rate)..(int)(to * Rate)].Average(v => (double)v * v)) + 1e-9);
        log.WriteLine($"送信中 {Rms(0.5, 4.5):F1} dBFS、終了後 {Rms(6, 6.5):F1} dBFS");
        Assert.True(Rms(0.5, 4.5) > -35);
        Assert.True(Rms(6, 6.5) < -70);
        Assert.InRange(latency, 1, 80);
        Assert.InRange(gaps, 0, 5);
    }
}
