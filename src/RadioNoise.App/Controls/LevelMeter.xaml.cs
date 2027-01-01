using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace RadioNoise.App.Controls;

/// <summary>横棒のメーター。値は 0 から 1。見た目が変わらない更新はしない。</summary>
public sealed partial class LevelMeter : UserControl
{
    private const double Resolution = 0.004;
    private double _value, _peak = -1, _threshold = -1;

    public LevelMeter() => InitializeComponent();

    public double Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(value - _value) < Resolution && value != 0)
                return;
            if (value == _value)
                return;
            _value = value;
            FillScale.ScaleX = value;
        }
    }

    public double Peak
    {
        get => _peak;
        set => SetMark(ref _peak, value, PeakMark, PeakOffset);
    }

    /// <summary>目印の位置。負の値なら表示しない。</summary>
    public double Threshold
    {
        get => _threshold;
        set => SetMark(ref _threshold, value, ThresholdMark, ThresholdOffset);
    }

    private void SetMark(ref double field, double value, Rectangle mark, TranslateTransform offset)
    {
        value = Math.Min(value, 1);
        if (Math.Abs(value - field) < Resolution)
            return;
        field = value;
        var visibility = value > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (mark.Visibility != visibility)
            mark.Visibility = visibility;
        offset.X = Math.Max(0, value) * Math.Max(0, Track.ActualWidth - mark.Width);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        PeakOffset.X = Math.Max(0, _peak) * Math.Max(0, e.NewSize.Width - PeakMark.Width);
        ThresholdOffset.X = Math.Max(0, _threshold) * Math.Max(0, e.NewSize.Width - ThresholdMark.Width);
    }
}
