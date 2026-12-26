using System.Text;
using System.Text.RegularExpressions;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Data;

/// <summary>Oracle değerlerini kayıpsız metne çevirir ve geri yazar.</summary>
static partial class OracleData
{
    const int BlockRows = 200;
    const int BlockChars = 100_000;

    /// <summary>"TIMESTAMP(6) WITH TIME ZONE" → "TIMESTAMP WITH TIME ZONE"</summary>
    public static string Base(string type) => Parens().Replace(type, "");
    [GeneratedRegex(@"\([^)]*\)")] private static partial Regex Parens();

    static readonly HashSet<string> Supported = ["NUMBER", "FLOAT", "BINARY_FLOAT", "BINARY_DOUBLE", "VARCHAR2", "CHAR", "NVARCHAR2", "NCHAR", "CLOB", "NCLOB", "BLOB", "RAW", "DATE",
        "TIMESTAMP", "TIMESTAMP WITH TIME ZONE", "TIMESTAMP WITH LOCAL TIME ZONE", "INTERVAL DAY TO SECOND", "INTERVAL YEAR TO MONTH", "XMLTYPE", "JSON", "BOOLEAN"];
    public static bool CanCompare(string type) => Supported.Contains(Base(type));

    const string Date = "SYYYY-MM-DD HH24:MI:SS";

    public static string Select(string col, string type) => Base(type) switch
    {
        "NUMBER" or "FLOAT" => $"TO_CHAR({col}, 'TM9')",
        "DATE" => $"LTRIM(TO_CHAR({col}, '{Date}'))",
        "TIMESTAMP" or "TIMESTAMP WITH LOCAL TIME ZONE" => $"LTRIM(TO_CHAR({col}, '{Date}.FF9'))",
        "TIMESTAMP WITH TIME ZONE" => $"LTRIM(TO_CHAR({col}, '{Date}.FF9 TZR'))",
        "BINARY_FLOAT" or "BINARY_DOUBLE" or "INTERVAL DAY TO SECOND" or "INTERVAL YEAR TO MONTH" or "BOOLEAN" => $"TO_CHAR({col})",
        "RAW" => $"RAWTOHEX({col})",
        "XMLTYPE" => $"XMLSERIALIZE(CONTENT {col} AS CLOB)",
        "JSON" => $"JSON_SERIALIZE({col} RETURNING CLOB)",
        _ => col, // metin ve LOB sürücüden olduğu gibi okunur
    };

    /// <summary>Veritabanının karakter kümesinden bağımsız olarak UTF-8 bayt (= kod noktası) sırası.</summary>
    public static string Order(string col, string type) => Base(type) is "VARCHAR2" or "CHAR" or "NVARCHAR2" or "NCHAR"
        ? $"UTL_I18N.STRING_TO_RAW({col}, 'AL32UTF8')" : Select(col, type);

    /// <summary>Tek ifadeye sığmayan LOB'lar blok başında değişkende biriktirilir.</summary>
    sealed class Block
    {
        public readonly StringBuilder Declare = new(), Init = new();
        public int Variables;
    }

    static string Value(string? v, ColumnDef c, Block b) => v == null ? "NULL" : Base(c.Type) switch
    {
        "NUMBER" or "FLOAT" or "BOOLEAN" => v,
        "BINARY_FLOAT" => $"TO_BINARY_FLOAT('{v}')",
        "BINARY_DOUBLE" => $"TO_BINARY_DOUBLE('{v}')",
        "DATE" => $"TO_DATE('{v}', '{Date}')",
        "TIMESTAMP" or "TIMESTAMP WITH LOCAL TIME ZONE" => $"TO_TIMESTAMP('{v}', '{Date}.FF9')",
        "TIMESTAMP WITH TIME ZONE" => $"TO_TIMESTAMP_TZ('{v}', '{Date}.FF9 TZR')",
        "INTERVAL DAY TO SECOND" => $"TO_DSINTERVAL('{v}')",
        "INTERVAL YEAR TO MONTH" => $"TO_YMINTERVAL('{v}')",
        "RAW" => $"HEXTORAW('{v}')",
        "BLOB" => v == "" ? "EMPTY_BLOB()" : Lob(Chunks(v, 2000).Select(x => $"TO_BLOB(HEXTORAW('{x}'))"), "BLOB", b),
        "CLOB" => v == "" ? "EMPTY_CLOB()" : Lob(Text(v, false).Select(x => $"TO_CLOB({x})"), "CLOB", b),
        "NCLOB" => v == "" ? "EMPTY_CLOB()" : Lob(Text(v, true).Select(x => $"TO_NCLOB({x})"), "NCLOB", b),
        "XMLTYPE" => $"XMLTYPE({Lob(Text(v, false).Select(x => $"TO_CLOB({x})"), "CLOB", b)})",
        "JSON" => $"JSON({Lob(Text(v, false).Select(x => $"TO_CLOB({x})"), "CLOB", b)})",
        "NVARCHAR2" or "NCHAR" => string.Join("||\n", Text(v, true)),
        _ => string.Join("||\n", Text(v, false)),
    };

