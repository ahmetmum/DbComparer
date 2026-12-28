using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbComparer.Core.Schema;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

namespace DbComparer.Core.Connections;

/// <summary>Connection string'den okunan alanlar. null: metinde yok, var olan değer korunabilir.</summary>
/// <param name="Port">null: motorun varsayılanı.</param>
public sealed record ImportedConnection(string Host, int? Port, string? Database, string? User, string? Password, bool? UseWindowsAuth, bool Encrypt, bool TrustServerCertificate)
{
    /// <summary>Kaydın kendi metni parolayı da yazardı.</summary>
    public override string ToString() => $"{Host}:{Port}/{Database}";
}

/// <summary>
/// .NET connection string'ini, PostgreSQL ve MySQL'de adres (postgresql://…) biçimini de okur.
/// Sürücülerin hata metinleri parolanın bir parçasını içerebilir; bu yüzden dışarı yalnızca kendi mesajlarımız çıkar.
/// </summary>
public static partial class ConnectionStringImport
{
    /// <exception cref="FormatException">Metin okunamadı ya da başka bir motora ait; mesajı kullanıcıya gösterilebilir.</exception>
    public static ImportedConnection Parse(DbEngine engine, string? text)
    {
        text = Unwrap(text ?? "");
        if (text.Length == 0) throw new FormatException(L.T("Connection string'i yapıştır."));
        if (Read(engine, text) is { } c) return c;
        var others = Enum.GetValues<DbEngine>().Where(e => e != engine && Fits(e, text)).Select(SqlDialect.EngineName).ToList();
        throw new FormatException(others.Count > 0
            ? L.F($"Bu metin {string.Join(" / ", others)} için yazılmış; bu workspace {SqlDialect.EngineName(engine)} kullanıyor.")
            : L.T("Connection string okunamadı. Yazım hatası, tanınmayan bir seçenek ya da eksik sunucu adı olabilir."));
    }

    static bool Fits(DbEngine e, string text)
    {
        try { return Read(e, text) != null; }
        catch (FormatException) { return true; } // o motorun metni, ama desteklenmeyen bir özelliği var
    }

    /// <summary>appsettings.json'dan tırnaklarıyla kopyalanan değerde ters bölüler de kaçışlıdır.</summary>
    static string Unwrap(string text)
    {
        text = text.Trim().TrimEnd(',');
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"') return text;
        try { return JsonSerializer.Deserialize<string>(text)!.Trim(); }
        catch (JsonException) { return text[1..^1].Trim(); }
    }

    /// <returns>null: metin bu motora uymuyor.</returns>
    static ImportedConnection? Read(DbEngine engine, string text)
    {
        ImportedConnection? c;
        if (Scheme().IsMatch(text)) c = FromUrl(engine, text);
        else
        {
            try
            {
                c = engine switch
                {
                    DbEngine.PostgreSql => Postgres(new(text)),
                    DbEngine.MySql => MySql(new(text)),
                    DbEngine.Oracle => Oracle(new(text)),
                    _ => SqlServer(new(text)),
                };
            }
            catch (UnsupportedException) { throw; }
            catch (Exception) { return null; } // her sürücü geçersiz metne başka türde hata verir
        }
        // Noktalı virgül yerine boşlukla ayrılmış metinde parola başka bir alanın içinde kalabilir; ekranda görünmesin.
        return c == null || !HostName().IsMatch(c.Host) || engine != DbEngine.PostgreSql && c.Host.Contains('/')
            || c.Port is < 1 or > 65535 || c.Database?.Contains('=') == true || c.User?.Contains('=') == true ? null : c;
    }

    static ImportedConnection Postgres(NpgsqlConnectionStringBuilder b)
    {
        var (host, port) = HostPort(b.Host);
        return new(host, port ?? b.Port, Text(b.Database), Text(b.Username), Text(b.Password), null,
            b.SslMode is SslMode.Require or SslMode.VerifyCA or SslMode.VerifyFull, b.SslMode == SslMode.Require);
    }

    static ImportedConnection MySql(MySqlConnectionStringBuilder b)
    {
        var (host, port) = HostPort(b.Server);
        var encrypt = b.SslMode is MySqlSslMode.Required or MySqlSslMode.VerifyCA or MySqlSslMode.VerifyFull;
        // Şifresiz bağlantıda aynı kutu sunucunun açık anahtarını istemeye izin verir.
        return new(host, port ?? checked((int)b.Port), Text(b.Database), Text(b.UserID), Text(b.Password), null,
            encrypt, encrypt ? b.SslMode == MySqlSslMode.Required : b.AllowPublicKeyRetrieval);
    }

    static ImportedConnection SqlServer(SqlConnectionStringBuilder b)
    {
        if (b.Authentication is not (SqlAuthenticationMethod.NotSpecified or SqlAuthenticationMethod.SqlPassword))
            throw new UnsupportedException(L.T("Microsoft Entra ID ile giriş desteklenmiyor; SQL Server ya da Windows kimlik doğrulaması kullan."));
        var host = b.DataSource.Trim();
        if (host.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) host = host[4..].Trim();
        int? port = null;
        if (host.LastIndexOf(',') is >= 0 and var i) (port, host) = (int.Parse(host[(i + 1)..]), host[..i].Trim());
        return new(host, port, Text(b.InitialCatalog), Text(b.UserID), Text(b.Password),
            b.IntegratedSecurity ? true : b.UserID.Length > 0 ? false : null, b.Encrypt != SqlConnectionEncryptOption.Optional, b.TrustServerCertificate);
    }

