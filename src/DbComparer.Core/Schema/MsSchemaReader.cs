using System.Data.Common;
using DbComparer.Core.Connections;
using static DbComparer.Core.Connections.DbConnector;

namespace DbComparer.Core.Schema;

/// <summary>SQL Server 2016 SP1+ / Azure SQL kataloglarını okur (CREATE OR ALTER gerektirir).</summary>
public static class MsSchemaReader
{
    static string Q(string s) => SqlDialect.SqlServer.Quote(s);

    const string TypeSql = """
        CASE WHEN ty.is_user_defined=1 THEN QUOTENAME(SCHEMA_NAME(ty.schema_id))+'.'+QUOTENAME(ty.name)
             ELSE ty.name + CASE
               WHEN ty.name IN ('varchar','char','varbinary','binary') THEN '('+CASE WHEN c.max_length=-1 THEN 'max' ELSE CAST(c.max_length AS varchar(10)) END+')'
               WHEN ty.name IN ('nvarchar','nchar') THEN '('+CASE WHEN c.max_length=-1 THEN 'max' ELSE CAST(c.max_length/2 AS varchar(10)) END+')'
               WHEN ty.name IN ('decimal','numeric') THEN '('+CAST(c.precision AS varchar(5))+','+CAST(c.scale AS varchar(5))+')'
               WHEN ty.name IN ('datetime2','time','datetimeoffset') THEN '('+CAST(c.scale AS varchar(5))+')'
               ELSE '' END END
        """;

