using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using RadioNoise.App.Pages;
using RadioNoise.App.Services;
using RadioNoise.Audio;
using RadioNoise.Dsp;
using Windows.Graphics;

namespace RadioNoise.App;

public sealed partial class MainWindow : Window
{
    private const int MinWidth = 480, MinHeight = 640;
    private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan InactiveInterval = TimeSpan.FromMilliseconds(100);

    private readonly AppModel _model;
    private readonly DispatcherQueueTimer _timer;
    private readonly TrayIcon _tray;
    private bool _exiting, _sized;
    private bool? _visible;

    public MainWindow(AppModel model)
    {
        _model = model;
        InitializeComponent();
        Title = Loc.Get("AppName");
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        AppWindow.SetIcon(IconPath(false));

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = ActiveInterval;
        _timer.Tick += (_, _) => _model.RaiseTick();
        Activated += (_, e) => _timer.Interval =
            e.WindowActivationState == WindowActivationState.Deactivated ? InactiveInterval : ActiveInterval;

        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnClosing;
        Root.Loaded += OnLoaded;
        _model.Changed += ApplyTheme;
        _model.PropertyChanged += OnModelChanged;
        ApplyTheme();

        _tray = new TrayIcon(IconPath(false), TrayText(), () => DispatcherQueue.TryEnqueue(ShowFromTray), BuildTrayMenu);
        Closed += (_, _) => _tray.Dispose();
        Navigation.SelectedItem = Navigation.MenuItems[0];
        SetVisible(true);
    }

    private static string IconPath(bool running) =>
        Path.Combine(AppContext.BaseDirectory, "Assets", running ? "active.ico" : "idle.ico");

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_sized)
        {
            _sized = true;
            FitToScreen();
        }
        if (_model.Settings.AutoStart && !_model.IsStarted)
            await _model.ToggleEngineAsync();
        if (!_model.Settings.GuideShown || _model.IsCableMissing)
            await ShowGuideAsync();
    }

    private void FitToScreen()
    {
        double scale = Root.XamlRoot.RasterizationScale;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int width = Math.Min((int)(1040 * scale), area.Width), height = Math.Min((int)(860 * scale), area.Height);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)(MinWidth * scale), area.Width);
            presenter.PreferredMinimumHeight = Math.Min((int)(MinHeight * scale), area.Height);
        }
        AppWindow.MoveAndResize(new RectInt32(
            area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
    }

    private void ApplyTheme()
    {
        var theme = _model.Settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        if (Root.RequestedTheme == theme && _sized)
            return;
        Root.RequestedTheme = theme;
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
    }

    private void OnNavigation(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag)
            Navigate(tag);
    }

    internal void Navigate(string tag)
    {
        Type page = tag switch
        {
            "Detail" => typeof(DetailPage),
            "Devices" => typeof(DevicesPage),
            "Settings" => typeof(SettingsPage),
            _ => typeof(HomePage),
        };
        if (ContentFrame.CurrentSourcePageType == page)
            return;
        ContentFrame.Navigate(page, this, new SuppressNavigationTransitionInfo());
        ContentFrame.BackStack.Clear();
        foreach (var item in Navigation.MenuItems.Concat(Navigation.FooterMenuItems).OfType<NavigationViewItem>())
            if (Equals(item.Tag, tag))
                Navigation.SelectedItem = item;
    }

    internal async Task ShowGuideAsync()
    {
        var dialog = new GuideDialog(_model) { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme };
        try
        {
            await dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // 別のダイアログが開いている。
            return;
        }
        _model.UpdateSettings(s => s with { GuideShown = true });
    }

    // 表示と常駐。見えていない間は、画面の更新と表示用の計算をすべて止める。

    private void SetVisible(bool visible)
    {
        if (_visible == visible)
            return;
        _visible = visible;
        _model.Engine.Processor.MetersEnabled = visible;
        if (visible)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _model.LogCounters();
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        // 最小化は位置の変化としてしか届かないことがあるので、変化の種類では絞り込まない。
        if (_exiting)
            return;
        bool minimized = sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (minimized && sender.IsVisible && _model.Settings.MinimizeToTray)
            sender.Hide();
        SetVisible(sender.IsVisible && !minimized);
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting)
            return;
        args.Cancel = true;
        if (_model.Settings.CloseToTray)
            sender.Hide();
        else
            Exit();
    }

    internal void ShowFromTray()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    private async void Exit()
    {
        if (_exiting)
            return;
        _exiting = true;
        _timer.Stop();
        if (_model.IsStarted)
            await _model.Engine.StopAsync();
        Close();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.IsRunning) or nameof(AppModel.StatusText))
            _tray.Update(IconPath(_model.IsRunning), TrayText());
    }

    private string TrayText() => $"{Loc.Get("AppName")} - {_model.StatusText}";

    // トレイの専用スレッドから呼ばれる。
    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        void OnUi(Action action) => DispatcherQueue.TryEnqueue(() => action());
        var current = _model.Settings.Preset;
        return
        [
            new(Loc.Get("Tray_Open"), () => OnUi(ShowFromTray)),
            new(Loc.Get(_model.IsStarted ? "Engine_StopButton" : "Engine_StartButton"),
                () => OnUi(async () => await _model.ToggleEngineAsync())),
            new(Loc.Get("Home_Preset"), Children:
                [.. _model.Presets.Select(p => new TrayMenuItem(p.Name, () => OnUi(() => _model.ApplyPreset(p)), p.Id == current))]),
            new(""),
            new(Loc.Get("Tray_Exit"), () => OnUi(Exit)),
        ];
    }
}
