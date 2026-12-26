using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace DbComparer.Core;

/// <summary>
/// Arayüz dili. Kaynak koddaki Türkçe metin aynı zamanda anahtardır; İngilizcesi en.json'dadır.
/// Aynı yazılıp farklı çevrilen metinler "yok##none" gibi ayrılır; ## sonrası gösterilmez.
/// </summary>
public static class L
{
    static Dictionary<string, string>? _map;
    /// <summary>Çevirisi bulunamayanlar; testler boş olduğunu denetler.</summary>
    public static ConcurrentDictionary<string, bool> Missing { get; } = new();
    public static bool IsEnglish => _map != null;
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("tr-TR");

    public static void Use(string language)
    {
        var en = language == "en";
        Culture = CultureInfo.GetCultureInfo(en ? "en-US" : "tr-TR");
        _map = en ? English() : null;
    }

    public static Dictionary<string, string> English()
    {
        using var s = typeof(L).Assembly.GetManifestResourceStream("en.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s)!;
    }

    public static string T(string key)
    {
        if (_map != null)
        {
            if (_map.TryGetValue(key, out var v)) return v;
            Missing[key] = true;
        }
        var i = key.IndexOf("##", StringComparison.Ordinal);
        return i < 0 ? key : key[..i];
    }

    public static string F(FormattableString s) => string.Format(Culture, T(s.Format), s.GetArguments());
}
