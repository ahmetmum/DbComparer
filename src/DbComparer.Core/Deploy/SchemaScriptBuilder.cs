using DbComparer.Core.Schema;

namespace DbComparer.Core.Deploy;

/// <summary>
/// Seçili değişikliklerden sıralı script üretir.
/// Sıra: hazırlık → sökme (trigger, view, FK, index, kısıt, tablo) → oluşturma/değiştirme (bağımlılık sırasıyla)
/// → index, FK, trigger, yetki → fonksiyon/sequence/tip/şema silme.
/// </summary>
public sealed class SchemaScriptBuilder
{
    readonly SchemaComparison _cmp;
    readonly SqlDialect _d;
    readonly bool _pg, _my;
    readonly List<(ObjectDiff diff, SchemaChange change)> _sel;
    readonly List<DeployStatement> _out = [];
    readonly List<string> _pre = [];
    readonly List<string> _warnings = [];
    readonly Dictionary<ObjectKey, ScriptObject> _targetObjects;
    /// <summary>Yeniden adlandırılması seçilmemiş kısıt/index hedefte hâlâ eski adıyladır.</summary>
    readonly Dictionary<(string schema, string table, string name), string> _oldNames = [];

    SchemaScriptBuilder(SchemaComparison cmp)
    {
        _cmp = cmp;
        _d = SqlDialect.For(cmp.Source.Engine);
        _pg = cmp.Source.Engine == DbEngine.PostgreSql;
        _my = cmp.Source.Engine == DbEngine.MySql;
        // Diğer değişiklikler hedefi yeni adlarla görür; adlandırma seçilmediyse aynı tablodaki kalanlar uygulanamaz.
        bool Blocked(ObjectDiff x) => x.Changes.Any(c => c is { IsGuess: true, Selected: false });
        foreach (var x in cmp.Diffs.Where(x => Blocked(x) && x.Changes.Any(c => c.Selected)))
            _warnings.Add(L.F($"{x.Key}: yeniden adlandırma seçilmediği için bu tablodaki diğer değişiklikler atlandı. Ayrı şeylerse 'Yeniden adlandırma değil' de."));
        _sel = [.. from x in cmp.Diffs where !Blocked(x) from c in x.Changes where c.Selected && !c.IsManual select (x, c)];
        foreach (var r in cmp.Diffs.SelectMany(x => x.Changes).Where(c => c is { Type: ChangeType.Rename, Selected: false }).Select(c => c.Rename!))
            if (r.Kind is RenameKind.Constraint or RenameKind.Index) _oldNames[(r.Schema, r.Table, r.To)] = r.From;
        _targetObjects = cmp.Target.Objects.DistinctBy(o => o.Key).ToDictionary(o => o.Key);
    }

    public static DeployScript Build(SchemaComparison cmp) => new SchemaScriptBuilder(cmp).Run();

    void Emit(string sql) => _out.Add(new(sql));
    IEnumerable<ObjectDiff> Of(ChangeType type, params ObjectKind[] kinds) =>
        _sel.Where(x => x.change.Type == type && (kinds.Length == 0 || kinds.Contains(x.diff.Key.Kind))).Select(x => x.diff);

    static bool IsView(ObjectKind k) => k is ObjectKind.View or ObjectKind.MaterializedView;

