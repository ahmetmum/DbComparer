using System.Data.Common;
using System.Text.RegularExpressions;
using static DbComparer.Core.Connections.DbConnector;

namespace DbComparer.Core.Schema;

/// <summary>
/// MySQL 8 ve MariaDB 10.5+. Bu motorda şema = veritabanıdır ve adı ortamdan ortama değişir;
/// bu yüzden nesnelerin <c>Schema</c>'sı boş bırakılır ve tanımlardaki veritabanı adı silinir.
/// </summary>
static partial class MySchemaReader
{
    static string Q(string s) => SqlDialect.MySql.Quote(s);

    public static async Task<DbSchema> ReadAsync(DbConnection c, CancellationToken ct)
    {
        var s = new DbSchema { Engine = DbEngine.MySql };
        var db = "";
        var columns = new HashSet<string>();
        await QueryAsync(c, "SELECT VERSION(), DATABASE()", r => (s.ServerVersion, db) = (r.Str(0), r.Str(1)), ct);
        await QueryAsync(c, "SELECT LOWER(CONCAT(table_name, '.', column_name)) FROM information_schema.columns WHERE table_schema='information_schema' AND LOWER(table_name) IN ('statistics','check_constraints','table_constraints')", r => columns.Add(r.Str(0)), ct);
        var maria = s.ServerVersion.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
        // MySQL ifadeleri katalogda bir kez daha kaçışlı saklar: _utf8mb4\'it\\\'s\' → _utf8mb4'it\'s'
        string Expr(string x) => maria ? x : Escape().Replace(x, m => m.Value[1] switch { 'n' => "\n", 'r' => "\r", '0' => "\0", 'Z' => "\x1a", var c => c.ToString() });

        var tables = new Dictionary<string, TableDef>();
        await QueryAsync(c, """
            SELECT table_name, table_type, engine, create_options FROM information_schema.tables
            WHERE table_schema=DATABASE() AND table_type<>'VIEW' ORDER BY table_name
            """, r =>
        {
            if (r.Str(1) != "BASE TABLE") { s.Warnings.Add(L.F($"Karşılaştırılmadı: {r.Str(0)} ({r.Str(1)})")); return; }
            var t = new TableDef { Name = r.Str(0), UnsupportedReason = r.Str(3).Contains("partitioned") ? L.T("Bölümlenmiş (partitioned) tablo") : null };
            if (r.Str(2) != "InnoDB") s.Warnings.Add(L.F($"{r.Str(0)}: tablo motoru {r.Str(2)}; bu özellik karşılaştırılmaz, hata olursa veri geri alınamaz"));
            tables[t.Name] = t;
            s.Tables.Add(t);
        }, ct);

        await QueryAsync(c, """
            SELECT table_name, column_name, column_type, is_nullable, column_default, extra, generation_expression, collation_name, column_comment, data_type
            FROM information_schema.columns WHERE table_schema=DATABASE() ORDER BY table_name, ordinal_position
            """, r =>
        {
            if (!tables.TryGetValue(r.Str(0), out var t)) return;
            var extra = r.Str(5);
            var nullable = r.Str(3) == "YES";
            // MySQL 8.0.19 tamsayı görüntü genişliğini bıraktı; MariaDB hâlâ yazar. tinyint(1) = boolean anlamı taşır, kalır.
            var type = IntWidth().Replace(r.Str(2), m => m.Value.StartsWith("tinyint(1)") || r.Str(2).Contains("zerofill") ? m.Value : m.Groups[1].Value);
            var generated = r.StrN(6) is { Length: > 0 } g ? $"({Expr(g)}) {(extra.Contains("STORED") || extra.Contains("PERSISTENT") ? "STORED" : "VIRTUAL")}" : null;
            string? def = null;
            if (generated == null && r.StrN(4) is { } d && !(maria && d == "NULL"))
                def = maria || r.Str(9) == "bit" ? d
                    : r.Str(9) is "timestamp" or "datetime" && IsNow().IsMatch(d) ? d
                    : extra.Contains("DEFAULT_GENERATED") ? $"({Expr(d)})" : SqlDialect.MySql.Literal(d);
            if (OnUpdate().Match(extra) is { Success: true } u) def = (def == null ? "" : def + " ") + "ON UPDATE " + u.Groups[1].Value;
            t.Columns.Add(new()
            {
                Name = r.Str(1), Type = type, Nullable = nullable, Default = def == null ? null : Now().Replace(def, "CURRENT_TIMESTAMP$1"), Generated = generated,
                Identity = extra.Contains("auto_increment", StringComparison.OrdinalIgnoreCase) ? "AUTO_INCREMENT" : null,
                Collation = r.StrN(7), Comment = r.StrN(8) is { Length: > 0 } cm ? cm : null,
            });
        }, ct);

        // Benzersiz kısıt ile benzersiz index bu motorda aynı şeydir; ikisi de index olarak tutulur.
        var expression = columns.Contains("statistics.expression") ? "expression" : "NULL";
        var ix = new Dictionary<(string table, string name), (bool unique, string type, List<(string sql, string? col, bool partial)> cols)>();
        await QueryAsync(c, $"""
            SELECT table_name, index_name, non_unique, index_type, column_name, sub_part, collation, {expression}
            FROM information_schema.statistics WHERE table_schema=DATABASE() ORDER BY table_name, index_name, seq_in_index
            """, r =>
        {
            var key = (r.Str(0), r.Str(1));
            if (!ix.TryGetValue(key, out var i)) ix[key] = i = (!r.Bool(2), r.Str(3), []);
            var text = i.type is "FULLTEXT" or "SPATIAL";
            var part = !text && r.StrN(5) != null;
            var name = r.StrN(4);
            i.cols.Add(((name != null ? Q(name) : $"({Expr(r.Str(7))})") + (part ? $"({r.Str(5)})" : "") + (r.Str(6) == "D" ? " DESC" : ""), name, part || name == null || text));
        }, ct);
        foreach (var ((table, name), (unique, type, cols)) in ix)
        {
            if (!tables.TryGetValue(table, out var t)) continue;
            var list = string.Join(", ", cols.Select(x => x.sql));
            List<string> names = [.. cols.Where(x => x.col != null).Select(x => x.col!)];
            if (name == "PRIMARY") t.Constraints.Add(new() { Name = name, Kind = ConstraintKind.PrimaryKey, Definition = $"PRIMARY KEY ({list})", Columns = names });
            else t.Indexes.Add(new()
            {
                Name = name, IsUnique = unique, IsPartial = cols.Any(x => x.partial), KeyColumns = names, AllColumns = names,
                Definition = $"CREATE {(type is "FULLTEXT" or "SPATIAL" ? type + " " : unique ? "UNIQUE " : "")}INDEX {Q(name)} ON {Q(table)} ({list})",
            });
        }

        await ReadChecks(c, s, tables, columns, maria, Expr, ct);

        await QueryAsync(c, """
            SELECT k.table_name, k.constraint_name, k.column_name, k.referenced_table_schema, k.referenced_table_name, k.referenced_column_name, r.delete_rule, r.update_rule
            FROM information_schema.key_column_usage k JOIN information_schema.referential_constraints r
              ON r.constraint_schema=k.constraint_schema AND r.constraint_name=k.constraint_name AND r.table_name=k.table_name
            WHERE k.table_schema=DATABASE() AND k.referenced_table_name IS NOT NULL ORDER BY k.table_name, k.constraint_name, k.ordinal_position
            """, r =>
        {
            if (!tables.TryGetValue(r.Str(0), out var t)) return;
            var k = t.Constraints.FirstOrDefault(x => x.Kind == ConstraintKind.ForeignKey && x.Name == r.Str(1));
            if (k == null)
            {
                // InnoDB'de NO ACTION ile RESTRICT aynıdır; sürümler farklı bildirir.
                string Action(string when, string rule) => rule is "NO ACTION" or "RESTRICT" ? "" : $" ON {when} {rule}";
                var actions = Action("DELETE", r.Str(6)) + Action("UPDATE", r.Str(7));
                k = new() { Name = r.Str(1), Kind = ConstraintKind.ForeignKey, RefSchema = r.Str(3) == db ? "" : r.Str(3), RefTable = r.Str(4), Definition = actions, Cascades = actions != "" };
                t.Constraints.Add(k);
            }
            k.Columns.Add(r.Str(2));
            k.RefColumns.Add(r.Str(5));
        }, ct);
        foreach (var k in s.Tables.SelectMany(t => t.Constraints).Where(k => k.Kind == ConstraintKind.ForeignKey))
            k.Definition = $"FOREIGN KEY ({string.Join(", ", k.Columns.Select(Q))}) REFERENCES {SqlDialect.MySql.Name(k.RefSchema!, k.RefTable!)} ({string.Join(", ", k.RefColumns.Select(Q))}){k.Definition}";

        await ReadObjects(c, s, tables, db, ct);
        return s;
    }

