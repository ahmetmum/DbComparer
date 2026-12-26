using System.Data.Common;
using DbComparer.Core.Connections;
using static DbComparer.Core.Connections.DbConnector;

namespace DbComparer.Core.Schema;

/// <summary>PostgreSQL 12+ kataloglarını okur. Eklentilere ait nesneler hariç tutulur.</summary>
public static class PgSchemaReader
{
    const string UserNs = "n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname !~ '^pg_(toast|temp)'";

    static string NotExt(string cls, string oid) =>
        $"NOT EXISTS (SELECT 1 FROM pg_depend x WHERE x.classid='{cls}'::regclass AND x.objid={oid} AND x.deptype='e')";

    static string Q(string s) => SqlDialect.Postgres.Quote(s);

    public static async Task<DbSchema> ReadAsync(DbConnection c, CancellationToken ct)
    {
        var s = new DbSchema { Engine = DbEngine.PostgreSql, ServerVersion = c.ServerVersion };
        var keys = new Dictionary<(string cls, long oid), ObjectKey>();
        var tables = new Dictionary<long, TableDef>();
        var objects = new Dictionary<ObjectKey, ScriptObject>();

        void Add(string cls, long oid, ScriptObject o)
        {
            s.Objects.Add(o);
            objects[o.Key] = o;
            if (oid != 0) keys[(cls, oid)] = o.Key;
        }

        await QueryAsync(c, "SELECT rolname::text FROM pg_roles", r => s.Principals.Add(r.Str(0)), ct);

        await QueryAsync(c, $"SELECT n.oid::bigint, n.nspname::text FROM pg_namespace n WHERE {UserNs} AND {NotExt("pg_namespace", "n.oid")}", r =>
            Add("pg_namespace", r.Long(0), new()
            {
                Kind = ObjectKind.Schema, Name = r.Str(1),
                Definition = $"CREATE SCHEMA {Q(r.Str(1))}", DropSql = $"DROP SCHEMA {Q(r.Str(1))}",
            }), ct);

        await QueryAsync(c, "SELECT e.oid::bigint, e.extname::text, n.nspname::text FROM pg_extension e JOIN pg_namespace n ON n.oid=e.extnamespace WHERE e.extname<>'plpgsql'", r =>
            Add("pg_extension", r.Long(0), new()
            {
                Kind = ObjectKind.Extension, Name = r.Str(1),
                Definition = $"CREATE EXTENSION IF NOT EXISTS {Q(r.Str(1))} WITH SCHEMA {Q(r.Str(2))}",
                DropSql = $"DROP EXTENSION {Q(r.Str(1))}",
            }), ct);

        await ReadTypes(c, Add, ct);
        await ReadSequences(c, Add, ct);
        await ReadTables(c, s, keys, tables, ct);

        // View'lar
        await QueryAsync(c, $"""
            SELECT c.oid::bigint, n.nspname::text, c.relname::text, c.relkind::text, pg_get_viewdef(c.oid),
                   array_to_string(c.reloptions, ', '),
                   ARRAY(SELECT pg_get_indexdef(i.indexrelid) FROM pg_index i WHERE i.indrelid=c.oid ORDER BY 1)
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE c.relkind IN ('v','m') AND {UserNs} AND {NotExt("pg_class", "c.oid")} ORDER BY 2,3
            """, r =>
        {
            var mat = r.Str(3) == "m";
            var word = mat ? "MATERIALIZED VIEW" : "VIEW";
            var name = $"{Q(r.Str(1))}.{Q(r.Str(2))}";
            var with = r.StrN(5) is { Length: > 0 } o ? $" WITH ({o})" : "";
            var def = $"CREATE {word} {name}{with} AS\n{r.Str(4).Trim().TrimEnd(';')}";
            foreach (var ix in r.Arr(6)) def += ";\n" + ix;
            Add("pg_class", r.Long(0), new()
            {
                Kind = mat ? ObjectKind.MaterializedView : ObjectKind.View, Schema = r.Str(1), Name = r.Str(2),
                Definition = def, DropSql = $"DROP {word} {name}",
            });
        }, ct);

        // Fonksiyon, prosedür (aggregate'ler ayrı ele alınır)
        await QueryAsync(c, $"""
            SELECT p.oid::bigint, n.nspname::text, p.proname::text, pg_get_function_identity_arguments(p.oid), p.prokind::text,
                   CASE WHEN p.prokind<>'a' THEN pg_get_functiondef(p.oid) END,
                   coalesce(pg_get_function_result(p.oid),'') || '|' || coalesce(array_to_string(p.proargnames, ','),'')
            FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
            WHERE {UserNs} AND {NotExt("pg_proc", "p.oid")} ORDER BY 2,3,4
            """, r =>
        {
            var name = $"{r.Str(2)}({r.Str(3)})";
            if (r.Str(4) == "a")
            {
                s.Warnings.Add(L.F($"Aggregate karşılaştırılmadı: {r.Str(1)}.{name}"));
                return;
            }
            var proc = r.Str(4) == "p";
            Add("pg_proc", r.Long(0), new()
            {
                Kind = proc ? ObjectKind.Procedure : ObjectKind.Function, Schema = r.Str(1), Name = name,
                Definition = r.Str(5).TrimEnd(), Signature = r.Str(6),
                DropSql = $"DROP {(proc ? "PROCEDURE" : "FUNCTION")} {Q(r.Str(1))}.{Q(r.Str(2))}({r.Str(3)})",
            });
        }, ct);

        await QueryAsync(c, $"""
            SELECT t.oid::bigint, n.nspname::text, c.relname::text, t.tgname::text, pg_get_triggerdef(t.oid), c.oid::bigint
            FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE NOT t.tgisinternal AND t.tgparentid=0 AND {UserNs} AND {NotExt("pg_class", "c.oid")} ORDER BY 2,3,4
            """.Replace("t.tgparentid=0", c.ServerVersion.StartsWith("12") ? "true" : "t.tgparentid=0"), r =>
            Add("pg_trigger", r.Long(0), new()
            {
                Kind = ObjectKind.Trigger, Schema = r.Str(1), Name = $"{r.Str(2)}.{r.Str(3)}", Definition = r.Str(4),
                DropSql = $"DROP TRIGGER {Q(r.Str(3))} ON {Q(r.Str(1))}.{Q(r.Str(2))}",
                Parent = keys.TryGetValue(("pg_class", r.Long(5)), out var k) ? k : null,
            }), ct);

        await ReadDependencies(c, keys, tables, objects, ct);
        await ReadPermissions(c, s, keys, Add, ct);

        await QueryAsync(c, $"SELECT n.nspname||'.'||c.relname||'.'||p.polname FROM pg_policy p JOIN pg_class c ON c.oid=p.polrelid JOIN pg_namespace n ON n.oid=c.relnamespace WHERE {UserNs}",
            r => s.Warnings.Add(L.F($"Satır güvenlik politikası (RLS) karşılaştırılmadı: {r.Str(0)}")), ct);
        return s;
    }

