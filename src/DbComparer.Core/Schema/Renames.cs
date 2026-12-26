using System.Text.RegularExpressions;

namespace DbComparer.Core.Schema;

public enum RenameKind { Table, Column, Constraint, Index, Sequence }

/// <param name="Table">Kolon, kısıt ve index için tablonun yeni adı; tablo ve sequence için boş.</param>
public sealed record Rename(RenameKind Kind, string Schema, string Table, string From, string To)
{
    /// <summary>Kullanıcının "bu yeniden adlandırma değil" dediği eşleşmeler workspace'te bu metinle saklanır.</summary>
    public string Id => $"{Kind}:{Schema}.{(Table == "" ? "" : Table + ".")}{From}>{To}";
    public Rename Inverse(IEnumerable<Rename> all) => Kind is RenameKind.Table or RenameKind.Sequence ? this with { From = To, To = From }
        : this with { From = To, To = From, Table = all.FirstOrDefault(r => r.Kind == RenameKind.Table && r.Schema == Schema && r.To == Table)?.From ?? Table };
}

/// <summary>
/// "Sil + ekle" görünen yeniden adlandırmaları bulur ve hedef modele uygular; karşılaştırmanın kalanı
/// hedefi yeni adlarla görür. Tablo ve kolonda ad benzerliği + tip, kısıt ve index'te birebir aynı tanım aranır.
/// </summary>
public static partial class Renames
{
    /// <returns>Yeni adlarla hedef ve sırayla çalıştırılacak SQL'leriyle yeniden adlandırmalar.</returns>
    /// <param name="known">Dolu ise tahmin yapılmaz, yalnızca bunlar uygulanır (geri alma script'i).</param>
    public static (DbSchema target, List<(Rename rename, List<string> sql)> renames) Apply(DbSchema source, DbSchema target, ISet<string>? rejected = null, IReadOnlyList<Rename>? known = null)
    {
        var t = DbSchema.FromJson(target.ToJson());
        var done = new List<(Rename, List<string>)>();
        void Do(IEnumerable<Rename> list)
        {
            foreach (var r in list.Where(r => rejected?.Contains(r.Id) != true)) { ApplyTo(t, r); done.Add((r, Sql(r, t))); }
        }
        if (known != null)
        {
            Do(known.OrderBy(r => r.Kind));
            return (t, done);
        }
        Do(Tables(source, t, rejected));
        foreach (var s in source.Tables)
            if (t.FindTable(s.Schema, s.Name) is { } o && s.UnsupportedReason == null && o.UnsupportedReason == null && s.PartitionOf == null && o.PartitionOf == null) Do(Columns(s, o, t, rejected));
        foreach (var s in source.Tables)
            if (t.FindTable(s.Schema, s.Name) is { UnsupportedReason: null } o && s.UnsupportedReason == null)
            {
                if (t.Engine != DbEngine.MySql) Do(Exact(s.Constraints, o.Constraints, k => k.Name, k => k.IsSystemNamed ? null : k.Definition).Select(x => new Rename(RenameKind.Constraint, s.Schema, s.Name, x.from, x.to)));
                Do(Exact(s.Indexes, o.Indexes, i => i.Name, i => Unnamed(i, t.Engine)).Select(x => new Rename(RenameKind.Index, s.Schema, s.Name, x.from, x.to)));
            }
        // Sahibi olan kolon aynıysa sequence de aynı sequence'tir; yenisi oluşturulursa sayaç başa dönerdi.
        string? Owner(ScriptObject o) => o.OwnedBySql is { } x ? o.Schema + x[x.IndexOf(" OWNED BY ", StringComparison.Ordinal)..] : null;
        Do(Exact([.. source.Objects.Where(o => o.Kind == ObjectKind.Sequence)], [.. t.Objects.Where(o => o.Kind == ObjectKind.Sequence)], o => $"{o.Schema}\n{o.Name}", Owner)
            .Select(x => new Rename(RenameKind.Sequence, x.to.Split('\n')[0], "", x.from.Split('\n')[1], x.to.Split('\n')[1])));
        return (t, done);
    }

    static List<(string from, string to)> Exact<T>(List<T> source, List<T> target, Func<T, string> name, Func<T, string?> same)
    {
        var (sn, tn) = (source.Select(name).ToHashSet(), target.Select(name).ToHashSet());
        var s = source.Where(x => !tn.Contains(name(x)) && same(x) != null).ToLookup(same);
        var t = target.Where(x => !sn.Contains(name(x)) && same(x) != null).ToLookup(same);
        return [.. s.Where(g => g.Count() == 1 && t[g.Key].Count() == 1).Select(g => (name(t[g.Key].Single()), name(g.Single())))];
    }

