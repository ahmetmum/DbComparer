using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Workspaces;

/// <summary>Ekiple/git ile paylaşılabilen çalışma alanı. Bu dosyaya parola YAZILMAZ.</summary>
public sealed class Workspace
{
    public const string Extension = ".dbcmp";

    public int FormatVersion { get; set; } = 1;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = L.T("Yeni workspace");
    public DbEngine Engine { get; set; }
    public List<EnvironmentConfig> Environments { get; set; } = [];
    public Dictionary<string, DataTableSettings> DataTables { get; set; } = [];
    /// <summary>"Yeniden adlandırma değil" denen eşleşmeler.</summary>
    public HashSet<string> RejectedRenames { get; set; } = [];
    /// <summary>EF Core projesinin klasörü; mümkünse workspace dosyasına göre göreli saklanır.</summary>
    public string? EfProjectPath { get; set; }
    public string? EfStartupPath { get; set; }
    public string? EfContext { get; set; }
    /// <summary>Geçici veritabanının açılacağı sunucuyu belirleyen ortam; prod olamaz.</summary>
    public Guid? EfShadowEnvironment { get; set; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }

    public static Workspace Load(string path)
    {
        var w = JsonSerializer.Deserialize<Workspace>(File.ReadAllText(path), Json)
                ?? throw new InvalidDataException(L.T("Workspace dosyası boş."));
        if (w.FormatVersion > 1)
            throw new InvalidDataException(L.T("Bu workspace daha yeni bir DbComparer sürümüyle kaydedilmiş."));
        return w;
    }
}

public sealed class EnvironmentConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Host { get; set; } = "localhost";
    public int? Port { get; set; }
    public string Database { get; set; } = "";
    public string User { get; set; } = "";
    /// <summary>Yalnızca Oracle: karşılaştırılacak şema; boşsa kullanıcının kendi şeması.</summary>
    public string? Schema { get; set; }
    public bool UseWindowsAuth { get; set; }
    public bool Encrypt { get; set; }
    public bool TrustServerCertificate { get; set; }
    public bool IsProduction { get; set; }
    /// <summary>Dolu ise ortam bir sunucu değil, şema anlık görüntüsüdür (yol workspace dosyasına göre).</summary>
    public string? SnapshotFile { get; set; }
}

public sealed class DataTableSettings
{
    public bool Selected { get; set; }
    /// <summary>Boşsa birincil anahtar ya da ilk benzersiz index kullanılır.</summary>
    public List<string> KeyColumns { get; set; } = [];
    public List<string> IgnoredColumns { get; set; } = [];
    public string? Where { get; set; }
    /// <summary>"eposta: email, ad: name"</summary>
    public string? Masks { get; set; }
}

/// <summary>
/// Parolalar: varsayılan olarak yalnızca oturum belleğinde. Kullanıcı isterse Windows'ta DPAPI ile
/// (yalnızca o Windows kullanıcısının açabileceği biçimde) bu bilgisayarda saklanır.
/// </summary>
public sealed class PasswordStore
{
    readonly string _path;
    readonly Dictionary<Guid, string> _session = [];
    Dictionary<Guid, string> _saved = [];

    public PasswordStore(string? directory = null)
    {
        directory ??= AppPaths.Root;
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "secrets.json");
        try
        {
            if (File.Exists(_path))
                _saved = JsonSerializer.Deserialize<Dictionary<Guid, string>>(File.ReadAllText(_path)) ?? [];
        }
        catch (JsonException) { _saved = []; }
    }

    public static bool CanPersist => OperatingSystem.IsWindows();
    public bool IsPersisted(Guid env) => _saved.ContainsKey(env);

    public string? Get(Guid env)
    {
        if (_session.TryGetValue(env, out var p)) return p;
        if (!OperatingSystem.IsWindows() || !_saved.TryGetValue(env, out var enc)) return null;
        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(enc), env.ToByteArray(), DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }

    public void Set(Guid env, string password, bool persist)
    {
        _session[env] = password;
        if (persist && OperatingSystem.IsWindows())
            _saved[env] = Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(password), env.ToByteArray(), DataProtectionScope.CurrentUser));
        else if (!_saved.Remove(env)) return;
        File.WriteAllText(_path, JsonSerializer.Serialize(_saved));
    }

    public void Forget(Guid env)
    {
        _session.Remove(env);
        if (_saved.Remove(env)) File.WriteAllText(_path, JsonSerializer.Serialize(_saved));
    }
}

public static class AppPaths
{
    public static string Root => Environment.GetEnvironmentVariable("DBCOMPARER_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DbComparer");
    /// <summary>Her aktarımdan önce geri alma bilgisi buraya yazılır.</summary>
    public static string Backups => Path.Combine(Root, "backups");
}
