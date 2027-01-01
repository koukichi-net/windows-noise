using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RadioNoise.App.Services;
using Windows.System;

namespace RadioNoise.App.Pages;

/// <summary>初回の手引き(仕様 8.6 節、14.4 節)。</summary>
internal sealed partial class GuideDialog : ContentDialog
{
    public GuideDialog(AppModel model)
    {
        Title = Loc.Get("Guide_Title");
        CloseButtonText = Loc.Get("Common_Close");
        DefaultButton = ContentDialogButton.Close;

        var content = new StackPanel { Spacing = 12 };
        if (model.IsCableMissing)
        {
            content.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = Loc.Get("Devices_NoCable"),
                Message = Loc.Get("Guide_Install"),
            });
            PrimaryButtonText = Loc.Get("Guide_OpenSite");
            DefaultButton = ContentDialogButton.Primary;
            PrimaryButtonClick += async (_, _) => await Launcher.LaunchUriAsync(new Uri("https://www.vb-cable.com"));
        }

        AddSteps(content, "Guide_Chat", "Guide_SelectCable", "Guide_DisableSuppression", "Guide_NotDefault", "Guide_UseMonitor");
        AddSteps(content, "Guide_Valorant", "Guide_ValorantCheck", "Guide_ValorantDevice", "Guide_ValorantPtt", "Guide_ValorantManners");
        Content = new ScrollViewer { Content = content, Padding = new Thickness(0, 0, 16, 0) };
    }

    private static void AddSteps(StackPanel content, string title, params string[] steps)
    {
        content.Children.Add(new TextBlock
        {
            Text = Loc.Get(title),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            Margin = new Thickness(0, 8, 0, 0),
        });
        for (int i = 0; i < steps.Length; i++)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = $"{i + 1}." });
            var text = new TextBlock { Text = Loc.Get(steps[i]), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            content.Children.Add(row);
        }
    }
}
