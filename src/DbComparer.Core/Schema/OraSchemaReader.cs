using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;
using DbComparer.Core.Connections;
using static DbComparer.Core.Connections.DbConnector;

namespace DbComparer.Core.Schema;

/// <summary>
/// Oracle 12.2+. Tek bir şema (bağlanan kullanıcı ya da seçilen şema) okunur. Şema adı ortamdan ortama
/// değişebildiği için MySQL'deki gibi boş bırakılır; betik, oturumun CURRENT_SCHEMA'sında çalışır.
/// </summary>
static partial class OraSchemaReader
{
    static string Q(string s) => SqlDialect.Oracle.Quote(s);

    public static async Task<DbSchema> ReadAsync(DbConnection c, CancellationToken ct)
    {
        var s = new DbSchema { Engine = DbEngine.Oracle };
        var owner = "";
        await QueryAsync(c, "SELECT SYS_CONTEXT('USERENV','CURRENT_SCHEMA') FROM dual", r => owner = r.Str(0), ct);
        s.ServerVersion = c.ServerVersion;
        var me = SqlDialect.Oracle.Literal(owner);
        // Sunucu, kolon ve sequence başvurularını "SAHIP"."AD" biçiminde saklar.
        string Local(string x) => x.Replace(Q(owner) + ".", "").Trim();

        var tables = new Dictionary<string, TableDef>();
        await QueryAsync(c, $"""
            SELECT t.table_name, t.temporary, t.duration, t.partitioned, t.iot_type, t.cluster_name, t.external
            FROM all_tables t WHERE t.owner={me} AND t.nested='NO' AND t.secondary='N' AND t.dropped='NO'
              AND (t.iot_type IS NULL OR t.iot_type='IOT') AND SUBSTR(t.table_name,1,5) NOT IN ('MLOG$','RUPD$')
              AND NOT EXISTS (SELECT 1 FROM all_mviews m WHERE m.owner=t.owner AND t.table_name IN (m.mview_name, m.container_name))
            ORDER BY t.table_name
            """, r =>
        {
            var t = new TableDef
            {
                Name = r.Str(0), Temporary = r.Str(1) != "Y" ? null : r.Str(2) == "SYS$SESSION" ? "ON COMMIT PRESERVE ROWS" : "ON COMMIT DELETE ROWS",
                UnsupportedReason = r.Str(3) == "YES" ? L.T("Bölümlenmiş (partitioned) tablo") : r.StrN(4) != null ? L.T("Index'le düzenlenmiş (IOT) tablo")
                    : r.StrN(5) != null ? L.T("Cluster tablosu") : r.Str(6) == "YES" ? L.T("Dış (external) tablo") : null,
            };
            tables[t.Name] = t;
            s.Tables.Add(t);
        }, ct);

        var identity = new Dictionary<(string, string), string>();
        await QueryAsync(c, $"SELECT table_name, column_name, generation_type FROM all_tab_identity_cols WHERE owner={me}", r => identity[(r.Str(0), r.Str(1))] = r.Str(2), ct);
        var viewColumns = new Dictionary<string, List<string>>();
        await QueryAsync(c, $"""
            SELECT table_name, column_name, data_type, data_type_owner, data_length, data_precision, data_scale, nullable, char_length, char_used,
              virtual_column, default_on_null, collation, data_default
            FROM all_tab_cols WHERE owner={me} AND hidden_column='NO' ORDER BY table_name, column_id
            """, r =>
        {
            if (!tables.TryGetValue(r.Str(0), out var t))
            {
                if (!viewColumns.TryGetValue(r.Str(0), out var list)) viewColumns[r.Str(0)] = list = [];
                list.Add(r.Str(1));
                return;
            }
            var expr = r.StrN(13) is { } d && d.Trim() is { Length: > 0 } x && !x.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? Local(x) : null;
            var (virt, onNull) = (r.Str(10) == "YES", r.Str(11) == "YES");
            var id = identity.TryGetValue((t.Name, r.Str(1)), out var g) ? g + (onNull ? " ON NULL" : "") : null;
            t.Columns.Add(new()
            {
                Name = r.Str(1), Type = TypeName(r, owner), Nullable = r.Str(7) == "Y", Identity = id,
                Generated = virt && expr != null ? $"({expr}) VIRTUAL" : null, Default = virt || id != null || expr == null ? null : (onNull ? "ON NULL " : "") + expr,
                Collation = r.StrN(12) is { } cl && cl != "USING_NLS_COMP" ? cl : null,
            });
        }, ct);

        var backing = await ReadConstraints(c, tables, owner, me, Local, ct);
        await ReadIndexes(c, s, tables, me, backing, Local, ct);
        await ReadObjects(c, s, tables, viewColumns, me, ct);
        return s;
    }

