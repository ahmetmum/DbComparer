using System.Security.Cryptography;
using System.Text;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.Core.Data;

public enum MaskKind { Email, Name, Digits, Text, Null }

/// <summary>
/// Kişisel veriyi geri döndürülemez ama hep aynı sahte değere çevirir (HMAC). Aynı değer her tabloda ve her
/// aktarımda aynı sonucu verir; tekrar aktarımda gereksiz güncelleme çıkmaz. Anahtar bu bilgisayarda kalır.
/// </summary>
public sealed class DataMask(byte[] key)
{
    static readonly string[] First = ["Ada", "Alp", "Arda", "Asya", "Ayla", "Baran", "Beril", "Bora", "Cem", "Defne", "Deniz", "Derya", "Ece", "Efe", "Ekin", "Elif", "Emre", "Esra", "Evren", "Ferda",
        "Gizem", "Hakan", "Irmak", "Kaan", "Kerem", "Lale", "Mert", "Mina", "Naz", "Onur", "Ozan", "Pelin", "Rana", "Selin", "Sema", "Sinan", "Tuna", "Umut", "Yasemin", "Zeynep"];
    static readonly string[] Last = ["Acar", "Akman", "Aksoy", "Arslan", "Aydin", "Bulut", "Candan", "Demir", "Dogan", "Duman", "Erdem", "Eren", "Gunes", "Kaplan", "Kara", "Kaya", "Koc", "Korkmaz", "Kurt", "Oral",
        "Ozkan", "Polat", "Sahin", "Sezer", "Tekin", "Toprak", "Tunc", "Turan", "Uysal", "Uzun", "Yalcin", "Yaman", "Yavuz", "Yildiz", "Yilmaz", "Yucel"];

    /// <summary>Bu Windows hesabına ait anahtar; yoksa üretilir.</summary>
    public static DataMask Local()
    {
        var path = Path.Combine(AppPaths.Root, "mask.key");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(path, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        }
        return new(Convert.FromHexString(File.ReadAllText(path).Trim()));
    }