    static string Unnamed(IndexDef i, DbEngine e)
    {
        var at = i.Definition.IndexOf("INDEX ", StringComparison.Ordinal) + 6;
        foreach (var q in new[] { SqlDialect.For(e).Quote(i.Name), i.Name })
            if (i.Definition.AsSpan(at).StartsWith(q)) return i.Definition[..at] + i.Definition[(at + q.Length)..];
        return i.Definition;
    }

    // ---- tahmin

    static List<Rename> Tables(DbSchema source, DbSchema target, ISet<string>? rejected)
    {
        var sk = source.Tables.Select(t => t.Key).ToHashSet();
        var tk = target.Tables.Select(t => t.Key).ToHashSet();
        static bool Plain(TableDef t) => t is { UnsupportedReason: null, PartitionOf: null, PartitionBy: null };
        var bound = target.Objects.Where(o => o.IsSchemaBound).SelectMany(o => o.Dependencies).ToHashSet(); // SQL Server bunların adını değiştirtmez
        var added = source.Tables.Where(t => !tk.Contains(t.Key) && Plain(t)).ToList();
        var gone = target.Tables.Where(t => !sk.Contains(t.Key) && Plain(t) && !bound.Contains(t.Key)).ToList();
        double Score(TableDef s, TableDef t)
        {
            if (s.Schema != t.Schema || rejected?.Contains(new Rename(RenameKind.Table, s.Schema, "", t.Name, s.Name).Id) == true) return 0;
            var (a, b) = (s.Columns.Select(c => (c.Name, c.Type)).ToHashSet(), t.Columns.Select(c => (c.Name, c.Type)).ToHashSet());
            var overlap = (double)a.Intersect(b).Count() / a.Union(b).Count();
            // Ad ilgisizse yalnızca birebir aynı ve yeterince ayırt edici kolon listesi kanıt sayılır; id+ad tabloları birbirine benzer.
            var near = Similar(t.Name, s.Name);
            return near >= 0.6 && overlap >= 0.6 ? near + overlap : overlap == 1 && a.Count >= 5 ? 1 : 0;
        }
        return [.. Best(added, gone, Score).Select(x => new Rename(RenameKind.Table, x.s.Schema, "", x.t.Name, x.s.Name))];
    }

    static List<Rename> Columns(TableDef s, TableDef t, DbSchema target, ISet<string>? rejected)
    {
        var (sn, tn) = (s.Columns.Select(c => c.Name).ToHashSet(), t.Columns.Select(c => c.Name).ToHashSet());
        var added = s.Columns.Where(c => !tn.Contains(c.Name) && c.Generated == null).ToList();
        var gone = t.Columns.Where(c => !sn.Contains(c.Name) && c.Generated == null).ToList();
        if (added.Count == 0 || gone.Count == 0) return [];
        if (target.Engine != DbEngine.PostgreSql)
        {
            // Hesaplanan kolon, filtreli index ya da schemabound nesne kolona dayanıyorsa sunucu yeniden adlandırmayı reddeder.
            if (target.Objects.Any(o => o.IsSchemaBound && o.Dependencies.Contains(t.Key))) return [];
            var q = SqlDialect.For(target.Engine);
            gone.RemoveAll(c => t.Columns.Any(x => x.Generated?.Contains(q.Quote(c.Name)) == true)
                || t.Indexes.Any(i => i.IsPartial && i.Definition.Contains(q.Quote(c.Name)))
                || target.Engine == DbEngine.MySql && t.Constraints.Any(k => k.Kind == ConstraintKind.Check && k.Definition.Contains(q.Quote(c.Name))));
        }
        double Score(ColumnDef a, ColumnDef b) =>
            a.Type.Split('(')[0] != b.Type.Split('(')[0] || a.Identity != b.Identity || rejected?.Contains(new Rename(RenameKind.Column, s.Schema, s.Name, b.Name, a.Name).Id) == true
                ? 0 : Similar(b.Name, a.Name) is >= 0.6 and var x ? x : 0;
        return [.. Best(added, gone, Score).Select(x => new Rename(RenameKind.Column, s.Schema, s.Name, x.t.Name, x.s.Name))];
    }

