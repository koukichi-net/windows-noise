using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using RadioNoise.App.Services;
using RadioNoise.Audio;

namespace RadioNoise.App.Pages;

public sealed partial class DevicesPage : Page
{
    private const int DiagnosticsIntervalMs = 500;
    private static readonly AudioDevice DefaultMicrophone = new("", Loc.Get("Device_DefaultMicrophone"));

    private MainWindow _window = null!;
    private bool _refreshing;
    private long _lastDiagnostics;

    public DevicesPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            App.Model.Changed += Refresh;
            App.Model.Tick += UpdateDiagnostics;
            Refresh();
            UpdateDiagnostics();
        };
        Unloaded += (_, _) =>
        {
            App.Model.Changed -= Refresh;
            App.Model.Tick -= UpdateDiagnostics;
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => _window = (MainWindow)e.Parameter;

    private void Refresh()
    {
        _refreshing = true;
        var model = App.Model;
        var settings = model.Settings;
        Fill(InputBox, [DefaultMicrophone, .. model.CaptureDevices], settings.InputDeviceId ?? "");
        Fill(OutputBox, model.RenderDevices, settings.OutputDeviceId);
        // 仮想マイクの出力先と同じデバイスは、モニターに選べない。
        Fill(MonitorBox, [.. model.RenderDevices.Where(d => d.Id != settings.OutputDeviceId)], settings.MonitorDeviceId);
        MonitorSwitch.IsOn = settings.MonitorEnabled;
        MonitorGain.Value = settings.MonitorGainDb;
        RawSwitch.IsOn = settings.RawCapture;
        LowLatencySwitch.IsOn = settings.LowLatency;
        CableBar.Visibility = model.IsCableMissing ? Visibility.Visible : Visibility.Collapsed;
        _refreshing = false;
    }

    private static void Fill(ComboBox box, IReadOnlyList<AudioDevice> devices, string? selected)
    {
        if (box.ItemsSource is not IReadOnlyList<AudioDevice> current || !current.SequenceEqual(devices))
            box.ItemsSource = devices;
        box.SelectedItem = devices.FirstOrDefault(d => d.Id == selected);
    }

    private void UpdateDiagnostics()
    {
        long now = Environment.TickCount64;
        if (now - _lastDiagnostics < DiagnosticsIntervalMs)
            return;
        _lastDiagnostics = now;
        var engine = App.Model.Engine;
        string text = App.Model.IsRunning
            ? Loc.Format("Devices_DiagnosticsFormat", engine.LatencyMs, engine.Underruns, engine.Overruns, engine.Processor.Meters.LoadPercent, engine.BufferTargetMs)
            : Loc.Get("Engine_Stopped");
        if (DiagnosticsText.Text != text)
            DiagnosticsText.Text = text;
    }

    private void OnInputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && InputBox.SelectedItem is AudioDevice device)
            App.Model.UpdateSettings(s => s with { InputDeviceId = device.Id.Length == 0 ? null : device.Id });
    }

    private void OnOutputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && OutputBox.SelectedItem is AudioDevice device)
            App.Model.UpdateSettings(s => s with { OutputDeviceId = device.Id });
    }

    private void OnMonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && MonitorBox.SelectedItem is AudioDevice device)
            App.Model.UpdateSettings(s => s with { MonitorDeviceId = device.Id });
    }

    private void OnMonitorToggled(object sender, RoutedEventArgs e)
    {
        if (!_refreshing)
            App.Model.UpdateSettings(s => s with { MonitorEnabled = MonitorSwitch.IsOn });
    }

    private void OnMonitorGainChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_refreshing)
            App.Model.UpdateSettings(s => s with { MonitorGainDb = e.NewValue });
    }

    private void OnRawToggled(object sender, RoutedEventArgs e)
    {
        if (!_refreshing)
            App.Model.UpdateSettings(s => s with { RawCapture = RawSwitch.IsOn });
    }

    private void OnLowLatencyToggled(object sender, RoutedEventArgs e)
    {
        if (!_refreshing)
            App.Model.UpdateSettings(s => s with { LowLatency = LowLatencySwitch.IsOn });
    }

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        App.Model.RefreshDevices();
        App.Model.SelectVirtualCable();
    }

    private async void OnGuide(object sender, RoutedEventArgs e) => await _window.ShowGuideAsync();
}
