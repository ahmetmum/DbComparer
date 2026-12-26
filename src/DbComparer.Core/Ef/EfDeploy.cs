using System.Text.RegularExpressions;
using DbComparer.Core.Connections;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Ef;

public sealed class EfPlan
{
    public required List<string> Pending { get; init; }
    public required DeployScript Script { get; init; }
    /// <summary>Down adımları; üretilemediyse null.</summary>
    public DeployScript? Undo { get; init; }
    /// <summary>Plan hazırlanırken hedefte uygulanmış olanlar.</summary>
    public required HashSet<string> Applied { get; init; }
}

/// <summary>Bekleyen migration'ları EF'in ürettiği SQL ile, tek işlemde uygulanacak biçimde hazırlar.</summary>
public static partial class EfDeploy
{
    public static async Task<EfPlan> PrepareAsync(EfProject project, DbConnector target, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(L.T("EF projesi derleniyor…"));
        var code = await EfTool.ListMigrationsAsync(project, ct);
        if (code.Count == 0) throw new EfToolException(L.T("Projede hiç migration bulunamadı."));
        var history = await EfMigrations.ReadHistoryAsync(target, ct);
        var applied = history?.Applied.Keys.ToHashSet() ?? [];
        var pending = code.Where(m => !applied.Contains(m)).ToList();
        var warnings = new List<string>();
        if (pending.Count > 0)
        {
            var unknown = applied.Except(code).Order(StringComparer.Ordinal).ToList();
            if (unknown.Count > 0) warnings.Add(L.F($"Hedefte, kodda olmayan migration'lar uygulanmış; yanlış branch'te olabilirsin: {string.Join(", ", unknown)}"));
            var last = code.FindLastIndex(applied.Contains);
            var skipped = pending.Where(m => code.IndexOf(m) < last).ToList();
            if (skipped.Count > 0) warnings.Add(L.F($"Bu migration'lar atlanmış; kendilerinden yenileri uygulandıktan sonra çalışacaklar: {string.Join(", ", skipped)}"));
            if (applied.Count == 0) warnings.Add(L.T("Hedefte uygulanmış migration kaydı yok; baştan tümü çalışacak. Tablolar başka yolla oluşturulduysa hata verip geri alınır."));
        }

        // `dotnet ef` her çağrıda saniyeler sürer: aralık başına tek script üretip migration'lara burada böleriz.
        var ranges = EfDrift.Ranges(code, pending).ToList();
        var up = new List<DeployStatement>();
        if (pending.Count > 0) progress?.Report(L.F($"{pending.Count} migration için ileri ve geri alma SQL'i üretiliyor…"));
        // Sırayla: `dotnet ef`, --no-build ile bile projenin obj klasörüne yazar; aynı anda iki çağrı çakışır.
        var scripts = new List<(string from, string to, string up, string? down)>();
        string? downError = null;
        foreach (var (from, to) in ranges)
        {
            var text = await EfTool.ScriptAsync(project, from, to, ct, transactions: false);
            string? down = null;
            if (downError == null)
                try { down = await EfTool.ScriptAsync(project, to, from, ct, transactions: false); }
                catch (EfToolException e) { downError = e.Message; }
            scripts.Add((from, to, text, down));
        }
        foreach (var (from, to, text, _) in scripts)
            foreach (var (m, sql) in Split(text, Between(code, from, to)))
            {
                if (Destructive().IsMatch(sql)) warnings.Add(L.F($"{m}: veri silebilecek ifade içeriyor (DROP / DELETE / TRUNCATE). SQL'i kontrol et."));
                up.AddRange(Statements(target.Engine, m, sql));
            }
        if (target.Engine == DbEngine.MySql && up.Count > 0) warnings.Add(L.T("MySQL yapısal değişiklikleri işlem içinde geri alamaz: ortada bir hata olursa önceki ifadeler kalır."));

        DeployScript? undo = null;
        if (downError != null) warnings.Add(L.F($"Geri alma dosyası üretilemedi, uygulanırsa Down ile geri dönüş hazır olmayacak. {downError}"));
        else if (pending.Count > 0)
            undo = new(target.Engine, [.. Enumerable.Reverse(scripts).SelectMany(x => Split(x.down!, [.. Enumerable.Reverse(Between(code, x.from, x.to))]))
                .SelectMany(x => Statements(target.Engine, x.migration + L.T(" (geri al)"), x.sql))],
                [L.T("Down adımlarını çalıştırır; eklenen tablo ve kolonlardaki veri silinir, silinmiş veri geri gelmez.")]);
        return new() { Pending = pending, Applied = applied, Script = new(target.Engine, up, warnings), Undo = undo };
    }

    /// <summary>Önizleme açıkken başka biri migration uyguladıysa durur.</summary>
    public static async Task EnsureUnchangedAsync(EfPlan plan, DbConnector target, CancellationToken ct)
    {
        var now = (await EfMigrations.ReadHistoryAsync(target, ct))?.Applied.Keys.ToHashSet() ?? [];
        if (!now.SetEquals(plan.Applied)) throw new DeployException(L.T("Hedefin migration geçmişi önizlemeden sonra değişmiş. Yeniden dene."));
    }

    /// <summary>from hariç, to dahil.</summary>
    static List<string> Between(List<string> code, string from, string to) =>
        code[(from == "0" ? 0 : code.IndexOf(from) + 1)..(code.IndexOf(to) + 1)];

    /// <summary>
    /// EF her migration'ı, kimliğini geçmiş tablosuna yazan (ya da silen) ifadeyle bitirir; oradan böleriz.
    /// İşaret bulunamazsa kalan kısım bölünmeden bırakılır: SQL hiçbir zaman eksilmez.
    /// </summary>
    internal static List<(string migration, string sql)> Split(string sql, List<string> migrations)
    {
        var parts = new List<(string, string)>();
        var pos = 0;
        for (var i = 0; i < migrations.Count; i++)
        {
            var mark = i == migrations.Count - 1 ? -1 : sql.IndexOf($"'{migrations[i]}'", pos, StringComparison.Ordinal);
            var end = mark < 0 ? -1 : sql.IndexOf(';', mark);
            if (end < 0)
            {
                parts.Add((i == migrations.Count - 1 ? migrations[i] : $"{migrations[i]} … {migrations[^1]}", sql[pos..]));
                break;
            }
            parts.Add((migrations[i], sql[pos..(end + 1)]));
            pos = end + 1;
        }
        return parts;
    }

    static IEnumerable<DeployStatement> Statements(DbEngine engine, string migration, string sql) =>
        EfDrift.Batches(engine, sql).Select(s => s.Trim()).Where(s => s != "")
        .Select(s => new DeployStatement($"-- Migration: {migration}\n{s}"));

    [GeneratedRegex(@"\b(DROP\s+(TABLE|COLUMN|SCHEMA)|TRUNCATE\s+TABLE|DELETE\s+FROM)\b", RegexOptions.IgnoreCase)] private static partial Regex Destructive();
}
