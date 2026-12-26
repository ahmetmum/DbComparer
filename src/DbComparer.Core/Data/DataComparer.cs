using System.Data;
using System.Data.Common;
using DbComparer.Core.Connections;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Data;

public sealed class DataTableSpec
{
    public required TableDef Source { get; init; }
    public required TableDef Target { get; init; }
    public required List<string> KeyColumns { get; init; }
    /// <summary>Anahtarlar dahil karşılaştırılan kolonlar (hedef tanımıyla).</summary>
    public required List<ColumnDef> Columns { get; init; }
    public string? Where { get; init; }
    public List<string> Notes { get; init; } = [];
    public ObjectKey Key => Target.Key;
}

public sealed class RowDiff
{
    public required DiffState State { get; init; }
    public string?[]? Source { get; init; }
    public string?[]? Target { get; init; }
    public bool Selected { get; set; }
}

public sealed class TableDataDiff
{
    public required DataTableSpec Spec { get; init; }
    public List<RowDiff> Rows { get; } = [];
    public long SameCount { get; set; }
    public int Count(DiffState s) => Rows.Count(r => r.State == s);
}

public static class DataComparer
{
    static readonly HashSet<string> MsUnsupported = ["timestamp", "rowversion", "geography", "geometry", "sql_variant", "image"];

    /// <summary>Anahtar adayları: PK, UNIQUE kısıt, filtresiz benzersiz index.</summary>
    public static List<string> DefaultKey(TableDef t)
    {
        var nullable = t.Columns.Where(c => c.Nullable).Select(c => c.Name).ToHashSet();
        return t.Constraints.Where(k => k.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique).OrderBy(k => k.Kind).Select(k => k.Columns)
            .Concat(t.Indexes.Where(i => i is { IsUnique: true, IsPartial: false }).Select(i => i.KeyColumns))
            .FirstOrDefault(k => k.Count > 0 && !k.Any(nullable.Contains)) ?? [];
    }

    public static DataTableSpec CreateSpec(TableDef source, TableDef target, IReadOnlyCollection<string>? key = null,
        IReadOnlyCollection<string>? ignored = null, string? where = null, DbEngine engine = DbEngine.PostgreSql)
    {
        var k = key is { Count: > 0 } ? key.ToList() : DefaultKey(target);
        var name = $"{target.Schema}.{target.Name}";
        if (k.Count == 0) throw new InvalidOperationException(L.F($"{name}: birincil anahtar ya da benzersiz index yok. Eşleştirme kolonlarını seç."));
        var notes = new List<string>();
        var src = source.Columns.ToDictionary(c => c.Name);
        var cols = new List<ColumnDef>();
        foreach (var c in target.Columns)
        {
            var inKey = k.Contains(c.Name);
            if (!inKey && ignored?.Contains(c.Name) == true) continue;
            if (!src.Remove(c.Name, out var s)) { notes.Add(L.F($"'{c.Name}' yalnızca hedefte var, atlandı")); continue; }
            if (c.Generated != null || s.Generated != null) continue;
            if (engine == DbEngine.SqlServer && MsUnsupported.Contains(c.Type)) { notes.Add(L.F($"'{c.Name}' ({c.Type}) karşılaştırılamıyor, atlandı")); continue; }
            cols.Add(c);
        }
        foreach (var s in src.Keys) notes.Add(L.F($"'{s}' yalnızca kaynakta var, atlandı (önce şemayı aktar)"));
        foreach (var x in k)
            if (cols.All(c => c.Name != x)) throw new InvalidOperationException(L.F($"{name}: anahtar kolon '{x}' iki tarafta da karşılaştırılabilir değil."));
        return new() { Source = source, Target = target, KeyColumns = k, Columns = cols, Where = string.IsNullOrWhiteSpace(where) ? null : where.Trim(), Notes = notes };
    }