    static string TypeName(Row r, string owner)
    {
        var (type, scale) = (r.Str(2), r.StrN(6));
        if (r.StrN(3) is { } o) return type == "XMLTYPE" ? type : o == owner ? Q(type) : SqlDialect.Oracle.Name(o, type);
        return type switch
        {
            "NUMBER" => r.StrN(5) is { } p ? scale is null or "0" ? $"NUMBER({p})" : $"NUMBER({p},{scale})" : scale == null ? "NUMBER" : $"NUMBER(*,{scale})",
            "FLOAT" => $"FLOAT({r.Str(5)})",
            "VARCHAR2" or "CHAR" => r.Str(9) == "C" ? $"{type}({r.Str(8)} CHAR)" : $"{type}({r.Str(4)} BYTE)",
            "NVARCHAR2" or "NCHAR" => $"{type}({r.Str(8)})",
            "RAW" or "UROWID" => $"{type}({r.Str(4)})",
            _ => type,
        };
    }

    /// <returns>Kısıtların dayandığı index'ler; kısıtla birlikte oluştukları için ayrıca listelenmezler.</returns>
    static async Task<HashSet<string>> ReadConstraints(DbConnection c, Dictionary<string, TableDef> tables, string owner, string me, Func<string, string> local, CancellationToken ct)
    {
        // Katalog view'larını sunucuda birleştirmek büyük sözlükte saniyeler sürer; burada birleştirilir.
        var columns = new Dictionary<string, (string table, List<string> cols)>();
        Task Columns(string where) => QueryAsync(c, $"SELECT owner, constraint_name, table_name, column_name FROM all_cons_columns WHERE {where} ORDER BY owner, constraint_name, position", r =>
        {
            var key = r.Str(0) + "." + r.Str(1);
            if (!columns.TryGetValue(key, out var x)) columns[key] = x = (r.Str(2), []);
            x.cols.Add(r.Str(3));
        }, ct);
        await Columns($"owner={me}");
        var rows = new List<string?[]>();
        await QueryAsync(c, $"""
            SELECT table_name, constraint_name, constraint_type, generated, deferrable, deferred, status, validated, delete_rule, r_owner, r_constraint_name, index_name, search_condition
            FROM all_constraints WHERE owner={me} AND constraint_type IN ('P','U','C','R') ORDER BY table_name, constraint_name
            """, r => rows.Add([.. Enumerable.Range(0, 13).Select(r.StrN)]), ct);
        // FK başka şemadaki bir anahtara da bakabilir.
        foreach (var g in rows.Where(r => r[9] != null && r[9] != owner).GroupBy(r => r[9]!))
            foreach (var part in g.Select(r => SqlDialect.Oracle.Literal(r[10]!)).Distinct().Chunk(500))
                await Columns($"owner={SqlDialect.Oracle.Literal(g.Key)} AND constraint_name IN ({string.Join(", ", part)})");
        var backing = new HashSet<string>();
        foreach (var r in rows)
        {
            if (!tables.TryGetValue(r[0]!, out var t)) continue;
            var cols = columns.GetValueOrDefault(owner + "." + r[1]).cols ?? [];
            var list = string.Join(", ", cols.Select(Q));
            if (r[11] is { } index) backing.Add(index);
            var k = new ConstraintDef { Name = r[1]!, IsSystemNamed = r[3] == "GENERATED NAME", Columns = cols, Deferrable = r[4] == "DEFERRABLE", IsDisabled = r[6] == "DISABLED" };
            switch (r[2])
            {
                case "P": (k.Kind, k.Definition) = (ConstraintKind.PrimaryKey, $"PRIMARY KEY ({list})"); break;
                case "U": (k.Kind, k.Definition) = (ConstraintKind.Unique, $"UNIQUE ({list})"); break;
                case "C":
                    var text = local(r[12]!);
                    // NOT NULL da burada CHECK olarak durur; kolonun kendisinde zaten var.
                    if (cols.Count == 1 && text == $"{Q(cols[0])} IS NOT NULL" && !t.Columns.First(x => x.Name == cols[0]).Nullable) continue;
                    (k.Kind, k.Definition) = (ConstraintKind.Check, $"CHECK ({text})");
                    break;
                default:
                    var target = columns.GetValueOrDefault(r[9] + "." + r[10]);
                    if (target.cols == null) continue; // başvurulan tablo görülemiyor
                    k.Kind = ConstraintKind.ForeignKey;
                    (k.RefSchema, k.RefTable, k.RefColumns) = (r[9] == owner ? "" : r[9]!, target.table, [.. target.cols]);
                    k.Cascades = r[8] is "CASCADE" or "SET NULL";
                    k.Definition = $"FOREIGN KEY ({list}) REFERENCES {SqlDialect.Oracle.Name(k.RefSchema, k.RefTable)} ({string.Join(", ", k.RefColumns.Select(Q))}){(k.Cascades ? " ON DELETE " + r[8] : "")}";
                    break;
            }
            if (k.Deferrable) k.Definition += r[5] == "DEFERRED" ? " DEFERRABLE INITIALLY DEFERRED" : " DEFERRABLE";
            if (k.IsDisabled) k.Definition += " DISABLE";
            else if (r[7] == "NOT VALIDATED") (k.IsNotTrusted, k.Definition) = (true, k.Definition + " ENABLE NOVALIDATE");
            t.Constraints.Add(k);
        }
        return backing;
    }