    public static async Task<DbSchema> ReadAsync(DbConnection c, CancellationToken ct)
    {
        var s = new DbSchema { Engine = DbEngine.SqlServer, ServerVersion = c.ServerVersion };
        var tables = new Dictionary<long, TableDef>();
        var objects = new Dictionary<long, ScriptObject>();
        var types = new Dictionary<long, ObjectKey>();

        await QueryAsync(c, "SELECT name FROM sys.database_principals", r => s.Principals.Add(r.Str(0)), ct);

        await QueryAsync(c, "SELECT name FROM sys.schemas WHERE schema_id BETWEEN 5 AND 16383 ORDER BY name", r => s.Objects.Add(new()
        {
            Kind = ObjectKind.Schema, Name = r.Str(0), Definition = $"CREATE SCHEMA {Q(r.Str(0))}", DropSql = $"DROP SCHEMA {Q(r.Str(0))}",
        }), ct);

        await QueryAsync(c, "SELECT name FROM sys.database_principals WHERE type='R' AND is_fixed_role=0 AND name<>'public' ORDER BY name", r => s.Objects.Add(new()
        {
            Kind = ObjectKind.Role, Name = r.Str(0), Definition = $"CREATE ROLE {Q(r.Str(0))}", DropSql = $"DROP ROLE {Q(r.Str(0))}",
        }), ct);

        await ReadTypes(c, s, types, ct);

        await QueryAsync(c, """
            SELECT q.object_id, SCHEMA_NAME(q.schema_id), q.name, ty.name, CAST(q.start_value AS varchar(50)), CAST(q.increment AS varchar(50)),
                   CAST(q.minimum_value AS varchar(50)), CAST(q.maximum_value AS varchar(50)), q.is_cycling, q.is_cached, q.cache_size
            FROM sys.sequences q JOIN sys.types ty ON ty.user_type_id=q.user_type_id WHERE q.is_ms_shipped=0 ORDER BY 2,3
            """, r =>
        {
            var name = $"{Q(r.Str(1))}.{Q(r.Str(2))}";
            var cache = !r.Bool(9) ? "NO CACHE" : r.StrN(10) is { } n ? $"CACHE {n}" : "CACHE";
            var o = new ScriptObject
            {
                Kind = ObjectKind.Sequence, Schema = r.Str(1), Name = r.Str(2), DropSql = $"DROP SEQUENCE {name}",
                Definition = $"CREATE SEQUENCE {name} AS {r.Str(3)} START WITH {r.Str(4)} INCREMENT BY {r.Str(5)} MINVALUE {r.Str(6)} MAXVALUE {r.Str(7)} {(r.Bool(8) ? "CYCLE" : "NO CYCLE")} {cache}",
                Signature = r.Str(3),
            };
            objects[r.Long(0)] = o;
            s.Objects.Add(o);
        }, ct);

        await ReadTables(c, s, tables, types, ct);

        await QueryAsync(c, """
            SELECT o.object_id, SCHEMA_NAME(o.schema_id), o.name, RTRIM(o.type), m.definition, m.is_schema_bound, o.parent_object_id, OBJECT_NAME(o.parent_object_id),
                   (SELECT COUNT(*) FROM sys.indexes i WHERE i.object_id=o.object_id AND o.type='V' AND i.index_id>0)
            FROM sys.objects o LEFT JOIN sys.sql_modules m ON m.object_id=o.object_id
            WHERE o.is_ms_shipped=0 AND o.type IN ('V','P','FN','IF','TF','TR','PC','FS','FT','AF','TA') ORDER BY 2,3
            """, r =>
        {
            var (schema, name, type) = (r.Str(1), r.Str(2), r.Str(3));
            if (r.StrN(4) is not { } def)
            {
                s.Warnings.Add(L.F($"Tanımı okunamadı (CLR, şifreli ya da VIEW DEFINITION yetkisi yok): {schema}.{name}"));
                return;
            }
            if (r.Int(8) > 0) s.Warnings.Add(L.F($"Indexed view'ın index'leri karşılaştırılmadı: {schema}.{name}"));
            var (kind, word) = type switch
            {
                "V" => (ObjectKind.View, "VIEW"), "P" => (ObjectKind.Procedure, "PROCEDURE"),
                "TR" => (ObjectKind.Trigger, "TRIGGER"), _ => (ObjectKind.Function, "FUNCTION"),
            };
            var o = new ScriptObject
            {
                Kind = kind, Schema = schema, Name = kind == ObjectKind.Trigger ? $"{r.Str(7)}.{name}" : name,
                Definition = def.Replace("\r\n", "\n").Trim(), DropSql = $"DROP {word} {Q(schema)}.{Q(name)}",
                Signature = type, IsSchemaBound = r.Bool(5),
            };
            objects[r.Long(0)] = o;
            s.Objects.Add(o);
            if (kind != ObjectKind.Trigger) return;
            var pid = r.Long(6);
            o.Parent = tables.TryGetValue(pid, out var t) ? t.Key : objects.TryGetValue(pid, out var v) ? v.Key : null;
        }, ct);
        // Trigger, bağlı olduğu view'dan önce okunmuş olabilir.
        await QueryAsync(c, "SELECT object_id, parent_id FROM sys.triggers WHERE parent_class=1 AND is_ms_shipped=0", r =>
        {
            if (objects.TryGetValue(r.Long(0), out var o) && o.Parent == null && objects.TryGetValue(r.Long(1), out var v)) o.Parent = v.Key;
        }, ct);

        ObjectKey? Resolve(long id) => tables.TryGetValue(id, out var t) ? t.Key : objects.TryGetValue(id, out var o) ? o.Key : null;

        // Kısıtların (default/check) bağımlılıkları tabloya yazılır.
        await QueryAsync(c, """
            SELECT DISTINCT CASE WHEN o.type IN ('D','C') THEN o.parent_object_id ELSE d.referencing_id END,
                   CASE WHEN d.referenced_class=6 THEN -d.referenced_id ELSE COALESCE(d.referenced_id, OBJECT_ID(QUOTENAME(COALESCE(d.referenced_schema_name,SCHEMA_NAME(o.schema_id)))+'.'+QUOTENAME(d.referenced_entity_name))) END
            FROM sys.sql_expression_dependencies d JOIN sys.objects o ON o.object_id=d.referencing_id
            WHERE d.referencing_class=1 AND d.referenced_class IN (1,6) AND d.referenced_database_name IS NULL
            """, r =>
        {
            var (from, to) = (r.Long(0), r.Long(1));
            ObjectKey? target = to < 0 && types.TryGetValue(-to, out var tk) ? tk : Resolve(to);
            if (target is not { } k || from == to) return;
            var list = tables.TryGetValue(from, out var t) ? t.Dependencies : objects.TryGetValue(from, out var o) ? o.Dependencies : null;
            if (list != null && !list.Contains(k)) list.Add(k);
        }, ct);

        await ReadPermissions(c, s, Resolve, ct);
        return s;
    }