    static string Lob(IEnumerable<string> parts, string type, Block b)
    {
        var list = parts.ToList();
        if (list.Count == 1) return list[0];
        var name = $"v{++b.Variables}";
        b.Declare.Append($"  {name} {type};\n");
        b.Init.Append($"  {name} := {list[0]};\n");
        foreach (var x in list.Skip(1)) b.Init.Append($"  DBMS_LOB.APPEND({name}, {x});\n");
        return name;
    }

    /// <summary>
    /// SQL metin sabiti en çok 4000 bayt, SQL*Plus satırı 2499 karakter olabilir. Ulusal tipler veritabanının
    /// karakter kümesinden geçerken bozulmasın diye ASCII dışını UNISTR ile yazar.
    /// </summary>
    static IEnumerable<string> Text(string v, bool national)
    {
        if (!national || v.All(ch => ch < 128)) return Chunks(v, 1000).Select(SqlDialect.Oracle.Literal);
        return Chunks(v, 400).Select(x =>
        {
            var sb = new StringBuilder("UNISTR('");
            foreach (var ch in x)
                if (ch == '\\') sb.Append(@"\\");
                else if (ch == '\'') sb.Append("''");
                else if (ch is >= ' ' and < (char)127) sb.Append(ch);
                else sb.Append('\\').Append(((int)ch).ToString("X4"));
            return sb.Append("')").ToString();
        });
    }

    static IEnumerable<string> Chunks(string v, int size)
    {
        for (var i = 0; i < v.Length;)
        {
            var n = Math.Min(size, v.Length - i);
            if (i + n < v.Length && char.IsHighSurrogate(v[i + n - 1])) n--;
            yield return v.Substring(i, n);
            i += n;
        }
        if (v == "") yield return "";
    }

    // ---- betik

