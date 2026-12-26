using System.Text;
using System.Text.RegularExpressions;

namespace DbComparer.Core.Schema;

public abstract partial class SqlDialect
{
    public static readonly SqlDialect Postgres = new PgDialect();
    public static readonly SqlDialect SqlServer = new MsDialect();
    public static readonly SqlDialect MySql = new MyDialect();
    public static readonly SqlDialect Oracle = new OraDialect();
    public static string EngineName(DbEngine e) => e switch { DbEngine.PostgreSql => "PostgreSQL", DbEngine.SqlServer => "SQL Server", DbEngine.MySql => "MySQL / MariaDB", _ => "Oracle" };
    public static SqlDialect For(DbEngine e) => e switch { DbEngine.PostgreSql => Postgres, DbEngine.SqlServer => SqlServer, DbEngine.MySql => MySql, _ => Oracle };

    public abstract string Quote(string name);
    public abstract string Literal(string value);
    public abstract string ColumnSql(ColumnDef c);
    /// <summary>Var olan nesneyi silmeden değiştiren ifade; yoksa null (DROP + CREATE gerekir).</summary>
    public abstract string? ReplaceSql(ScriptObject source, ScriptObject target);

    public string Name(string schema, string name) => schema == "" ? Quote(name) : $"{Quote(schema)}.{Quote(name)}";
    public string Name(TableDef t) => Name(t.Schema, t.Name);
    public string ConstraintSql(ConstraintDef k) => k.IsSystemNamed || this == MySql && k.Kind == ConstraintKind.PrimaryKey ? k.Definition : $"CONSTRAINT {Quote(k.Name)} {k.Definition}";

    public string CreateTableSql(TableDef t)
    {
        var inline = t.Constraints.Where(k => k.Kind != ConstraintKind.ForeignKey).OrderBy(k => k.Kind).ThenBy(k => k.Name).Select(ConstraintSql);
        var suffix = t.PartitionBy is { } p ? $" PARTITION BY {p}" : "";
        if (t.PartitionOf is { } of)
        {
            var own = string.Join(",\n    ", inline);
            var body = own == "" ? "" : $" (\n    {own}\n)";
            var split = of.IndexOf(" FOR VALUES", StringComparison.Ordinal);
            if (split < 0) split = of.LastIndexOf(" DEFAULT", StringComparison.Ordinal);
            return $"CREATE TABLE {Name(t)} {of[..split]}{body}{of[split..]}{suffix}";
        }
        var lines = t.Columns.Select(ColumnSql).Concat(inline);
        return $"CREATE {(t.Temporary != null ? "GLOBAL TEMPORARY " : "")}TABLE {Name(t)} (\n    {string.Join(",\n    ", lines)}\n){suffix}{(t.Temporary is { } tmp ? " " + tmp : "")}";
    }

    /// <summary>Ekranda yan yana gösterilen tam tanım.</summary>
    public string DisplaySql(TableDef t)
    {
        var sb = new StringBuilder(CreateTableSql(t)).Append(";\n");
        foreach (var k in t.Constraints.Where(k => k.Kind == ConstraintKind.ForeignKey).OrderBy(k => k.Name))
            sb.Append($"\nALTER TABLE {Name(t)} ADD {ConstraintSql(k)};\n");
        foreach (var i in t.Indexes.OrderBy(i => i.Name)) sb.Append('\n').Append(i.Definition).Append(";\n");
        return sb.ToString();
    }

    public string DisplaySql(ScriptObject o) => o.Definition + (o.OwnedBySql is { } own ? $";\n{own};" : "");