    public string? Apply(string? value, MaskKind kind, ColumnDef c)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        if (kind == MaskKind.Null) return null;
        var h = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{kind}\n{value.TrimEnd()}"));
        var hex = Convert.ToHexString(h).ToLowerInvariant();
        var max = MaxLength(c.Type);
        if (kind == MaskKind.Digits)
        {
            // Uzunluk ve biçim korunur: "+90 (532) 111" → "+37 (904) 268"
            var i = 0;
            return string.Create(value.Length, value, (span, v) => { for (var n = 0; n < v.Length; n++) span[n] = char.IsAsciiDigit(v[n]) ? (char)('0' + (h[i % 32] + 7 * (i++ / 32)) % 10) : v[n]; });
        }
        var text = kind switch
        {
            MaskKind.Email => $"u{hex[..16]}@example.com",
            MaskKind.Name => First[BitConverter.ToUInt16(h, 0) % First.Length] + (value.Trim().Contains(' ') ? " " + Last[BitConverter.ToUInt16(h, 2) % Last.Length] : ""),
            _ => hex[..16],
        };
        // Sığmayan e-posta kesilirse benzersizliği kaybolur; yalnızca özet kalsın.
        if (text.Length > max) text = kind == MaskKind.Email ? hex[..Math.Min(max, 64)] : text[..max];
        // SQL Server char(n) değerini boşlukla doldurup döndürür; sonraki karşılaştırmada fark görünmesin.
        return c.Type.StartsWith("char(", StringComparison.OrdinalIgnoreCase) || c.Type.StartsWith("nchar(", StringComparison.OrdinalIgnoreCase) ? text.PadRight(value.Length > text.Length && value.Length == max ? max : 0) : text;
    }

    static int MaxLength(string type) => type.Split('(') is [_, var n] && int.TryParse(n.TrimEnd(')').Split(' ')[0], out var x) ? x : int.MaxValue;

    public static bool IsText(ColumnDef c) => c.Type.Split('(')[0] is "VARCHAR2" or "NVARCHAR2" or "CHAR" or "NCHAR" or "CLOB" or "NCLOB" or "text" or "bpchar" or "character" or "character varying" or "varchar" or "nvarchar" or "char" or "nchar" or "ntext" or "tinytext" or "mediumtext" or "longtext" or "public.citext" or "citext";

    // ---- "eposta: email, ad: name" yazımı

    public static Dictionary<string, MaskKind> Parse(string? text)
    {
        var r = new Dictionary<string, MaskKind>();
        foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = part.LastIndexOf(':');
            if (at < 1 || !Enum.TryParse<MaskKind>(part[(at + 1)..].Trim(), true, out var kind) || !Enum.IsDefined(kind) || char.IsAsciiDigit(part[(at + 1)..].Trim()[0]))
                throw new FormatException(L.F($"Maskeleme anlaşılamadı: '{part}'. Örnek: eposta: email, ad: name (email, name, digits, text, null)"));
            r[part[..at].Trim()] = kind;
        }
        return r;
    }

    public static string Format(IEnumerable<KeyValuePair<string, MaskKind>> masks) => string.Join(", ", masks.Select(m => $"{m.Key}: {m.Value.ToString().ToLowerInvariant()}"));

    /// <summary>Kolon adına bakarak kişisel veri taşıyabilecekleri önerir; kesin değildir.</summary>
    public static Dictionary<string, MaskKind> Suggest(TableDef t)
    {
        var fixedCols = t.Constraints.Where(k => k.Kind is ConstraintKind.PrimaryKey or ConstraintKind.ForeignKey).SelectMany(k => k.Columns).ToHashSet();
        var person = Renames.Words(t.Name).Any(w => People.Contains(w.TrimEnd('s')) || People.Contains(w));
        var r = new Dictionary<string, MaskKind>();
        foreach (var c in t.Columns.Where(c => c.Generated == null && c.Identity == null && !fixedCols.Contains(c.Name)))
        {
            var w = Renames.Words(c.Name).ToHashSet();
            var id = string.Concat(Renames.Words(c.Name));
            bool Any(params string[] x) => x.Any(w.Contains);
            MaskKind? kind =
                Any("email", "eposta", "mail") || id.Contains("eposta") ? MaskKind.Email
                : Any("phone", "tel", "telefon", "gsm", "mobile", "cep", "fax", "faks") || Any("tckn", "ssn", "iban", "passport", "pasaport", "vkn") || id is "tcno" or "tckimlik" or "tckimlikno" or "kimlikno" or "nationalid" or "identityno" or "taxno" or "vergino" ? MaskKind.Digits
                : id is "firstname" or "lastname" or "fullname" or "middlename" or "surname" or "soyad" or "soyadi" or "adsoyad" or "adisoyadi" || person && id is "name" or "ad" or "adi" || Any("customer", "contact", "musteri") && Any("name", "ad", "adi") ? MaskKind.Name
                : Any("password", "parola", "sifre", "secret", "token", "address", "adres", "adress") ? MaskKind.Text
                : Any("birth", "birthdate", "birthday", "dogum") || id.StartsWith("dogumtarih") ? MaskKind.Null : null;
            if (kind is { } k && (IsText(c) ? k != MaskKind.Null : c.Nullable && c.Type is not ("boolean" or "bit") && k is MaskKind.Null or MaskKind.Digits)) r[c.Name] = IsText(c) ? k : MaskKind.Null;
            else if (kind == MaskKind.Null && IsText(c)) r[c.Name] = MaskKind.Text;
        }
        return r;
    }

    static readonly HashSet<string> People = ["user", "customer", "person", "people", "employee", "contact", "member", "patient", "student", "client", "account", "kullanici", "musteri", "personel", "calisan", "uye", "hasta", "ogrenci", "kisi"];
}