    static async Task ReadTypes(DbConnection c, Action<string, long, ScriptObject> add, CancellationToken ct)
    {
        await QueryAsync(c, $"""
            SELECT t.oid::bigint, n.nspname::text, t.typname::text, t.typtype::text,
                   ARRAY(SELECT e.enumlabel::text FROM pg_enum e WHERE e.enumtypid=t.oid ORDER BY e.enumsortorder),
                   CASE WHEN t.typtype='d' THEN format_type(t.typbasetype,t.typtypmod)
                        || coalesce(' DEFAULT '||t.typdefault,'') || CASE WHEN t.typnotnull THEN ' NOT NULL' ELSE '' END
                        || coalesce((SELECT string_agg(' CONSTRAINT '||quote_ident(k.conname)||' '||pg_get_constraintdef(k.oid),'' ORDER BY k.conname)
                                     FROM pg_constraint k WHERE k.contypid=t.oid AND k.contype='c'),'') END,
                   CASE WHEN t.typtype='c' THEN (SELECT string_agg(quote_ident(a.attname)||' '||format_type(a.atttypid,a.atttypmod),', ' ORDER BY a.attnum)
                                     FROM pg_attribute a WHERE a.attrelid=t.typrelid AND a.attnum>0 AND NOT a.attisdropped) END,
                   (SELECT format_type(g.rngsubtype,NULL) FROM pg_range g WHERE g.rngtypid=t.oid)
            FROM pg_type t JOIN pg_namespace n ON n.oid=t.typnamespace LEFT JOIN pg_class c ON c.oid=t.typrelid
            WHERE t.typtype IN ('e','d','c','r') AND (t.typtype<>'c' OR c.relkind='c') AND {UserNs} AND {NotExt("pg_type", "t.oid")}
            ORDER BY 2,3
            """, r =>
        {
            var name = $"{Q(r.Str(1))}.{Q(r.Str(2))}";
            var domain = r.Str(3) == "d";
            var labels = r.Str(3) == "e" ? r.Arr(4).ToList() : null;
            add("pg_type", r.Long(0), new()
            {
                Kind = ObjectKind.Type, Schema = r.Str(1), Name = r.Str(2), EnumLabels = labels,
                Definition = r.Str(3) switch
                {
                    "e" => $"CREATE TYPE {name} AS ENUM ({string.Join(", ", labels!.Select(SqlDialect.Postgres.Literal))})",
                    "d" => $"CREATE DOMAIN {name} AS {r.Str(5)}",
                    "c" => $"CREATE TYPE {name} AS ({r.Str(6)})",
                    _ => $"CREATE TYPE {name} AS RANGE (subtype = {r.Str(7)})",
                },
                DropSql = $"DROP {(domain ? "DOMAIN" : "TYPE")} {name}",
            });
        }, ct);
    }

