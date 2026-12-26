using System.Text.RegularExpressions;

namespace DbComparer.Core.Schema;

public enum DiffState { OnlyInSource, Different, OnlyInTarget, Same }

public enum ChangeType
{
    CreateObject, ReplaceObject, DropObject, AddEnumValues, SetSequenceOwner,
    AddColumn, AlterColumn, DropColumn,
    AddConstraint, ReplaceConstraint, DropConstraint,
    AddIndex, ReplaceIndex, DropIndex,
    Rename,
    Manual,
}

public sealed class CompareOptions
{
    /// <summary>View/fonksiyon/prosedür/trigger gövdesindeki boşluk ve satır sonu farklarını yok sayar.</summary>
    public bool IgnoreWhitespace { get; set; } = true;
    public bool IgnoreCollation { get; set; }
    /// <summary>Kapalıysa yeniden adlandırma "sil + ekle" görünür.</summary>
    public bool DetectRenames { get; set; } = true;
    /// <summary>Kullanıcının reddettiği tahminler (<see cref="Schema.Rename.Id"/>).</summary>
    public HashSet<string> RejectedRenames { get; set; } = [];
    /// <summary>Dolu ise tahmin yerine yalnızca bunlar kullanılır.</summary>
    public List<Rename>? KnownRenames { get; set; }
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
    public Rename? Rename { get; init; }
    public List<string> RenameSql { get; init; } = [];
    /// <summary>Tahmine dayanır; kullanıcı reddedebilir.</summary>
    public bool IsGuess => Rename?.Kind is RenameKind.Table or RenameKind.Column;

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
    /// <summary>Yeniden adlandırmalar uygulanmış hedef; script bunun üzerinden üretilir.</summary>
    public required DbSchema Target { get; init; }
    /// <summary>Sunucudan okunduğu haliyle hedef.</summary>
    public required DbSchema OriginalTarget { get; init; }
    public List<Rename> Renames { get; init; } = [];
    public required List<ObjectDiff> Diffs { get; init; }
}

