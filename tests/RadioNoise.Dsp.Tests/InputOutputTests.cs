namespace RadioNoise.Dsp.Tests;

public class InputOutputTests
{
    [Theory]
    [InlineData(PcmFormat.Float32)]
    [InlineData(PcmFormat.Int16)]
    [InlineData(PcmFormat.Int24)]
    [InlineData(PcmFormat.Int32)]
    public void PcmRoundTrip(PcmFormat format)
    {
        float[] x = [0, 0.5f, -0.5f, 0.999f, -1, 0.001f, -0.001f];
        var bytes = new byte[x.Length * 2 * PcmConverter.BytesPerSample(format)];
        PcmConverter.FromMono(x, format, 2, 1, bytes);
        var y = new float[x.Length];
        PcmConverter.ToMono(bytes, format, 2, y);
        for (int i = 0; i < x.Length; i++)
            Assert.Equal(x[i], y[i], 1e-4f);
    }

    [Fact]
    public void HotkeysReportPressAndRelease()
    {
        var log = new List<(HotkeyAction, bool)>();
        var tracker = new HotkeyTracker((a, d) => log.Add((a, d)));
        tracker.SetBinding(HotkeyAction.Ptt, new() { VirtualKey = 0x56 });
        tracker.SetBinding(HotkeyAction.Engine, new() { VirtualKey = 0x52, Control = true });
        Assert.False(tracker.UsesMouse);
        tracker.SetBinding(HotkeyAction.Doubling, new() { MouseButton = 1 });
        Assert.True(tracker.UsesMouse);

        tracker.OnKey(0x56, true);
        tracker.OnKey(0x56, true); // 自動リピート
        tracker.OnKey(0xA0, true); // 余分な修飾キー
        tracker.OnKey(0x56, false);
        tracker.OnKey(0x52, true); // Ctrl なし
        tracker.OnKey(0x52, false);
        tracker.OnKey(0xA2, true);
        tracker.OnKey(0x52, true);
        tracker.OnKey(0xA2, false);
        tracker.OnMouse(1, true);
        tracker.OnMouse(2, true);
        tracker.OnMouse(1, false);

        Assert.Equal(
        [
            (HotkeyAction.Ptt, true), (HotkeyAction.Ptt, false),
            (HotkeyAction.Engine, true), (HotkeyAction.Engine, false),
            (HotkeyAction.Doubling, true), (HotkeyAction.Doubling, false),
        ], log);
    }

    [Fact]
    public void RebindingReleasesHeldKey()
    {
        var log = new List<(HotkeyAction, bool)>();
        var tracker = new HotkeyTracker((a, d) => log.Add((a, d)));
        tracker.SetBinding(HotkeyAction.Ptt, new() { VirtualKey = 0x56 });
        tracker.OnKey(0x56, true);
        tracker.SetBinding(HotkeyAction.Ptt, new() { VirtualKey = 0x42 });
        Assert.Equal([(HotkeyAction.Ptt, true), (HotkeyAction.Ptt, false)], log);
    }
}
