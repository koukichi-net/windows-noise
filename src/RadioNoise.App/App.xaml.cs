using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.Globalization;
using RadioNoise.App.Services;

namespace RadioNoise.App;

public partial class App : Application
{
    private const string InstanceName = @"Local\WindowsNoise.Show";

    private readonly AppLog _log = new(Path.Combine(SettingsStore.Root, "logs"));
    private readonly SettingsStore _store;
    private readonly Dsp.AppSettings _settings;
    private EventWaitHandle? _showRequest;
    private Mutex? _running;
    private int _failed;
    private MainWindow? _window;

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => OnFatal(e.ExceptionObject as Exception);
        try
        {
            _store = new SettingsStore(SettingsStore.Root, _log);
            _settings = _store.Load();
            // 文字列を読む前に言語を決める。空の文字列を渡すと例外になるので、OS の言語に合わせるときは触らない。
            if (_settings.Language.Length > 0)
                ApplicationLanguages.PrimaryLanguageOverride = _settings.Language;
            InitializeComponent();
        }
        catch (Exception e)
        {
            OnFatal(e);
            throw;
        }
        UnhandledException += (_, e) => OnFatal(e.Exception);
    }

    public static AppModel Model { get; private set; } = null!;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Launch();
        }
        catch (Exception e)
        {
            OnFatal(e);
            throw;
        }
    }

    private void Launch()
    {
        // すでに動いていれば、そちらのウィンドウを表示させて終わる。
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName, out bool first);
        if (!first)
        {
            _showRequest.Set();
            Environment.Exit(0);
        }

        // インストーラーは、この名前でアプリが動いているかを調べる(installer/WindowsNoise.iss の AppMutex)。
        _running = new Mutex(false, "WindowsNoise.Running");
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        _log.Write($"Start {typeof(App).Assembly.GetName().Version}");
        Model = new AppModel(dispatcher, _log, _store, _settings);
        _window = new MainWindow(Model);
        _window.Closed += (_, _) =>
        {
            Model.Dispose();
            _log.Dispose();
        };
        ThreadPool.RegisterWaitForSingleObject(_showRequest,
            (_, _) => dispatcher.TryEnqueue(_window.ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);
        _window.Activate();
    }

    /// <summary>記録を残し、何が起きたかを知らせる。黙って終わると利用者には原因がわからない。</summary>
    private void OnFatal(Exception? e)
    {
        if (Interlocked.Exchange(ref _failed, 1) != 0)
            return;
        _log.Write($"Unhandled: {e}");
        _log.Flush();
        try
        {
            Model?.Engine.Dispose();
        }
        catch (Exception)
        {
            // 終了の途中なので、これ以上できることはない。
        }

        // 文字列のリソースを読めずに失敗した場合もあるので、ここでは .resw を使わない。
        string log = Path.Combine(SettingsStore.Root, "logs");
        string text = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja"
            ? $"問題が起きたため、アプリを終了します。\n\n{e?.Message}\n\n詳しい記録: {log}"
            : $"The app has to close because of a problem.\n\n{e?.Message}\n\nDetails: {log}";
        const uint iconError = 0x10, setForeground = 0x10000;
        _ = MessageBoxW(0, text, "Windows Noise", iconError | setForeground);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