    static async Task ReadSequences(DbConnection c, Action<string, long, ScriptObject> add, CancellationToken ct)
    {
        await QueryAsync(c, $"""
            SELECT c.oid::bigint, n.nspname::text, c.relname::text, format_type(q.seqtypid,NULL), q.seqincrement, q.seqmin, q.seqmax,
                   q.seqstart, q.seqcache, q.seqcycle, quote_ident(tn.nspname)||'.'||quote_ident(tc.relname)||'.'||quote_ident(a.attname)
            FROM pg_sequence q JOIN pg_class c ON c.oid=q.seqrelid JOIN pg_namespace n ON n.oid=c.relnamespace
            LEFT JOIN pg_depend d ON d.classid='pg_class'::regclass AND d.objid=c.oid AND d.refclassid='pg_class'::regclass AND d.deptype='a' AND d.refobjsubid>0
            LEFT JOIN pg_class tc ON tc.oid=d.refobjid LEFT JOIN pg_namespace tn ON tn.oid=tc.relnamespace
            LEFT JOIN pg_attribute a ON a.attrelid=d.refobjid AND a.attnum=d.refobjsubid
            WHERE {UserNs} AND {NotExt("pg_class", "c.oid")}
              AND NOT EXISTS (SELECT 1 FROM pg_depend i WHERE i.classid='pg_class'::regclass AND i.objid=c.oid AND i.deptype='i')
            ORDER BY 2,3
            """, r =>
        {
            var name = $"{Q(r.Str(1))}.{Q(r.Str(2))}";
            add("pg_class", r.Long(0), new()
            {
                Kind = ObjectKind.Sequence, Schema = r.Str(1), Name = r.Str(2),
                Definition = $"CREATE SEQUENCE {name} AS {r.Str(3)} INCREMENT BY {r.Str(4)} MINVALUE {r.Str(5)} MAXVALUE {r.Str(6)} START WITH {r.Str(7)} CACHE {r.Str(8)} {(r.Bool(9) ? "CYCLE" : "NO CYCLE")}",
                // Sahibi olan tablo/kolon silinince sequence de kendiliğinden silinir.
                DropSql = $"DROP SEQUENCE IF EXISTS {name}",
                OwnedBySql = r.StrN(10) is { } own ? $"ALTER SEQUENCE {name} OWNED BY {own}" : null,
            });
        }, ct);
    }