public static partial class SchemaComparer
{
    public static SchemaComparison Compare(DbSchema source, DbSchema target, CompareOptions? options = null)
    {
        if (source.Engine != target.Engine) throw new ArgumentException(L.T("Farklı motorlar karşılaştırılamaz."));
        options ??= new();
        var d = SqlDialect.For(source.Engine);
        var diffs = new List<ObjectDiff>();
        var original = target;
        List<(Rename rename, List<string> sql)> renames = [];
        if (options.KnownRenames != null || options.DetectRenames) (target, renames) = Renames.Apply(source, target, options.RejectedRenames, options.KnownRenames);
        // Farkın içinde yeniden adlandırma önce gelir; diğer değişiklikler ona dayanabilir.
        IEnumerable<SchemaChange> Renamed(ObjectKey k) => renames
            .Where(r => r.rename.Schema == k.Schema && (k.Kind == ObjectKind.Sequence ? r.rename.Kind == RenameKind.Sequence && r.rename.To == k.Name
                : k.Kind == ObjectKind.Table && (r.rename.Kind == RenameKind.Table ? r.rename.To == k.Name : r.rename.Table == k.Name)))
            .Select(r => new SchemaChange
            {
                Type = ChangeType.Rename, Rename = r.rename, RenameSql = r.sql,
                Description = r.rename.Kind switch
                {
                    RenameKind.Column => L.F($"Kolonu yeniden adlandır: {r.rename.From} → {r.rename.To}"),
                    RenameKind.Constraint => L.F($"Kısıtı yeniden adlandır: {r.rename.From} → {r.rename.To}"),
                    RenameKind.Index => L.F($"Index'i yeniden adlandır: {r.rename.From} → {r.rename.To}"),
                    _ => L.F($"Yeniden adlandır: {r.rename.From} → {r.rename.To}"),
                },
                Warning = options.KnownRenames == null && r.rename.Kind is RenameKind.Table or RenameKind.Column
                    ? L.T("Ad ve tip benzerliğine göre tahmin edildi. İkisi ayrı şeylerse 'Yeniden adlandırma değil' de; veri eski addan yenisine taşınmasın.") : null,
            });
        string Before(ObjectKey k)
        {
            var old = renames.FirstOrDefault(r => r.rename.Kind == (k.Kind == ObjectKind.Table ? RenameKind.Table : RenameKind.Sequence) && r.rename.Schema == k.Schema && r.rename.To == k.Name).rename?.From ?? k.Name;
            return k.Kind == ObjectKind.Table ? d.DisplaySql(original.FindTable(k.Schema, old)!) : d.DisplaySql(original.Objects.First(o => o.Kind == k.Kind && o.Schema == k.Schema && o.Name == old));
        }

        var tt = target.Tables.ToDictionary(t => t.Key);
        foreach (var s in source.Tables)
        {
            tt.Remove(s.Key, out var t);
            var changes = t == null ? CreateTable(s) : [.. Renamed(s.Key), .. TableChanges(s, t, options, d)];
            if (changes.Count > 0) diffs.Add(new()
            {
                Key = s.Key, State = t == null ? DiffState.OnlyInSource : DiffState.Different, SourceTable = s, TargetTable = t,
                SourceSql = d.DisplaySql(s), TargetSql = t == null ? "" : Before(s.Key), Changes = changes,
            });
        }
        foreach (var t in tt.Values) diffs.Add(new()
        {
            Key = t.Key, State = DiffState.OnlyInTarget, TargetTable = t, TargetSql = d.DisplaySql(t),
            Changes = [new() { Type = ChangeType.DropObject, Description = L.T("Tabloyu sil"), Warning = L.T("Tablodaki tüm veri silinir.") }],
        });

        // Aynı adlı aşırı yüklemeler ad+parametre ile ayrışır; yine de çift anahtar gelirse ilki alınır.
        var to = target.Objects.DistinctBy(o => o.Key).ToDictionary(o => o.Key);
        foreach (var s in source.Objects.DistinctBy(o => o.Key))
        {
            to.Remove(s.Key, out var t);
            List<SchemaChange> changes = t == null ? CreateObject(s, target) : [.. s.Kind == ObjectKind.Sequence ? Renamed(s.Key) : [], .. ObjectChanges(s, t, options, d)];
            if (changes.Count > 0) diffs.Add(new()
            {
                Key = s.Key, State = t == null ? DiffState.OnlyInSource : DiffState.Different, SourceObject = s, TargetObject = t,
                SourceSql = d.DisplaySql(s), TargetSql = t == null ? "" : s.Kind == ObjectKind.Sequence ? Before(s.Key) : d.DisplaySql(t), Changes = changes,
            });
        }
        foreach (var t in to.Values) diffs.Add(new()
        {
            Key = t.Key, State = DiffState.OnlyInTarget, TargetObject = t, TargetSql = d.DisplaySql(t),
            Changes = [new() { Type = ChangeType.DropObject, Description = t.Kind == ObjectKind.Permission ? L.T("Yetkiyi geri al") : L.T("Nesneyi sil") }],
        });

        diffs = [.. diffs.OrderBy(x => x.Key.Kind).ThenBy(x => x.Key.Schema, StringComparer.Ordinal).ThenBy(x => x.Key.Name, StringComparer.Ordinal)];
        // Silmeler, elle yapılacaklar ve ortama özgü olan rol/yetkiler seçili gelmez.
        foreach (var diff in diffs)
            foreach (var c in diff.Changes)
                c.Selected = c is { IsDestructive: false, IsManual: false } && diff.Key.Kind is not (ObjectKind.Role or ObjectKind.Permission);
        return new() { Source = source, Target = target, OriginalTarget = original, Renames = [.. renames.Select(r => r.rename)], Diffs = diffs };
    }

    static List<SchemaChange> CreateTable(TableDef s) => s.UnsupportedReason is { } why
        ? [Manual(L.F($"Tablo oluşturulmalı: {why} için otomatik script üretilmiyor"))]
        : [new() { Type = ChangeType.CreateObject, Description = L.T("Tabloyu oluştur") }];

    static List<SchemaChange> CreateObject(ScriptObject s, DbSchema target)
    {
        var missing = s.Principal != null && !target.Principals.Contains(s.Principal);
        return [new()
        {
            Type = ChangeType.CreateObject, Description = s.Kind == ObjectKind.Permission ? L.T("Yetkiyi ver") : L.T("Nesneyi oluştur"),
            Warning = missing ? L.F($"'{s.Principal}' hedefte yok; önce rol/kullanıcı oluşturulmalı.")
                : s.Kind == ObjectKind.Role && target.Engine == DbEngine.PostgreSql ? L.T("Rol parolasız oluşturulur; giriş yapacaksa parolayı elle ver.") : null,
        }];
    }