    static async Task ReadTypes(DbConnection c, DbSchema s, Dictionary<long, ObjectKey> types, CancellationToken ct)
    {
        await QueryAsync(c, """
            SELECT t.user_type_id, SCHEMA_NAME(t.schema_id), t.name, t.is_nullable,
                   b.name + CASE WHEN b.name IN ('varchar','char','varbinary','binary') THEN '('+CASE WHEN t.max_length=-1 THEN 'max' ELSE CAST(t.max_length AS varchar(10)) END+')'
                                 WHEN b.name IN ('nvarchar','nchar') THEN '('+CASE WHEN t.max_length=-1 THEN 'max' ELSE CAST(t.max_length/2 AS varchar(10)) END+')'
                                 WHEN b.name IN ('decimal','numeric') THEN '('+CAST(t.precision AS varchar(5))+','+CAST(t.scale AS varchar(5))+')'
                                 WHEN b.name IN ('datetime2','time','datetimeoffset') THEN '('+CAST(t.scale AS varchar(5))+')' ELSE '' END
            FROM sys.types t JOIN sys.types b ON b.user_type_id=t.system_type_id
            WHERE t.is_user_defined=1 AND t.is_table_type=0 AND t.is_assembly_type=0 ORDER BY 2,3
            """, r =>
        {
            var name = $"{Q(r.Str(1))}.{Q(r.Str(2))}";
            var o = new ScriptObject
            {
                Kind = ObjectKind.Type, Schema = r.Str(1), Name = r.Str(2), DropSql = $"DROP TYPE {name}",
                Definition = $"CREATE TYPE {name} FROM {r.Str(4)} {(r.Bool(3) ? "NULL" : "NOT NULL")}",
            };
            types[r.Long(0)] = o.Key;
            s.Objects.Add(o);
        }, ct);

        var tt = new Dictionary<long, (ScriptObject o, List<string> parts)>();
        await QueryAsync(c, $"""
            SELECT t.type_table_object_id, t.user_type_id, SCHEMA_NAME(t.schema_id), t.name, c.name, {TypeSql}, c.is_nullable, c.is_identity,
                   CASE WHEN ty.is_user_defined=1 THEN ty.user_type_id END, cc.definition
            FROM sys.table_types t JOIN sys.columns c ON c.object_id=t.type_table_object_id JOIN sys.types ty ON ty.user_type_id=c.user_type_id
            LEFT JOIN sys.computed_columns cc ON cc.object_id=c.object_id AND cc.column_id=c.column_id
            ORDER BY t.user_type_id, c.column_id
            """, r =>
        {
            if (!tt.TryGetValue(r.Long(0), out var e))
            {
                e = (new() { Kind = ObjectKind.Type, Schema = r.Str(2), Name = r.Str(3), DropSql = $"DROP TYPE {Q(r.Str(2))}.{Q(r.Str(3))}" }, []);
                tt[r.Long(0)] = e;
                types[r.Long(1)] = e.o.Key;
                s.Objects.Add(e.o);
            }
            e.parts.Add(r.StrN(9) is { } comp ? $"{Q(r.Str(4))} AS {comp}"
                : $"{Q(r.Str(4))} {r.Str(5)}{(r.Bool(7) ? " IDENTITY" : "")} {(r.Bool(6) ? "NULL" : "NOT NULL")}");
            if (types.TryGetValue(r.Long(8), out var dep) && !e.o.Dependencies.Contains(dep)) e.o.Dependencies.Add(dep);
        }, ct);
        await QueryAsync(c, """
            SELECT i.object_id, i.is_primary_key, i.type,
                   STUFF((SELECT ', '+QUOTENAME(c.name)+CASE WHEN ic.is_descending_key=1 THEN ' DESC' ELSE '' END FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
                          WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0 ORDER BY ic.key_ordinal FOR XML PATH(''),TYPE).value('.','nvarchar(max)'),1,2,'')
            FROM sys.indexes i JOIN sys.table_types t ON t.type_table_object_id=i.object_id WHERE i.is_primary_key=1 OR i.is_unique_constraint=1 ORDER BY 1,2 DESC,4
            """, r => tt[r.Long(0)].parts.Add($"{(r.Bool(1) ? "PRIMARY KEY" : "UNIQUE")} {(r.Int(2) == 1 ? "CLUSTERED" : "NONCLUSTERED")} ({r.Str(3)})"), ct);
        foreach (var (o, parts) in tt.Values)
            o.Definition = $"CREATE TYPE {Q(o.Schema)}.{Q(o.Name)} AS TABLE (\n    {string.Join(",\n    ", parts)}\n)";
    }

