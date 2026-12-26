using System.Text.RegularExpressions;

namespace DbComparer.Core.Schema;

public enum DiffState { OnlyInSource, Different, OnlyInTarget, Same }

public enum ChangeType
{
    CreateObject, ReplaceObject, DropObject, AddEnumValues, SetSequenceOwner,
    AddColumn, AlterColumn, DropColumn,
    AddConstraint, ReplaceConstraint, DropConstraint,
    AddIndex, ReplaceIndex, DropIndex,
    Manual,
}

public sealed class CompareOptions
{
    /// <summary>View/fonksiyon/prosedür/trigger gövdesindeki boşluk ve satır sonu farklarını yok sayar.</summary>
    public bool IgnoreWhitespace { get; set; } = true;
    public bool IgnoreCollation { get; set; }
}

/// <summary>Tek tek seçilebilen en küçük değişiklik.</summary>
public sealed class SchemaChange
{
    public required ChangeType Type { get; init; }
    public required string Description { get; init; }
    public string? Warning { get; init; }
    public bool Selected { get; set; }
    public ColumnDef? SourceColumn { get; init; }
    public ColumnDef? TargetColumn { get; init; }
    public ConstraintDef? SourceConstraint { get; init; }
    public ConstraintDef? TargetConstraint { get; init; }
    public IndexDef? SourceIndex { get; init; }
    public IndexDef? TargetIndex { get; init; }

    public bool IsDestructive => Type is ChangeType.DropObject or ChangeType.DropColumn or ChangeType.DropConstraint or ChangeType.DropIndex;
    public bool IsManual => Type == ChangeType.Manual;
}

public sealed class ObjectDiff
{
    public required ObjectKey Key { get; init; }
    public required DiffState State { get; init; }
    public TableDef? SourceTable { get; init; }
    public TableDef? TargetTable { get; init; }
    public ScriptObject? SourceObject { get; init; }
    public ScriptObject? TargetObject { get; init; }
    public string SourceSql { get; init; } = "";
    public string TargetSql { get; init; } = "";
    public List<SchemaChange> Changes { get; init; } = [];
}

public sealed class SchemaComparison
{
    public required DbSchema Source { get; init; }
    public required DbSchema Target { get; init; }
    public required List<ObjectDiff> Diffs { get; init; }
}

public static partial class SchemaComparer
{
    public static SchemaComparison Compare(DbSchema source, DbSchema target, CompareOptions? options = null)
    {
        if (source.Engine != target.Engine) throw new ArgumentException("Farklı motorlar karşılaştırılamaz.");
        options ??= new();
        var d = SqlDialect.For(source.Engine);
        var diffs = new List<ObjectDiff>();

        var tt = target.Tables.ToDictionary(t => t.Key);
        foreach (var s in source.Tables)
        {
            tt.Remove(s.Key, out var t);
            var changes = t == null ? CreateTable(s) : TableChanges(s, t, options, d);
            if (changes.Count > 0) diffs.Add(new()
            {
                Key = s.Key, State = t == null ? DiffState.OnlyInSource : DiffState.Different, SourceTable = s, TargetTable = t,
                SourceSql = d.DisplaySql(s), TargetSql = t == null ? "" : d.DisplaySql(t), Changes = changes,
            });
        }
        foreach (var t in tt.Values) diffs.Add(new()
        {
            Key = t.Key, State = DiffState.OnlyInTarget, TargetTable = t, TargetSql = d.DisplaySql(t),
            Changes = [new() { Type = ChangeType.DropObject, Description = "Tabloyu sil", Warning = "Tablodaki tüm veri silinir." }],
        });

        // Aynı adlı aşırı yüklemeler ad+parametre ile ayrışır; yine de çift anahtar gelirse ilki alınır.
        var to = target.Objects.DistinctBy(o => o.Key).ToDictionary(o => o.Key);
        foreach (var s in source.Objects.DistinctBy(o => o.Key))
        {
            to.Remove(s.Key, out var t);
            var changes = t == null ? CreateObject(s, target) : ObjectChanges(s, t, options, d);
            if (changes.Count > 0) diffs.Add(new()
            {
                Key = s.Key, State = t == null ? DiffState.OnlyInSource : DiffState.Different, SourceObject = s, TargetObject = t,
                SourceSql = d.DisplaySql(s), TargetSql = t == null ? "" : d.DisplaySql(t), Changes = changes,
            });
        }
        foreach (var t in to.Values) diffs.Add(new()
        {
            Key = t.Key, State = DiffState.OnlyInTarget, TargetObject = t, TargetSql = d.DisplaySql(t),
            Changes = [new() { Type = ChangeType.DropObject, Description = t.Kind == ObjectKind.Permission ? "Yetkiyi geri al" : "Nesneyi sil" }],
        });

        diffs = [.. diffs.OrderBy(x => x.Key.Kind).ThenBy(x => x.Key.Schema, StringComparer.Ordinal).ThenBy(x => x.Key.Name, StringComparer.Ordinal)];
        // Silmeler, elle yapılacaklar ve ortama özgü olan rol/yetkiler seçili gelmez.
        foreach (var diff in diffs)
            foreach (var c in diff.Changes)
                c.Selected = c is { IsDestructive: false, IsManual: false } && diff.Key.Kind is not (ObjectKind.Role or ObjectKind.Permission);
        return new() { Source = source, Target = target, Diffs = diffs };
    }