    sealed partial class PgDialect : SqlDialect
    {
        public override string Quote(string name) => $"\"{name.Replace("\"", "\"\"")}\"";
        public override string Literal(string value) => $"'{value.Replace("'", "''")}'";

        public override string ColumnSql(ColumnDef c)
        {
            var sb = new StringBuilder($"{Quote(c.Name)} {c.Type}");
            if (c.Collation != null) sb.Append(" COLLATE ").Append(c.Collation);
            if (c.Generated != null) sb.Append(" GENERATED ALWAYS AS ").Append(c.Generated);
            if (c.Identity != null) sb.Append($" GENERATED {c.Identity} AS IDENTITY");
            if (c.Default != null) sb.Append(" DEFAULT ").Append(c.Default);
            if (!c.Nullable) sb.Append(" NOT NULL");
            return sb.ToString();
        }

        public override string? ReplaceSql(ScriptObject s, ScriptObject t) => s.Kind switch
        {
            ObjectKind.Function or ObjectKind.Procedure when s.Signature == t.Signature => s.Definition,
            ObjectKind.Sequence => s.Definition.Replace("CREATE SEQUENCE", "ALTER SEQUENCE"),
            _ => null,
        };
    }

    sealed class MyDialect : SqlDialect
    {
        public override string Quote(string name) => $"`{name.Replace("`", "``")}`";
        // Oturum ters bölüyü kaçış sayar (DbConnector NO_BACKSLASH_ESCAPES'i kapatır).
        public override string Literal(string value) => $"'{value.Replace("\\", "\\\\").Replace("'", "''")}'";

        public override string ColumnSql(ColumnDef c)
        {
            var sb = new StringBuilder($"{Quote(c.Name)} {c.Type}");
            if (c.Collation != null) sb.Append(" COLLATE ").Append(c.Collation);
            if (c.Generated != null) sb.Append(" GENERATED ALWAYS AS ").Append(c.Generated);
            // MariaDB hesaplanan kolonda NULL/NOT NULL kabul etmez.
            if (c.Generated == null) sb.Append(c.Nullable ? " NULL" : " NOT NULL");
            if (c.Default != null) sb.Append(c.Default.StartsWith("ON UPDATE", StringComparison.Ordinal) ? " " : " DEFAULT ").Append(c.Default);
            if (c.Identity != null) sb.Append(" AUTO_INCREMENT");
            if (c.Comment != null) sb.Append(" COMMENT ").Append(Literal(c.Comment));
            return sb.ToString();
        }

        public override string? ReplaceSql(ScriptObject s, ScriptObject t) =>
            s.Kind == ObjectKind.View ? "CREATE OR REPLACE" + s.Definition["CREATE".Length..] : null;
    }

    sealed class OraDialect : SqlDialect
    {
        // Oracle adlarında çift tırnak bulunamaz.
        public override string Quote(string name) => $"\"{name}\"";
        // Satır sonu metnin dışına alınır: SQL*Plus, metnin içinde bile "/" ve ";" ile biten satırı ifade sonu sayar.
        public override string Literal(string value) =>
            $"'{value.Replace("'", "''").Replace("\r", "'||CHR(13)||'").Replace("\n", "'||CHR(10)||\n'")}'";

        public override string ColumnSql(ColumnDef c)
        {
            var sb = new StringBuilder($"{Quote(c.Name)} {c.Type}");
            if (c.Collation != null) sb.Append(" COLLATE ").Append(c.Collation);
            if (c.Generated != null) return sb.Append(" GENERATED ALWAYS AS ").Append(c.Generated).ToString();
            if (c.Default != null) sb.Append(" DEFAULT ").Append(c.Default);
            if (c.Identity != null) sb.Append($" GENERATED {c.Identity} AS IDENTITY");
            if (!c.Nullable) sb.Append(" NOT NULL");
            return sb.ToString();
        }

        public override string? ReplaceSql(ScriptObject s, ScriptObject t) =>
            s.Kind is ObjectKind.View or ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Package or ObjectKind.PackageBody ? "CREATE OR REPLACE" + s.Definition["CREATE".Length..]
            : s.Kind == ObjectKind.Sequence ? AlterSequence(s, t) : null;

        /// <summary>Değişmeyen MINVALUE bile yazılırsa Oracle onu sayacın yeriyle karşılaştırıp reddedebilir (ORA-04007).</summary>
        static string AlterSequence(ScriptObject s, ScriptObject t)
        {
            static string[] Parts(string d) => [.. System.Text.RegularExpressions.Regex.Matches(d[(d.LastIndexOf('"') + 1)..], @"INCREMENT BY \S+|M(?:IN|AX)VALUE \S+|CACHE \d+|\w+").Select(m => m.Value)];
            return $"ALTER SEQUENCE {Oracle.Quote(s.Name)} {string.Join(' ', Parts(s.Definition).Except(Parts(t.Definition)))}";
        }
    }

    sealed partial class MsDialect : SqlDialect
    {
        public override string Quote(string name) => $"[{name.Replace("]", "]]")}]";

        public override string Literal(string value)
        {
            var s = value.Replace("'", "''");
            // Değerin içindeki tek başına "GO" satırı, kaydedilen dosyayı sqlcmd/SSMS'te bölmesin.
            if (GoLine().IsMatch(s)) s = s.Replace("\n", "'+NCHAR(10)+N'");
            return $"N'{s}'";
        }

        [GeneratedRegex(@"^\s*GO\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
        private static partial Regex GoLine();

        public override string ColumnSql(ColumnDef c)
        {
            if (c.Generated != null) return $"{Quote(c.Name)} AS {c.Generated}";
            var sb = new StringBuilder($"{Quote(c.Name)} {c.Type}");
            if (c.Collation != null) sb.Append(" COLLATE ").Append(c.Collation);
            if (c.Identity != null) sb.Append($" IDENTITY({c.Identity})");
            sb.Append(c.Nullable ? " NULL" : " NOT NULL");
            if (c.Default != null)
                sb.Append(c is { DefaultNameIsSystem: false, DefaultName: { } n } ? $" CONSTRAINT {Quote(n)}" : "").Append(" DEFAULT ").Append(c.Default);
            return sb.ToString();
        }

        public override string? ReplaceSql(ScriptObject s, ScriptObject t)
        {
            if (s.Signature != t.Signature) return null;
            if (s.Kind == ObjectKind.Sequence)
                return Regex.Replace(s.Definition.Replace("CREATE SEQUENCE", "ALTER SEQUENCE"), @" AS \w+ START WITH -?\d+", "");
            if (s.Kind is not (ObjectKind.View or ObjectKind.Function or ObjectKind.Procedure)) return null;
            var at = FindCreate(s.Definition);
            if (at < 0) return null;
            var rest = s.Definition[(at + 6)..];
            return AlreadyOrAlter().IsMatch(rest) ? s.Definition : s.Definition[..at] + "CREATE OR ALTER" + rest;
        }

        [GeneratedRegex(@"^\s+OR\s+ALTER\b", RegexOptions.IgnoreCase)]
        private static partial Regex AlreadyOrAlter();

        /// <summary>Baştaki yorumları atlayarak CREATE sözcüğünü bulur.</summary>
        static int FindCreate(string sql)
        {
            var i = 0;
            while (i < sql.Length)
            {
                if (char.IsWhiteSpace(sql[i])) i++;
                else if (sql.AsSpan(i).StartsWith("--"))
                {
                    i = sql.IndexOf('\n', i);
                    if (i < 0) return -1;
                }
                else if (sql.AsSpan(i).StartsWith("/*"))
                {
                    var depth = 1;
                    i += 2;
                    while (i < sql.Length && depth > 0)
                    {
                        if (sql.AsSpan(i).StartsWith("/*")) { depth++; i += 2; }
                        else if (sql.AsSpan(i).StartsWith("*/")) { depth--; i += 2; }
                        else i++;
                    }
                }
                else return sql.AsSpan(i).StartsWith("CREATE", StringComparison.OrdinalIgnoreCase) ? i : -1;
            }
            return -1;
        }
    }
}