    public static void Build(DbSchema target, List<DataScriptBuilder.Work> order, List<(TableDef t, ConstraintDef k)> fks, List<DeployStatement> sql, List<string> post, List<string> warnings)
    {
        var d = SqlDialect.Oracle;
        if (fks.Any(f => f.k.Deferrable)) sql.Add(new("SET CONSTRAINTS ALL DEFERRED"));

        var always = order.Where(w => w.Inserts.Any() && w.Diff.Spec.Columns.Any(c => c.Identity?.StartsWith("ALWAYS") == true)).ToHashSet();
        foreach (var w in always)
            warnings.Add(L.F($"{w.Diff.Spec.Key}: identity kolonu GENERATED ALWAYS olduğu için satır eklenemez, eklemeler atlandı. Kolonu önce BY DEFAULT yap."));

        // Oracle FK denetimini erteleyemez (kısıtı kapatmak işlemi kesinleştirir); satırlar bu yüzden bağımlılık sırasıyla yazılır.
        var inserts = order.Where(w => !always.Contains(w)).ToDictionary(w => w, w => Sorted(w, w.Inserts.ToList(), fks));
        var deletes = order.ToDictionary(w => w, w => Enumerable.Reverse(Sorted(w, w.Deletes.ToList(), fks)).ToList());

        int[]? Index(DataTableSpec s, List<string> cols) => cols.Select(n => s.Columns.FindIndex(c => c.Name == n)).ToArray() is var x && x.Contains(-1) ? null : x;
        static string? Tuple(string?[] r, int[] idx) => idx.Any(i => r[i] == null) ? null : string.Join('\u001f', idx.Select(i => r[i]));

        // Silinecek üst satıra bakan bir alt satır güncellemeyle başka yere bağlanıyorsa, silme güncellemeden sonraya kalır.
        var late = new HashSet<string?[]>();
        foreach (var (t, k) in fks)
            if (order.FirstOrDefault(w => w.Diff.Spec.Key == t.Key) is { } child && order.FirstOrDefault(w => w.Diff.Spec.Target.Name == k.RefTable && k.RefSchema == "") is { } parent
                && Index(child.Diff.Spec, k.Columns) is { } ci && Index(parent.Diff.Spec, k.RefColumns) is { } pi)
            {
                var moved = child.Updates.Where(u => Tuple(u.from, ci) != Tuple(u.to, ci)).Select(u => Tuple(u.from, ci)).ToHashSet();
                foreach (var r in deletes[parent].Where(r => Tuple(r, pi) is { } x && moved.Contains(x))) late.Add(r);
            }
        // Geç silinen satırın üst satırları da ondan önce silinemez.
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var (t, k) in fks)
                if (order.FirstOrDefault(w => w.Diff.Spec.Key == t.Key) is { } child && order.FirstOrDefault(w => w.Diff.Spec.Target.Name == k.RefTable && k.RefSchema == "") is { } parent
                    && Index(child.Diff.Spec, k.Columns) is { } ci && Index(parent.Diff.Spec, k.RefColumns) is { } pi)
                {
                    var needed = deletes[child].Where(late.Contains).Select(r => Tuple(r, ci)).Where(x => x != null).ToHashSet();
                    if (needed.Count > 0) foreach (var r in deletes[parent].Where(r => needed.Contains(Tuple(r, pi)))) grew |= late.Add(r);
                }
        }

        // Karşılıklı FK'larda sonradan eklenecek satıra bakan kolon önce NULL yazılır, sonunda doldurulur.
        var fill = new List<(DataScriptBuilder.Work w, string?[] row, List<int> cols)>();
        var done = new Dictionary<(string table, string cols), HashSet<string>>();
        var later = new Dictionary<(DataScriptBuilder.Work, string?[]), HashSet<int>>();
        foreach (var w in order.Where(inserts.ContainsKey))
        {
            var own = fks.Where(f => f.t.Key == w.Diff.Spec.Key && f.k.RefSchema == "" && !f.k.Deferrable).Select(f => (f.k, ci: Index(w.Diff.Spec, f.k.Columns),
                parent: inserts.Keys.FirstOrDefault(p => p.Diff.Spec.Target.Name == f.k.RefTable))).Where(x => x.ci != null && x.parent != null)
                .Select(x => (x.k, ci: x.ci!, x.parent, pi: Index(x.parent!.Diff.Spec, x.k.RefColumns))).Where(x => x.pi != null)
                .Select(x => (x.k, x.ci, x.pi, seen: Seen(x.k), all: inserts[x.parent!].Select(r => Tuple(r, x.pi!)).ToHashSet())).ToList();
            var refs = fks.Where(f => f.k.RefTable == w.Diff.Spec.Target.Name && f.k.RefSchema == "").Select(f => (pi: Index(w.Diff.Spec, f.k.RefColumns), seen: Seen(f.k))).Where(x => x.pi != null).ToList();
            foreach (var r in inserts[w])
            {
                foreach (var (pi, seen) in refs) if (Tuple(r, pi!) is { } me) seen.Add(me); // satır kendine de bakabilir
                var wait = own.Where(x => Tuple(r, x.ci) is { } want && x.all.Contains(want) && !x.seen.Contains(want) && x.ci.All(i => w.Diff.Spec.Columns[i].Nullable)).SelectMany(x => x.ci).ToHashSet();
                if (wait.Count == 0) continue;
                later[(w, r)] = wait;
                fill.Add((w, r, [.. wait]));
            }
        }
        HashSet<string> Seen(ConstraintDef k)
        {
            var key = (k.RefTable!, string.Join('\u001f', k.RefColumns));
            if (!done.TryGetValue(key, out var x)) done[key] = x = [];
            return x;
        }

        string Where(DataTableSpec s, string?[] row, Block b) => string.Join(" AND ", s.KeyColumns.Select(k => { var i = s.Columns.FindIndex(c => c.Name == k); return $"{d.Quote(k)} = {Value(row[i], s.Columns[i], b)}"; }));
        string Set(DataTableSpec s, string?[] row, IEnumerable<int> cols, Block b) => Wrap(cols.Select(i => $"{d.Quote(s.Columns[i].Name)} = {Value(row[i], s.Columns[i], b)}"));
        IEnumerable<Func<Block, string>> Delete(DataScriptBuilder.Work w, bool isLate) =>
            deletes[w].Where(r => late.Contains(r) == isLate).Select(r => (Func<Block, string>)(b => $"DELETE FROM {d.Name(w.Diff.Spec.Target)} WHERE {Where(w.Diff.Spec, r, b)}"));

        // Birbirine bakan silinecek satırların bağı önce koparılır.
        var position = new Dictionary<string?[], int>();
        foreach (var isLate in new[] { false, true })
            foreach (var w in Enumerable.Reverse(order))
                foreach (var r in deletes[w].Where(r => late.Contains(r) == isLate)) position[r] = position.Count;
        var cut = new Dictionary<string?[], (DataScriptBuilder.Work w, HashSet<int> cols)>();
        foreach (var (t, k) in fks.Where(f => f.k.RefSchema == "" && !f.k.Deferrable))
            if (order.FirstOrDefault(w => w.Diff.Spec.Key == t.Key) is { } child && order.FirstOrDefault(w => w.Diff.Spec.Target.Name == k.RefTable) is { } parent
                && Index(child.Diff.Spec, k.Columns) is { } ci && Index(parent.Diff.Spec, k.RefColumns) is { } pi && ci.All(i => child.Diff.Spec.Columns[i].Nullable))
            {
                var at = deletes[parent].Where(r => Tuple(r, pi) != null).GroupBy(r => Tuple(r, pi)!).ToDictionary(g => g.Key, g => position[g.First()]);
                foreach (var r in deletes[child].Where(r => Tuple(r, ci) is { } x && at.TryGetValue(x, out var p) && p < position[r]))
                {
                    if (!cut.TryGetValue(r, out var x)) cut[r] = x = (child, []);
                    x.cols.UnionWith(ci);
                }
            }
        Emit(cut.Select(c => (Func<Block, string>)(b =>
            $"UPDATE {d.Name(c.Value.w.Diff.Spec.Target)} SET {string.Join(", ", c.Value.cols.Select(i => $"{d.Quote(c.Value.w.Diff.Spec.Columns[i].Name)} = NULL"))} WHERE {Where(c.Value.w.Diff.Spec, c.Key, b)}")), sql);
        foreach (var w in Enumerable.Reverse(order)) Emit(Delete(w, false), sql);
        foreach (var w in order.Where(inserts.ContainsKey))
        {
            var s = w.Diff.Spec;
            var head = $"INSERT INTO {d.Name(s.Target)} ({Wrap(s.Columns.Select(c => d.Quote(c.Name)))}) VALUES ";
            Emit(inserts[w].Select(r => (Func<Block, string>)(b => $"{head}({Wrap(s.Columns.Select((c, i) => later.TryGetValue((w, r), out var x) && x.Contains(i) ? "NULL" : Value(r[i], c, b)))})")), sql);
        }
        Emit(fill.Select(f => (Func<Block, string>)(b => $"UPDATE {d.Name(f.w.Diff.Spec.Target)} SET {Set(f.w.Diff.Spec, f.row, f.cols, b)} WHERE {Where(f.w.Diff.Spec, f.row, b)}")), sql);
        foreach (var w in order)
        {
            var s = w.Diff.Spec;
            var skipped = false;
            Emit(w.Updates.Select(u =>
            {
                var cols = Enumerable.Range(0, s.Columns.Count).Where(i => u.from[i] != u.to[i] && !s.KeyColumns.Contains(s.Columns[i].Name)).ToList();
                skipped |= cols.RemoveAll(i => s.Columns[i].Identity?.StartsWith("ALWAYS") == true) > 0;
                return cols.Count == 0 ? null : (Func<Block, string>)(b => $"UPDATE {d.Name(s.Target)} SET {Set(s, u.to, cols, b)} WHERE {Where(s, u.from, b)}");
            }).OfType<Func<Block, string>>(), sql);
            if (skipped) warnings.Add(L.F($"{s.Key}: identity kolonu güncellenemez, bu kolondaki farklar atlandı."));
        }
        foreach (var w in Enumerable.Reverse(order)) Emit(Delete(w, true), sql);
        if (fks.Any(f => f.k.Deferrable)) sql.Add(new("SET CONSTRAINTS ALL IMMEDIATE"));

        foreach (var w in order.Where(w => inserts.ContainsKey(w) && w.Inserts.Any()))
            foreach (var c in w.Diff.Spec.Columns.Where(c => c.Identity != null)) post.Add(SyncIdentity(d, w.Diff.Spec.Target, c));
    }

    /// <summary>Uygulamanın ekleyeceği ilk satır çakışmasın. ALTER işlemi kesinleştirdiği için veri işlemi bittikten sonra çalışır; sayaç yeterince ilerideyse dokunmaz.</summary>
    static string SyncIdentity(SqlDialect d, TableDef t, ColumnDef c) => $"""
        DECLARE
          m NUMBER;
          n NUMBER;
        BEGIN
          SELECT MAX({d.Quote(c.Name)}) INTO m FROM {d.Name(t)};
          SELECT MIN(s.last_number - s.cache_size * s.increment_by) INTO n FROM all_tab_identity_cols i JOIN all_sequences s ON s.sequence_owner = i.owner AND s.sequence_name = i.sequence_name
            WHERE i.owner = SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') AND i.table_name = {d.Literal(t.Name)} AND s.increment_by > 0;
          IF m >= n THEN
            EXECUTE IMMEDIATE {d.Literal($"ALTER TABLE {d.Name(t)} MODIFY ({d.Quote(c.Name)} GENERATED {c.Identity} AS IDENTITY (START WITH LIMIT VALUE))")};
          END IF;
        END;
        """.ReplaceLineEndings("\n");

    /// <summary>Kendi tablosuna bakan FK'larda üst satır önce gelir.</summary>
    static List<string?[]> Sorted(DataScriptBuilder.Work w, List<string?[]> rows, List<(TableDef t, ConstraintDef k)> fks)
    {
        var s = w.Diff.Spec;
        var self = fks.Where(f => f.t.Key == s.Key && f.k.RefSchema == "" && f.k.RefTable == s.Target.Name).Select(f => (
            from: f.k.Columns.Select(n => s.Columns.FindIndex(c => c.Name == n)).ToArray(), to: f.k.RefColumns.Select(n => s.Columns.FindIndex(c => c.Name == n)).ToArray()))
            .Where(x => !x.from.Contains(-1) && !x.to.Contains(-1)).ToList();
        if (self.Count == 0 || rows.Count < 2) return rows;
        string Key(string?[] r, int[] idx) => string.Join('\u001f', idx.Select(i => r[i] ?? "\0"));
        var byKey = self.Select(x => rows.GroupBy(r => Key(r, x.to)).ToDictionary(g => g.Key, g => g.First())).ToList();
        var seen = new HashSet<string?[]>();
        var result = new List<string?[]>(rows.Count);
        var stack = new Stack<(string?[] row, bool ready)>();
        foreach (var root in rows)
        {
            stack.Push((root, false));
            while (stack.TryPop(out var x))
            {
                if (x.ready) { result.Add(x.row); continue; }
                if (!seen.Add(x.row)) continue;
                stack.Push((x.row, true));
                for (var i = 0; i < self.Count; i++)
                    if (byKey[i].TryGetValue(Key(x.row, self[i].from), out var up) && !seen.Contains(up)) stack.Push((up, false));
            }
        }
        return result;
    }

    static string Wrap(IEnumerable<string> parts)
    {
        var sb = new StringBuilder();
        var line = 0;
        foreach (var p in parts)
        {
            if (sb.Length > 0) { sb.Append(line > 400 ? ",\n    " : ", "); if (line > 400) line = 0; }
            sb.Append(p);
            line += p.Length;
        }
        return sb.ToString();
    }

    /// <summary>İfadeleri bloklarda toplar; sürücü blokta etkilenen satırı bildirmediği için sayım bloğun içinde yapılır.</summary>
    static void Emit(IEnumerable<Func<Block, string>> statements, List<DeployStatement> sql)
    {
        var (b, body, n) = (new Block(), new StringBuilder(), 0);
        void Flush()
        {
            if (n == 0) return;
            var error = SqlDialect.Oracle.Literal(L.T("Beklenenden az satır etkilendi. Hedef, karşılaştırmadan sonra değişmiş olabilir; yeniden karşılaştır."));
            sql.Add(new($"DECLARE\n  n PLS_INTEGER := 0;\n{b.Declare}BEGIN\n{b.Init}{body}  IF n < {n} THEN RAISE_APPLICATION_ERROR(-20001, {error}); END IF;\nEND;"));
            (b, body, n) = (new(), new(), 0);
        }
        foreach (var s in statements)
        {
            body.Append("  ").Append(s(b)).Append(";\n  n := n + SQL%ROWCOUNT;\n");
            if (++n >= BlockRows || body.Length + b.Init.Length > BlockChars) Flush();
        }
        Flush();
    }
}