    static async Task ReadTables(DbConnection c, DbSchema s, Dictionary<(string, long), ObjectKey> keys,
        Dictionary<long, TableDef> tables, CancellationToken ct)
    {
        await QueryAsync(c, $"""
            SELECT c.oid::bigint, n.nspname::text, c.relname::text, c.relkind::text,
                   CASE WHEN c.relkind='p' THEN pg_get_partkeydef(c.oid) END,
                   CASE WHEN c.relispartition THEN (SELECT quote_ident(pn.nspname)||'.'||quote_ident(pc.relname) FROM pg_inherits i
                        JOIN pg_class pc ON pc.oid=i.inhparent JOIN pg_namespace pn ON pn.oid=pc.relnamespace WHERE i.inhrelid=c.oid) END,
                   pg_get_expr(c.relpartbound, c.oid),
                   NOT c.relispartition AND EXISTS (SELECT 1 FROM pg_inherits i WHERE i.inhrelid=c.oid), c.relpersistence::text
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE c.relkind IN ('r','p','f') AND c.relpersistence<>'t' AND {UserNs} AND {NotExt("pg_class", "c.oid")} ORDER BY 2,3
            """, r =>
        {
            var t = new TableDef
            {
                Schema = r.Str(1), Name = r.Str(2), PartitionBy = r.StrN(4),
                PartitionOf = r.StrN(5) is { } p ? $"PARTITION OF {p} {r.Str(6)}" : null,
                UnsupportedReason = r.Str(3) == "f" ? "Foreign table" : r.Bool(7) ? L.T("Tablo kalıtımı (INHERITS)")
                    : r.Str(8) == "u" ? "UNLOGGED tablo" : null,
            };
            tables[r.Long(0)] = t;
            keys[("pg_class", r.Long(0))] = t.Key;
            s.Tables.Add(t);
        }, ct);

        await QueryAsync(c, $"""
            SELECT a.attrelid::bigint, a.attname::text, format_type(a.atttypid,a.atttypmod), a.attnotnull, pg_get_expr(d.adbin,d.adrelid),
                   a.attidentity::text, a.attgenerated::text,
                   CASE WHEN a.attcollation<>t.typcollation AND a.attcollation<>0 THEN quote_ident(cn.nspname)||'.'||quote_ident(co.collname) END
            FROM pg_attribute a JOIN pg_class c ON c.oid=a.attrelid JOIN pg_namespace n ON n.oid=c.relnamespace JOIN pg_type t ON t.oid=a.atttypid
            LEFT JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
            LEFT JOIN pg_collation co ON co.oid=a.attcollation LEFT JOIN pg_namespace cn ON cn.oid=co.collnamespace
            WHERE c.relkind IN ('r','p','f') AND a.attnum>0 AND NOT a.attisdropped AND {UserNs} ORDER BY a.attrelid, a.attnum
            """, r =>
        {
            if (!tables.TryGetValue(r.Long(0), out var t)) return;
            var gen = r.Str(6);
            t.Columns.Add(new()
            {
                Name = r.Str(1), Type = r.Str(2), Nullable = !r.Bool(3),
                Default = gen == "" ? r.StrN(4) : null,
                Identity = r.Str(5) switch { "a" => "ALWAYS", "d" => "BY DEFAULT", _ => null },
                Generated = gen switch { "s" => $"({r.Str(4)}) STORED", "v" => $"({r.Str(4)}) VIRTUAL", _ => null },
                Collation = r.StrN(7),
            });
        }, ct);

        await QueryAsync(c, $"""
            SELECT k.conrelid::bigint, k.conname::text, k.contype::text, pg_get_constraintdef(k.oid),
                   ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY u(n,o) JOIN pg_attribute a ON a.attrelid=k.conrelid AND a.attnum=u.n ORDER BY u.o),
                   fn.nspname::text, fc.relname::text,
                   ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY u(n,o) JOIN pg_attribute a ON a.attrelid=k.confrelid AND a.attnum=u.n ORDER BY u.o),
                   k.condeferrable, k.confdeltype::text, k.confupdtype::text
            FROM pg_constraint k JOIN pg_class c ON c.oid=k.conrelid JOIN pg_namespace n ON n.oid=c.relnamespace
            LEFT JOIN pg_class fc ON fc.oid=k.confrelid LEFT JOIN pg_namespace fn ON fn.oid=fc.relnamespace
            WHERE k.contype IN ('p','u','c','f','x') AND k.conparentid=0 AND (k.conislocal OR k.coninhcount=0) AND {UserNs}
            ORDER BY k.conrelid, k.conname
            """, r =>
        {
            if (!tables.TryGetValue(r.Long(0), out var t)) return;
            t.Constraints.Add(new()
            {
                Name = r.Str(1), Definition = r.Str(3), Columns = [.. r.Arr(4)],
                Kind = r.Str(2) switch
                {
                    "p" => ConstraintKind.PrimaryKey, "u" => ConstraintKind.Unique, "c" => ConstraintKind.Check,
                    "x" => ConstraintKind.Exclusion, _ => ConstraintKind.ForeignKey,
                },
                RefSchema = r.StrN(5), RefTable = r.StrN(6), RefColumns = [.. r.Arr(7)], Deferrable = r.Bool(8),
                Cascades = r.Str(2) == "f" && (r.Str(9) is "c" or "n" or "d" || r.Str(10) is "c" or "n" or "d"),
            });
        }, ct);

        await QueryAsync(c, $"""
            SELECT i.indrelid::bigint, ic.relname::text, pg_get_indexdef(i.indexrelid), i.indisunique, i.indpred IS NOT NULL OR i.indexprs IS NOT NULL,
                   ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY u(n,o) JOIN pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=u.n WHERE u.o<=i.indnkeyatts ORDER BY u.o),
                   ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) u(n) JOIN pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=u.n)
            FROM pg_index i JOIN pg_class ic ON ic.oid=i.indexrelid JOIN pg_class c ON c.oid=i.indrelid JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE c.relkind IN ('r','p') AND {UserNs}
              AND NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conindid=i.indexrelid AND k.contype IN ('p','u','x'))
              AND NOT EXISTS (SELECT 1 FROM pg_inherits h WHERE h.inhrelid=i.indexrelid)
            ORDER BY 1,2
            """, r =>
        {
            if (!tables.TryGetValue(r.Long(0), out var t)) return;
            t.Indexes.Add(new()
            {
                Name = r.Str(1), Definition = r.Str(2), IsUnique = r.Bool(3), IsPartial = r.Bool(4),
                KeyColumns = [.. r.Arr(5)], AllColumns = [.. r.Arr(6)],
            });
        }, ct);
    }