    static List<SchemaChange> CreateTable(TableDef s) => s.UnsupportedReason is { } why
        ? [Manual($"Tablo oluşturulmalı: {why} için otomatik script üretilmiyor")]
        : [new() { Type = ChangeType.CreateObject, Description = "Tabloyu oluştur" }];

    static List<SchemaChange> CreateObject(ScriptObject s, DbSchema target)
    {
        var missing = s.Principal != null && !target.Principals.Contains(s.Principal);
        return [new()
        {
            Type = ChangeType.CreateObject, Description = s.Kind == ObjectKind.Permission ? "Yetkiyi ver" : "Nesneyi oluştur",
            Warning = missing ? $"'{s.Principal}' hedefte yok; önce rol/kullanıcı oluşturulmalı."
                : s.Kind == ObjectKind.Role && target.Engine == DbEngine.PostgreSql ? "Rol parolasız oluşturulur; giriş yapacaksa parolayı elle ver." : null,
        }];
    }

    static List<SchemaChange> ObjectChanges(ScriptObject s, ScriptObject t, CompareOptions o, SqlDialect d)
    {
        var list = new List<SchemaChange>();
        var code = s.Kind is ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Trigger;
        // START WITH yalnızca ilk oluşturmayı etkiler; değiştirmek hedefteki sayacı sıfırlamayı gerektirir.
        string N(ScriptObject x) => Norm(x.Kind == ObjectKind.Sequence ? StartWith().Replace(x.Definition, "") : x.Definition, code && o.IgnoreWhitespace);
        if (N(s) != N(t))
        {
            if (s is { Kind: ObjectKind.Type, EnumLabels: { } sl } && t.EnumLabels is { } tl && IsSubsequence(tl, sl))
                list.Add(new()
                {
                    Type = ChangeType.AddEnumValues, Description = $"Enum'a değer ekle: {string.Join(", ", sl.Except(tl))}",
                    Warning = "Ana işlemden önce ayrı eklenir; aktarımın kalanı hata verip geri alınsa bile yeni değerler kalır.",
                });
            else if (s.Kind == ObjectKind.Type) list.Add(Manual("Tip tanımı farklı: tipi kullanan nesneler nedeniyle elle değiştirilmeli"));
            else if (s.Kind == ObjectKind.Role) list.Add(Manual("Rol özellikleri farklı: elle değiştirilmeli"));
            else if (s.Kind == ObjectKind.Extension) list.Add(Manual("Eklentinin şeması farklı: elle değiştirilmeli"));
            else list.Add(new()
            {
                Type = ChangeType.ReplaceObject, Description = "Tanımı güncelle",
                Warning = s.Kind == ObjectKind.Sequence && d.ReplaceSql(s, t) == null ? "Sequence silinip yeniden oluşturulur; sayaç başa döner." : null,
            });
        }
        if (s.OwnedBySql != t.OwnedBySql)
            list.Add(new() { Type = ChangeType.SetSequenceOwner, Description = s.OwnedBySql == null ? "Sequence sahipliğini kaldır" : "Sequence sahipliğini ayarla" });
        return list;
    }

