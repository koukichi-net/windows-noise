using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace RadioNoise.Audio;

/// <summary>トレイのメニューの 1 項目。<paramref name="Text"/> が空なら区切り線。</summary>
public sealed record TrayMenuItem(string Text, Action? Invoke = null, bool Checked = false, IReadOnlyList<TrayMenuItem>? Children = null);

/// <summary>通知領域のアイコン(仕様 8.7 節)。</summary>
public sealed class TrayIcon : IDisposable
{
    private const uint CallbackMessage = 0x8001, UpdateMessage = 0x8002;
    private const uint IconId = 1;

    private readonly MessageWindow _window;
    private readonly Action _open;
    private readonly Func<IReadOnlyList<TrayMenuItem>> _menu;
    private readonly uint _taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
    private readonly object _sync = new();
    private string _iconPath, _tooltip;
    private HICON _icon;

    /// <param name="open">アイコンがクリックされた。</param>
    /// <param name="menu">右クリックされたときに、表示するメニューを作る。</param>
    /// <remarks>どちらも専用スレッドから呼ばれる。</remarks>
    public TrayIcon(string iconPath, string tooltip, Action open, Func<IReadOnlyList<TrayMenuItem>> menu)
    {
        _iconPath = iconPath;
        _tooltip = tooltip;
        _open = open;
        _menu = menu;
        // エクスプローラーの再起動の通知を受け取るため、メッセージ専用ではなく普通の(表示しない)ウィンドウにする。
        _window = new MessageWindow("Radio tray", messageOnly: false, OnMessage);
        _window.Post(UpdateMessage);
    }

    public void Update(string iconPath, string tooltip)
    {
        lock (_sync)
        {
            if (iconPath == _iconPath && tooltip == _tooltip)
                return;
            _iconPath = iconPath;
            _tooltip = tooltip;
        }
        _window.Post(UpdateMessage);
    }

    private bool OnMessage(HWND window, uint message, WPARAM w, LPARAM l)
    {
        if (message == UpdateMessage || (message == _taskbarCreated && message != 0))
        {
            Show(window);
            return true;
        }
        if (message == CallbackMessage)
        {
            switch ((uint)l.Value)
            {
                case PInvoke.WM_LBUTTONUP:
                    _open();
                    break;
                case PInvoke.WM_RBUTTONUP:
                case PInvoke.WM_CONTEXTMENU:
                    ShowMenu(window);
                    break;
            }
            return true;
        }
        return false;
    }

    private unsafe void Show(HWND window)
    {
        lock (_sync)
        {
            var old = _icon;
            _icon = LoadIcon(_iconPath);
            var data = new NOTIFYICONDATAW
            {
                cbSize = (uint)sizeof(NOTIFYICONDATAW),
                hWnd = window,
                uID = IconId,
                uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_TIP,
                uCallbackMessage = CallbackMessage,
                hIcon = _icon,
                szTip = _tooltip.Length > 127 ? _tooltip[..127] : _tooltip,
            };
            if (!PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, data))
                PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, data);
            Destroy(old);
        }
    }

    private static HICON LoadIcon(string path)
    {
        int size = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON);
        unsafe
        {
            fixed (char* p = path)
            {
                var handle = PInvoke.LoadImage(default, p, GDI_IMAGE_TYPE.IMAGE_ICON, size, size, IMAGE_FLAGS.LR_LOADFROMFILE);
                return new HICON(handle.Value);
            }
        }
    }

    private static void Destroy(HICON icon)
    {
        if (!icon.IsNull)
            PInvoke.DestroyIcon(icon);
    }

    private unsafe void ShowMenu(HWND window)
    {
        var actions = new List<Action?>();
        HMENU menu = Build(_menu(), actions);
        try
        {
            System.Drawing.Point point;
            PInvoke.GetCursorPos(&point);
            // 先に前面へ出しておかないと、メニューの外をクリックしても閉じない。
            PInvoke.SetForegroundWindow(window);
            const uint returnCommand = 0x0100, rightButton = 0x0002;
            int command = PInvoke.TrackPopupMenuEx(menu, returnCommand | rightButton, point.X, point.Y, window, null);
            PInvoke.PostMessage(window, PInvoke.WM_NULL, default, default);
            if (command > 0 && command <= actions.Count)
                actions[command - 1]?.Invoke();
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    private static unsafe HMENU Build(IReadOnlyList<TrayMenuItem> items, List<Action?> actions)
    {
        HMENU menu = PInvoke.CreatePopupMenu();
        foreach (var item in items)
        {
            if (item.Text.Length == 0)
            {
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, default);
                continue;
            }
            fixed (char* text = item.Text)
            {
                if (item.Children is { } children)
                {
                    HMENU child = Build(children, actions);
                    PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_POPUP, (nuint)(nint)child.Value, text);
                }
                else
                {
                    actions.Add(item.Invoke);
                    var flags = item.Checked ? MENU_ITEM_FLAGS.MF_CHECKED : MENU_ITEM_FLAGS.MF_STRING;
                    PInvoke.AppendMenu(menu, flags, (nuint)actions.Count, text);
                }
            }
        }
        return menu;
    }

    public unsafe void Dispose()
    {
        var data = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _window.Handle, uID = IconId };
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, data);
        _window.Dispose();
        Destroy(_icon);
    }
}
