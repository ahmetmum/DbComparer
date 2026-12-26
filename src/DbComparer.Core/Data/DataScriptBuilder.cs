using System.Text;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Data;

public static class DataScriptBuilder
{
    const int BatchRows = 200;
    const int BatchChars = 500_000;

    /// <param name="deferForeignKeys">FK denetimini işlem sonuna bırakır; sonunda tümü yeniden doğrulanır.</param>
    /// <param name="reverse">Geri alma script'i: hedefi karşılaştırma anındaki haline döndürür.</param>
    public static DeployScript Build(DbSchema target, IEnumerable<TableDataDiff> tables, bool deferForeignKeys, bool reverse = false)
    {
        var d = SqlDialect.For(target.Engine);
        var pg = target.Engine == DbEngine.PostgreSql;
        var my = target.Engine == DbEngine.MySql;
        var ora = target.Engine == DbEngine.Oracle;
        var list = tables.Select(t => new Work(t, [.. t.Rows.Where(r => r.Selected)], reverse)).Where(w => w.Rows.Count > 0).ToList();
        var warnings = new List<string>();
        var sql = new List<DeployStatement>();
        if (list.Count == 0) return new(target.Engine, sql, warnings);

        var byKey = list.ToDictionary(w => w.Diff.Spec.Key);
        ObjectKey Ref(ConstraintDef k) => new(ObjectKind.Table, k.RefSchema!, k.RefTable!);
        var fks = (from t in target.Tables from k in t.Constraints
                   where k is { Kind: ConstraintKind.ForeignKey, IsDisabled: false } && (byKey.ContainsKey(t.Key) || byKey.ContainsKey(Ref(k)))
                   select (t, k)).ToList();
        foreach (var (t, k) in fks)
            if (k.Cascades && byKey.TryGetValue(Ref(k), out var p) && p.Deletes.Any())
                if (pg || ora || !deferForeignKeys)
                    warnings.Add(L.F($"{Ref(k)} satırlarını silmek, '{k.Name}' üzerinden {t.Key} tablosunda da silme/güncelleme yapar (CASCADE)."));

        // Üst tablo önce
        var order = SchemaScriptBuilder.Topo(byKey.Keys, k => fks.Where(f => f.t.Key == k).Select(f => Ref(f.k))).Select(k => byKey[k]).ToList();

        if (ora)
        {
            var post = new List<string>();
            foreach (var w in order) _ = SwappedUniques(w, d, pg, target, warnings).Count(); // yalnızca uyarır
            OracleData.Build(target, order, fks, sql, post, warnings);
            return new(target.Engine, sql, warnings) { PostStatements = post };
        }

        if (deferForeignKeys && my) sql.Add(new("SET foreign_key_checks=0"));
        else if (deferForeignKeys)
            foreach (var (t, k) in fks.Where(f => !f.k.Deferrable))
                sql.Add(new(pg ? $"ALTER TABLE {d.Name(t)} ALTER CONSTRAINT {d.Quote(k.Name)} DEFERRABLE INITIALLY DEFERRED"
                    : $"ALTER TABLE {d.Name(t)} NOCHECK CONSTRAINT {d.Quote(k.Name)}"));
        if (pg) sql.Add(new("SET CONSTRAINTS ALL DEFERRED"));

        // Benzersiz değer satırlar arasında yer değiştiriyorsa hiçbir güncelleme sırası çakışmayı önleyemez:
        // o benzersizliği geçici kaldırıp sonunda (aynı işlemde, doğrulanarak) geri koyarız.
        var unique = order.SelectMany(w => SwappedUniques(w, d, pg, target, warnings)).ToList();
        foreach (var (drop, _) in unique) sql.Add(new(drop));

        foreach (var w in Enumerable.Reverse(order)) Deletes(w, d, sql);
        foreach (var w in order)
        {
            Inserts(w, d, pg, sql);
            Updates(w, d, pg, sql, warnings);
        }

        // PG: bekleyen FK denetimleri varken tablo değiştirilemez, önce onları bitir.
        if (pg) sql.Add(new("SET CONSTRAINTS ALL IMMEDIATE"));
        foreach (var (_, add) in unique) sql.Add(new(add));

        if (pg)
        {
            foreach (var w in order.Where(w => w.Inserts.Any())) SyncSequences(w, d, target, sql);
        }
        if (deferForeignKeys && my)
        {
            sql.Add(new("SET foreign_key_checks=1"));
            // MySQL denetimi açarken var olan satırlara bakmaz. Yetim satır varsa alt sorgu birden çok satır döndürür ve işlem hata verip geri alınır.
            foreach (var (t, k) in fks)
                sql.Add(new($"SELECT (SELECT 1 UNION ALL SELECT 1 FROM {d.Name(t)} c WHERE {string.Join(" AND ", k.Columns.Select(x => $"c.{d.Quote(x)} IS NOT NULL"))} AND NOT EXISTS (SELECT 1 FROM {d.Name(k.RefSchema!, k.RefTable!)} p WHERE {string.Join(" AND ", k.Columns.Zip(k.RefColumns, (x, y) => $"p.{d.Quote(y)} = c.{d.Quote(x)}"))})) AS {d.Quote("FK " + k.Name)}"));
        }
        else if (deferForeignKeys)
            foreach (var (t, k) in fks.Where(f => !f.k.Deferrable))
                sql.Add(new(pg ? $"ALTER TABLE {d.Name(t)} ALTER CONSTRAINT {d.Quote(k.Name)} NOT DEFERRABLE"
                    // Önceden güvenilmeyen (eski, hatalı veri içeren) FK'yı baştan doğrulamaya kalkma.
                    : $"ALTER TABLE {d.Name(t)} {(k.IsNotTrusted ? "" : "WITH CHECK ")}CHECK CONSTRAINT {d.Quote(k.Name)}"));
        return new(target.Engine, sql, warnings);
    }