    static async Task ReadTables(DbConnection c, DbSchema s, Dictionary<long, TableDef> tables, Dictionary<long, ObjectKey> types, CancellationToken ct)
    {
        await QueryAsync(c, """
            SELECT t.object_id, SCHEMA_NAME(t.schema_id), t.name, t.temporal_type, t.is_memory_optimized, t.is_external, t.is_filetable,
                   (SELECT COUNT(*) FROM sys.indexes i JOIN sys.partition_schemes p ON p.data_space_id=i.data_space_id WHERE i.object_id=t.object_id AND i.index_id IN (0,1))
            FROM sys.tables t WHERE t.is_ms_shipped=0 AND t.name<>'sysdiagrams' ORDER BY 2,3
            """, r =>
        {
            var t = new TableDef
            {
                Schema = r.Str(1), Name = r.Str(2),
                UnsupportedReason = r.Int(3) != 0 ? L.T("Temporal tablo / geçmiş tablosu") : r.Bool(4) ? L.T("Bellek içi (memory-optimized) tablo")
                    : r.Bool(5) ? "External table" : r.Bool(6) ? "FileTable" : r.Int(7) > 0 ? L.T("Bölümlenmiş (partitioned) tablo") : null,
            };
            tables[r.Long(0)] = t;
            s.Tables.Add(t);
        }, ct);

        await QueryAsync(c, $"""
            SELECT c.object_id, c.name, {TypeSql}, c.is_nullable, dc.definition, dc.name, dc.is_system_named,
                   CASE WHEN ic.column_id IS NOT NULL THEN CAST(ic.seed_value AS varchar(50))+','+CAST(ic.increment_value AS varchar(50)) END,
                   cc.definition + CASE WHEN cc.is_persisted=1 THEN ' PERSISTED' ELSE '' END,
                   CASE WHEN c.collation_name<>CAST(DATABASEPROPERTYEX(DB_NAME(),'Collation') AS sysname) THEN c.collation_name END,
                   CASE WHEN ty.is_user_defined=1 THEN ty.user_type_id END, c.is_sparse, c.is_rowguidcol, c.is_masked
            FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id JOIN sys.types ty ON ty.user_type_id=c.user_type_id
            LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id
            LEFT JOIN sys.identity_columns ic ON ic.object_id=c.object_id AND ic.column_id=c.column_id
            LEFT JOIN sys.computed_columns cc ON cc.object_id=c.object_id AND cc.column_id=c.column_id
            WHERE t.is_ms_shipped=0 ORDER BY c.object_id, c.column_id
            """, r =>
        {
            if (!tables.TryGetValue(r.Long(0), out var t)) return;
            t.Columns.Add(new()
            {
                Name = r.Str(1), Type = r.Str(2), Nullable = r.Bool(3), Default = r.StrN(4), DefaultName = r.StrN(5), DefaultNameIsSystem = r.Bool(6),
                Identity = r.StrN(7), Generated = r.StrN(8), Collation = r.StrN(9),
            });
            if (types.TryGetValue(r.Long(10), out var dep) && !t.Dependencies.Contains(dep)) t.Dependencies.Add(dep);
            if (r.Bool(11) || r.Bool(12) || r.Bool(13))
                s.Warnings.Add(L.F($"SPARSE/ROWGUIDCOL/maskeleme özelliği karşılaştırılmadı: {t.Schema}.{t.Name}.{r.Str(1)}"));
        }, ct);

        // Index ve PK/UNIQUE kısıtları
        var ix = new Dictionary<(long, int), IxInfo>();
        await QueryAsync(c, """
            SELECT i.object_id, i.index_id, i.name, i.type, i.is_unique, i.is_primary_key, i.is_unique_constraint, i.filter_definition, k.is_system_named,
                   i.ignore_dup_key, i.is_disabled
            FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id LEFT JOIN sys.key_constraints k ON k.parent_object_id=i.object_id AND k.unique_index_id=i.index_id
            WHERE i.index_id>0 AND i.is_hypothetical=0 AND t.is_ms_shipped=0 ORDER BY 1,3
            """, r => ix[(r.Long(0), r.Int(1))] = new(r.Str(2), r.Int(3), r.Bool(4), r.Bool(5), r.Bool(6), r.StrN(7), r.Bool(8), r.Bool(9)), ct);
        await QueryAsync(c, """
            SELECT ic.object_id, ic.index_id, c.name, ic.is_descending_key, ic.is_included_column
            FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
            ORDER BY 1,2, ic.is_included_column, ic.key_ordinal, c.name
            """, r =>
        {
            if (ix.TryGetValue((r.Long(0), r.Int(1)), out var i)) i.Cols.Add((r.Str(2), r.Bool(3), r.Bool(4)));
        }, ct);
        foreach (var ((oid, _), i) in ix)
        {
            if (!tables.TryGetValue(oid, out var t)) continue;
            var keyCols = i.Cols.Where(x => !x.Included).ToList();
            var keyList = string.Join(", ", keyCols.Select(x => Q(x.Name) + (x.Desc ? " DESC" : "")));
            var clustered = i.Type is 1 or 5 ? "CLUSTERED" : "NONCLUSTERED";
            if (i.Pk || i.Uc)
            {
                t.Constraints.Add(new()
                {
                    Name = i.Name, IsSystemNamed = i.SystemNamed, Kind = i.Pk ? ConstraintKind.PrimaryKey : ConstraintKind.Unique,
                    Definition = $"{(i.Pk ? "PRIMARY KEY" : "UNIQUE")} {clustered} ({keyList})", Columns = [.. keyCols.Select(x => x.Name)],
                });
                continue;
            }
            var name = $"{Q(i.Name)} ON {Q(t.Schema)}.{Q(t.Name)}";
            string? def = i.Type switch
            {
                1 or 2 => $"CREATE {(i.Unique ? "UNIQUE " : "")}{clustered} INDEX {name} ({keyList})"
                    + (i.Cols.Any(x => x.Included) ? $" INCLUDE ({string.Join(", ", i.Cols.Where(x => x.Included).Select(x => Q(x.Name)))})" : "")
                    + (i.Filter is { } f ? $" WHERE {f}" : "") + (i.IgnoreDup ? " WITH (IGNORE_DUP_KEY = ON)" : ""),
                5 => $"CREATE CLUSTERED COLUMNSTORE INDEX {name}",
                6 => $"CREATE NONCLUSTERED COLUMNSTORE INDEX {name} ({string.Join(", ", i.Cols.Select(x => Q(x.Name)))})" + (i.Filter is { } f ? $" WHERE {f}" : ""),
                _ => null,
            };
            if (def == null)
            {
                s.Warnings.Add(L.F($"XML/spatial/hash index karşılaştırılmadı: {t.Schema}.{t.Name}.{i.Name}"));
                continue;
            }
            t.Indexes.Add(new()
            {
                Name = i.Name, Definition = def, IsUnique = i.Unique, IsPartial = i.Filter != null || i.Type > 2,
                KeyColumns = [.. keyCols.Select(x => x.Name)], AllColumns = [.. i.Cols.Select(x => x.Name)],
            });
        }

        await QueryAsync(c, """
            SELECT k.parent_object_id, k.name, k.is_system_named, k.definition, k.is_disabled, k.is_not_trusted
            FROM sys.check_constraints k ORDER BY 1,2
            """, r =>
        {
            if (!tables.TryGetValue(r.Long(0), out var t)) return;
            t.Constraints.Add(new()
            {
                Name = r.Str(1), IsSystemNamed = r.Bool(2), Kind = ConstraintKind.Check, Definition = $"CHECK {r.Str(3)}",
                IsDisabled = r.Bool(4), IsNotTrusted = r.Bool(5),
                Columns = [.. t.Columns.Select(x => x.Name).Where(n => r.Str(3).Contains(Q(n)))],
            });
        }, ct);

        var fks = new Dictionary<long, ConstraintDef>();
        await QueryAsync(c, """
            SELECT f.object_id, f.parent_object_id, f.name, f.is_system_named, SCHEMA_NAME(rt.schema_id), rt.name, pc.name, rc.name,
                   f.delete_referential_action_desc, f.update_referential_action_desc, f.is_disabled, f.is_not_trusted
            FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.objects rt ON rt.object_id=f.referenced_object_id
            JOIN sys.columns pc ON pc.object_id=fc.parent_object_id AND pc.column_id=fc.parent_column_id
            JOIN sys.columns rc ON rc.object_id=fc.referenced_object_id AND rc.column_id=fc.referenced_column_id
            ORDER BY f.parent_object_id, f.name, fc.constraint_column_id
            """, r =>
        {
            if (!tables.TryGetValue(r.Long(1), out var t)) return;
            if (!fks.TryGetValue(r.Long(0), out var k))
            {
                var actions = "";
                if (r.Str(8) != "NO_ACTION") actions += " ON DELETE " + r.Str(8).Replace('_', ' ');
                if (r.Str(9) != "NO_ACTION") actions += " ON UPDATE " + r.Str(9).Replace('_', ' ');
                fks[r.Long(0)] = k = new()
                {
                    Name = r.Str(2), IsSystemNamed = r.Bool(3), Kind = ConstraintKind.ForeignKey, RefSchema = r.Str(4), RefTable = r.Str(5),
                    Definition = actions, Cascades = actions != "", IsDisabled = r.Bool(10), IsNotTrusted = r.Bool(11),
                };
                t.Constraints.Add(k);
            }
            k.Columns.Add(r.Str(6));
            k.RefColumns.Add(r.Str(7));
        }, ct);
        foreach (var k in fks.Values)
            k.Definition = $"FOREIGN KEY ({string.Join(", ", k.Columns.Select(Q))}) REFERENCES {Q(k.RefSchema!)}.{Q(k.RefTable!)} ({string.Join(", ", k.RefColumns.Select(Q))}){k.Definition}";
    }