    static async Task ReadIndexes(DbConnection c, DbSchema s, Dictionary<string, TableDef> tables, string me, HashSet<string> backing, Func<string, string> local, CancellationToken ct)
    {
        var expressions = new Dictionary<(string, string), string>();
        await QueryAsync(c, $"SELECT index_name, column_position, column_expression FROM all_ind_expressions WHERE index_owner={me}", r => expressions[(r.Str(0), r.Str(1))] = local(r.Str(2)), ct);
        var parts = new Dictionary<string, List<(string sql, string? col)>>();
        await QueryAsync(c, $"SELECT index_name, column_position, column_name, descend FROM all_ind_columns WHERE index_owner={me} ORDER BY index_name, column_position", r =>
        {
            if (!parts.TryGetValue(r.Str(0), out var l)) parts[r.Str(0)] = l = [];
            var desc = r.Str(3) == "DESC" ? " DESC" : "";
            // Azalan kolon da ifade olarak saklanır; ifade yalnızca "KOLON" ise düz kolondur.
            if (!expressions.TryGetValue((r.Str(0), r.Str(1)), out var e)) l.Add((Q(r.Str(2)) + desc, r.Str(2)));
            else l.Add((e + desc, PlainName().Match(e) is { Success: true } m ? m.Groups[1].Value : null));
        }, ct);
        await QueryAsync(c, $"SELECT table_name, index_name, index_type, uniqueness, partitioned FROM all_indexes WHERE owner={me} AND table_owner={me} AND index_type<>'LOB' ORDER BY table_name, index_name", r =>
        {
            var (name, type) = (r.Str(1), r.Str(2));
            if (!tables.TryGetValue(r.Str(0), out var t) || backing.Contains(name) || type.StartsWith("IOT") || !parts.TryGetValue(name, out var cols)) return;
            if (type.Contains("DOMAIN") || r.Str(4) == "YES") { s.Warnings.Add(L.F($"Karşılaştırılmadı: {name} ({(r.Str(4) == "YES" ? "PARTITIONED" : type)} INDEX)")); return; }
            List<string> names = [.. cols.Where(x => x.col != null).Select(x => x.col!)];
            t.Indexes.Add(new()
            {
                Name = name, IsUnique = r.Str(3) == "UNIQUE", IsPartial = names.Count < cols.Count, KeyColumns = names,
                // İfadede geçen kolon da kaldırılmadan önce index'in kaldırılmasını gerektirir.
                AllColumns = [.. t.Columns.Select(x => x.Name).Where(n => names.Contains(n) || cols.Any(x => x.col == null && x.sql.Contains(Q(n))))],
                Definition = $"CREATE {(r.Str(3) == "UNIQUE" ? "UNIQUE " : type.Contains("BITMAP") ? "BITMAP " : "")}INDEX {Q(name)} ON {Q(t.Name)} ({string.Join(", ", cols.Select(x => x.sql))}){(type.EndsWith("/REV") ? " REVERSE" : "")}",
            });
        }, ct);
    }

