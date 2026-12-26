using System.Text.RegularExpressions;
using DbComparer.Core.Connections;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Ef;

public sealed class EfDriftResult
{
    /// <summary>Yalnızca migration'larla açıklanamayan farklar. Kaynak: migration'ların ürettiği, hedef: ortamın gerçek hali.</summary>
    public List<ObjectDiff> Diffs { get; init; } = [];
    public List<string> Notes { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>
/// Her ortam için, o ortama uygulanmış migration'lardan geçici bir veritabanı kurar ve ortamla karşılaştırır.
/// Ortamlar yalnızca okunur; geçici veritabanı iş bitince silinir.
/// </summary>
public static partial class EfDrift
{
    public const string ShadowPrefix = "dbcomparer_shadow_";

    /// <param name="server">Geçici veritabanının açılacağı sunucudaki bir ortam (CREATE DATABASE yetkisi gerekir).</param>
    public static async Task<List<EfDriftResult>> CheckAsync(EfProject project, DbConnector server, IReadOnlyList<(string name, DbConnector k)> envs,
        CompareOptions? options = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(L.T("EF projesi derleniyor…"));
        var code = await EfTool.ListMigrationsAsync(project, ct);
        if (code.Count == 0) throw new EfToolException(L.T("Projede hiç migration bulunamadı."));
        var shadows = new Dictionary<string, DbSchema>();
        var results = new List<EfDriftResult>();
        foreach (var (name, k) in envs)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                progress?.Report(L.F($"{name}: migration geçmişi okunuyor…"));
                var history = await EfMigrations.ReadHistoryAsync(k, ct);
                if (history == null || history.Applied.Count == 0) { results.Add(new() { Error = L.T("EF migration geçmişi yok; denetlenemedi.") }); continue; }
                var applied = code.Where(history.Applied.ContainsKey).ToList();
                var unknown = history.Applied.Keys.Except(code).Order(StringComparer.Ordinal).ToList();
                if (applied.Count == 0) { results.Add(new() { Error = L.T("Uygulanmış migration'ların hiçbiri bu projede yok. Proje ya da DbContext yanlış olabilir.") }); continue; }

                var key = string.Join('\n', applied);
                if (!shadows.TryGetValue(key, out var expected))
                {
                    progress?.Report(L.F($"{name}: {applied.Count} migration'dan geçici veritabanı kuruluyor…"));
                    var scripts = new List<string>();
                    foreach (var (from, to) in Ranges(code, applied)) scripts.Add(await EfTool.ScriptAsync(project, from, to, ct));
                    shadows[key] = expected = await BuildShadowAsync(server, scripts, ct);
                }
                progress?.Report(L.F($"{name}: karşılaştırılıyor…"));
                var actual = await SchemaReader.ReadAsync(k, ct);
                var notes = new List<string>();
                if (unknown.Count > 0) notes.Add(L.F($"Kodda olmayan migration'lar uygulanmış, etkileri 'elle değişiklik' gibi görünür: {string.Join(", ", unknown)}"));
                if (Major(expected.ServerVersion) != Major(actual.ServerVersion))
                    notes.Add(L.F($"Geçici veritabanının sunucu sürümü farklı ({expected.ServerVersion} / {actual.ServerVersion}); tanımların yazımı farklı görünebilir."));
                results.Add(new()
                {
                    Notes = notes,
                    // Roller ve yetkiler migration'larla yönetilmez.
                    Diffs = [.. SchemaComparer.Compare(expected, actual, new() { IgnoreWhitespace = options?.IgnoreWhitespace ?? true, IgnoreCollation = options?.IgnoreCollation ?? false, DetectRenames = false }).Diffs.Where(d => d.Key.Kind is not (ObjectKind.Role or ObjectKind.Permission))],
                });
            }
            // Projeyle ilgili hata tüm ortamlar için geçerlidir; yalnızca ortama özgü hatalar satırda kalsın.
            catch (Exception e) when (e is not (OperationCanceledException or EfToolException)) { results.Add(new() { Error = e.Message }); }
        }
        return results;
    }

    static string Major(string v) => v.Split('.')[0];