    /// <summary>İki tarafı da anahtar sırasıyla akıtır; yalnızca farklı satırlar bellekte tutulur.</summary>
    public static async Task<TableDataDiff> CompareAsync(DbConnector source, DbConnector target, DataTableSpec spec,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var engine = source.Engine;
        var keyIdx = spec.KeyColumns.Select(k => spec.Columns.FindIndex(c => c.Name == k)).ToArray();
        var src = spec.Source.Columns.ToDictionary(c => c.Name);
        var integer = spec.KeyColumns.Select(k => IsInteger(src[k].Type) && IsInteger(spec.Target.Columns.First(c => c.Name == k).Type)).ToArray();
        var loose = spec.Columns.Select(c => engine == DbEngine.PostgreSql && c.Type.StartsWith("numeric")).ToArray();
        var cmp = new KeyComparer(keyIdx, integer, engine);
        var result = new TableDataDiff { Spec = spec };

        await using var a = await RowStream.OpenAsync(source, BuildSelect(engine, spec, spec.Source, integer), spec, cmp, L.T("Kaynak"), ct);
        await using var b = await RowStream.OpenAsync(target, BuildSelect(engine, spec, spec.Target, integer), spec, cmp, L.T("Hedef"), ct);
        var next = await Task.WhenAll(a.NextAsync(ct), b.NextAsync(ct));
        var (s, t) = (next[0], next[1]);
        long n = 0;
        while (s != null || t != null)
        {
            if (++n % 5000 == 0) { progress?.Report(n); ct.ThrowIfCancellationRequested(); }
            var order = s == null ? 1 : t == null ? -1 : cmp.Compare(s, t);
            if (order < 0)
            {
                result.Rows.Add(new() { State = DiffState.OnlyInSource, Source = s, Selected = true });
                s = await a.NextAsync(ct);
            }
            else if (order > 0)
            {
                result.Rows.Add(new() { State = DiffState.OnlyInTarget, Target = t }); // silme: seçili gelmez
                t = await b.NextAsync(ct);
            }
            else
            {
                var same = true;
                for (var i = 0; i < s!.Length && same; i++) same = Same(s[i], t![i], loose[i]);
                if (same) result.SameCount++;
                else result.Rows.Add(new() { State = DiffState.Different, Source = s, Target = t, Selected = true });
                s = await a.NextAsync(ct);
                t = await b.NextAsync(ct);
            }
        }
        progress?.Report(n);
        return result;
    }

    internal static bool Same(string? a, string? b, bool numeric) =>
        a == b || numeric && a != null && b != null && TrimScale(a) == TrimScale(b);

    static string TrimScale(string s) => s.Contains('.') ? s.TrimEnd('0').TrimEnd('.') : s;

    static bool IsInteger(string type) => type is "smallint" or "integer" or "bigint" or "int" or "tinyint";

    static string BuildSelect(DbEngine engine, DataTableSpec spec, TableDef side, bool[] integerKeys)
    {
        var d = SqlDialect.For(engine);
        var types = side.Columns.ToDictionary(c => c.Name, c => c.Type);
        // 't.' şart: PostgreSQL yalın adı, metne çevrilmiş çıktı kolonu sayar ve sayıları metin gibi sıralar.
        // Sıralama iki sunucunun collation'ından bağımsız, C# tarafıyla birebir aynı olmalı.
        string Order(string k, int i) => integerKeys[i] ? $"t.{d.Quote(k)}"
            : engine == DbEngine.PostgreSql ? $"t.{d.Quote(k)}::text COLLATE \"C\"" : $"{MsText($"t.{d.Quote(k)}", types[k])} COLLATE Latin1_General_BIN2";
        var cols = spec.Columns.Select(c => engine == DbEngine.PostgreSql ? $"{d.Quote(c.Name)}::text" : MsText(d.Quote(c.Name), types[c.Name]));
        return $"SELECT {string.Join(", ", cols)} FROM {d.Name(side)} t"
               + (spec.Where is { } w ? $" WHERE (\n{w}\n)" : "")
               + $" ORDER BY {string.Join(", ", spec.KeyColumns.Select(Order))}";
    }

    /// <summary>Değeri kayıpsız metne çevirir; geri dönüşü <see cref="DataScriptBuilder"/> aynı stille yapar.</summary>
    static string MsText(string col, string type)
    {
        var b = type.Split('(')[0];
        // nvarchar(4000) en fazla 4000 karakter taşır; daha uzunu olabilecek her tip max ile okunur, yoksa sessizce kırpılır.
        var length = type.Contains('(') && int.TryParse(type.Split('(')[1].TrimEnd(')'), out var n) ? n : int.MaxValue;
        var wide = b switch
        {
            "nvarchar" or "nchar" or "varchar" or "char" => length > 4000,
            "binary" or "varbinary" => length > 1900,
            _ => b is "text" or "ntext" or "xml" or "hierarchyid" || b.StartsWith('['),
        };
        return $"CONVERT(nvarchar({(wide ? "max" : "4000")}), {col}{MsStyle(b)})";
    }