    static ObjectKind? KindOf(string type) => type switch
    {
        "TABLE" => ObjectKind.Table, "VIEW" => ObjectKind.View, "MATERIALIZED VIEW" => ObjectKind.MaterializedView, "FUNCTION" => ObjectKind.Function, "PROCEDURE" => ObjectKind.Procedure,
        "PACKAGE" => ObjectKind.Package, "PACKAGE BODY" or "TYPE BODY" => ObjectKind.PackageBody, "TYPE" => ObjectKind.Type, "SEQUENCE" => ObjectKind.Sequence, "TRIGGER" => ObjectKind.Trigger, _ => null,
    };

    static async Task ReadObjects(DbConnection c, DbSchema s, Dictionary<string, TableDef> tables, Dictionary<string, List<string>> viewColumns, string me, CancellationToken ct)
    {
        // Döngüsel sequence MINVALUE'dan, diğeri de en küçük değerden başlar; hedefteki sayacın yeri ortama özgüdür.
        await QueryAsync(c, $"""
            SELECT sequence_name, TO_CHAR(increment_by), TO_CHAR(min_value), TO_CHAR(max_value), cycle_flag, order_flag, TO_CHAR(cache_size)
            FROM all_sequences WHERE sequence_owner={me} AND SUBSTR(sequence_name,1,6)<>'ISEQ$$' ORDER BY 1
            """, r => s.Objects.Add(new()
        {
            Kind = ObjectKind.Sequence, Name = r.Str(0), DropSql = $"DROP SEQUENCE {Q(r.Str(0))}",
            Definition = $"CREATE SEQUENCE {Q(r.Str(0))} INCREMENT BY {r.Str(1)} MINVALUE {r.Str(2)} MAXVALUE {r.Str(3)} {(r.Str(4) == "Y" ? "CYCLE" : "NOCYCLE")} {(r.Str(6) == "0" ? "NOCACHE" : "CACHE " + r.Str(6))} {(r.Str(5) == "Y" ? "ORDER" : "NOORDER")}",
        }), ct);

        await QueryAsync(c, $"SELECT view_name, text FROM all_views WHERE owner={me} ORDER BY view_name", r => s.Objects.Add(new()
        {
            Kind = ObjectKind.View, Name = r.Str(0), DropSql = $"DROP VIEW {Q(r.Str(0))}",
            Definition = $"CREATE VIEW {Q(r.Str(0))} ({string.Join(", ", (viewColumns.GetValueOrDefault(r.Str(0)) ?? []).Select(Q))}) AS\n{r.Str(1).Trim()}",
        }), ct);
        await QueryAsync(c, $"SELECT mview_name, refresh_method, refresh_mode, query FROM all_mviews WHERE owner={me} ORDER BY mview_name", r => s.Objects.Add(new()
        {
            Kind = ObjectKind.MaterializedView, Name = r.Str(0), DropSql = $"DROP MATERIALIZED VIEW {Q(r.Str(0))}",
            Definition = $"CREATE MATERIALIZED VIEW {Q(r.Str(0))} {(r.Str(1) == "NEVER" ? "NEVER REFRESH" : $"REFRESH {r.Str(1)} ON {r.Str(2)}")} AS\n{r.Str(3).Trim()}",
        }), ct);

        var triggers = new Dictionary<string, string>();
        await QueryAsync(c, $"SELECT trigger_name, base_object_type, table_name, status FROM all_triggers WHERE owner={me} ORDER BY trigger_name", r =>
        {
            if (r.Str(0).StartsWith("BIN$")) return;
            if (r.Str(1) is not ("TABLE" or "VIEW")) { s.Warnings.Add(L.F($"Karşılaştırılmadı: {r.Str(0)} ({r.Str(1)} TRIGGER)")); return; }
            triggers[r.Str(0)] = r.Str(2);
            if (r.Str(3) == "DISABLED") s.Warnings.Add(L.F($"Trigger kapalı; aktarılırsa açık oluşturulur: {r.Str(0)}"));
        }, ct);

        var source = new List<(string type, string name, StringBuilder text)>();
        await QueryAsync(c, $"""
            SELECT type, name, text FROM all_source WHERE owner={me} AND type IN ('FUNCTION','PROCEDURE','PACKAGE','PACKAGE BODY','TYPE','TYPE BODY','TRIGGER')
              AND SUBSTR(name,1,9)<>'SYS_PLSQL' AND SUBSTR(name,1,5)<>'SYSTP' ORDER BY type, name, line
            """, r =>
        {
            if (source.Count == 0 || source[^1].type != r.Str(0) || source[^1].name != r.Str(1)) source.Add((r.Str(0), r.Str(1), new()));
            source[^1].text.Append(r.Str(2));
        }, ct);
        foreach (var (type, name, sb) in source)
        {
            var text = sb.ToString().TrimEnd('\0', ' ', '\t', '\r', '\n');
            if (Wrapped().IsMatch(text)) { s.Warnings.Add(L.F($"Karşılaştırılmadı: {name} ({type}, wrapped)")); continue; }
            string? table = null;
            if (type == "TRIGGER" && !triggers.TryGetValue(name, out table)) continue;
            s.Objects.Add(new()
            {
                Kind = KindOf(type)!.Value, Name = table != null ? $"{table}.{name}" : name, Definition = "CREATE " + text, DropSql = $"DROP {type} {Q(name)}",
                Parent = table == null ? null : new(tables.ContainsKey(table) ? ObjectKind.Table : ObjectKind.View, "", table),
            });
        }

        var byKey = s.Objects.Where(o => o.Kind != ObjectKind.Trigger).DistinctBy(o => o.Key).ToDictionary(o => o.Key);
        await QueryAsync(c, $"SELECT type, name, referenced_type, referenced_name FROM all_dependencies WHERE owner={me} AND referenced_owner={me}", r =>
        {
            if (KindOf(r.Str(0)) is not { } kind || KindOf(r.Str(2)) is not { } on) return;
            var (from, to) = (new ObjectKey(kind, "", r.Str(1)), new ObjectKey(on, "", r.Str(3)));
            if (from == to) return;
            // Materialized view, başvuruda aynı adlı tablosuyla görünür.
            if (on == ObjectKind.Table && byKey.ContainsKey(to with { Kind = ObjectKind.MaterializedView })) to = to with { Kind = ObjectKind.MaterializedView };
            if (byKey.TryGetValue(from, out var o)) o.Dependencies.Add(to);
            else if (kind == ObjectKind.Table && tables.TryGetValue(from.Name, out var t)) t.Dependencies.Add(to);
        }, ct);
        await QueryAsync(c, $"SELECT synonym_name FROM all_synonyms WHERE owner={me} ORDER BY 1", r => s.Warnings.Add(L.F($"Karşılaştırılmadı: {r.Str(0)} (SYNONYM)")), ct);
    }

    [GeneratedRegex("^\"([^\"]+)\"$")] private static partial Regex PlainName();
    [GeneratedRegex(@"^\S+(?:\s+BODY)?\s+\S+\s+wrapped\b", RegexOptions.IgnoreCase)] private static partial Regex Wrapped();
}