    static ImportedConnection? Oracle(OracleConnectionStringBuilder b)
    {
        var source = b.DataSource.Trim();
        string host;
        string? port, service;
        bool encrypt, trust;
        if (source.StartsWith('('))
        {
            string? One(string key)
            {
                var m = Regex.Matches(source, $@"\(\s*{key}\s*=\s*([^()]*?)\s*\)", RegexOptions.IgnoreCase);
                return m.Count > 1 ? throw ManyHosts() : m.Count == 1 ? m[0].Groups[1].Value : null;
            }
            (host, port, service) = (One("HOST") ?? "", One("PORT"), One("SERVICE_NAME"));
            if (service == null && One("SID") != null) throw new UnsupportedException(L.T("SID ile bağlantı desteklenmiyor; SERVICE_NAME içeren bir connection string kullan."));
            encrypt = "TCPS".Equals(One("PROTOCOL"), StringComparison.OrdinalIgnoreCase);
            trust = Off(One("SSL_SERVER_DN_MATCH"));
        }
        else
        {
            var m = EasyConnect().Match(source);
            if (!m.Success) return source.Contains(',') ? throw ManyHosts() : null;
            string? Part(string name) => m.Groups[name] is { Success: true, Value: var v } ? v : null;
            (host, port, service) = (m.Groups["host"].Value.Trim('[', ']'), Part("port"), Part("service"));
            if (port == null && service == null)
                throw new UnsupportedException(L.T("tnsnames.ora takma adı desteklenmiyor; Data Source'u sunucu:port/servis biçiminde yaz."));
            encrypt = m.Groups["tcps"].Success;
            trust = Off(DnMatch().Match(source) is { Success: true } d ? d.Groups[1].Value : null);
        }
        return new(host, port == null ? null : int.Parse(port), Text(service), Text(b.UserID), Text(b.Password), null, encrypt, encrypt && trust);
    }

    static ImportedConnection? FromUrl(DbEngine engine, string text)
    {
        var scheme = Scheme().Match(text).Groups[1].Value.ToLowerInvariant();
        if (engine != scheme switch { "postgres" or "postgresql" => DbEngine.PostgreSql, "mysql" or "mariadb" => DbEngine.MySql, _ => (DbEngine?)null }) return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u)) return null;
        var login = u.UserInfo.Split(':', 2);
        string? Part(string? s) => Text(s == null ? null : Uri.UnescapeDataString(s));
        bool encrypt = false, trust = false;
        foreach (var pair in u.Query.TrimStart('?').Split('&'))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length != 2) continue;
            var value = Plain(kv[1]);
            if (Plain(kv[0]) is not ("sslmode" or "ssl")) continue;
            encrypt = value is "require" or "required" or "verifyca" or "verifyfull" or "verifyidentity" or "true" or "1";
            trust = value is "require" or "required";
        }
        return new(u.Host.Trim('[', ']'), u.Port > 0 ? u.Port : engine == DbEngine.MySql ? 3306 : 5432, Part(u.AbsolutePath.Trim('/')), Part(login[0]), Part(login.ElementAtOrDefault(1)), null, encrypt, trust);
    }

    /// <summary>Sunucu adına "ad:port" yazılabilir; birden çok ':' varsa IPv6 adresidir.</summary>
    static (string, int?) HostPort(string? host)
    {
        host = host?.Trim() ?? "";
        if (host.Contains(',')) throw ManyHosts();
        if (host.StartsWith('[') && host.IndexOf(']') is > 0 and var end)
            return (host[1..end], end + 1 < host.Length ? int.Parse(host[(end + 2)..]) : null);
        return host.Split(':') is [var h, var p] && int.TryParse(p, out var n) ? (h, n) : (host, null);
    }

    static UnsupportedException ManyHosts() => new(L.T("Birden çok sunucu içeren connection string desteklenmiyor; tek sunucu bırak."));
    static string? Text(string? s) => string.IsNullOrEmpty(s) ? null : s;
    static string Plain(string s) => s.Replace("-", "").Replace("_", "").ToLowerInvariant();
    static bool Off(string? s) => s?.ToLowerInvariant() is "no" or "off" or "false";

    /// <summary>Metin bu motora ait ama uygulamanın bağlanamayacağı bir özellik kullanıyor.</summary>
    sealed class UnsupportedException(string message) : FormatException(message);

    [GeneratedRegex(@"^([a-z][a-z0-9]*)(?:\+[a-z0-9]+)?://", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();

    [GeneratedRegex(@"^[^\s=;@,]+$")]
    private static partial Regex HostName();

    [GeneratedRegex(@"^(?:(?<tcps>tcps):|tcp:)?(?://)?(?<host>\[[0-9a-f:.]+\]|[^\s:/\\,()?\[\]]+)(?::(?<port>\d+))?(?:/(?<service>[^:/?\s]+)?(?::\w+)?(?:/\w+)?)?(?:\?.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex EasyConnect();

    [GeneratedRegex(@"[?&]ssl_server_dn_match=(\w+)", RegexOptions.IgnoreCase)]
    private static partial Regex DnMatch();
}
