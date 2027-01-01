namespace RadioNoise.Dsp;

public enum HotkeyAction { Ptt, Scenario, Doubling, Battery, Engine }

/// <summary>
/// キーの押下と解放を割り当てと比べる。押されたキーの内容は、割り当てに関係する状態以外は残さない。
/// </summary>
public sealed class HotkeyTracker(Action<HotkeyAction, bool> changed)
{
    private const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12;
    private static readonly int ActionCount = Enum.GetValues<HotkeyAction>().Length;

    private readonly KeyBinding[] _bindings = Enumerable.Repeat(new KeyBinding(), ActionCount).ToArray();
    private readonly bool[] _keyDown = new bool[ActionCount], _active = new bool[ActionCount];
    private bool _shift, _control, _alt;

    public bool UsesMouse => _bindings.Any(b => b.MouseButton != 0);

    public bool UsesKeyboard => _bindings.Any(b => b.VirtualKey != 0 || b.Control || b.Shift || b.Alt);

    public void SetBinding(HotkeyAction action, KeyBinding binding)
    {
        int i = (int)action;
        if (_bindings[i] == binding)
            return;
        _bindings[i] = binding;
        _keyDown[i] = false;
        Update(i);
    }

    public void OnKey(int virtualKey, bool down)
    {
        // 左右を区別しない。
        virtualKey = virtualKey switch
        {
            0xA0 or 0xA1 => VkShift,
            0xA2 or 0xA3 => VkControl,
            0xA4 or 0xA5 => VkMenu,
            _ => virtualKey,
        };
        switch (virtualKey)
        {
            case VkShift: _shift = down; break;
            case VkControl: _control = down; break;
            case VkMenu: _alt = down; break;
        }
        for (int i = 0; i < ActionCount; i++)
        {
            if (virtualKey != 0 && _bindings[i].VirtualKey == virtualKey)
                _keyDown[i] = down;
            Update(i);
        }
    }

    public void OnMouse(int button, bool down)
    {
        for (int i = 0; i < ActionCount; i++)
        {
            if (button != 0 && _bindings[i].MouseButton == button)
                _keyDown[i] = down;
            Update(i);
        }
    }

    // ゲーム中は別の修飾キーを押しながら話すことがあるので、余分な修飾キーは無視する。
    private void Update(int i)
    {
        var b = _bindings[i];
        bool active = b.IsAssigned && _keyDown[i] &&
            (!b.Control || _control) && (!b.Shift || _shift) && (!b.Alt || _alt);
        if (active == _active[i])
            return;
        _active[i] = active;
        changed((HotkeyAction)i, active);
    }
}