    internal sealed class Work(TableDataDiff diff, List<RowDiff> rows, bool reverse)
    {
        public TableDataDiff Diff => diff;
        public List<RowDiff> Rows => rows;
        public IEnumerable<string?[]> Inserts => reverse
            ? rows.Where(r => r.State == DiffState.OnlyInTarget).Select(r => r.Target!)
            : rows.Where(r => r.State == DiffState.OnlyInSource).Select(r => r.Source!);
        public IEnumerable<string?[]> Deletes => reverse
            ? rows.Where(r => r.State == DiffState.OnlyInSource).Select(r => r.Source!)
            : rows.Where(r => r.State == DiffState.OnlyInTarget).Select(r => r.Target!);
        public IEnumerable<(string?[] from, string?[] to)> Updates => rows.Where(r => r.State == DiffState.Different)
            .Select(r => reverse ? (r.Source!, r.Target!) : (r.Target!, r.Source!));
    }

    static IEnumerable<(string drop, string add)> SwappedUniques(Work w, SqlDialect d, bool pg, DbSchema target, List<string> warnings)
    {
        var s = w.Diff.Spec;
        var t = s.Target;
        // SQL Server'da silmek yerine index'i devre dışı bırakırız: sistemin verdiği kısıt adı değişmez.
        // (Clustered index devre dışı kalırsa tablo okunamaz, o yüzden hariç.)
        (string, string) Ms(string name) => ($"ALTER INDEX {d.Quote(name)} ON {d.Name(t)} DISABLE", $"ALTER INDEX {d.Quote(name)} ON {d.Name(t)} REBUILD");
        var noDdl = d == SqlDialect.MySql || d == SqlDialect.Oracle;
        var candidates = t.Constraints.Where(k => k is { Kind: ConstraintKind.Unique, Deferrable: false } && (pg || noDdl || k.Definition.Contains("NONCLUSTERED")))
            .Select(k => (k.Name, k.Columns, sql: pg ? ($"ALTER TABLE {d.Name(t)} DROP CONSTRAINT {d.Quote(k.Name)}", $"ALTER TABLE {d.Name(t)} ADD {d.ConstraintSql(k)}") : Ms(k.Name)))
            .Concat(t.Indexes.Where(i => i.IsUnique && i.KeyColumns.Count > 0 && (pg || noDdl || i.Definition.Contains("NONCLUSTERED")))
                .Select(i => (i.Name, Columns: i.KeyColumns, sql: pg ? ($"DROP INDEX {d.Name(t.Schema, i.Name)}", i.Definition) : Ms(i.Name))));
        foreach (var c in candidates)
        {
            var idx = c.Columns.Select(n => s.Columns.FindIndex(x => x.Name == n)).Where(i => i >= 0).ToArray();
            if (idx.Length == 0) continue;
            string Tuple(string?[] r) => string.Join('\u001f', idx.Select(i => r[i] ?? "\0"));
            // Büyük/küçük harfe duyarsız: fazladan eşleşme zararsızdır, kaçırılan eşleşme işlemi düşürür.
            var changed = w.Updates.Where(u => Tuple(u.from) != Tuple(u.to)).ToList();
            var old = changed.Select(u => Tuple(u.from)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (old.Count == 0 || !changed.Select(u => Tuple(u.to)).Concat(w.Inserts.Select(Tuple)).Any(old.Contains)) continue;
            if (noDdl)
            {
                // Index kaldırmak MySQL ve Oracle'da işlemi kesinleştirir; geri alınabilirlik daha önemli.
                warnings.Add(L.F($"{s.Key}: '{c.Name}' benzersiz değerleri satırlar arasında yer değiştiriyor; aktarım hata verip geri alınabilir."));
                continue;
            }
            if (target.Tables.Any(o => o.Constraints.Any(k => k.Kind == ConstraintKind.ForeignKey && k.RefSchema == t.Schema && k.RefTable == t.Name && k.RefColumns.ToHashSet().SetEquals(c.Columns))))
            {
                warnings.Add(L.F($"{s.Key}: '{c.Name}' benzersiz değerleri satırlar arasında yer değiştiriyor ve bir FK buna dayanıyor; aktarım hata verebilir."));
                continue;
            }
            warnings.Add(L.F($"{s.Key}: '{c.Name}' benzersizliği, değerler yer değiştirdiği için işlem içinde geçici kaldırılıp geri konur."));
            yield return c.sql;
        }
    }

    static string Value(string? v, ColumnDef c, bool pg, SqlDialect d)
    {
        if (v == null) return "NULL";
        if (pg) return $"{d.Literal(v)}::{c.Type}";
        if (d == SqlDialect.MySql)
            return DataComparer.MyBase(c.Type) switch
            {
                "tinyint" or "smallint" or "mediumint" or "int" or "bigint" or "bit" => v,
                "binary" or "varbinary" or "tinyblob" or "blob" or "mediumblob" or "longblob" => v == "" ? "''" : $"0x{v}",
                _ => d.Literal(v),
            };
        var b = c.Type.Split('(')[0];
        return b switch
        {
            "int" or "bigint" or "smallint" or "tinyint" or "bit" => v,
            "nvarchar" or "nchar" or "ntext" => d.Literal(v),
            "binary" or "varbinary" => v, // stil 1 zaten 0x... biçimindedir
            _ when b.StartsWith('[') => d.Literal(v), // CONVERT alias tipleri kabul etmez, örtük dönüşür
            _ => $"CONVERT({c.Type}, {d.Literal(v)}{DataComparer.MsStyle(b)})",
        };
    }

    static string Where(DataTableSpec s, string?[] row, bool pg, SqlDialect d) => string.Join(" AND ", s.KeyColumns.Select(k =>
    {
        var i = s.Columns.FindIndex(c => c.Name == k);
        return $"{d.Quote(k)} = {Value(row[i], s.Columns[i], pg, d)}";
    }));

    static void Batch(IEnumerable<string> statements, List<DeployStatement> sql)
    {
        var sb = new StringBuilder();
        var n = 0;
        foreach (var s in statements)
        {
            if (n > 0) sb.Append('\n');
            sb.Append(s).Append(';');
            if (++n < BatchRows && sb.Length < BatchChars) continue;
            sql.Add(new(sb.ToString(), n));
            sb.Clear();
            n = 0;
        }
        if (n > 0) sql.Add(new(sb.ToString(), n));
    }

    static void Deletes(Work w, SqlDialect d, List<DeployStatement> sql)
    {
        var s = w.Diff.Spec;
        var pg = d == SqlDialect.Postgres;
        Batch(w.Deletes.Select(r => $"DELETE FROM {d.Name(s.Target)} WHERE {Where(s, r, pg, d)}"), sql);
    }

    static void Updates(Work w, SqlDialect d, bool pg, List<DeployStatement> sql, List<string> warnings)
    {
        var s = w.Diff.Spec;
        var skippedIdentity = false;
        IEnumerable<string> Build()
        {
            foreach (var (from, to) in w.Updates)
            {
                var set = new List<string>();
                for (var i = 0; i < s.Columns.Count; i++)
                {
                    var c = s.Columns[i];
                    if (from[i] == to[i] || s.KeyColumns.Contains(c.Name)) continue;
                    if (c.Identity != null && d != SqlDialect.MySql) { skippedIdentity = true; continue; }
                    set.Add($"{d.Quote(c.Name)} = {Value(to[i], c, pg, d)}");
                }
                if (set.Count > 0) yield return $"UPDATE {d.Name(s.Target)} SET {string.Join(", ", set)} WHERE {Where(s, from, pg, d)}";
            }
        }
        Batch(Build(), sql);
        if (skippedIdentity) warnings.Add(L.F($"{s.Key}: identity kolonu güncellenemez, bu kolondaki farklar atlandı."));
    }

    static void Inserts(Work w, SqlDialect d, bool pg, List<DeployStatement> sql)
    {
        if (!w.Inserts.Any()) return;
        var s = w.Diff.Spec;
        var identity = d != SqlDialect.MySql && s.Columns.Any(c => c.Identity != null);
        var head = $"INSERT INTO {d.Name(s.Target)} ({string.Join(", ", s.Columns.Select(c => d.Quote(c.Name)))}){(pg && identity ? " OVERRIDING SYSTEM VALUE" : "")} VALUES\n";
        if (!pg && identity) sql.Add(new($"SET IDENTITY_INSERT {d.Name(s.Target)} ON"));
        var sb = new StringBuilder();
        var n = 0;
        void Flush()
        {
            if (n == 0) return;
            sql.Add(new(sb.ToString(), n));
            sb.Clear();
            n = 0;
        }
        foreach (var r in w.Inserts)
        {
            sb.Append(n == 0 ? head : ",\n").Append('(').AppendJoin(", ", s.Columns.Select((c, i) => Value(r[i], c, pg, d))).Append(')');
            if (++n >= BatchRows || sb.Length > BatchChars) Flush();
        }
        Flush();
        if (!pg && identity) sql.Add(new($"SET IDENTITY_INSERT {d.Name(s.Target)} OFF"));
    }

    /// <summary>Elle verilen kimliklerden sonra uygulamanın ekleyeceği ilk satır çakışmasın.</summary>
    static void SyncSequences(Work w, SqlDialect d, DbSchema target, List<DeployStatement> sql)
    {
        var s = w.Diff.Spec;
        foreach (var c in s.Columns)
        {
            var serial = c.Default?.StartsWith("nextval(") == true
                && target.Objects.Any(o => o.OwnedBySql?.EndsWith(
                    $" OWNED BY {PgIdent(s.Target.Schema)}.{PgIdent(s.Target.Name)}.{PgIdent(c.Name)}", StringComparison.Ordinal) == true);
            if (c.Identity == null && !serial) continue;
            var seq = $"pg_get_serial_sequence({d.Literal(d.Name(s.Target))}, {d.Literal(c.Name)})";
            // Sayaç yalnızca ileri alınır.
            sql.Add(new($"SELECT setval({seq}, m) FROM (SELECT MAX({d.Quote(c.Name)})::bigint AS m FROM {d.Name(s.Target)}) x WHERE m >= nextval({seq})"));
        }
    }

    /// <summary>quote_ident ile aynı: yalnızca gerekiyorsa tırnaklar (anahtar sözcükler hariç).</summary>
    static string PgIdent(string s) =>
        s.Length > 0 && (char.IsAsciiLetterLower(s[0]) || s[0] == '_') && s.All(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch == '_')
            ? s : SqlDialect.Postgres.Quote(s);
}