    /// <summary>Uygulananları kesintisiz aralıklara böler; atlanmış migration'lar geçici veritabanına da girmez.</summary>
    internal static IEnumerable<(string from, string to)> Ranges(List<string> code, IReadOnlyCollection<string> applied)
    {
        for (var i = 0; i < code.Count; i++)
        {
            if (!applied.Contains(code[i])) continue;
            var start = i;
            while (i + 1 < code.Count && applied.Contains(code[i + 1])) i++;
            yield return (start == 0 ? "0" : code[start - 1], code[i]);
        }
    }

    static async Task<DbSchema> BuildShadowAsync(DbConnector server, List<string> scripts, CancellationToken ct)
    {
        // Oracle'da geçici veritabanının karşılığı yeni bir kullanıcıdır; bunun için gereken yetki uygulama hesaplarında bulunmaz.
        if (server.Engine == DbEngine.Oracle) throw new EfToolException(L.T("Elle değişiklik denetimi Oracle'da desteklenmiyor."));
        var pg = server.Engine == DbEngine.PostgreSql;
        var name = ShadowPrefix + Guid.NewGuid().ToString("N")[..12];
        await using (var admin = await server.OpenAsync(ct))
        {
            try { await DbConnector.ExecAsync(admin, null, $"CREATE DATABASE {name}", ct); }
            catch (System.Data.Common.DbException e) { throw new EfToolException(L.F($"Geçici veritabanı açılamadı (seçilen sunucuda CREATE DATABASE yetkisi gerekir):\n{e.Message}"), e); }
        }
        try
        {
            var shadow = server.WithDatabase(name);
            await using (var c = await shadow.OpenAsync(ct))
            {
                if (pg) await DbConnector.ExecAsync(c, null, "RESET search_path", ct);
                foreach (var batch in scripts.SelectMany(s => Batches(server.Engine, s)))
                {
                    if (string.IsNullOrWhiteSpace(batch)) continue;
                    try { await DbConnector.ExecAsync(c, null, batch, ct); }
                    catch (System.Data.Common.DbException e) { throw new EfToolException(L.F($"Migration'lar boş veritabanında çalışmadı:\n{e.Message}"), e); }
                }
            }
            return await SchemaReader.ReadAsync(shadow, ct);
        }
        finally
        {
            // İptal edilse bile silinmeli.
            try
            {
                await using var admin = await server.OpenAsync(CancellationToken.None);
                if (server.Engine == DbEngine.SqlServer) await DbConnector.ExecAsync(admin, null, $"ALTER DATABASE {name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
                await DbConnector.ExecAsync(admin, null, $"DROP DATABASE {name}");
            }
            catch (System.Data.Common.DbException e) { throw new EfToolException(L.F($"Geçici veritabanı '{name}' silinemedi, elle silmen gerekiyor:\n{e.Message}"), e); }
        }
    }

    internal static IEnumerable<string> Batches(DbEngine engine, string sql)
    {
        if (engine == DbEngine.PostgreSql) return [sql];
        if (engine == DbEngine.SqlServer) return GoLine().Split(sql);
        if (engine == DbEngine.Oracle) return Deploy.OracleScript.Split(sql);
        // MySQL istemcisinin DELIMITER komutunu sunucu tanımaz; bloklar burada ayrılır.
        var parts = new List<string>();
        var (sb, end) = (new System.Text.StringBuilder(), ";");
        void Flush() { if (sb.ToString().Trim() is { Length: > 0 } x) parts.Add(x); sb.Clear(); }
        foreach (var line in sql.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.TrimStart().StartsWith("DELIMITER ", StringComparison.OrdinalIgnoreCase)) { Flush(); end = line.Trim()["DELIMITER ".Length..].Trim(); }
            else if (end != ";" && line.TrimEnd().EndsWith(end, StringComparison.Ordinal)) { sb.Append(line.TrimEnd()[..^end.Length]); Flush(); }
            else sb.Append(line).Append('\n');
        }
        Flush();
        return parts;
    }

    [GeneratedRegex(@"^\s*GO\s*;?\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] internal static partial Regex GoLine();
}