    internal static string MsStyle(string baseType) => baseType switch
    {
        "date" or "time" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" => ", 121",
        "float" or "real" => ", 3",
        "money" or "smallmoney" => ", 2",
        "binary" or "varbinary" => ", 1",
        _ => "",
    };

    sealed class KeyComparer(int[] idx, bool[] integer, DbEngine engine)
    {
        public int Compare(string?[] a, string?[] b)
        {
            for (var i = 0; i < idx.Length; i++)
            {
                var (x, y) = (a[idx[i]]!, b[idx[i]]!);
                var c = integer[i] ? long.Parse(x).CompareTo(long.Parse(y))
                    : engine == DbEngine.PostgreSql ? CodePoint(x, y) : string.CompareOrdinal(x, y);
                if (c != 0) return c;
            }
            return 0;
        }

        public void RequireKey(string?[] row, string side)
        {
            foreach (var i in idx)
                if (row[i] == null) throw new InvalidOperationException(L.F($"{side}: eşleştirme anahtarında NULL değer var. Başka bir anahtar seç ya da WHERE ile dışarıda bırak."));
        }

        /// <summary>UTF-8 bayt sırası = kod noktası sırası; UTF-16'dan yalnızca surrogate çiftlerinde ayrılır.</summary>
        static int CodePoint(string x, string y)
        {
            var n = Math.Min(x.Length, y.Length);
            for (var i = 0; i < n; i++)
            {
                if (x[i] == y[i]) continue;
                var (sx, sy) = (char.IsSurrogate(x[i]), char.IsSurrogate(y[i]));
                return sx == sy ? x[i].CompareTo(y[i]) : sx ? 1 : -1;
            }
            return x.Length.CompareTo(y.Length);
        }
    }

    sealed class RowStream : IAsyncDisposable
    {
        readonly DbConnection _c;
        readonly DbTransaction _tx;
        readonly DbDataReader _r;
        readonly DbCommand _cmd;
        readonly KeyComparer _cmp;
        readonly string _side;
        readonly DataTableSpec _spec;
        string?[]? _prev;

        RowStream(DbConnection c, DbTransaction tx, DbCommand cmd, DbDataReader r, DataTableSpec spec, KeyComparer cmp, string side) =>
            (_c, _tx, _cmd, _r, _spec, _cmp, _side) = (c, tx, cmd, r, spec, cmp, side);

        public static async Task<RowStream> OpenAsync(DbConnector k, string sql, DataTableSpec spec, KeyComparer cmp, string side, CancellationToken ct)
        {
            var c = await k.OpenAsync(ct);
            try
            {
                var tx = await c.BeginTransactionAsync(ct);
                // Okuma işlemi asla commit edilmez; PG'de ayrıca salt okunurdur.
                if (k.Engine == DbEngine.PostgreSql) await DbConnector.ExecAsync(c, tx, "SET TRANSACTION READ ONLY", ct);
                var cmd = c.CreateCommand();
                cmd.CommandText = sql;
                cmd.Transaction = tx;
                cmd.CommandTimeout = 0;
                return new(c, tx, cmd, await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct), spec, cmp, side);
            }
            catch { await c.DisposeAsync(); throw; }
        }

        public async Task<string?[]?> NextAsync(CancellationToken ct)
        {
            if (!await _r.ReadAsync(ct)) return null;
            var row = new string?[_r.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = await _r.IsDBNullAsync(i, ct) ? null : _r.GetString(i);
            _cmp.RequireKey(row, _side);
            if (_prev != null)
            {
                var c = _cmp.Compare(_prev, row);
                if (c == 0) throw new InvalidOperationException(L.F($"{_side}: {_spec.Key} tablosunda seçilen anahtar benzersiz değil ({string.Join(", ", _spec.KeyColumns)})."));
                if (c > 0) throw new InvalidOperationException(L.F($"{_side}: {_spec.Key} satırları beklenen sırada gelmedi; bu anahtarla güvenli karşılaştırma yapılamıyor."));
            }
            return _prev = row;
        }

        public async ValueTask DisposeAsync()
        {
            _cmd.Cancel(); // yarıda bırakılan büyük sorgunun kalanını çekmeyelim
            try { await _r.DisposeAsync(); } catch (DbException) { }
            await _cmd.DisposeAsync();
            try { await _tx.DisposeAsync(); } catch (Exception e) when (e is DbException or InvalidOperationException) { }
            await _c.DisposeAsync();
        }
    }
}