    static async Task ReadDependencies(DbConnection c, Dictionary<(string, long), ObjectKey> keys,
        Dictionary<long, TableDef> tables, Dictionary<ObjectKey, ScriptObject> objects, CancellationToken ct)
    {
        // Alt nesneler (view kuralı, kolon varsayılanı, kısıt, dizi tipi, satır tipi) sahibi olan nesneye çevrilir.
        const string map = """
            CASE {0}
              WHEN 'pg_rewrite'::regclass THEN (SELECT ev_class::bigint FROM pg_rewrite WHERE oid={1})
              WHEN 'pg_attrdef'::regclass THEN (SELECT adrelid::bigint FROM pg_attrdef WHERE oid={1})
              WHEN 'pg_constraint'::regclass THEN (SELECT CASE WHEN conrelid<>0 THEN conrelid ELSE contypid END::bigint FROM pg_constraint WHERE oid={1})
              WHEN 'pg_type'::regclass THEN (SELECT CASE WHEN t.typrelid<>0 AND EXISTS (SELECT 1 FROM pg_class k WHERE k.oid=t.typrelid AND k.relkind<>'c') THEN t.typrelid
                                                         WHEN t.typelem<>0 AND t.typcategory='A' THEN t.typelem ELSE t.oid END::bigint FROM pg_type t WHERE t.oid={1})
              ELSE {1}::bigint END
            """;
        var sql = $"""
            SELECT DISTINCT {string.Format(map, "d.classid", "d.objid")}, {string.Format(map, "d.refclassid", "d.refobjid")}
            FROM pg_depend d
            WHERE d.deptype IN ('n','a','i') AND d.refobjid>=16384 AND d.objid>=16384
              AND d.classid IN ('pg_class'::regclass,'pg_rewrite'::regclass,'pg_attrdef'::regclass,'pg_constraint'::regclass,'pg_proc'::regclass,'pg_type'::regclass)
              AND d.refclassid IN ('pg_class'::regclass,'pg_proc'::regclass,'pg_type'::regclass)
              -- SERIAL: sequence -> tablo (sahiplik) ilişkisi döngü yaratır; OWNED BY sonradan verilir.
              AND NOT (d.classid='pg_class'::regclass AND d.deptype='a' AND EXISTS (SELECT 1 FROM pg_class q WHERE q.oid=d.objid AND q.relkind='S'))
              -- FK'lar en sonda eklenir, sıralamayı etkilemesin.
              AND NOT (d.classid='pg_constraint'::regclass AND EXISTS (SELECT 1 FROM pg_constraint f WHERE f.oid=d.objid AND f.contype='f'))
            """;
        // OID tüm sınıflar arasında pratikte benzersizdir; değilse yanlış eşleşme yerine ilk sınıf kazanır.
        var byOid = new Dictionary<long, ObjectKey>();
        foreach (var ((cls, oid), key) in keys)
            if (cls is "pg_class" or "pg_proc" or "pg_type") byOid.TryAdd(oid, key);
        await QueryAsync(c, sql, r =>
        {
            if (!byOid.TryGetValue(r.Long(0), out var from) || !byOid.TryGetValue(r.Long(1), out var to) || from == to) return;
            var list = from.Kind == ObjectKind.Table
                ? tables.TryGetValue(r.Long(0), out var t) ? t.Dependencies : null
                : objects.TryGetValue(from, out var o) ? o.Dependencies : null;
            if (list != null && !list.Contains(to)) list.Add(to);
        }, ct);
    }