    static List<SchemaChange> ObjectChanges(ScriptObject s, ScriptObject t, CompareOptions o, SqlDialect d)
    {
        var list = new List<SchemaChange>();
        var code = s.Kind is ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Package or ObjectKind.PackageBody or ObjectKind.Trigger;
        // START WITH yalnızca ilk oluşturmayı etkiler; değiştirmek hedefteki sayacı sıfırlamayı gerektirir.
        string N(ScriptObject x) => Norm(x.Kind == ObjectKind.Sequence ? StartWith().Replace(x.Definition, "") : x.Definition, code && o.IgnoreWhitespace);
        if (N(s) != N(t))
        {
            if (s is { Kind: ObjectKind.Type, EnumLabels: { } sl } && t.EnumLabels is { } tl && IsSubsequence(tl, sl))
                list.Add(new()
                {
                    Type = ChangeType.AddEnumValues, Description = L.F($"Enum'a değer ekle: {string.Join(", ", sl.Except(tl))}"),
                    Warning = L.T("Ana işlemden önce ayrı eklenir; aktarımın kalanı hata verip geri alınsa bile yeni değerler kalır."),
                });
            else if (s.Kind == ObjectKind.Type) list.Add(Manual(L.T("Tip tanımı farklı: tipi kullanan nesneler nedeniyle elle değiştirilmeli")));
            else if (s.Kind == ObjectKind.Role) list.Add(Manual(L.T("Rol özellikleri farklı: elle değiştirilmeli")));
            else if (s.Kind == ObjectKind.Extension) list.Add(Manual(L.T("Eklentinin şeması farklı: elle değiştirilmeli")));
            else list.Add(new()
            {
                Type = ChangeType.ReplaceObject, Description = L.T("Tanımı güncelle"),
                Warning = s.Kind == ObjectKind.Sequence && d.ReplaceSql(s, t) == null ? L.T("Sequence silinip yeniden oluşturulur; sayaç başa döner.") : null,
            });
        }
        if (s.OwnedBySql != t.OwnedBySql)
            list.Add(new() { Type = ChangeType.SetSequenceOwner, Description = s.OwnedBySql == null ? L.T("Sequence sahipliğini kaldır") : L.T("Sequence sahipliğini ayarla") });
        return list;
    }

