using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using RadioNoise.Audio;
using RadioNoise.Dsp;

namespace RadioNoise.App.Services;

public sealed record PresetItem(string Id, string Name, RadioParameters Parameters, bool IsBuiltIn);

/// <summary>画面全体で共有する状態。公開メンバーは UI スレッドから使う。</summary>
public sealed partial class AppModel : ObservableObject, IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly AppLog _log;
    private readonly SettingsStore _store;
    private readonly HotkeyListener _hotkeys;
    private int _loggedUnderruns, _loggedOverruns;
    private volatile bool _hotkeysSuspended;
    private bool _disposed;

    internal AppModel(DispatcherQueue dispatcher, AppLog log, SettingsStore store, AppSettings settings)
    {
        _dispatcher = dispatcher;
        _log = log;
        _store = store;
        Settings = settings;
        Devices = new AudioDevices();
        Engine = new RadioEngine(Devices);
        Engine.StatusChanged += status => _dispatcher.TryEnqueue(() => OnStatusChanged(status));
        Devices.Changed += (_, _) => _dispatcher.TryEnqueue(RefreshDevices);
        Engine.Processor.SetParameters(settings.Parameters);
        LoadPhrases();
        Engine.SetMonitorGain(settings.MonitorGainDb);
        _hotkeys = new HotkeyListener(OnHotkey);
        ApplyHotkeys();
        ReloadPresets();
        RefreshDevices();
        SelectVirtualCable();
        ApplyDevices();
        UpdateStatusTexts();
    }

    /// <summary>他局の声を読み込む。読めなければ、言葉のない疑似音声のまま動かす。</summary>
    private void LoadPhrases() => Task.Run(() =>
    {
        try
        {
            var bank = PhraseBank.Load(Path.Combine(AppContext.BaseDirectory, "phrases"));
            Engine.Processor.SetPhraseBank(bank);
            _log.Write($"Phrases: {bank.Count}");
        }
        catch (Exception e)
        {
            _log.Write($"Cannot load phrases: {e.Message}");
        }
    });

    public AudioDevices Devices { get; }

    public RadioEngine Engine { get; }

    public AppSettings Settings { get; private set; }

    public RadioParameters Parameters => Settings.Parameters;

    public IReadOnlyList<PresetItem> Presets { get; private set; } = [];

    public IReadOnlyList<AudioDevice> CaptureDevices { get; private set; } = [];

    public IReadOnlyList<AudioDevice> RenderDevices { get; private set; } = [];

    /// <summary>設定、プリセット、デバイスのどれかが変わった。</summary>
    public event Action? Changed;

    /// <summary>表示値の更新。ウィンドウが見えている間だけ呼ばれる。</summary>
    public event Action? Tick;

    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>利用者が処理を動かすよう求めているか。デバイス待ちの間も true。</summary>
    [ObservableProperty]
    public partial bool IsStarted { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; private set; } = "";

    [ObservableProperty]
    public partial EngineError Error { get; private set; }

    [ObservableProperty]
    public partial string InputName { get; private set; } = "";

    [ObservableProperty]
    public partial string OutputName { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsBatteryLow { get; private set; }

    public bool IsCableMissing => RenderDevices.All(d => d.Id != Settings.OutputDeviceId);

    internal void RaiseTick() => Tick?.Invoke();

    public void UpdateSettings(Func<AppSettings, AppSettings> change)
    {
        var updated = change(Settings);
        if (updated == Settings)
            return;
        bool parametersChanged = updated.Parameters != Settings.Parameters;
        Settings = updated;
        if (parametersChanged)
            Engine.Processor.SetParameters(updated.Parameters);
        Engine.SetMonitorGain(updated.MonitorGainDb);
        ApplyHotkeys();
        ApplyDevices();
        _store.Save(updated);
        UpdateStatusTexts();
        Changed?.Invoke();
    }

    public void UpdateParameters(Func<RadioParameters, RadioParameters> change) =>
        UpdateSettings(s => s with { Parameters = change(s.Parameters).Clamped() });

    // プリセット

    public PresetItem? CurrentPreset => Presets.FirstOrDefault(p => p.Id == Settings.Preset);

    public bool IsPresetModified =>
        CurrentPreset is { } preset && Preset.Apply(preset.Parameters, Parameters) != Parameters;

    public void ApplyPreset(PresetItem preset) => UpdateSettings(s => s with
    {
        Preset = preset.Id,
        Parameters = Preset.Apply(preset.Parameters, s.Parameters),
    });

    /// <summary>今の値を名前を付けて保存する。同じ名前があれば上書きする。保存できなければ false。</summary>
    public bool SavePreset(string name, RadioParameters? parameters = null)
    {
        name = name.Trim();
        if (name.Length == 0)
            return false;
        try
        {
            _store.SavePreset(new UserPreset { Name = name, Parameters = parameters ?? Parameters });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Cannot save preset: {e.Message}");
            return false;
        }
        ReloadPresets();
        if (Presets.FirstOrDefault(p => p.Id == UserPresetId(name)) is { } saved)
            ApplyPreset(saved);
        Changed?.Invoke();
        return true;
    }

    public void DeletePreset(PresetItem preset)
    {
        if (preset.IsBuiltIn)
            return;
        try
        {
            _store.DeletePreset(preset.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Cannot delete preset: {e.Message}");
        }
        ReloadPresets();
        if (CurrentPreset is null)
            UpdateSettings(s => s with { Preset = "" });
        Changed?.Invoke();
    }

    public bool ImportPreset(string path) =>
        SettingsStore.ReadPreset(path) is { } preset && SavePreset(preset.Name, preset.Parameters);

    public bool ExportPreset(string path)
    {
        try
        {
            SettingsStore.WritePreset(path, new UserPreset { Name = CurrentPreset?.Name ?? "", Parameters = Parameters });
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Cannot export preset: {e.Message}");
            return false;
        }
    }

    private static string UserPresetId(string name) => "user:" + name;

    private void ReloadPresets()
    {
        bool japanese = Loc.Get("LanguageCode") == "ja";
        Presets =
        [
            .. Preset.BuiltIn.Select(p => new PresetItem(p.Id, japanese ? p.NameJa : p.NameEn, p.Parameters, true)),
            .. _store.LoadPresets().OrderBy(p => p.Name, StringComparer.CurrentCulture)
                .Select(p => new PresetItem(UserPresetId(p.Name), p.Name, p.Parameters, false)),
        ];
    }

    // デバイス

    public void RefreshDevices()
    {
        if (_disposed)
            return;
        try
        {
            CaptureDevices = Devices.Capture();
            RenderDevices = Devices.Render();
        }
        catch (COMException e)
        {
            _log.Write($"Cannot list devices: {e.Message}");
        }
        UpdateStatusTexts();
        Changed?.Invoke();
    }

    /// <summary>保存した出力先が見つからなければ、VB-CABLE を探して選ぶ。</summary>
    public void SelectVirtualCable()
    {
        if (!IsCableMissing)
            return;
        try
        {
            if (Devices.FindVirtualCable() is { } cable)
                UpdateSettings(s => s with { OutputDeviceId = cable.Id });
        }
        catch (COMException e)
        {
            _log.Write($"Cannot find the virtual cable: {e.Message}");
        }
    }

    private async void ApplyDevices()
    {
        string? monitor = Settings.MonitorEnabled && Settings.MonitorDeviceId != Settings.OutputDeviceId
            ? Settings.MonitorDeviceId
            : null;
        await Engine.ConfigureAsync(new EngineConfig(
            Settings.InputDeviceId, Settings.OutputDeviceId, monitor, Settings.RawCapture, Settings.LowLatency));
    }

    // 処理の開始と停止

    public async Task ToggleEngineAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try
        {
            if (IsStarted)
            {
                IsStarted = false;
                await Engine.StopAsync();
            }
            else
            {
                IsStarted = true;
                IsBatteryLow = false;
                Engine.Processor.SetBatteryLow(false);
                await Engine.StartAsync();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnStatusChanged(EngineStatus status)
    {
        _log.Write($"Engine: {status.State} {status.Error} {status.Detail}");
        LogCounters();
        IsRunning = status.State == EngineState.Running;
        Error = status.Error;
        UpdateStatusTexts();
    }

    /// <summary>音切れの回数が増えていれば記録する。</summary>
    public void LogCounters()
    {
        int underruns = Engine.Underruns, overruns = Engine.Overruns;
        if (underruns != _loggedUnderruns || overruns != _loggedOverruns)
            _log.Write($"Buffer: {underruns} underruns, {overruns} overruns");
        _loggedUnderruns = underruns;
        _loggedOverruns = overruns;
    }

    private void UpdateStatusTexts()
    {
        var status = Engine.Status;
        StatusText = Loc.Get("Engine_" + status.State);
        string error = status.Error == EngineError.None ? "" : Loc.Get("Error_" + status.Error);
        ErrorText = status.Error == EngineError.Unknown ? $"{error}\n{status.Detail}" : error;
        InputName = Settings.InputDeviceId is null
            ? Loc.Get("Device_DefaultMicrophone")
            : NameOf(CaptureDevices, Settings.InputDeviceId);
        OutputName = NameOf(RenderDevices, Settings.OutputDeviceId);
    }

    private static string NameOf(IReadOnlyList<AudioDevice> devices, string? id) =>
        devices.FirstOrDefault(d => d.Id == id)?.Name ?? Loc.Get("Device_NotFound");

    // キーの割り当て

    /// <summary>割り当ての変更中は、押したキーで動作しないようにする。</summary>
    public bool HotkeysSuspended { get => _hotkeysSuspended; set => _hotkeysSuspended = value; }

    private void ApplyHotkeys() => _hotkeys.SetBindings(
    [
        (HotkeyAction.Ptt, Settings.PttKey),
        (HotkeyAction.Scenario, Settings.ScenarioKey),
        (HotkeyAction.Doubling, Settings.DoublingKey),
        (HotkeyAction.Battery, Settings.BatteryKey),
        (HotkeyAction.Engine, Settings.EngineKey),
    ]);

    // キー入力の専用スレッドから呼ばれる。遅れを避けるため、送信は UI スレッドを通さない。
    private void OnHotkey(HotkeyAction action, bool pressed)
    {
        if (_hotkeysSuspended && pressed)
            return;
        switch (action)
        {
            case HotkeyAction.Ptt:
                Engine.Processor.SetPttPressed(pressed);
                break;
            case HotkeyAction.Doubling:
                Engine.Processor.SetDoublingPressed(pressed);
                break;
            case HotkeyAction.Scenario when pressed:
                _dispatcher.TryEnqueue(ToggleScenario);
                break;
            case HotkeyAction.Battery when pressed:
                _dispatcher.TryEnqueue(ToggleBattery);
                break;
            case HotkeyAction.Engine when pressed:
                _dispatcher.TryEnqueue(async () => await ToggleEngineAsync());
                break;
        }
    }

    // 演出

    public void ToggleScenario()
    {
        if (Engine.Processor.CurrentScenario is null)
            Engine.Processor.StartScenario(Settings.Scenario);
        else
            Engine.Processor.StopScenario();
    }

    public void ToggleBattery()
    {
        IsBatteryLow = !IsBatteryLow;
        Engine.Processor.SetBatteryLow(IsBatteryLow);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _hotkeys.Dispose();
        Engine.Dispose();
        Devices.Dispose();
        _store.Dispose();
    }
}