    /// <summary>Yalnızca iki tarafın da birbirini açık farkla en iyi bulduğu eşler; belirsizse tahmin yapılmaz.</summary>
    static IEnumerable<(T s, T t)> Best<T>(List<T> source, List<T> target, Func<T, T, double> score) where T : class
    {
        var all = (from s in source from t in target let x = score(s, t) where x > 0 select (s, t, x)).ToList();
        return all.Where(p => all.All(o => o == p || o.s != p.s && o.t != p.t || o.x < p.x - 0.05)).Select(p => (p.s, p.t));
    }

    /// <summary>0–1. Ortak sözcükler atılır, kalanlar karşılaştırılır: customer_name / customer_phone benzer sayılmaz.</summary>
    internal static double Similar(string a, string b)
    {
        var (x, y) = (Words(a), Words(b));
        foreach (var w in x.ToList()) if (y.Remove(w)) x.Remove(w);
        if (x.Count == 0 && y.Count == 0) return 1;
        if (x.Count == 0 || y.Count == 0) return 0.8;
        var (p, q) = (string.Concat(x), string.Concat(y));
        if (p == q) return 1;
        // order/orders, address/adress gibi küçük yazım farkları
        return p.Any(char.IsDigit) || q.Any(char.IsDigit) ? 0 : 1 - (double)Distance(p, q) / Math.Max(p.Length, q.Length);
    }

    internal static List<string> Words(string s) => [.. WordPattern().Matches(s).Select(m => m.Value.ToLowerInvariant())];
    [GeneratedRegex(@"\d+|\p{Lu}+(?!\p{Ll})|\p{Lu}?\p{Ll}+")] private static partial Regex WordPattern();