    static async Task ReadPermissions(DbConnection c, DbSchema s, Dictionary<(string, long), ObjectKey> keys,
        Action<string, long, ScriptObject> add, CancellationToken ct)
    {
        var grantees = new HashSet<string>();
        // publicDefault: ACL hiç değiştirilmemişken PUBLIC'in zaten sahip olduğu yetki (fonksiyonlarda EXECUTE).
        var sql = $"""
            WITH acl AS (
              SELECT 'pg_class' cls, c.oid, CASE c.relkind WHEN 'S' THEN 'SEQUENCE ' ELSE 'TABLE ' END || quote_ident(n.nspname)||'.'||quote_ident(c.relname) tgt,
                     c.relacl acl, c.relowner own, false pubexec
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE c.relkind IN ('r','p','v','m','S') AND {UserNs} AND {NotExt("pg_class", "c.oid")}
              UNION ALL
              SELECT 'pg_proc', p.oid, CASE p.prokind WHEN 'p' THEN 'PROCEDURE ' ELSE 'FUNCTION ' END || quote_ident(n.nspname)||'.'||quote_ident(p.proname)||'('||pg_get_function_identity_arguments(p.oid)||')',
                     p.proacl, p.proowner, true
              FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE p.prokind IN ('f','p','w') AND {UserNs} AND {NotExt("pg_proc", "p.oid")}
              UNION ALL
              SELECT 'pg_namespace', n.oid, 'SCHEMA '||quote_ident(n.nspname), n.nspacl, n.nspowner, false FROM pg_namespace n WHERE {UserNs})
            SELECT a.cls, a.oid::bigint, a.tgt, x.privilege_type::text, x.is_grantable, r.rolname::text, false
            FROM acl a CROSS JOIN LATERAL aclexplode(a.acl) x LEFT JOIN pg_roles r ON r.oid=x.grantee
            WHERE a.acl IS NOT NULL AND x.grantee<>a.own AND NOT (a.pubexec AND x.grantee=0 AND x.privilege_type='EXECUTE')
            UNION ALL
            SELECT a.cls, a.oid::bigint, a.tgt, 'EXECUTE', false, NULL, true FROM acl a
            WHERE a.pubexec AND a.acl IS NOT NULL AND NOT EXISTS (SELECT 1 FROM aclexplode(a.acl) x WHERE x.grantee=0 AND x.privilege_type='EXECUTE')
            ORDER BY 3,6,4
            """;
        await QueryAsync(c, sql, r =>
        {
            var who = r.StrN(5);
            var to = who == null ? "PUBLIC" : Q(who);
            if (who != null) grantees.Add(who);
            var priv = r.Str(3);
            var grant = $"GRANT {priv} ON {r.Str(2)} TO {to}" + (r.Bool(4) ? " WITH GRANT OPTION" : "");
            var revoke = $"REVOKE {priv} ON {r.Str(2)} FROM {to}";
            var inverted = r.Bool(6);
            add("", 0, new()
            {
                Kind = ObjectKind.Permission, Name = inverted ? revoke : grant, Definition = inverted ? revoke : grant,
                DropSql = inverted ? grant : revoke, Principal = who,
                Parent = keys.TryGetValue((r.Str(0), r.Long(1)), out var k) ? k : null,
            });
        }, ct);

        // Roller sunucu genelindedir; yalnızca bu veritabanında yetkisi olanlar gösterilir.
        await QueryAsync(c, "SELECT rolname::text, rolcanlogin, rolcreatedb, rolcreaterole, rolinherit FROM pg_roles WHERE NOT rolsuper AND rolname !~ '^pg_' ORDER BY 1", r =>
        {
            if (!grantees.Contains(r.Str(0))) return;
            var opts = $"{(r.Bool(1) ? "LOGIN" : "NOLOGIN")}{(r.Bool(2) ? " CREATEDB" : "")}{(r.Bool(3) ? " CREATEROLE" : "")}{(r.Bool(4) ? "" : " NOINHERIT")}";
            var create = $"CREATE ROLE {Q(r.Str(0))} {opts}";
            add("", 0, new()
            {
                Kind = ObjectKind.Role, Name = r.Str(0), DropSql = $"DROP ROLE {Q(r.Str(0))}",
                Definition = $"DO $do$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = {SqlDialect.Postgres.Literal(r.Str(0))}) THEN {create}; END IF; END $do$",
            });
        }, ct);
    }
}
