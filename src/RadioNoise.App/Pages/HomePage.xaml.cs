using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using RadioNoise.App.Controls;
using RadioNoise.App.Services;
using RadioNoise.Audio;
using RadioNoise.Dsp;
using Windows.System;

namespace RadioNoise.App.Pages;

public sealed partial class HomePage : Page
{
    private const double MeterFloorDb = -60;

    private MainWindow _window = null!;
    private bool _refreshing;
    private TxState? _shownState;
    private bool? _shownSquelch;
    private bool? _shownScenario;

    public HomePage()
    {
        InitializeComponent();
        foreach (var id in Enum.GetNames<ScenarioId>())
            ScenarioBox.Items.Add(Loc.Get("Scenario_" + id));
        Loaded += (_, _) =>
        {
            Model.Changed += Refresh;
            Model.Tick += UpdateMeters;
            Refresh();
            UpdateMeters();
        };
        Unloaded += (_, _) =>
        {
            Model.Changed -= Refresh;
            Model.Tick -= UpdateMeters;
            Bindings.StopTracking();
        };
    }

    public AppModel Model => App.Model;

    protected override void OnNavigatedTo(NavigationEventArgs e) => _window = (MainWindow)e.Parameter;

    // x:Bind から使う変換
    private static bool Not(bool value) => !value;
    private static bool? Checked(bool value) => value;
    private static bool HasText(string text) => text.Length > 0;
    private static string EngineButtonLabel(bool started) => Loc.Get(started ? "Engine_StopButton" : "Engine_StartButton");
    private static string ErrorActionLabel(EngineError error) =>
        Loc.Get(error == EngineError.MicrophoneDenied ? "Error_OpenPrivacy" : "Error_OpenDevices");
    private static Visibility ErrorActionVisibility(EngineError error) =>
        error == EngineError.None ? Visibility.Collapsed : Visibility.Visible;

    private void Refresh()
    {
        _refreshing = true;
        if (!ReferenceEquals(PresetBox.ItemsSource, Model.Presets))
            PresetBox.ItemsSource = Model.Presets;
        PresetBox.SelectedItem = Model.CurrentPreset;
        ModifiedText.Visibility = Model.IsPresetModified ? Visibility.Visible : Visibility.Collapsed;
        RevertPreset.IsEnabled = Model.IsPresetModified;
        DeletePreset.IsEnabled = Model.CurrentPreset is { IsBuiltIn: false };
        MonitorSwitch.IsOn = Model.Settings.MonitorEnabled;
        ScenarioBox.SelectedIndex = (int)Model.Settings.Scenario;
        InputMeter.Threshold = Model.Parameters.Keying == KeyingMode.Vox ? MeterPosition(Model.Parameters.VoxThresholdDb) : -1;
        _refreshing = false;
    }

    // 表示値の更新。変わった要素だけを書き換える。

    private static double MeterPosition(double db) => Math.Clamp(1 - db / MeterFloorDb, 0, 1);

    private static void SetText(TextBlock block, string text)
    {
        if (block.Text != text)
            block.Text = text;
    }

