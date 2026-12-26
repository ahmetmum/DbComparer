using System.Data.Common;
using System.Numerics;
using DbComparer.Core.Connections;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Migrations;

public enum MigrationTool { Flyway, Liquibase }

/// <summary>Baseline: araç devreye girmeden önce var olan kısım. MarkedRan: Liquibase çalıştırmadan uygulanmış saymış.</summary>
public enum AppliedState { Missing, Applied, Failed, Baseline, MarkedRan }

public enum MigrationRowState { Synced, Missing, Skipped, Different, Failed }

/// <param name="Key">Ortamlar arasında eşleştirme anahtarı.</param>
/// <param name="Version">Yalnızca sürümlü Flyway migration'larında dolu; normalleştirilmiş.</param>
public sealed record AppliedMigration(string Key, string Name, AppliedState State, string? Version = null, string? Checksum = null, string? Description = null);

/// <summary>Bir ortamdaki bir geçmiş tablosu; kayıtlar uygulanma sırasındadır.</summary>
/// <param name="Baseline">Flyway: bu sürüm ve öncesi araç devreye girmeden önce vardı.</param>
public sealed record MigrationHistory(MigrationTool Tool, string Table, IReadOnlyList<AppliedMigration> Entries, string? Baseline = null);

public sealed record MigrationCell(AppliedState State, bool Different);

public sealed class MigrationRow
{
    public required MigrationTool Tool { get; init; }
    public required string Name { get; init; }
    /// <summary>Ortam sırasıyla; null: ortamda bu aracın geçmişi yok ya da okunamadı.</summary>
    public required List<MigrationCell?> Cells { get; init; }
    public required MigrationRowState State { get; init; }
    public required string Note { get; init; }
}

/// <summary>Flyway ve Liquibase geçmişini salt okunur olarak okur ve ortamlar arasında karşılaştırır. Java gerekmez.</summary>
public static class MigrationHistories
{
    // Tablo adları ayarla değiştirilebildiği için kolonlarından tanınır.
    static readonly string[] FlywayColumns = ["installed_rank", "version", "description", "type", "script", "checksum", "success"];
    static readonly string[] LiquibaseColumns = ["id", "author", "filename", "orderexecuted", "exectype", "md5sum"];

    static MigrationTool? Recognize(IEnumerable<string> columns)
    {
        var c = columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return FlywayColumns.All(c.Contains) ? MigrationTool.Flyway : LiquibaseColumns.All(c.Contains) ? MigrationTool.Liquibase : null;
    }

    public static MigrationTool? ToolOf(TableDef t) => Recognize(t.Columns.Select(c => c.Name));

    /// <summary>Geçmiş tabloları ve Liquibase'in kilit tablosu veri olarak taşınmaz; taşınırsa araç şemayı güncel sanır.</summary>
    public static bool IsBookkeeping(TableDef t) => ToolOf(t) != null || t.Name.Equals("databasechangeloglock", StringComparison.OrdinalIgnoreCase);

    sealed record Found(MigrationTool Tool, string Schema, string Table, Dictionary<string, string> Columns);