    static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var (prev, _) = (row[0], row[0] = i);
            for (var j = 1; j <= b.Length; j++) (prev, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, prev + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    // ---- modele uygulama

    static void ApplyTo(DbSchema d, Rename r)
    {
        var e = d.Engine;
        if (r.Kind is RenameKind.Constraint or RenameKind.Index)
        {
            var t = d.FindTable(r.Schema, r.Table)!;
            if (r.Kind == RenameKind.Constraint) { t.Constraints.First(k => k.Name == r.From).Name = r.To; return; }
            var i = t.Indexes.First(i => i.Name == r.From);
            var at = i.Definition.IndexOf("INDEX ", StringComparison.Ordinal) + 6;
            i.Definition = i.Definition[..at] + Token(r.From, e).Replace(i.Definition[at..], _ => Ident(r.To, e), 1);
            i.Name = r.To;
            return;
        }
        if (r.Kind == RenameKind.Column) { RenameColumn(d, r); return; }

        var kind = r.Kind == RenameKind.Table ? ObjectKind.Table : ObjectKind.Sequence;
        var (from, to) = (new ObjectKey(kind, r.Schema, r.From), new ObjectKey(kind, r.Schema, r.To));
        // MySQL ve Oracle'da şema adı yazılmaz; ad yalnızca tablo beklenen yerde aranır.
        var full = e is DbEngine.MySql or DbEngine.Oracle ? new Regex($@"(?<=\b(?:REFERENCES|ON) ){Regex.Escape(Ident(r.From, e))}") : new Regex($@"(?<![\w"".\]`]){Regex.Escape(Ident(r.Schema, e))}\.{Regex.Escape(Ident(r.From, e))}(?![\w""\]`])");
        var name = e is DbEngine.MySql or DbEngine.Oracle ? Ident(r.To, e) : $"{Ident(r.Schema, e)}.{Ident(r.To, e)}";
        string? Fix(string? s) => s == null ? null : full.Replace(s, _ => name);
        foreach (var t in d.Tables)
        {
            if (t.Key == from) t.Name = r.To;
            foreach (var c in t.Columns) c.Default = Fix(c.Default); // nextval('şema.sequence')
            foreach (var i in t.Indexes) i.Definition = Fix(i.Definition)!;
            foreach (var k in t.Constraints.Where(k => kind == ObjectKind.Table && k.RefSchema == r.Schema && k.RefTable == r.From)) (k.RefTable, k.Definition) = (r.To, Fix(k.Definition)!);
            Swap(t.Dependencies);
        }
        foreach (var o in d.Objects)
        {
            Swap(o.Dependencies);
            o.OwnedBySql = Fix(o.OwnedBySql);
            if (o.Key == from) (o.Name, o.Definition, o.DropSql) = (r.To, Quoted(o.Definition), Quoted(o.DropSql));
            if (o.Parent != from) continue;
            o.Parent = to;
            if (o.Kind == ObjectKind.Trigger)
            {
                if (e == DbEngine.Oracle) { o.Name = r.To + o.Name[r.From.Length..]; continue; } // metin kaynakta nasılsa öyle karşılaştırılır
                o.Name = r.To + o.Name[r.From.Length..];
                // SQL Server trigger metnini güncellemez; metin eski kalmalı ki kaynaktakiyle değiştirilsin.
                if (e == DbEngine.MySql) o.Definition = full.Replace(o.Definition, _ => name, 1);
                else if (e != DbEngine.SqlServer) (o.Definition, o.DropSql) = (Quoted(Fix(o.Definition)!), Quoted(o.DropSql));
            }
            else (o.Name, o.Definition, o.DropSql) = (Fix(o.Name)!, Fix(o.Definition)!, Fix(o.DropSql)!);
        }
        void Swap(List<ObjectKey> keys) { for (var i = 0; i < keys.Count; i++) if (keys[i] == from) keys[i] = to; }
        // Bizim ürettiğimiz ifadeler adı her zaman tırnaklar.
        string Quoted(string s) { var q = SqlDialect.For(e); return s.Replace(q.Name(r.Schema, r.From), q.Name(r.Schema, r.To)); }
    }

    static void RenameColumn(DbSchema d, Rename r)
    {
        var e = d.Engine;
        var token = Token(r.From, e);
        string Fix(string s) => token.Replace(s, _ => Ident(r.To, e));
        void Names(List<string> l) { for (var i = 0; i < l.Count; i++) if (l[i] == r.From) l[i] = r.To; }
        var table = d.FindTable(r.Schema, r.Table)!;
        // Partition'ların kolonları ana tabloyla birlikte değişir.
        var parent = $"PARTITION OF {Ident(r.Schema, e)}.{Ident(r.Table, e)} ";
        foreach (var t in d.Tables.Where(t => t == table || t.PartitionOf?.StartsWith(parent, StringComparison.Ordinal) == true))
        {
            t.Columns.First(c => c.Name == r.From).Name = r.To;
            if (t.PartitionBy != null) t.PartitionBy = Fix(t.PartitionBy);
            foreach (var c in t.Columns.Where(c => c.Generated != null)) c.Generated = Fix(c.Generated!);
            foreach (var k in t.Constraints)
            {
                Names(k.Columns);
                var at = k.Kind == ConstraintKind.ForeignKey ? k.Definition.IndexOf(" REFERENCES ", StringComparison.Ordinal) : k.Definition.Length;
                k.Definition = Fix(k.Definition[..at]) + k.Definition[at..];
            }
            foreach (var i in t.Indexes)
            {
                Names(i.KeyColumns);
                Names(i.AllColumns);
                var at = i.Definition.IndexOf('(');
                if (at > 0) i.Definition = i.Definition[..at] + Fix(i.Definition[at..]);
            }
        }
        foreach (var k in d.Tables.SelectMany(t => t.Constraints).Where(k => k.Kind == ConstraintKind.ForeignKey && k.RefSchema == r.Schema && k.RefTable == r.Table))
        {
            Names(k.RefColumns);
            var at = k.Definition.IndexOf('(', k.Definition.IndexOf(" REFERENCES ", StringComparison.Ordinal));
            k.Definition = k.Definition[..at] + Fix(k.Definition[at..]);
        }
        var owned = $" OWNED BY {Ident(r.Schema, e)}.{Ident(r.Table, e)}.";
        foreach (var o in d.Objects.Where(o => o.OwnedBySql?.EndsWith(owned + Ident(r.From, e), StringComparison.Ordinal) == true))
            o.OwnedBySql = o.OwnedBySql![..(o.OwnedBySql!.LastIndexOf(owned, StringComparison.Ordinal) + owned.Length)] + Ident(r.To, e);
    }

    /// <summary>Sunucunun tanım metinlerinde yazdığı biçim.</summary>
    internal static string Ident(string name, DbEngine e) => e != DbEngine.PostgreSql || !PgPlain().IsMatch(name) || PgKeywords.Contains(name) ? SqlDialect.For(e).Quote(name) : name;

    /// <summary>Metin sabitlerinin ve fonksiyon adlarının içine dokunmadan bir adı bulur.</summary>
    static Regex Token(string name, DbEngine e)
    {
        var q = Regex.Escape(Ident(name, e));
        // Sabitler önce eşleşip olduğu gibi geçsin diye değiştirme yalnızca bakış koşullarıyla sınırlanır: sabit içi = kalan tırnak sayısı tek.
        return new($@"(?<![\w"".\[`]){q}(?![\w""\]`]|\s*\()(?=(?:[^']*'[^']*')*[^']*$)");
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]*$")] private static partial Regex PgPlain();

    // quote_ident'in tırnakladığı sözcükler (UNRESERVED olmayanlar).
    static readonly HashSet<string> PgKeywords = [.. """
        all analyse analyze and any array as asc asymmetric authorization between bigint binary bit boolean both case cast char character check coalesce collate
        collation column concurrently constraint create cross current_catalog current_date current_role current_schema current_time current_timestamp current_user
        dec decimal default deferrable desc distinct do else end except exists extract false fetch float for foreign freeze from full grant greatest group grouping
        having ilike in initially inner inout int integer intersect interval into is isnull join json json_array json_arrayagg json_exists json_object json_objectagg
        json_query json_scalar json_serialize json_table json_value lateral leading least left like limit localtime localtimestamp merge_action national natural nchar
        none normalize not notnull null nullif numeric offset on only or order out outer overlaps overlay placing position precision primary real references returning
        right row select session_user setof similar smallint some substring symmetric system_user table tablesample then time timestamp to trailing treat trim true
        union unique user using values varchar variadic verbose when where window with xmlattributes xmlconcat xmlelement xmlexists xmlforest xmlnamespaces xmlparse
        xmlpi xmlroot xmlserialize xmltable
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    static List<string> Sql(Rename r, DbSchema renamedTarget)
    {
        var e = renamedTarget.Engine;
        var d = SqlDialect.For(e);
        var table = d.Name(r.Schema, r.Table);
        if (e == DbEngine.SqlServer)
        {
            string Exec(string what, string? type) => $"EXEC sp_rename {d.Literal(what)}, {d.Literal(r.To)}" + (type == null ? "" : $", '{type}'");
            if (r.Kind != RenameKind.Column)
                return [r.Kind switch
                {
                    RenameKind.Index => Exec($"{table}.{d.Quote(r.From)}", "INDEX"),
                    RenameKind.Constraint => Exec(d.Name(r.Schema, r.From), "OBJECT"),
                    _ => Exec(d.Name(r.Schema, r.From), null),
                }];
            // CHECK kısıtı, kullandığı kolonun yeniden adlandırılmasını engeller. Kısıt adları daha sonra değiştiği için burada hâlâ hedefteki adlarıyladır.
            var checks = renamedTarget.FindTable(r.Schema, r.Table)!.Constraints.Where(k => k.Kind == ConstraintKind.Check && k.Columns.Contains(r.To)).ToList();
            return [.. checks.Select(k => $"ALTER TABLE {table} DROP CONSTRAINT {d.Quote(k.Name)}"), Exec($"{table}.{d.Quote(r.From)}", "COLUMN"),
                .. checks.Select(k => $"ALTER TABLE {table} {(k.IsNotTrusted ? "WITH NOCHECK " : "")}ADD {d.ConstraintSql(k)}"),
                .. checks.Where(k => k.IsDisabled).Select(k => $"ALTER TABLE {table} NOCHECK CONSTRAINT {d.Quote(k.Name)}")];
        }
        return [r.Kind switch
        {
            RenameKind.Table => $"ALTER TABLE {d.Name(r.Schema, r.From)} RENAME TO {(e == DbEngine.MySql ? d.Name(r.Schema, r.To) : d.Quote(r.To))}",
            RenameKind.Sequence => e == DbEngine.Oracle ? $"RENAME {d.Quote(r.From)} TO {d.Quote(r.To)}" : $"ALTER SEQUENCE {d.Name(r.Schema, r.From)} RENAME TO {d.Quote(r.To)}",
            RenameKind.Constraint => $"ALTER TABLE {table} RENAME CONSTRAINT {d.Quote(r.From)} TO {d.Quote(r.To)}",
            RenameKind.Index => e == DbEngine.MySql ? $"ALTER TABLE {table} RENAME INDEX {d.Quote(r.From)} TO {d.Quote(r.To)}" : $"ALTER INDEX {d.Name(r.Schema, r.From)} RENAME TO {d.Quote(r.To)}",
            _ => $"ALTER TABLE {table} RENAME COLUMN {d.Quote(r.From)} TO {d.Quote(r.To)}",
        }];
    }
}