    static List<SchemaChange> TableChanges(TableDef s, TableDef t, CompareOptions o, SqlDialect d)
    {
        var list = new List<SchemaChange>();
        var why = s.UnsupportedReason ?? t.UnsupportedReason;
        if (s.UnsupportedReason != t.UnsupportedReason) list.Add(Manual(L.F($"Tablo türü farklı: {s.UnsupportedReason ?? "normal"} / {t.UnsupportedReason ?? "normal"}")));
        if (s.PartitionBy != t.PartitionBy || s.PartitionOf != t.PartitionOf) list.Add(Manual(L.T("Bölümleme (partition) tanımı farklı: elle değiştirilmeli")));

        if (s.Temporary != t.Temporary) list.Add(Manual(L.F($"Tablo türü farklı: {s.Temporary ?? "normal"} / {t.Temporary ?? "normal"}")));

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
                        Type = ChangeType.AddColumn, Description = L.F($"Kolon ekle: {d.ColumnSql(c)}"), SourceColumn = c,
                        Warning = risky ? L.T("NOT NULL ve varsayılan değeri yok; tabloda satır varsa hata verir.") : null,
                    });
                    continue;
                }
                var what = ColumnDifferences(c, old, o, d);
                if (what.Count == 0) continue;
                var text = $"{c.Name}: {string.Join("; ", what.Select(w => w.text))}";
                if (what.Any(w => w.manual)) { list.Add(Manual(L.F($"Kolon elle değiştirilmeli — {text}"))); continue; }
                string? warn = null;
                if (c.Type != old.Type) warn = L.T("Tip değişiyor; mevcut veri yeni tipe sığmazsa hata verir ya da hassasiyet kaybolabilir.");
                if (!c.Nullable && old.Nullable) warn = (warn == null ? "" : warn + " ") + L.T("NOT NULL oluyor; hedefte NULL değer varsa hata verir.");
                list.Add(new() { Type = ChangeType.AlterColumn, Description = L.F($"Kolonu değiştir — {text}"), SourceColumn = c, TargetColumn = old, Warning = warn });
            }
            foreach (var c in t.Columns.Where(c => tc.ContainsKey(c.Name)))
                list.Add(new() { Type = ChangeType.DropColumn, Description = L.F($"Kolonu sil: {c.Name} ({c.Type})"), TargetColumn = c, Warning = L.T("Kolondaki tüm veri silinir. Adı değiştiyse ve tanınmadıysa yeniden adlandırmayı elle yap.") });
        }

        var tk = new Dictionary<string, ConstraintDef>();
        foreach (var k in t.Constraints) tk.TryAdd(k.MatchKey, k);
        foreach (var k in s.Constraints)
        {
            // Tabloda tek birincil anahtar olur: adı ya da kolonları değişse de eskisi silinmeden yenisi eklenemez.
            if (!tk.Remove(k.MatchKey, out var old) && k.Kind == ConstraintKind.PrimaryKey && tk.FirstOrDefault(x => x.Value.Kind == ConstraintKind.PrimaryKey) is { Value: not null } pk)
            {
                tk.Remove(pk.Key);
                list.Add(new() { Type = ChangeType.ReplaceConstraint, Description = L.F($"Kısıtı değiştir: {k.Name}"), SourceConstraint = k, TargetConstraint = pk.Value,
                    Warning = L.T("Hedefteki veri yeni kısıta uymuyorsa hata verir.") });
            }
            else if (old == null)
                list.Add(new() { Type = ChangeType.AddConstraint, Description = L.F($"Kısıt ekle: {d.ConstraintSql(k)}"), SourceConstraint = k,
                    Warning = L.T("Hedefteki veri kısıta uymuyorsa hata verir.") });
            else if (k.Definition != old.Definition)
                list.Add(new() { Type = ChangeType.ReplaceConstraint, Description = L.F($"Kısıtı değiştir: {k.Name}"), SourceConstraint = k, TargetConstraint = old,
                    Warning = L.T("Hedefteki veri yeni kısıta uymuyorsa hata verir.") });
        }
        foreach (var k in tk.Values)
            list.Add(new() { Type = ChangeType.DropConstraint, Description = L.F($"Kısıtı sil: {k.Name} {k.Definition}"), TargetConstraint = k });

        var ti = t.Indexes.ToDictionary(i => i.Name);
        foreach (var i in s.Indexes)
        {
            if (!ti.Remove(i.Name, out var old))
                list.Add(new() { Type = ChangeType.AddIndex, Description = L.F($"Index ekle: {i.Name}"), SourceIndex = i });
            else if (i.Definition != old.Definition)
                list.Add(new() { Type = ChangeType.ReplaceIndex, Description = L.F($"Index'i değiştir: {i.Name}"), SourceIndex = i, TargetIndex = old });
        }
        foreach (var i in ti.Values)
            list.Add(new() { Type = ChangeType.DropIndex, Description = L.F($"Index'i sil: {i.Name}"), TargetIndex = i });

        return why == null ? list : [.. list.Select(c => c.IsManual ? c : Manual(L.F($"{c.Description} ({why}: elle yapılmalı)")))];
    }

    static List<(string text, bool manual)> ColumnDifferences(ColumnDef s, ColumnDef t, CompareOptions o, SqlDialect d)
    {
        var r = new List<(string, bool)>();
        if (s.Generated != t.Generated)
        {
            // Hesaplanan kolon veri taşımaz, silinip eklenebilir; normal kolona/kolondan geçiş veri kaybettirir.
            r.Add((L.F($"hesaplama {t.Generated ?? L.T("yok##none")} → {s.Generated ?? L.T("yok##none")}"), s.Generated == null || t.Generated == null));
            return r;
        }
        if (s.Generated != null) return r;
        if (s.Type != t.Type) r.Add((L.F($"tip {t.Type} → {s.Type}"), false));
        if (s.Nullable != t.Nullable) r.Add((s.Nullable ? L.T("NULL olabilir") : "NOT NULL", false));
        if (s.Default != t.Default) r.Add((L.F($"varsayılan {t.Default ?? L.T("yok##none")} → {s.Default ?? L.T("yok##none")}"), false));
        else if (s.Default != null && (s.DefaultNameIsSystem != t.DefaultNameIsSystem || !s.DefaultNameIsSystem && s.DefaultName != t.DefaultName))
            r.Add((L.T("varsayılan kısıtının adı"), false));
        if (!o.IgnoreCollation && s.Collation != t.Collation) r.Add((L.F($"collation {t.Collation ?? L.T("varsayılan")} → {s.Collation ?? L.T("varsayılan")}"), false));
        if (s.Comment != t.Comment) r.Add((L.T("açıklama"), false));
        if (s.Identity != t.Identity)
        {
            var ms = (s.Identity ?? t.Identity)!.Contains(',');
            r.Add((L.F($"identity {t.Identity ?? L.T("yok##none")} → {s.Identity ?? L.T("yok##none")}") + (ms ? L.T(" (SQL Server tabloyu yeniden kurmadan değiştiremez)") : ""), ms || d == SqlDialect.Oracle && t.Identity == null)); // Oracle var olan kolonu identity yapamaz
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
