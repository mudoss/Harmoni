using System;
using System.ComponentModel;

namespace Harmoni.Core;

/// <summary>Turkish/English UI strings. XAML binds to Loc.Instance[key]; changing the language refreshes every binding.</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    private string _lang = "en";
    public string Language => _lang;

    /// <param name="setting">"auto" follows the Windows display language.</param>
    public void SetLanguage(string setting)
    {
        var l = setting == "auto" ? SystemInfo.DetectLanguage() : (setting == "tr" ? "tr" : "en");
        if (l == _lang) return;
        _lang = l;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public string this[string key] => Get(key);
    public static string T(string key) => Instance.Get(key);
    public static string F(string key, params object[] args) => string.Format(Instance.Get(key), args);

    private string Get(string key)
    {
        if (!Strings.All.TryGetValue(key, out var v)) return "[" + key + "]";
        return _lang == "tr" ? v.Tr : v.En;
    }
}
