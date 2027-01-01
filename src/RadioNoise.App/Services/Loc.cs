using Microsoft.UI.Xaml.Markup;
using Microsoft.Windows.ApplicationModel.Resources;

namespace RadioNoise.App.Services;

/// <summary>Strings フォルダーの .resw から文字列を引く。</summary>
internal static class Loc
{
    private static readonly ResourceLoader Loader = new();

    public static string Get(string key)
    {
        string text = Loader.GetString(key);
        return text.Length > 0 ? text : key;
    }

    public static string Format(string key, params object[] args) => string.Format(Get(key), args);

    /// <summary>パラメーターの表示名。混信波 1 と 2 は同じ名前を使う。</summary>
    public static string Parameter(string key) => Get("P_" + Strip(key));

    public static string Option(string key, string option) => Get($"O_{Strip(key)}_{option}");

    private static string Strip(string key) => key[(key.IndexOf('.') + 1)..];
}

/// <summary>XAML から文字列を引く。例: Text="{l:Text Key=Home_Start}"</summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class TextExtension : MarkupExtension
{
    public string Key { get; set; } = "";

    protected override object ProvideValue() => Loc.Get(Key);
}