    private static void SetVisible(UIElement element, bool visible)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (element.Visibility != visibility)
            element.Visibility = visibility;
    }

    private void UpdateMeters()
    {
        var processor = Model.Engine.Processor;
        var meters = processor.Meters;
        bool running = Model.IsRunning;

        var state = running ? meters.TxState : TxState.Idle;
        if (state != _shownState)
        {
            _shownState = state;
            TxText.Text = Loc.Get("Tx_" + state);
            SetVisible(TxLamp, state is not (TxState.Idle or TxState.Tail));
            SetVisible(TailLamp, state == TxState.Tail);
        }
        bool squelch = running && meters.SquelchOpen;
        if (squelch != _shownSquelch)
        {
            _shownSquelch = squelch;
            SquelchText.Text = Loc.Get(squelch ? "Squelch_Open" : "Squelch_Closed");
            SetVisible(SquelchLamp, squelch);
        }

        float s = running ? meters.SMeter : 0;
        SMeter.Value = s / 13;
        SetText(SMeterText, RadioMeters.FormatSMeter(s));
        ShowLevel(InputMeter, InputText, running, meters.InputRmsDb, meters.InputPeakDb);
        ShowLevel(OutputMeter, OutputText, running, meters.OutputRmsDb, meters.OutputPeakDb);

        string notice = "";
        if (running && meters.TimedOut)
            notice = Loc.Get("Notice_TimedOut");
        else if (running && meters.Battery == 0)
            notice = Loc.Get("Notice_BatteryDead");
        else if (running && meters.Battery > 0)
            notice = Loc.Format("Notice_Battery", (int)Math.Round(meters.Battery * 100));
        else if (running && meters.TimeoutRemainingSeconds is >= 0 and <= 10 && state != TxState.Idle)
            notice = Loc.Format("Notice_Timeout", (int)Math.Ceiling(meters.TimeoutRemainingSeconds));
        SetText(NoticeText, notice);
        SetVisible(NoticeText, notice.Length > 0);

        bool scenario = running && processor.CurrentScenario is not null;
        if (scenario != _shownScenario)
        {
            _shownScenario = scenario;
            ScenarioButton.Content = Loc.Get(scenario ? "Common_Stop" : "Common_Start");
            SetVisible(ScenarioMeter, scenario);
        }
        if (scenario)
            ScenarioMeter.Value = meters.ScenarioProgress;
    }

    private static void ShowLevel(LevelMeter meter, TextBlock text, bool running, float rms, float peak)
    {
        meter.Value = running ? MeterPosition(rms) : 0;
        meter.Peak = running ? MeterPosition(peak) : 0;
        SetText(text, running && peak > MeterFloorDb ? $"{peak:0} dB" : "-");
    }

    // 操作

    private async void OnEngineClick(object sender, RoutedEventArgs e) => await Model.ToggleEngineAsync();

    private async void OnErrorAction(object sender, RoutedEventArgs e)
    {
        if (Model.Error == EngineError.MicrophoneDenied)
            await Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-microphone"));
        else
            _window.Navigate("Devices");
    }

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && PresetBox.SelectedItem is PresetItem preset)
            Model.ApplyPreset(preset);
    }

    private void OnRevertPreset(object sender, RoutedEventArgs e)
    {
        if (Model.CurrentPreset is { } preset)
            Model.ApplyPreset(preset);
    }

    private async void OnSavePreset(object sender, RoutedEventArgs e)
    {
        var name = new TextBox
        {
            Header = Loc.Get("Home_PresetName"),
            Text = Model.CurrentPreset is { IsBuiltIn: false } current ? current.Name : "",
            MaxLength = 60,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Loc.Get("Home_SavePreset"),
            Content = name,
            PrimaryButtonText = Loc.Get("Common_Save"),
            CloseButtonText = Loc.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = name.Text.Length > 0,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !Model.SavePreset(name.Text))
            await ShowFileErrorAsync();
    }

    private async void OnDeletePreset(object sender, RoutedEventArgs e)
    {
        if (Model.CurrentPreset is not { IsBuiltIn: false } preset)
            return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Loc.Get("Home_DeletePreset"),
            Content = Loc.Format("Home_DeleteConfirm", preset.Name),
            PrimaryButtonText = Loc.Get("Common_Delete"),
            CloseButtonText = Loc.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            Model.DeletePreset(preset);
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(_window.AppWindow.Id) { FileTypeFilter = { ".json" } };
        if (await picker.PickSingleFileAsync() is { } file && !Model.ImportPreset(file.Path))
            await ShowFileErrorAsync();
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker(_window.AppWindow.Id)
        {
            SuggestedFileName = "preset",
            DefaultFileExtension = ".json",
        };
        picker.FileTypeChoices.Add("JSON", [".json"]);
        if (await picker.PickSaveFileAsync() is { } file && !Model.ExportPreset(file.Path))
            await ShowFileErrorAsync();
    }

    private async Task ShowFileErrorAsync() => await new ContentDialog
    {
        XamlRoot = XamlRoot,
        RequestedTheme = ActualTheme,
        Title = Loc.Get("Home_FileError"),
        Content = Loc.Get("Home_FileErrorHelp"),
        CloseButtonText = Loc.Get("Common_Close"),
    }.ShowAsync();

    private void OnTestTransmit(object sender, RoutedEventArgs e) => Model.Engine.Processor.StartTestTransmission();

    private void OnMonitorToggled(object sender, RoutedEventArgs e)
    {
        if (_refreshing)
            return;
        if (MonitorSwitch.IsOn && Model.RenderDevices.All(d => d.Id != Model.Settings.MonitorDeviceId))
        {
            // モニターの出力先がまだ決まっていない。
            _window.Navigate("Devices");
            return;
        }
        Model.UpdateSettings(s => s with { MonitorEnabled = MonitorSwitch.IsOn });
    }

    private void OnScenarioChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && ScenarioBox.SelectedIndex >= 0)
            Model.UpdateSettings(s => s with { Scenario = (ScenarioId)ScenarioBox.SelectedIndex });
    }

    private void OnScenarioClick(object sender, RoutedEventArgs e) => Model.ToggleScenario();

    private void OnDoubling(object sender, RoutedEventArgs e) => Model.Engine.Processor.TriggerDoubling();

    private void OnBattery(object sender, RoutedEventArgs e) => Model.ToggleBattery();
}