    DeployScript Run()
    {
        foreach (var (diff, c) in _sel)
            if (c.Warning != null) _warnings.Add($"{diff.Key}: {c.Description} — {c.Warning}");

        if (_my && _sel.Count > 0) _warnings.Add(L.T("MySQL yapısal değişiklikleri işlem içinde geri alamaz: ortada bir hata olursa önceki ifadeler kalır."));

        // ---- Hazırlık ----
        foreach (var x in Of(ChangeType.AddEnumValues)) AddEnumValues(x);
        foreach (var x in Of(ChangeType.CreateObject, ObjectKind.Role).Concat(Of(ChangeType.CreateObject, ObjectKind.Schema)).Concat(Of(ChangeType.CreateObject, ObjectKind.Extension)))
            Emit(x.SourceObject!.Definition);
        // Diff sırasından bağımsız: tablo, kolon, kısıt, index, sequence.
        foreach (var (_, c) in _sel.Where(x => x.change.Type == ChangeType.Rename).OrderBy(x => x.change.Rename!.Kind)) c.RenameSql.ForEach(Emit);

        // ---- Sökülüp yeniden kurulacaklar ----
        var dropped = Of(ChangeType.DropObject).Select(x => x.Key).ToHashSet();
        var recreate = new HashSet<ObjectKey>(); // hedefte var; silinip kaynak ya da hedef tanımıyla yeniden oluşturulacak
        foreach (var x in Of(ChangeType.ReplaceObject))
            if (x.Key.Kind != ObjectKind.Trigger && _d.ReplaceSql(x.SourceObject!, x.TargetObject!) == null) recreate.Add(x.Key);
        var disruptedTables = _sel.Where(x => x.change.Type == ChangeType.DropColumn
                || x.change.Type == ChangeType.AlterColumn && (x.change.SourceColumn!.Type != x.change.TargetColumn!.Type
                    || x.change.SourceColumn.Generated != null || x.change.SourceColumn.Collation != x.change.TargetColumn.Collation || !_pg))
            .Select(x => x.diff.Key).ToHashSet();
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var o in _targetObjects.Values)
            {
                var candidate = _pg ? IsView(o.Kind) : o.IsSchemaBound && (IsView(o.Kind) || o.Kind == ObjectKind.Function);
                if (!candidate || recreate.Contains(o.Key) || dropped.Contains(o.Key)) continue;
                if (o.Dependencies.Any(k => recreate.Contains(k) || disruptedTables.Contains(k))) grew |= recreate.Add(o.Key);
            }
        }
        var replacedBySource = Of(ChangeType.ReplaceObject).ToDictionary(x => x.Key, x => x.SourceObject!);
        ScriptObject Final(ObjectKey k) => replacedBySource.TryGetValue(k, out var s) ? s : _targetObjects[k];

        // ---- Sökme ----
        foreach (var x in Of(ChangeType.DropObject, ObjectKind.Permission)) Emit(x.TargetObject!.DropSql);
        foreach (var x in Of(ChangeType.DropObject, ObjectKind.Trigger).Concat(Of(ChangeType.ReplaceObject, ObjectKind.Trigger))) Emit(x.TargetObject!.DropSql);

        var teardown = recreate.Where(k => k.Kind != ObjectKind.Sequence).Concat(dropped.Where(k => IsView(k.Kind))).Distinct();
        foreach (var k in Topo(teardown, k => _targetObjects[k].Dependencies).Reverse()) Emit(_targetObjects[k].DropSql);

        var tables = new TableWork(this);
        tables.EmitTeardown(dropped);

        foreach (var k in Topo(dropped.Where(k => k.Kind == ObjectKind.Table), k =>
                     _cmp.Target.Tables.First(t => t.Key == k) is { } t ? PartitionParents(t).Concat(t.Dependencies) : []).Reverse())
            Emit($"DROP TABLE {_d.Name(k.Schema, k.Name)}");

        // ---- Oluşturma / değiştirme ----
        var nodes = new Dictionary<ObjectKey, (IEnumerable<ObjectKey> deps, Action emit)>();
        foreach (var x in Of(ChangeType.CreateObject))
        {
            if (x.SourceTable is { } t) nodes[x.Key] = (t.Dependencies.Concat(PartitionParents(t)), () => Emit(_d.CreateTableSql(t)));
            else if (x.Key.Kind is not (ObjectKind.Role or ObjectKind.Schema or ObjectKind.Extension or ObjectKind.Trigger or ObjectKind.Permission))
                nodes[x.Key] = (x.SourceObject!.Dependencies, () => Emit(x.SourceObject.Definition));
        }
        foreach (var x in Of(ChangeType.ReplaceObject).Where(x => x.Key.Kind != ObjectKind.Trigger && !recreate.Contains(x.Key)))
            nodes[x.Key] = (x.SourceObject!.Dependencies, () => Emit(_d.ReplaceSql(x.SourceObject, x.TargetObject!)!));
        foreach (var k in recreate)
        {
            var o = Final(k);
            nodes[k] = (o.Dependencies, () =>
            {
                if (k.Kind == ObjectKind.Sequence) Emit(_targetObjects[k].DropSql);
                Emit(o.Definition);
            });
        }
        foreach (var t in tables.Altered) nodes[t.Key] = (t.SourceTable!.Dependencies, () => tables.EmitAlter(t));
        foreach (var k in Topo(nodes.Keys, k => nodes[k].deps)) nodes[k].emit();

        // ---- Tamamlama ----
        tables.EmitIndexesAndForeignKeys();
        foreach (var x in Of(ChangeType.SetSequenceOwner).Concat(Of(ChangeType.CreateObject, ObjectKind.Sequence).Where(x => x.SourceObject!.OwnedBySql != null)))
            Emit(x.SourceObject!.OwnedBySql ?? $"ALTER SEQUENCE {_d.Name(x.Key.Schema, x.Key.Name)} OWNED BY NONE");
        foreach (var x in Of(ChangeType.CreateObject, ObjectKind.Trigger).Concat(Of(ChangeType.ReplaceObject, ObjectKind.Trigger))) Emit(x.SourceObject!.Definition);
        // DROP + CREATE edilen nesnenin trigger ve yetkileri de gitti; seçilmemiş olanları olduğu gibi geri koy.
        var replacedTriggers = Of(ChangeType.ReplaceObject, ObjectKind.Trigger).Select(x => x.Key).ToHashSet();
        foreach (var o in _targetObjects.Values.Where(o => o.Parent is { } p && recreate.Contains(p) && !dropped.Contains(o.Key) && !replacedTriggers.Contains(o.Key)).OrderBy(o => o.Kind))
            Emit(o.Definition);
        foreach (var x in Of(ChangeType.CreateObject, ObjectKind.Permission)) Emit(x.SourceObject!.Definition);

        // ---- Geç silme: artık kimse kullanmıyor ----
        var late = dropped.Where(k => k.Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Sequence or ObjectKind.Type);
        foreach (var k in Topo(late, k => _targetObjects[k].Dependencies).Reverse()) Emit(_targetObjects[k].DropSql);
        foreach (var kind in new[] { ObjectKind.Extension, ObjectKind.Role, ObjectKind.Schema })
            foreach (var k in dropped.Where(k => k.Kind == kind)) Emit(_targetObjects[k].DropSql);

        return new(_cmp.Source.Engine, _out, _warnings) { PreStatements = _pre };
    }

    /// <summary>"PARTITION OF "s"."t" FOR ..." içindeki ana tabloyu bulur.</summary>
    IEnumerable<ObjectKey> PartitionParents(TableDef t) => t.PartitionOf == null ? [] :
        _cmp.Source.Tables.Concat(_cmp.Target.Tables)
            .Where(p => p.PartitionBy != null && p.Key != t.Key && MatchesName(t.PartitionOf, p)).Select(p => p.Key).Distinct();

    static bool MatchesName(string partitionOf, TableDef p) =>
        partitionOf["PARTITION OF ".Length..].Replace("\"", "").StartsWith($"{p.Schema}.{p.Name} ", StringComparison.Ordinal);

    void AddEnumValues(ObjectDiff x)
    {
        var have = x.TargetObject!.EnumLabels!.ToHashSet();
        string? prev = null;
        foreach (var label in x.SourceObject!.EnumLabels!)
        {
            if (have.Add(label))
                _pre.Add($"ALTER TYPE {_d.Name(x.Key.Schema, x.Key.Name)} ADD VALUE IF NOT EXISTS {_d.Literal(label)} "
                     + (prev != null ? $"AFTER {_d.Literal(prev)}" : $"BEFORE {_d.Literal(x.TargetObject.EnumLabels![0])}"));
            prev = label;
        }
    }

    /// <summary>Bağımlılıklar önce gelir; eşitlikte tür sırası, sonra ad. Döngüde en iyi sıra korunur.</summary>
    internal static IEnumerable<ObjectKey> Topo(IEnumerable<ObjectKey> keys, Func<ObjectKey, IEnumerable<ObjectKey>> deps)
    {
        var ordered = keys.Distinct().OrderBy(k => k.Kind).ThenBy(k => k.Schema, StringComparer.Ordinal).ThenBy(k => k.Name, StringComparer.Ordinal).ToList();
        var set = ordered.ToHashSet();
        var state = new Dictionary<ObjectKey, bool>();
        var result = new List<ObjectKey>();
        void Visit(ObjectKey k)
        {
            if (!state.TryAdd(k, false)) return;
            foreach (var x in deps(k)) if (set.Contains(x)) Visit(x);
            result.Add(k);
        }
        foreach (var k in ordered) Visit(k);
        return result;
    }

    /// <summary>Tablo içi değişiklikler: hangi kısıt/index'in sökülüp hangi tanımla geri kurulacağını yönetir.</summary>
    sealed class TableWork
    {
        readonly SchemaScriptBuilder _b;
        readonly SqlDialect _d;
        public List<ObjectDiff> Altered { get; }
        readonly List<(TableDef table, ConstraintDef k)> _addKeys = [], _addFks = [];
        readonly List<IndexDef> _addIndexes = [];
        /// <summary>MySQL: AUTO_INCREMENT kolon bir an bile anahtarsız kalamaz; birincil anahtar tek ALTER içinde değişir.</summary>
        readonly HashSet<TableDef> _dropPrimary = [];

        public TableWork(SchemaScriptBuilder b)
        {
            _b = b;
            _d = b._d;
            Altered = [.. b._sel.Where(x => x.diff is { SourceTable: not null, TargetTable: not null } && x.change.Type != ChangeType.Rename).Select(x => x.diff).Distinct()];
        }

        string Now(TableDef t, string name) => _d.Quote(_b._oldNames.GetValueOrDefault((t.Schema, t.Name, name), name));

        IEnumerable<SchemaChange> Selected(ObjectDiff x) => x.Changes.Where(c => c is { Selected: true, IsManual: false });

        public void EmitTeardown(HashSet<ObjectKey> dropped)
        {
            var diffs = Altered.ToDictionary(x => x.Key);
            // SQL Server, üzerinde index/kısıt/FK olan kolonu değiştirmeye izin vermez.
            HashSet<string> Disturbed(ObjectKey k) => _b._pg || !diffs.TryGetValue(k, out var x) ? [] :
                [.. Selected(x).Where(c => c.Type is ChangeType.AlterColumn or ChangeType.DropColumn).Select(c => c.TargetColumn!.Name)];
            HashSet<string> Gone(ObjectKey k) => !diffs.TryGetValue(k, out var x) ? [] :
                [.. Selected(x).Where(c => c.Type == ChangeType.DropColumn).Select(c => c.TargetColumn!.Name)];

            var keyDrops = new List<(TableDef, ConstraintDef)>();
            var checkDrops = new List<(TableDef, ConstraintDef)>();
            var indexDrops = new List<(TableDef, IndexDef)>();
            var brokenKeys = new List<(ObjectKey table, List<string> cols)>();

            foreach (var x in Altered)
            {
                var t = x.TargetTable!;
                var disturbed = Disturbed(x.Key);
                var gone = Gone(x.Key);
                var byTarget = Selected(x).Where(c => c.TargetConstraint != null).ToDictionary(c => c.TargetConstraint!);
                foreach (var k in t.Constraints.Where(k => k.Kind != ConstraintKind.ForeignKey))
                {
                    byTarget.TryGetValue(k, out var c);
                    if (c == null && (_b._my || !k.Columns.Any(disturbed.Contains))) continue;
                    if (_b._my && k.Kind == ConstraintKind.PrimaryKey) _dropPrimary.Add(t);
                    else (k.Kind == ConstraintKind.Check ? checkDrops : keyDrops).Add((t, k));
                    if (k.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique) brokenKeys.Add((x.Key, k.Columns));
                    if (c?.SourceConstraint is { } s) _addKeys.Add((t, s));
                    else if (c == null && !k.Columns.Any(gone.Contains)) _addKeys.Add((t, k));
                }
                foreach (var c in Selected(x).Where(c => c.Type == ChangeType.AddConstraint))
                    (c.SourceConstraint!.Kind == ConstraintKind.ForeignKey ? _addFks : _addKeys).Add((t, c.SourceConstraint));

                var byIndex = Selected(x).Where(c => c.TargetIndex != null).ToDictionary(c => c.TargetIndex!);
                foreach (var i in t.Indexes)
                {
                    byIndex.TryGetValue(i, out var c);
                    if (c == null && (_b._my || !i.AllColumns.Any(disturbed.Contains))) continue;
                    indexDrops.Add((t, i));
                    if (i.IsUnique) brokenKeys.Add((x.Key, i.KeyColumns));
                    if (c?.SourceIndex is { } s) _addIndexes.Add(s);
                    else if (c == null && !i.AllColumns.Any(gone.Contains)) _addIndexes.Add(i);
                }
                _addIndexes.AddRange(Selected(x).Where(c => c.Type == ChangeType.AddIndex).Select(c => c.SourceIndex!));
            }

            // FK'lar: seçilenler, silinen tablolarınkiler ve dayandığı anahtar/kolon sökülenler
            foreach (var t in _b._cmp.Target.Tables)
            {
                diffs.TryGetValue(t.Key, out var x);
                var tableGone = dropped.Contains(t.Key);
                foreach (var k in t.Constraints.Where(k => k.Kind == ConstraintKind.ForeignKey))
                {
                    var refKey = new ObjectKey(ObjectKind.Table, k.RefSchema!, k.RefTable!);
                    var c = x == null ? null : Selected(x).FirstOrDefault(c => c.TargetConstraint == k);
                    // MySQL: FK, iki tarafta da ilk kolonları aynı olan bir index'e dayanır; dayandığı index silinirken FK durmamalı.
                    var noIndex = _b._my && indexDrops.Any(i => i.Item1.Key == t.Key && i.Item2.KeyColumns.FirstOrDefault() == k.Columns[0] || i.Item1.Key == refKey && i.Item2.KeyColumns.FirstOrDefault() == k.RefColumns[0]);
                    var refBroken = brokenKeys.Any(b => b.table == refKey && b.cols.ToHashSet().SetEquals(k.RefColumns));
                    var hit = noIndex || refBroken || k.Columns.Any(Disturbed(t.Key).Contains) || k.RefColumns.Any(Disturbed(refKey).Contains);
                    if (!tableGone && c == null && !hit) continue;
                    // Silinen tablonun FK'ları tabloyla gider; ancak karşılıklı FK'lar silme sırasını engellemesin.
                    _b.Emit($"ALTER TABLE {_d.Name(t)} DROP {(_b._my ? "FOREIGN KEY" : "CONSTRAINT")} {Now(t, k.Name)}");
                    if (tableGone) continue;
                    if (c?.SourceConstraint is { } s) _addFks.Add((t, s));
                    else if (c == null && !k.Columns.Any(Gone(t.Key).Contains) && !k.RefColumns.Any(Gone(refKey).Contains))
                    {
                        _addFks.Add((t, k));
                        var cols = k.RefColumns.ToHashSet();
                        if (refBroken && !_addKeys.Any(a => a.table.Key == refKey && a.k.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique && cols.SetEquals(a.k.Columns))
                                      && !_addIndexes.Any(i => i.IsUnique && cols.SetEquals(i.KeyColumns)))
                            _b._warnings.Add(L.F($"{t.Key}: '{k.Name}' FK'sı {refKey} üzerinde değişen anahtara dayanıyor ve yeni anahtara uymuyor; bu FK'yı da silmek üzere seçmezsen aktarım hata verir."));
                    }
                }
            }
            foreach (var x in _b.Of(ChangeType.CreateObject, ObjectKind.Table))
            {
                _addFks.AddRange(x.SourceTable!.Constraints.Where(k => k.Kind == ConstraintKind.ForeignKey).Select(k => (x.SourceTable, k)));
                _addIndexes.AddRange(x.SourceTable.Indexes);
            }

            foreach (var (t, i) in indexDrops)
                _b.Emit(_b._pg ? $"DROP INDEX {_d.Quote(t.Schema)}.{Now(t, i.Name)}" : $"DROP INDEX {Now(t, i.Name)} ON {_d.Name(t)}");
            foreach (var (t, k) in checkDrops.Concat(keyDrops)) _b.Emit($"ALTER TABLE {_d.Name(t)} DROP CONSTRAINT {Now(t, k.Name)}");
        }

        public void EmitAlter(ObjectDiff x)
        {
            var t = _d.Name(x.TargetTable!);
            var changes = Selected(x).ToList();
            if (_b._my)
            {
                AlterMy(t, x.TargetTable!, changes);
                return;
            }
            void Drop(ColumnDef c)
            {
                if (!_b._pg && c.DefaultName != null) _b.Emit($"ALTER TABLE {t} DROP CONSTRAINT {_d.Quote(c.DefaultName)}");
                _b.Emit($"ALTER TABLE {t} DROP COLUMN {_d.Quote(c.Name)}");
            }
            void Add(ColumnDef c) => _b.Emit($"ALTER TABLE {t} ADD {(_b._pg ? "COLUMN " : "")}{_d.ColumnSql(c)}");

            // Hesaplanan kolon, değişecek kolona dayanıyor olabilir: önce sök, en son ekle.
            var computed = changes.Where(c => c is { Type: ChangeType.AlterColumn, SourceColumn.Generated: not null }).ToList();
            foreach (var c in computed) Drop(c.TargetColumn!);
            foreach (var c in changes.Where(c => c.Type == ChangeType.DropColumn && c.TargetColumn!.Generated != null)) Drop(c.TargetColumn!);
            foreach (var c in changes.Where(c => c.Type == ChangeType.AddColumn && c.SourceColumn!.Generated == null)) Add(c.SourceColumn!);
            foreach (var c in changes.Where(c => c.Type == ChangeType.AlterColumn).Except(computed))
                if (_b._pg) AlterPg(t, c.SourceColumn!, c.TargetColumn!, x.TargetTable!);
                else AlterMs(t, c.SourceColumn!, c.TargetColumn!);
            foreach (var c in changes.Where(c => c.Type == ChangeType.AddColumn && c.SourceColumn!.Generated != null)) Add(c.SourceColumn!);
            foreach (var c in computed) Add(c.SourceColumn!);
            foreach (var c in changes.Where(c => c.Type == ChangeType.DropColumn && c.TargetColumn!.Generated == null)) Drop(c.TargetColumn!);

            foreach (var (table, k) in _addKeys.Where(a => a.table == x.TargetTable).OrderBy(a => a.k.Kind))
                _b.Emit($"ALTER TABLE {_d.Name(table)} ADD {_d.ConstraintSql(k)}");
        }

        /// <summary>Tablodaki tüm değişiklikler tek ALTER TABLE'dır: MySQL'de tek başına ya olur ya olmaz.</summary>
        void AlterMy(string t, TableDef table, List<SchemaChange> changes)
        {
            var parts = new List<string>();
            // VIRTUAL ↔ STORED geçişi MODIFY ile yapılamaz.
            var computed = changes.Where(c => c is { Type: ChangeType.AlterColumn, SourceColumn.Generated: not null }).ToList();
            foreach (var c in changes.Where(c => c.Type == ChangeType.DropColumn).Concat(computed)) parts.Add($"DROP COLUMN {_d.Quote(c.TargetColumn!.Name)}");
            foreach (var c in changes.Where(c => c.Type == ChangeType.AddColumn && c.SourceColumn!.Generated == null)) parts.Add($"ADD COLUMN {_d.ColumnSql(c.SourceColumn!)}");
            foreach (var c in changes.Where(c => c.Type == ChangeType.AlterColumn).Except(computed)) parts.Add($"MODIFY COLUMN {_d.ColumnSql(c.SourceColumn!)}");
            foreach (var c in changes.Where(c => c.Type == ChangeType.AddColumn && c.SourceColumn!.Generated != null).Concat(computed)) parts.Add($"ADD COLUMN {_d.ColumnSql(c.SourceColumn!)}");
            if (_dropPrimary.Contains(table)) parts.Add("DROP PRIMARY KEY");
            foreach (var (_, k) in _addKeys.Where(a => a.table == table).OrderBy(a => a.k.Kind)) parts.Add($"ADD {_d.ConstraintSql(k)}");
            if (parts.Count > 0) _b.Emit($"ALTER TABLE {t}\n    {string.Join(",\n    ", parts)}");
        }

        void AlterPg(string t, ColumnDef s, ColumnDef o, TableDef table)
        {
            var col = $"ALTER TABLE {t} ALTER COLUMN {_d.Quote(s.Name)}";
            var retype = s.Type != o.Type || s.Collation != o.Collation;
            if (o.Identity != null && s.Identity == null) _b.Emit($"{col} DROP IDENTITY");
            if (o.Default != null && (retype || s.Default == null)) _b.Emit($"{col} DROP DEFAULT");
            if (retype)
                // USING varchar(n)'e sessizce kırpar; yalnızca otomatik dönüşümü olmayan metin → diğer geçişlerde kullan.
                _b.Emit($"{col} TYPE {s.Type}{(s.Collation is { } cl ? $" COLLATE {cl}" : "")}{(IsText(o.Type) && !IsText(s.Type) ? $" USING {_d.Quote(s.Name)}::{s.Type}" : "")}");
            if (s.Default != null && (retype || s.Default != o.Default)) _b.Emit($"{col} SET DEFAULT {s.Default}");
            if (s.Nullable != o.Nullable) _b.Emit($"{col} {(s.Nullable ? "DROP" : "SET")} NOT NULL");
            if (s.Identity != null && s.Identity != o.Identity)
            {
                if (o.Identity != null) { _b.Emit($"{col} SET GENERATED {s.Identity}"); return; }
                _b.Emit($"{col} ADD GENERATED {s.Identity} AS IDENTITY");
                _b.Emit($"SELECT setval(pg_get_serial_sequence({_d.Literal(_d.Name(table))}, {_d.Literal(s.Name)}), COALESCE(MAX({_d.Quote(s.Name)}), 0) + 1, false) FROM {t}");
            }
        }

        static bool IsText(string type) => type.StartsWith("character") || type is "text" or "bpchar";

        void AlterMs(string t, ColumnDef s, ColumnDef o)
        {
            var retype = s.Type != o.Type || s.Nullable != o.Nullable || s.Collation != o.Collation;
            if (o.DefaultName != null) _b.Emit($"ALTER TABLE {t} DROP CONSTRAINT {_d.Quote(o.DefaultName)}");
            if (retype)
                _b.Emit($"ALTER TABLE {t} ALTER COLUMN {_d.Quote(s.Name)} {s.Type}{(s.Collation is { } cl ? $" COLLATE {cl}" : "")} {(s.Nullable ? "NULL" : "NOT NULL")}");
            if (s.Default != null)
                _b.Emit($"ALTER TABLE {t} ADD {(s is { DefaultNameIsSystem: false, DefaultName: { } n } ? $"CONSTRAINT {_d.Quote(n)} " : "")}DEFAULT {s.Default} FOR {_d.Quote(s.Name)}");
        }

        public void EmitIndexesAndForeignKeys()
        {
            foreach (var i in _addIndexes) _b.Emit(i.Definition);
            foreach (var (t, k) in _addFks) _b.Emit($"ALTER TABLE {_d.Name(t)} ADD {_d.ConstraintSql(k)}");
        }
    }
}
