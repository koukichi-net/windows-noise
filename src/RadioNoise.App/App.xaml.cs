using System.Runtime;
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
    private MainWindow? _window;

    public App()
    {
        _store = new SettingsStore(SettingsStore.Root, _log);
        _settings = _store.Load();
        // 文字列を読む前に言語を決める。
        ApplicationLanguages.PrimaryLanguageOverride = _settings.Language;
        InitializeComponent();
        UnhandledException += (_, e) => OnFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => OnFatal(e.ExceptionObject as Exception);
    }

    public static AppModel Model { get; private set; } = null!;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // すでに動いていれば、そちらのウィンドウを表示させて終わる。
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName, out bool first);
        if (!first)
        {
            _showRequest.Set();
            Environment.Exit(0);
        }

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

    private void OnFatal(Exception? e)
    {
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
    }
}
