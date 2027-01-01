using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace RadioNoise.Audio;

/// <summary>専用スレッドで動く、表示しないウィンドウ。</summary>
internal sealed class MessageWindow : IDisposable
{
    internal delegate bool Handler(HWND window, uint message, WPARAM w, LPARAM l);

    private static readonly HWND MessageOnly = new(new IntPtr(-3));

    private readonly Handler _handler;
    private readonly WNDPROC _procedure; // ネイティブ側から呼ばれる間、回収されないように持つ
    private readonly string _className = "RadioNoise." + Guid.NewGuid().ToString("N");
    private readonly Thread _thread;

    /// <param name="name">スレッドの名前。</param>
    /// <param name="messageOnly">ブロードキャストを受け取る必要があるときは false。</param>
    /// <param name="handler">処理したら true を返す。</param>
    public MessageWindow(string name, bool messageOnly, Handler handler)
    {
        _handler = handler;
        _procedure = Procedure;
        var created = new TaskCompletionSource<HWND>();
        _thread = new Thread(() => Run(messageOnly, created)) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        Handle = created.Task.GetAwaiter().GetResult();
    }

    public HWND Handle { get; }

    /// <summary>自分のウィンドウへ通知を送り、そのスレッドで処理させる。</summary>
    public void Post(uint message) => PInvoke.PostMessage(Handle, message, default, default);

    private unsafe void Run(bool messageOnly, TaskCompletionSource<HWND> created)
    {
        var instance = PInvoke.GetModuleHandle(default(PCWSTR));
        fixed (char* className = _className)
        {
            var windowClass = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _procedure,
                hInstance = new HINSTANCE(instance.Value),
                lpszClassName = className,
            };
            HWND window = default;
            if (PInvoke.RegisterClassEx(windowClass) != 0)
            {
                window = PInvoke.CreateWindowEx(default, className, null, default, 0, 0, 0, 0,
                    messageOnly ? MessageOnly : default, default, windowClass.hInstance, null);
            }
            if (window.IsNull)
            {
                created.SetException(new Win32Exception(Marshal.GetLastPInvokeError()));
                return;
            }
            created.SetResult(window);

            while (PInvoke.GetMessage(out var message, default, 0, 0) > 0)
                PInvoke.DispatchMessage(message);
            PInvoke.UnregisterClass(className, windowClass.hInstance);
        }
    }

    private LRESULT Procedure(HWND window, uint message, WPARAM w, LPARAM l)
    {
        if (message == PInvoke.WM_DESTROY)
            PInvoke.PostQuitMessage(0);
        else if (_handler(window, message, w, l) && message != PInvoke.WM_INPUT)
            return default;
        // WM_INPUT は、処理した後も既定の処理に渡して後始末をさせる。
        return PInvoke.DefWindowProc(window, message, w, l);
    }

    public void Dispose()
    {
        Post(PInvoke.WM_CLOSE);
        if (Thread.CurrentThread != _thread)
            _thread.Join(1000);
    }
}