    static async Task ReadPermissions(DbConnection c, DbSchema s, Func<long, ObjectKey?> resolve, CancellationToken ct)
    {
        void Add(string definition, string drop, string who, ObjectKey? parent) => s.Objects.Add(new()
        {
            Kind = ObjectKind.Permission, Name = definition, Definition = definition, DropSql = drop, Principal = who, Parent = parent,
        });

        await QueryAsync(c, """
            SELECT p.state, p.permission_name, p.class, p.major_id, u.name, col.name,
                   CASE p.class WHEN 1 THEN 'OBJECT::'+QUOTENAME(OBJECT_SCHEMA_NAME(p.major_id))+'.'+QUOTENAME(OBJECT_NAME(p.major_id))
                                WHEN 3 THEN 'SCHEMA::'+QUOTENAME(SCHEMA_NAME(p.major_id))
                                WHEN 6 THEN 'TYPE::'+(SELECT QUOTENAME(SCHEMA_NAME(t.schema_id))+'.'+QUOTENAME(t.name) FROM sys.types t WHERE t.user_type_id=p.major_id) END
            FROM sys.database_permissions p JOIN sys.database_principals u ON u.principal_id=p.grantee_principal_id
            LEFT JOIN sys.columns col ON p.class=1 AND p.minor_id>0 AND col.object_id=p.major_id AND col.column_id=p.minor_id
            WHERE p.class IN (0,1,3,6) AND p.major_id>=0 AND NOT (p.class=0 AND (p.permission_name='CONNECT' OR u.name='public'))
              AND NOT (p.class=1 AND ISNULL(OBJECTPROPERTY(p.major_id,'IsMSShipped'),1)=1)
            ORDER BY 7,5,2
            """, r =>
        {
            var on = r.StrN(6) is { } tgt ? $" ON {tgt}{(r.StrN(5) is { } col ? $" ({Q(col)})" : "")}" : "";
            var (state, perm, who) = (r.Str(0).Trim(), r.Str(1), Q(r.Str(4)));
            Add($"{(state == "D" ? "DENY" : "GRANT")} {perm}{on} TO {who}{(state == "W" ? " WITH GRANT OPTION" : "")}",
                $"REVOKE {perm}{on} FROM {who}{(state == "W" ? " CASCADE" : "")}", r.Str(4), r.Int(2) == 1 ? resolve(r.Long(3)) : null);
        }, ct);

        await QueryAsync(c, """
            SELECT r.name, m.name FROM sys.database_role_members x JOIN sys.database_principals r ON r.principal_id=x.role_principal_id
            JOIN sys.database_principals m ON m.principal_id=x.member_principal_id WHERE m.name<>'dbo' ORDER BY 1,2
            """, r => Add($"ALTER ROLE {Q(r.Str(0))} ADD MEMBER {Q(r.Str(1))}", $"ALTER ROLE {Q(r.Str(0))} DROP MEMBER {Q(r.Str(1))}", r.Str(1), null), ct);
    }

    sealed record IxInfo(string Name, int Type, bool Unique, bool Pk, bool Uc, string? Filter, bool SystemNamed, bool IgnoreDup)
    {
        public List<(string Name, bool Desc, bool Included)> Cols { get; } = [];
    }
}