    /// <summary>Gövdeyle birlikte saklanabilen sondaki noktalı virgül anlam taşımaz.</summary>
    static string End(string sql) => sql.TrimEnd(' ', '\t', '\r', '\n', ';');

    static async Task ReadChecks(DbConnection c, DbSchema s, Dictionary<string, TableDef> tables, HashSet<string> columns, bool maria, Func<string, string> expr, CancellationToken ct)
    {
        if (!columns.Contains("check_constraints.check_clause")) return; // MySQL 5.7
        var enforced = columns.Contains("table_constraints.enforced") ? "t.enforced" : "'YES'";
        await QueryAsync(c, maria
            ? "SELECT table_name, constraint_name, check_clause, 'YES' FROM information_schema.check_constraints WHERE constraint_schema=DATABASE() ORDER BY 1,2"
            : $"""
              SELECT t.table_name, k.constraint_name, k.check_clause, {enforced} FROM information_schema.check_constraints k
              JOIN information_schema.table_constraints t ON t.constraint_schema=k.constraint_schema AND t.constraint_name=k.constraint_name AND t.constraint_type='CHECK'
              WHERE k.constraint_schema=DATABASE() ORDER BY 1,2
              """, r =>
        {
            if (!tables.TryGetValue(r.Str(0), out var t)) return;
            var clause = expr(r.Str(2));
            // MariaDB'de json, bu denetimi taşıyan longtext'tir.
            if (maria && t.Columns.FirstOrDefault(x => x.Name == r.Str(1)) is { Type: "longtext" } json && clause == $"json_valid({Q(json.Name)})")
            {
                (json.Type, json.Collation) = ("json", null);
                return;
            }
            t.Constraints.Add(new()
            {
                Name = r.Str(1), Kind = ConstraintKind.Check, Definition = $"CHECK ({clause}){(r.Str(3) == "NO" ? " NOT ENFORCED" : "")}", IsDisabled = r.Str(3) == "NO",
                Columns = [.. t.Columns.Select(x => x.Name).Where(n => clause.Contains(Q(n)))],
            });
        }, ct);
    }

