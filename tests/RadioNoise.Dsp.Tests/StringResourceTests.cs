using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RadioNoise.Dsp.Tests;

/// <summary>アプリの文言が両方の言語にそろっているかを、ソースと突き合わせて確かめる。</summary>
public class StringResourceTests
{
    private static string AppFolder([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../../src/RadioNoise.App"));

    private static Dictionary<string, string> Load(string language) =>
        XDocument.Load(Path.Combine(AppFolder(), "Strings", language, "Resources.resw")).Root!
            .Elements("data").ToDictionary(e => (string)e.Attribute("name")!, e => (string)e.Element("value")!);

    private static IEnumerable<string> Sources(string pattern) =>
        Directory.EnumerateFiles(AppFolder(), pattern, SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"))
            .SelectMany(File.ReadLines)
            .Where(line => !line.TrimStart().StartsWith("//"));

    [Fact]
    public void BothLanguagesHaveTheSameKeysAndPlaceholders()
    {
        var ja = Load("ja-JP");
        var en = Load("en-US");
        Assert.Equal(ja.Keys.Order(), en.Keys.Order());
        foreach (var (key, text) in ja)
        {
            Assert.NotEqual("", text);
            Assert.NotEqual("", en[key]);
            Assert.Equal(
                Regex.Matches(text, @"\{\d").Select(m => m.Value).Order(),
                Regex.Matches(en[key], @"\{\d").Select(m => m.Value).Order());
        }
    }

    [Fact]
    public void EveryUsedKeyExists()
    {
        var used = new HashSet<string>();
        foreach (string line in Sources("*.xaml"))
        {
            foreach (Match m in Regex.Matches(line, @"l:Text Key=(\w+)"))
                used.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(line, @"KeyBindingBox Action=""(\w+)"""))
                used.Add("Key_" + m.Groups[1].Value);
        }
        foreach (string line in Sources("*.cs"))
            foreach (Match m in Regex.Matches(line, @"""((?:[A-Z][A-Za-z]+_\w+)|AppName|LanguageCode)""(?!\s*\+)"))
                used.Add(m.Groups[1].Value);

        string Strip(string key) => key[(key.IndexOf('.') + 1)..];
        used.UnionWith(ParameterCatalog.Numeric.Select(p => "P_" + Strip(p.Key)));
        used.UnionWith(ParameterCatalog.Toggles.Select(p => "P_" + Strip(p.Key)));
        used.UnionWith(["P_Speed", "P_Interference", "Key_Mouse1", "Key_Mouse2", "Key_Mouse3"]);
        foreach (var choice in ParameterCatalog.Choices)
        {
            used.Add("P_" + Strip(choice.Key));
            used.UnionWith(choice.Options.Select(o => $"O_{Strip(choice.Key)}_{o}"));
        }
        used.UnionWith(Enum.GetNames<TxState>().Select(n => "Tx_" + n));
        used.UnionWith(Enum.GetNames<ScenarioId>().Select(n => "Scenario_" + n));
        used.UnionWith(Enum.GetNames<AppTheme>().Select(n => "Theme_" + n));
        used.UnionWith(Enum.GetNames<HotkeyAction>().Select(n => "Key_" + n));
        // RadioNoise.Audio の EngineState と EngineError。このテストは Linux でも動くので参照しない。
        used.UnionWith(["Engine_Stopped", "Engine_Starting", "Engine_Running", "Engine_Stopping", "Engine_WaitingForDevice", "Engine_Failed"]);
        used.UnionWith(["Error_NoInput", "Error_NoOutput", "Error_MicrophoneDenied", "Error_DeviceLost", "Error_DeviceBusy", "Error_Unknown"]);

        var defined = Load("ja-JP").Keys.ToHashSet();
        Assert.Empty(used.Except(defined).Order());
        Assert.Empty(defined.Except(used).Order());
    }

    [Fact]
    public void EveryParameterControlRefersToTheCatalog()
    {
        foreach (string line in Sources("*.xaml"))
        {
            foreach (Match m in Regex.Matches(line, @"c:Parameter(Slider|Toggle|Choice) Key=""([\w.]+)"""))
            {
                string key = m.Groups[2].Value;
                bool found = m.Groups[1].Value switch
                {
                    "Slider" => key is "Speed" or "Interference" || ParameterCatalog.Numeric.Any(p => p.Key == key),
                    "Toggle" => ParameterCatalog.Toggles.Any(p => p.Key == key),
                    _ => ParameterCatalog.Choices.Any(p => p.Key == key),
                };
                Assert.True(found, key);
            }
        }
    }
}
