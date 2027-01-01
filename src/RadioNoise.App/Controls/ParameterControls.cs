using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RadioNoise.App.Services;
using RadioNoise.Dsp;

namespace RadioNoise.App.Controls;

/// <summary>パラメーター 1 つの入力欄。<see cref="Key"/> で対象を選ぶ。</summary>
public abstract partial class ParameterControl : UserControl
{
    private bool _built;

    protected ParameterControl()
    {
        IsTabStop = false;
        Loaded += (_, _) =>
        {
            if (!_built)
            {
                _built = true;
                Build();
            }
            App.Model.Changed += Refresh;
            Refresh();
        };
        Unloaded += (_, _) => App.Model.Changed -= Refresh;
    }

    public string Key { get; set; } = "";

    /// <summary>設定の値を画面に写している間は true。画面の変更を設定へ書き戻さない。</summary>
    protected bool IsRefreshing { get; private set; }

    protected abstract void Build();

    protected abstract void Show(RadioParameters p);

    private void Refresh()
    {
        IsRefreshing = true;
        Show(App.Model.Parameters);
        IsRefreshing = false;
    }
}

/// <summary>数値のスライダー。ダブルクリックか右クリックのメニューで既定値に戻る。</summary>
public sealed partial class ParameterSlider : ParameterControl
{
    private readonly TextBlock _value = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Slider _slider = new();
    private NumericParameter _parameter = null!;
    private string _format = "0";

    protected override void Build()
    {
        _parameter = Key switch
        {
            "Speed" => SimpleControls.Speed,
            "Interference" => SimpleControls.Interference,
            _ => ParameterCatalog.Get(Key),
        };
        _format = _parameter.Step switch { < 0.1 => "0.00", < 1 => "0.0", _ => "0" };
        string name = Loc.Parameter(Key);

        _slider.Minimum = _parameter.Min;
        _slider.Maximum = _parameter.Max;
        _slider.StepFrequency = _parameter.Step;
        _slider.SmallChange = _parameter.Step;
        _slider.LargeChange = _parameter.Step * 10;
        _slider.IsThumbToolTipEnabled = false;
        AutomationProperties.SetName(_slider, name);
        _slider.ValueChanged += (_, e) =>
        {
            if (!IsRefreshing)
                App.Model.UpdateParameters(p => _parameter.Set(p, e.NewValue));
        };
        _slider.AddHandler(DoubleTappedEvent, new DoubleTappedEventHandler((_, _) => Reset()), handledEventsToo: true);
        var reset = new MenuFlyoutItem { Text = Loc.Get("Common_Reset") };
        reset.Click += (_, _) => Reset();
        _slider.ContextFlyout = new MenuFlyout { Items = { reset } };

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(_value, 1);
        header.Children.Add(_value);
        Content = new StackPanel { Children = { header, _slider } };
    }

    private void Reset() => App.Model.UpdateParameters(p => _parameter.Set(p, _parameter.Get(RadioParameters.Default)));

    protected override void Show(RadioParameters p)
    {
        double value = _parameter.Get(p);
        if (Math.Abs(_slider.Value - value) > _parameter.Step / 1000)
            _slider.Value = value;
        string text = value.ToString(_format);
        if (_parameter.Unit.Length > 0)
            text += " " + _parameter.Unit;
        if (_value.Text != text)
            _value.Text = text;
    }
}

public sealed partial class ParameterToggle : ParameterControl
{
    private readonly ToggleSwitch _switch = new() { OnContent = "", OffContent = "", MinWidth = 0 };
    private ToggleParameter _parameter = null!;

    protected override void Build()
    {
        _parameter = ParameterCatalog.Toggles.First(t => t.Key == Key);
        string name = Loc.Parameter(Key);
        AutomationProperties.SetName(_switch, name);
        _switch.Toggled += (_, _) =>
        {
            if (!IsRefreshing)
                App.Model.UpdateParameters(p => _parameter.Set(p, _switch.IsOn));
        };
        Content = LabeledRow.Create(name, _switch);
    }

    protected override void Show(RadioParameters p) => _switch.IsOn = _parameter.Get(p);
}

public sealed partial class ParameterChoice : ParameterControl
{
    private readonly ComboBox _box = new() { MinWidth = 180 };
    private ChoiceParameter _parameter = null!;

    protected override void Build()
    {
        _parameter = ParameterCatalog.Choices.First(c => c.Key == Key);
        string name = Loc.Parameter(Key);
        AutomationProperties.SetName(_box, name);
        foreach (string option in _parameter.Options)
            _box.Items.Add(Loc.Option(Key, option));
        _box.SelectionChanged += (_, _) =>
        {
            if (!IsRefreshing && _box.SelectedIndex >= 0)
                App.Model.UpdateParameters(p => _parameter.Set(p, _box.SelectedIndex));
        };
        Content = LabeledRow.Create(name, _box);
    }

    protected override void Show(RadioParameters p) => _box.SelectedIndex = _parameter.Get(p);
}

/// <summary>左に名前、右に操作部品を置く行。</summary>
internal static class LabeledRow
{
    public static Grid Create(string label, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = 36 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }
}