    static async Task<List<Found>> FindAsync(DbConnection c, DbEngine e, CancellationToken ct)
    {
        var names = string.Join(",", FlywayColumns.Concat(LiquibaseColumns).Distinct().Select(x => $"'{x}'"));
        var columns = new List<(string schema, string table, string column)>();
        await DbConnector.QueryAsync(c, e == DbEngine.Oracle
            ? $"SELECT '', c.table_name, c.column_name FROM all_tab_columns c JOIN all_tables t ON t.owner = c.owner AND t.table_name = c.table_name WHERE c.owner = SYS_CONTEXT('USERENV','CURRENT_SCHEMA') AND LOWER(c.column_name) IN ({names})"
            : $"SELECT c.TABLE_SCHEMA, c.TABLE_NAME, c.COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS c JOIN INFORMATION_SCHEMA.TABLES t ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME WHERE t.TABLE_TYPE = 'BASE TABLE' AND LOWER(c.COLUMN_NAME) IN ({names})" + (e == DbEngine.MySql ? " AND c.TABLE_SCHEMA = DATABASE()" : ""),
            r => columns.Add((r.Str(0), r.Str(1), r.Str(2))), ct);
        return [.. from g in columns.GroupBy(x => (x.schema, x.table))
                   let tool = Recognize(g.Select(x => x.column)) where tool != null
                   orderby g.Key.schema, g.Key.table
                   select new Found(tool.Value, g.Key.schema, g.Key.table, g.DistinctBy(x => x.column.ToLowerInvariant()).ToDictionary(x => x.column, x => x.column, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>Yalnızca hangi araçların kullanıldığı; tablolar okunmaz.</summary>
    public static async Task<List<MigrationTool>> DetectAsync(DbConnection c, DbEngine e, CancellationToken ct = default) =>
        [.. (await FindAsync(c, e, ct)).Select(f => f.Tool).Distinct().Order()];

    public static async Task<List<MigrationHistory>> ReadAsync(DbConnector k, CancellationToken ct = default)
    {
        await using var c = await k.OpenAsync(ct);
        var d = SqlDialect.For(k.Engine);
        var result = new List<MigrationHistory>();
        foreach (var f in await FindAsync(c, k.Engine, ct))
        {
            var flyway = f.Tool == MigrationTool.Flyway;
            var wanted = flyway ? FlywayColumns : LiquibaseColumns;
            var rows = new List<string?[]>();
            await DbConnector.QueryAsync(c, $"SELECT {string.Join(", ", wanted.Select(x => d.Quote(f.Columns[x])))} FROM {d.Name(f.Schema, f.Table)} ORDER BY {d.Quote(f.Columns[flyway ? "installed_rank" : "orderexecuted"])}",
                r => rows.Add([.. wanted.Select((_, i) => r.StrN(i))]), ct);
            var table = f.Schema == "" ? f.Table : $"{f.Schema}.{f.Table}";
            result.Add(flyway ? Flyway(table, rows.Select(r => new FlywayRecord(r[1], r[2] ?? "", r[3] ?? "", r[4] ?? "", r[5], r[6] is "1" or "True")))
                : Liquibase(table, rows.Select(r => new LiquibaseRecord(r[0] ?? "", r[1] ?? "", r[2] ?? "", r[4] ?? "", r[5]))));
        }
        return result;
    }

    internal sealed record FlywayRecord(string? Version, string Description, string Type, string Script, string? Checksum, bool Success);
    internal sealed record LiquibaseRecord(string Id, string Author, string File, string ExecType, string? Md5);

    /// <summary>Flyway geçmişe hep ekler: geri alma ve silme de birer kayıttır. Güncel durum için kayıtlar sırayla işlenir.</summary>
    internal static MigrationHistory Flyway(string table, IEnumerable<FlywayRecord> records)
    {
        var entries = new OrderedDictionary<string, AppliedMigration>();
        string? baseline = null;
        foreach (var r in records)
        {
            if (r.Type.Equals("SCHEMA", StringComparison.OrdinalIgnoreCase)) continue; // Flyway'in şemayı kendisinin açtığını söyleyen kayıt
            var version = string.IsNullOrEmpty(r.Version) ? null : NormalizeVersion(r.Version);
            var key = version != null ? "V" + version : "R" + r.Description;
            var isBaseline = r.Type.Contains("BASELINE", StringComparison.OrdinalIgnoreCase);
            var reverts = r.Type.StartsWith("UNDO", StringComparison.OrdinalIgnoreCase) || r.Type.Equals("DELETE", StringComparison.OrdinalIgnoreCase);
            if (reverts && r.Success) { entries.Remove(key); continue; }
            if (isBaseline && r.Success && version != null && (baseline == null || CompareVersions(version, baseline) > 0)) baseline = version;
            // Tekrarlanabilir migration yeniden çalıştığında son kaydı geçerlidir.
            entries.Remove(key);
            entries.Add(key, new(key, version != null ? $"V{r.Version} {r.Description}" : $"R {r.Description}",
                !r.Success ? AppliedState.Failed : isBaseline ? AppliedState.Baseline : AppliedState.Applied,
                version, isBaseline ? null : r.Checksum, isBaseline ? null : r.Description));
        }
        return new(MigrationTool.Flyway, table, [.. entries.Values], baseline);
    }

    internal static MigrationHistory Liquibase(string table, IEnumerable<LiquibaseRecord> records)
    {
        var entries = new OrderedDictionary<string, AppliedMigration>();
        foreach (var r in records)
        {
            var type = r.ExecType.ToUpperInvariant();
            if (type == "SKIPPED") continue;
            var file = NormalizeFile(r.File);
            var key = $"{file}::{r.Id}::{r.Author}";
            entries[key] = new(key, $"{r.Id} · {r.Author} · {file}", type switch { "FAILED" => AppliedState.Failed, "MARK_RAN" => AppliedState.MarkedRan, _ => AppliedState.Applied }, Checksum: r.Md5);
        }
        return new(MigrationTool.Liquibase, table, [.. entries.Values]);
    }

    /// <summary>Flyway 1, 01 ve 1.0'ı aynı sürüm sayar.</summary>
    internal static string NormalizeVersion(string v)
    {
        var parts = v.Replace('_', '.').Split('.').Select(p => p.TrimStart('0') is { Length: > 0 } x ? x : "0").ToList();
        while (parts.Count > 1 && parts[^1] == "0") parts.RemoveAt(parts.Count - 1);
        return string.Join(".", parts);
    }

    internal static int CompareVersions(string a, string b)
    {
        var (x, y) = (a.Split('.'), b.Split('.'));
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var (p, q) = (i < x.Length ? x[i] : "0", i < y.Length ? y[i] : "0");
            var c = BigInteger.TryParse(p, out var m) && BigInteger.TryParse(q, out var n) ? m.CompareTo(n) : string.CompareOrdinal(p, q);
            if (c != 0) return c;
        }
        return 0;
    }

    static string NormalizeFile(string f)
    {
        f = f.Replace('\\', '/');
        if (f.StartsWith("classpath:", StringComparison.OrdinalIgnoreCase)) f = f["classpath:".Length..];
        while (f.StartsWith("./", StringComparison.Ordinal)) f = f[2..];
        return f.TrimStart('/');
    }

    /// <summary>Liquibase sağlaması "9:…" gibi algoritma sürümüyle başlar; farklı algoritmalar karşılaştırılamaz.</summary>
    static bool Differs(AppliedMigration a, AppliedMigration b)
    {
        if (a.Description != null && b.Description != null && a.Description != b.Description) return true;
        if (string.IsNullOrEmpty(a.Checksum) || string.IsNullOrEmpty(b.Checksum) || a.Checksum == b.Checksum) return false;
        var (i, j) = (a.Checksum.IndexOf(':'), b.Checksum.IndexOf(':'));
        return i < 0 || j < 0 || a.Checksum[..i] == b.Checksum[..j];
    }

    /// <param name="envs">Ortam sırasıyla geçmişler; okunamayan ortam boş listedir.</param>
    public static List<MigrationRow> Compare(IReadOnlyList<IReadOnlyList<MigrationHistory>> envs)
    {
        var rows = new List<MigrationRow>();
        foreach (var tool in Enum.GetValues<MigrationTool>())
        {
            var found = envs.Select(e => e.Where(h => h.Tool == tool).ToList()).ToList();
            // Ortam başına tek tablo varsa adı ya da şeması farklı olsa da aynı geçmiştir; birden çoksa adla eşleşir.
            if (found.All(h => h.Count <= 1)) rows.AddRange(Compare(tool, [.. found.Select(h => h.FirstOrDefault())], ""));
            else
                foreach (var table in found.SelectMany(h => h.Select(x => x.Table)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                    rows.AddRange(Compare(tool, [.. found.Select(h => h.FirstOrDefault(x => x.Table.Equals(table, StringComparison.OrdinalIgnoreCase)))], table + ": "));
        }
        return rows;
    }

    static IEnumerable<MigrationRow> Compare(MigrationTool tool, List<MigrationHistory?> envs, string prefix)
    {
        var maps = envs.Select(h => h?.Entries.ToDictionary(x => x.Key)).ToList();
        var last = envs.Select(h => h?.Entries.Where(x => x is { Version: not null, State: AppliedState.Applied or AppliedState.Baseline }).Select(x => x.Version!).Aggregate((string?)null, (a, b) => a == null || CompareVersions(b, a) > 0 ? b : a)).ToList();
        foreach (var key in Order(envs))
        {
            var entries = maps.Select(m => m?.GetValueOrDefault(key)).ToList();
            var known = entries.Where(x => x != null).ToList();
            if (known.All(x => x!.State == AppliedState.Baseline)) continue; // yalnızca işaret; karşılaştırılacak migration yok
            var version = known[0]!.Version;
            var reference = known.FirstOrDefault(x => x!.State is AppliedState.Applied && x.Checksum != null) ?? known.First(x => x!.State != AppliedState.Baseline)!;
            var skipped = false;
            var cells = entries.Select((x, i) =>
            {
                if (envs[i] is not { } h) return null;
                if (x != null) return new MigrationCell(x.State, Differs(reference, x));
                if (version != null && h.Baseline != null && CompareVersions(version, h.Baseline) <= 0) return new(AppliedState.Baseline, false);
                skipped |= version != null && last[i] != null && CompareVersions(version, last[i]!) < 0;
                return new(AppliedState.Missing, false);
            }).ToList();
            var state = cells.Any(c => c?.State == AppliedState.Failed) ? MigrationRowState.Failed
                : cells.Any(c => c is { Different: true }) ? MigrationRowState.Different
                : skipped ? MigrationRowState.Skipped
                : cells.Any(c => c?.State == AppliedState.Missing) ? MigrationRowState.Missing : MigrationRowState.Synced;
            yield return new()
            {
                Tool = tool, Name = prefix + reference.Name, Cells = cells, State = state,
                Note = state switch
                {
                    MigrationRowState.Failed => L.T("Yarıda kalmış: hata vermiş ve düzeltilmemiş"),
                    MigrationRowState.Different when tool == MigrationTool.Flyway && version == null => L.T("Ortamlarda farklı sürümleri uygulanmış"),
                    MigrationRowState.Different => L.T("İçeriği ortamlar arasında farklı; uygulandıktan sonra değiştirilmiş olabilir"),
                    MigrationRowState.Skipped => L.T("Atlanmış: aynı ortamda daha yeni bir migration uygulanmış"),
                    MigrationRowState.Missing => L.T("Her ortamda uygulanmamış"),
                    _ => L.T("Tamam"),
                },
            };
        }
    }

    /// <summary>Flyway'de sürüm sırası, sonra tekrarlanabilirler. Liquibase'de sıra yalnızca çalışma sırasıdır; ortamların sıraları birleştirilir.</summary>
    static List<string> Order(List<MigrationHistory?> envs)
    {
        var all = envs.SelectMany(h => h?.Entries ?? []).DistinctBy(x => x.Key).ToList();
        if (envs.FirstOrDefault(h => h != null)?.Tool == MigrationTool.Flyway)
            return [.. all.Where(x => x.Version != null).OrderBy(x => x.Version!, Comparer<string>.Create(CompareVersions)).Concat(all.Where(x => x.Version == null).OrderBy(x => x.Name, StringComparer.Ordinal)).Select(x => x.Key)];
        // En uzun geçmiş iskelettir; ötekilerde fazladan olanlar kendi öncüllerinin arkasına girer.
        var next = new LinkedList<string>();
        var nodes = new Dictionary<string, LinkedListNode<string>>();
        foreach (var h in envs.Where(h => h != null).OrderByDescending(h => h!.Entries.Count))
        {
            LinkedListNode<string>? previous = null;
            foreach (var x in h!.Entries)
            {
                if (!nodes.TryGetValue(x.Key, out var node)) nodes[x.Key] = node = previous == null ? next.AddFirst(x.Key) : next.AddAfter(previous, x.Key);
                previous = node;
            }
        }
        return [.. next];
    }
}
