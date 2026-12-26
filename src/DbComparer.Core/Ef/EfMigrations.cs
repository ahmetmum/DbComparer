using System.Text.RegularExpressions;
using DbComparer.Core.Connections;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Ef;

public sealed record EfHistory(string Table, Dictionary<string, string> Applied);

public enum EfRowState { Synced, Pending, MissingInCode, OutOfOrder }

public sealed class EfMigrationRow
{
    public required string Id { get; init; }
    /// <summary>null: proje klasörü verilmedi.</summary>
    public bool? InCode { get; init; }
    /// <summary>Ortam sırasıyla; null: o ortam okunamadı ya da EF geçmiş tablosu yok.</summary>
    public required List<bool?> Applied { get; init; }
    public required EfRowState State { get; init; }
    public required string Note { get; init; }
}

/// <summary>EF Core migration durumunu salt okunur olarak karşılaştırır; projeyi derlemez, çalıştırmaz.</summary>
public static partial class EfMigrations
{
    public const string HistoryTable = "__EFMigrationsHistory";

    /// <summary>Geçmiş tablosu yoksa null döner.</summary>
    public static async Task<EfHistory?> ReadHistoryAsync(DbConnector k, CancellationToken ct = default)
    {
        await using var c = await k.OpenAsync(ct);
        var found = new List<(string schema, string table)>();
        await DbConnector.QueryAsync(c,
            k.Engine == DbEngine.Oracle ? "SELECT '', table_name FROM all_tables WHERE owner = SYS_CONTEXT('USERENV','CURRENT_SCHEMA') AND LOWER(table_name) IN ('__efmigrationshistory','__ef_migrations_history')" :
            "SELECT TABLE_SCHEMA, TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE LOWER(TABLE_NAME) IN ('__efmigrationshistory','__ef_migrations_history')" + (k.Engine == DbEngine.MySql ? " AND table_schema = DATABASE()" : "") + " ORDER BY 1",
            r => found.Add((r.Str(0), r.Str(1))), ct);
        if (found.Count == 0) return null;
        var applied = new Dictionary<string, string>();
        foreach (var (schema, table) in found)
            // Kolon adları adlandırma kuralına göre değişebilir (MigrationId / migration_id); sıraları sabittir.
            await DbConnector.QueryAsync(c, $"SELECT * FROM {SqlDialect.For(k.Engine).Name(schema, table)}", r => applied[r.Str(0)] = r.Str(1), ct);
        return new(string.Join(", ", found.Select(f => $"{f.schema}.{f.table}")), applied);
    }

    /// <summary>Kaynak koddaki [Migration("...")] kimliklerini derlemeden bulur.</summary>
    /// <param name="context">Verilirse başka bir DbContext'e ait olduğu belli olan migration'lar sayılmaz.</param>
    public static HashSet<string> ScanProject(string folder, string? context = null)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(L.F($"EF proje klasörü bulunamadı: {folder}"));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var f in Directory.EnumerateFiles(folder, "*.cs", opts))
        {
            var rel = Path.GetRelativePath(folder, f).Replace('\\', '/');
            if (rel.Contains("bin/") || rel.Contains("obj/") || rel.Contains("node_modules/")) continue;
            var text = File.ReadAllText(f);
            if (!text.Contains("Migration(")) continue;
            // Öznitelikler ayrı satırlarda da, tek parantezde virgülle de yazılabilir.
            foreach (Match block in AttributeBlock().Matches(text))
            {
                if (!string.IsNullOrWhiteSpace(context) && ContextAttribute().Match(block.Value) is { Success: true } c && Simple(c.Groups[1].Value) != Simple(context.Trim())) continue;
                foreach (Match m in MigrationAttribute().Matches(block.Value)) ids.Add(m.Groups[1].Value);
            }
        }
        return ids;
    }

    public static List<EfMigrationRow> Compare(IReadOnlyCollection<string>? code, IReadOnlyList<EfHistory?> envs)
    {
        // Kimlikler zaman damgasıyla başladığı için sözlük sırası = oluşturulma sırası.
        var all = (code ?? []).Concat(envs.Where(e => e != null).SelectMany(e => e!.Applied.Keys)).Distinct().Order(StringComparer.Ordinal).ToList();
        var last = envs.Select(e => e?.Applied.Keys.Max(StringComparer.Ordinal)).ToList();
        return [.. all.Select(id =>
        {
            var applied = envs.Select(e => e == null ? (bool?)null : e.Applied.ContainsKey(id)).ToList();
            bool? inCode = code?.Contains(id);
            var skipped = applied.Where((a, i) => a == false && last[i] != null && string.CompareOrdinal(id, last[i]) < 0).Any();
            var state = inCode == false ? EfRowState.MissingInCode
                : skipped ? EfRowState.OutOfOrder
                : applied.Any(a => a == false) ? EfRowState.Pending : EfRowState.Synced;
            return new EfMigrationRow
            {
                Id = id, InCode = inCode, Applied = applied, State = state,
                Note = state switch
                {
                    EfRowState.MissingInCode => L.T("Veritabanında var, kodda yok (silinmiş ya da başka branch'te)"),
                    EfRowState.OutOfOrder => L.T("Atlanmış: aynı ortamda daha yeni bir migration uygulanmış"),
                    EfRowState.Pending => L.T("Bekliyor"),
                    _ => L.T("Tamam"),
                },
            };
        })];
    }

    static string Simple(string type) => type[(type.LastIndexOf('.') + 1)..];

    [GeneratedRegex("""(?:\[[^\[\]]*\]\s*)+""")] private static partial Regex AttributeBlock();
    [GeneratedRegex("""[\[,]\s*(?:\w+\.)*Migration(?:Attribute)?\(\s*"([^"]+)"\s*\)\s*[\],]""")] private static partial Regex MigrationAttribute();
    [GeneratedRegex("""DbContext(?:Attribute)?\(\s*typeof\(\s*(?:global::)?([\w.]+)\s*\)""")] private static partial Regex ContextAttribute();
}
