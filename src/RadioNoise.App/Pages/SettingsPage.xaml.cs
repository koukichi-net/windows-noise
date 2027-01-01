using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RadioNoise.App.Services;
using RadioNoise.Dsp;

namespace RadioNoise.App.Pages;

public sealed partial class SettingsPage : Page
{
    private static readonly string[] Languages = ["", "ja-JP", "en-US"];
    private bool _refreshing = true;

    public SettingsPage()
    {
        InitializeComponent();
        foreach (string theme in Enum.GetNames<AppTheme>())
            ThemeBox.Items.Add(Loc.Get("Theme_" + theme));
        LanguageBox.Items.Add(Loc.Get("Language_System"));
        LanguageBox.Items.Add("日本語");
        LanguageBox.Items.Add("English");
        MainsBox.Items.Add("50 Hz");
        MainsBox.Items.Add("60 Hz");
        VersionText.Text = $"{Loc.Get("AppName")} {typeof(App).Assembly.GetName().Version?.ToString(3)}";

        Loaded += (_, _) =>
        {
            App.Model.Changed += Refresh;
            Refresh();
        };
        Unloaded += (_, _) => App.Model.Changed -= Refresh;
    }

    private void Refresh()
    {
        _refreshing = true;
        var settings = App.Model.Settings;
        ThemeBox.SelectedIndex = (int)settings.Theme;
        LanguageBox.SelectedIndex = Math.Max(0, Array.IndexOf(Languages, settings.Language));
        MainsBox.SelectedIndex = settings.Parameters.MainsHz >= 55 ? 1 : 0;
        AutoStartSwitch.IsOn = settings.AutoStart;
        MinimizeSwitch.IsOn = settings.MinimizeToTray;
        CloseSwitch.IsOn = settings.CloseToTray;
        _refreshing = false;
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && ThemeBox.SelectedIndex >= 0)
            App.Model.UpdateSettings(s => s with { Theme = (AppTheme)ThemeBox.SelectedIndex });
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && LanguageBox.SelectedIndex >= 0)
            App.Model.UpdateSettings(s => s with { Language = Languages[LanguageBox.SelectedIndex] });
    }

    private void OnMainsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && MainsBox.SelectedIndex >= 0)
            App.Model.UpdateParameters(p => p with { MainsHz = MainsBox.SelectedIndex == 1 ? 60 : 50 });
    }

    private void OnToggled(object sender, RoutedEventArgs e)
    {
        if (!_refreshing)
        {
            App.Model.UpdateSettings(s => s with
            {
                AutoStart = AutoStartSwitch.IsOn,
                MinimizeToTray = MinimizeSwitch.IsOn,
                CloseToTray = CloseSwitch.IsOn,
            });
        }
    }
}
