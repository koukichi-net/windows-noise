using System.Runtime.InteropServices;
using RadioNoise.Dsp;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input;

namespace RadioNoise.Audio;

/// <summary>
/// Raw Input でキーの押下と解放を読む(仕様 4.8 節)。フックは使わないので、ほかのアプリの入力経路に割り込まない。
/// 入力を合成したり、押されたキーを記録したりはしない。
/// </summary>
public sealed class HotkeyListener : IDisposable
{
    private const uint UpdateMessage = 0x8001; // WM_APP + 1
    private const uint RimTypeMouse = 0, RimTypeKeyboard = 1;
    private const ushort KeyBreak = 1;
    private const ushort UsagePageGeneric = 1, UsageMouse = 2, UsageKeyboard = 6;
    private static readonly (ushort Down, ushort Up, int Button)[] MouseButtons =
        [(0x0040, 0x0080, 1), (0x0100, 0x0200, 2), (0x0010, 0x0020, 3)];

    private readonly HotkeyTracker _tracker;
    private readonly MessageWindow _window;
    private readonly object _sync = new();
    private bool _keyboard, _mouse;

    /// <param name="changed">割り当てたキーが押された、または離された。専用スレッドから呼ばれる。</param>
    public HotkeyListener(Action<HotkeyAction, bool> changed)
    {
        _tracker = new HotkeyTracker(changed);
        _window = new MessageWindow("Radio hotkeys", messageOnly: true, OnMessage);
    }

    public void SetBindings(IEnumerable<(HotkeyAction Action, KeyBinding Binding)> bindings)
    {
        lock (_sync)
        {
            foreach (var (action, binding) in bindings)
                _tracker.SetBinding(action, binding);
        }
        _window.Post(UpdateMessage);
    }

    private bool OnMessage(HWND window, uint message, WPARAM w, LPARAM l)
    {
        switch (message)
        {
            case UpdateMessage:
                lock (_sync)
                {
                    // マウスは動かすたびに通知が届くので、割り当てがあるときだけ登録する。
                    Register(window, UsageKeyboard, _tracker.UsesKeyboard, ref _keyboard);
                    Register(window, UsageMouse, _tracker.UsesMouse, ref _mouse);
                }
                return true;
            case PInvoke.WM_INPUT:
                OnInput(new HRAWINPUT(l.Value));
                return true;
            default:
                return false;
        }
    }

    private static unsafe void Register(HWND window, ushort usage, bool wanted, ref bool registered)
    {
        if (wanted == registered)
            return;
        var device = new RAWINPUTDEVICE
        {
            usUsagePage = UsagePageGeneric,
            usUsage = usage,
            dwFlags = wanted ? RAWINPUTDEVICE_FLAGS.RIDEV_INPUTSINK : RAWINPUTDEVICE_FLAGS.RIDEV_REMOVE,
            hwndTarget = wanted ? window : default,
        };
        if (PInvoke.RegisterRawInputDevices(&device, 1, (uint)sizeof(RAWINPUTDEVICE)))
            registered = wanted;
    }

    private unsafe void OnInput(HRAWINPUT handle)
    {
        RAWINPUT input;
        uint size = (uint)sizeof(RAWINPUT);
        uint read = PInvoke.GetRawInputData(handle, RAW_INPUT_DATA_COMMAND_FLAGS.RID_INPUT, &input, &size, (uint)sizeof(RAWINPUTHEADER));
        if (read is 0 or uint.MaxValue)
            return;
        lock (_sync)
        {
            if (input.header.dwType == RimTypeKeyboard)
            {
                _tracker.OnKey(input.data.keyboard.VKey, (input.data.keyboard.Flags & KeyBreak) == 0);
            }
            else if (input.header.dwType == RimTypeMouse)
            {
                ushort flags = input.data.mouse.usButtonFlags;
                if (flags == 0)
                    return;
                foreach (var (down, up, button) in MouseButtons)
                {
                    if ((flags & down) != 0) _tracker.OnMouse(button, true);
                    if ((flags & up) != 0) _tracker.OnMouse(button, false);
                }
            }
        }
    }

    public void Dispose() => _window.Dispose();
}