    static List<SchemaChange> TableChanges(TableDef s, TableDef t, CompareOptions o, SqlDialect d)
    {
        var list = new List<SchemaChange>();
        var why = s.UnsupportedReason ?? t.UnsupportedReason;
        if (s.UnsupportedReason != t.UnsupportedReason) list.Add(Manual($"Tablo türü farklı: {s.UnsupportedReason ?? "normal"} / {t.UnsupportedReason ?? "normal"}"));
        if (s.PartitionBy != t.PartitionBy || s.PartitionOf != t.PartitionOf) list.Add(Manual("Bölümleme (partition) tanımı farklı: elle değiştirilmeli"));

        // Partition'ın kolonları ana tablodan gelir.
        if (s.PartitionOf == null || t.PartitionOf == null)
        {
            var tc = t.Columns.ToDictionary(c => c.Name);
            foreach (var c in s.Columns)
            {
                if (!tc.Remove(c.Name, out var old))
                {
                    var risky = c is { Nullable: false, Default: null, Identity: null, Generated: null };
                    list.Add(new()
                    {
                        Type = ChangeType.AddColumn, Description = $"Kolon ekle: {d.ColumnSql(c)}", SourceColumn = c,
                        Warning = risky ? "NOT NULL ve varsayılan değeri yok; tabloda satır varsa hata verir." : null,
                    });
                    continue;
                }
                var what = ColumnDifferences(c, old, o);
                if (what.Count == 0) continue;
                var text = $"{c.Name}: {string.Join("; ", what.Select(w => w.text))}";
                if (what.Any(w => w.manual)) { list.Add(Manual($"Kolon elle değiştirilmeli — {text}")); continue; }
                string? warn = null;
                if (c.Type != old.Type) warn = "Tip değişiyor; mevcut veri yeni tipe sığmazsa hata verir ya da hassasiyet kaybolabilir.";
                if (!c.Nullable && old.Nullable) warn = (warn == null ? "" : warn + " ") + "NOT NULL oluyor; hedefte NULL değer varsa hata verir.";
                list.Add(new() { Type = ChangeType.AlterColumn, Description = $"Kolonu değiştir — {text}", SourceColumn = c, TargetColumn = old, Warning = warn });
            }
            foreach (var c in t.Columns.Where(c => tc.ContainsKey(c.Name)))
                list.Add(new() { Type = ChangeType.DropColumn, Description = $"Kolonu sil: {c.Name} ({c.Type})", TargetColumn = c, Warning = "Kolondaki tüm veri silinir. Yeniden adlandırma da ekle + sil olarak görünür." });
        }

        var tk = new Dictionary<string, ConstraintDef>();
        foreach (var k in t.Constraints) tk.TryAdd(k.MatchKey, k);
        foreach (var k in s.Constraints)
        {
            if (!tk.Remove(k.MatchKey, out var old))
                list.Add(new() { Type = ChangeType.AddConstraint, Description = $"Kısıt ekle: {d.ConstraintSql(k)}", SourceConstraint = k,
                    Warning = "Hedefteki veri kısıta uymuyorsa hata verir." });
            else if (k.Definition != old.Definition)
                list.Add(new() { Type = ChangeType.ReplaceConstraint, Description = $"Kısıtı değiştir: {k.Name}", SourceConstraint = k, TargetConstraint = old,
                    Warning = "Hedefteki veri yeni kısıta uymuyorsa hata verir." });
        }
        foreach (var k in tk.Values)
            list.Add(new() { Type = ChangeType.DropConstraint, Description = $"Kısıtı sil: {k.Name} {k.Definition}", TargetConstraint = k });

        var ti = t.Indexes.ToDictionary(i => i.Name);
        foreach (var i in s.Indexes)
        {
            if (!ti.Remove(i.Name, out var old))
                list.Add(new() { Type = ChangeType.AddIndex, Description = $"Index ekle: {i.Name}", SourceIndex = i });
            else if (i.Definition != old.Definition)
                list.Add(new() { Type = ChangeType.ReplaceIndex, Description = $"Index'i değiştir: {i.Name}", SourceIndex = i, TargetIndex = old });
        }
        foreach (var i in ti.Values)
            list.Add(new() { Type = ChangeType.DropIndex, Description = $"Index'i sil: {i.Name}", TargetIndex = i });

        return why == null ? list : [.. list.Select(c => c.IsManual ? c : Manual($"{c.Description} ({why}: elle yapılmalı)"))];
    }

    static List<(string text, bool manual)> ColumnDifferences(ColumnDef s, ColumnDef t, CompareOptions o)
    {
        var r = new List<(string, bool)>();
        if (s.Generated != t.Generated)
        {
            // Hesaplanan kolon veri taşımaz, silinip eklenebilir; normal kolona/kolondan geçiş veri kaybettirir.
            r.Add(($"hesaplama {t.Generated ?? "yok"} → {s.Generated ?? "yok"}", s.Generated == null || t.Generated == null));
            return r;
        }
        if (s.Generated != null) return r;
        if (s.Type != t.Type) r.Add(($"tip {t.Type} → {s.Type}", false));
        if (s.Nullable != t.Nullable) r.Add((s.Nullable ? "NULL olabilir" : "NOT NULL", false));
        if (s.Default != t.Default) r.Add(($"varsayılan {t.Default ?? "yok"} → {s.Default ?? "yok"}", false));
        else if (s.Default != null && (s.DefaultNameIsSystem != t.DefaultNameIsSystem || !s.DefaultNameIsSystem && s.DefaultName != t.DefaultName))
            r.Add(("varsayılan kısıtının adı", false));
        if (!o.IgnoreCollation && s.Collation != t.Collation) r.Add(($"collation {t.Collation ?? "varsayılan"} → {s.Collation ?? "varsayılan"}", false));
        if (s.Identity != t.Identity)
        {
            var ms = (s.Identity ?? t.Identity)!.Contains(',');
            r.Add(($"identity {t.Identity ?? "yok"} → {s.Identity ?? "yok"}" + (ms ? " (SQL Server tabloyu yeniden kurmadan değiştiremez)" : ""), ms));
        }
        return r;
    }

    static SchemaChange Manual(string text) => new() { Type = ChangeType.Manual, Description = text };

    static bool IsSubsequence(List<string> small, List<string> big)
    {
        var i = 0;
        foreach (var x in big) if (i < small.Count && small[i] == x) i++;
        return i == small.Count;
    }

    static string Norm(string s, bool collapse)
    {
        s = s.Replace("\r\n", "\n").Trim();
        return collapse ? Spaces().Replace(s, " ") : s;
    }

    [GeneratedRegex(@" START WITH -?\d+")] private static partial Regex StartWith();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