    static async Task ReadObjects(DbConnection c, DbSchema s, Dictionary<string, TableDef> tables, string db, CancellationToken ct)
    {
        string Local(string sql) => sql.Replace(Q(db) + ".", "");
        await QueryAsync(c, "SELECT table_name, view_definition, check_option, security_type FROM information_schema.views WHERE table_schema=DATABASE() ORDER BY 1", r =>
        {
            if (r.Str(1) == "") { s.Warnings.Add(L.F($"Tanımı okunamadı (yetki yok): {r.Str(0)}")); return; }
            s.Objects.Add(new()
            {
                Kind = ObjectKind.View, Name = r.Str(0), DropSql = $"DROP VIEW {Q(r.Str(0))}",
                Definition = $"CREATE {(r.Str(3) == "INVOKER" ? "SQL SECURITY INVOKER " : "")}VIEW {Q(r.Str(0))} AS {Local(r.Str(1))}{(r.Str(2) is "NONE" or "" ? "" : $" WITH {r.Str(2)} CHECK OPTION")}",
            });
        }, ct);

        var routines = new List<(string name, string type)>();
        await QueryAsync(c, "SELECT routine_name, routine_type FROM information_schema.routines WHERE routine_schema=DATABASE() AND routine_type IN ('FUNCTION','PROCEDURE') ORDER BY 2,1", r => routines.Add((r.Str(0), r.Str(1))), ct);
        foreach (var (name, type) in routines)
            await QueryAsync(c, $"SHOW CREATE {type} {Q(name)}", r =>
            {
                if (r.StrN(2) is not { } def) { s.Warnings.Add(L.F($"Tanımı okunamadı (yetki yok): {name}")); return; }
                s.Objects.Add(new()
                {
                    Kind = type == "FUNCTION" ? ObjectKind.Function : ObjectKind.Procedure, Name = name, DropSql = $"DROP {type} {Q(name)}", Definition = End(Definer().Replace(def, "CREATE ", 1)),
                });
            }, ct);

        await QueryAsync(c, "SELECT trigger_name, action_timing, event_manipulation, event_object_table, action_statement, action_order FROM information_schema.triggers WHERE trigger_schema=DATABASE() ORDER BY event_object_table, action_order, trigger_name", r =>
            s.Objects.Add(new()
            {
                Kind = ObjectKind.Trigger, Name = $"{r.Str(3)}.{r.Str(0)}", DropSql = $"DROP TRIGGER {Q(r.Str(0))}", Parent = tables.TryGetValue(r.Str(3), out var t) ? t.Key : null,
                Definition = $"CREATE TRIGGER {Q(r.Str(0))} {r.Str(1)} {r.Str(2)} ON {Q(r.Str(3))} FOR EACH ROW {End(r.Str(4))}",
            }), ct);
        await QueryAsync(c, "SELECT event_name FROM information_schema.events WHERE event_schema=DATABASE() ORDER BY 1", r => s.Warnings.Add(L.F($"Zamanlanmış olay (event) karşılaştırılmadı: {r.Str(0)}")), ct);

        // View metnini sunucu üretir ve her adı tırnaklar; bağımlılık katalogda her sürümde bulunmadığı için metinden çıkarılır.
        foreach (var v in s.Objects.Where(o => o.Kind == ObjectKind.View))
        {
            var body = v.Definition[v.Definition.IndexOf(" AS ", StringComparison.Ordinal)..];
            v.Dependencies = [.. s.Tables.Select(t => t.Key).Concat(s.Objects.Where(o => o != v && o.Kind is ObjectKind.View or ObjectKind.Function).Select(o => o.Key)).Where(k => body.Contains(Q(k.Name)))];
        }
    }

    [GeneratedRegex(@"\\.", RegexOptions.Singleline)] private static partial Regex Escape();
    [GeneratedRegex(@"^(tinyint|smallint|mediumint|int|bigint)\(\d+\)")] private static partial Regex IntWidth();
    [GeneratedRegex(@"^(current_timestamp|now)(\(\d*\))?$", RegexOptions.IgnoreCase)] private static partial Regex IsNow();
    [GeneratedRegex(@"\bcurrent_timestamp(?:\(\)|(\(\d+\)))?", RegexOptions.IgnoreCase)] private static partial Regex Now();
    [GeneratedRegex(@"on update (\S+)", RegexOptions.IgnoreCase)] private static partial Regex OnUpdate();
    [GeneratedRegex(@"^CREATE\s+DEFINER=(?:`(?:[^`]|``)*`|[^@\s]+)@(?:`(?:[^`]|``)*`|\S+)\s+", RegexOptions.IgnoreCase)] private static partial Regex Definer();
}
