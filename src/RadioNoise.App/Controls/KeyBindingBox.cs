using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RadioNoise.App.Services;
using RadioNoise.Dsp;
using Windows.System;
using Windows.UI.Core;

namespace RadioNoise.App.Controls;

/// <summary>押したキーやマウスボタンを記録して割り当てる欄。</summary>
public sealed partial class KeyBindingBox : UserControl
{
    private readonly Button _button = new() { MinWidth = 180 };
    private readonly Button _clear = new() { Content = new SymbolIcon(Symbol.Clear) };
    private bool _built, _listening;
    private VirtualKey _pendingModifier;

    public KeyBindingBox()
    {
        IsTabStop = false;
        Loaded += (_, _) =>
        {
            if (!_built)
                Build();
            App.Model.Changed += Refresh;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            App.Model.Changed -= Refresh;
            Listen(false);
        };
    }

    public HotkeyAction Action { get; set; }

    private void Build()
    {
        _built = true;
        string name = Loc.Get("Key_" + Action);
        AutomationProperties.SetName(_button, name);
        AutomationProperties.SetName(_clear, Loc.Format("Key_ClearFor", name));
        ToolTipService.SetToolTip(_clear, Loc.Get("Key_Clear"));
        _button.Click += (_, _) => Listen(true);
        _button.LostFocus += (_, _) => Listen(false);
        _button.PreviewKeyDown += OnKeyDown;
        _button.PreviewKeyUp += OnKeyUp;
        _button.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointerPressed), handledEventsToo: true);
        _clear.Click += (_, _) => Assign(new KeyBinding());
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _button, _clear } };
        Content = LabeledRow.Create(name, row);
    }

    private KeyBinding Current => Action switch
    {
        HotkeyAction.Ptt => App.Model.Settings.PttKey,
        HotkeyAction.Scenario => App.Model.Settings.ScenarioKey,
        HotkeyAction.Doubling => App.Model.Settings.DoublingKey,
        HotkeyAction.Battery => App.Model.Settings.BatteryKey,
        _ => App.Model.Settings.EngineKey,
    };

    private void Assign(KeyBinding binding)
    {
        Listen(false);
        App.Model.UpdateSettings(s => Action switch
        {
            HotkeyAction.Ptt => s with { PttKey = binding },
            HotkeyAction.Scenario => s with { ScenarioKey = binding },
            HotkeyAction.Doubling => s with { DoublingKey = binding },
            HotkeyAction.Battery => s with { BatteryKey = binding },
            _ => s with { EngineKey = binding },
        });
    }

    private void Listen(bool listening)
    {
        if (_listening == listening)
            return;
        _listening = listening;
        _pendingModifier = VirtualKey.None;
        App.Model.HotkeysSuspended = listening;
        Refresh();
    }

    private void Refresh()
    {
        _button.Content = _listening ? Loc.Get("Key_Press") : Describe(Current);
        _clear.IsEnabled = Current.IsAssigned;
    }

    private static bool IsModifier(VirtualKey key) => key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu;

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_listening)
            return;
        e.Handled = true;
        if (e.Key == VirtualKey.Escape)
        {
            Listen(false);
        }
        else if (IsModifier(e.Key))
        {
            // 修飾キーだけの割り当ては、ほかのキーを押さずに離したときに決まる。
            _pendingModifier = e.Key;
        }
        else
        {
            Assign(new KeyBinding
            {
                VirtualKey = (int)e.Key,
                Control = IsDown(VirtualKey.Control),
                Shift = IsDown(VirtualKey.Shift),
                Alt = IsDown(VirtualKey.Menu),
            });
        }
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!_listening)
            return;
        e.Handled = true;
        if (_pendingModifier != VirtualKey.None && e.Key == _pendingModifier)
            Assign(new KeyBinding { VirtualKey = (int)e.Key });
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_listening)
            return;
        var point = e.GetCurrentPoint(_button).Properties;
        int button = point.IsXButton1Pressed ? 1 : point.IsXButton2Pressed ? 2 : point.IsMiddleButtonPressed ? 3 : 0;
        if (button == 0)
            return;
        e.Handled = true;
        Assign(new KeyBinding
        {
            MouseButton = button,
            Control = IsDown(VirtualKey.Control),
            Shift = IsDown(VirtualKey.Shift),
            Alt = IsDown(VirtualKey.Menu),
        });
    }

    private static string Describe(KeyBinding binding)
    {
        if (!binding.IsAssigned)
            return Loc.Get("Key_None");
        var parts = new List<string>();
        if (binding.Control) parts.Add("Ctrl");
        if (binding.Shift) parts.Add("Shift");
        if (binding.Alt) parts.Add("Alt");
        parts.Add(binding.MouseButton != 0
            ? Loc.Get("Key_Mouse" + binding.MouseButton)
            : (VirtualKey)binding.VirtualKey switch
            {
                >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)binding.VirtualKey).ToString(),
                VirtualKey.Control => "Ctrl",
                VirtualKey.Menu => "Alt",
                var key when Enum.IsDefined(key) => key.ToString(),
                var key => $"0x{(int)key:X2}",
            });
        return string.Join(" + ", parts);
    }
}
