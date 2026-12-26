using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbComparer.Core.Schema;

[JsonConverter(typeof(JsonStringEnumConverter<DbEngine>))]
public enum DbEngine { PostgreSql, SqlServer, MySql, Oracle }

/// <summary>Sıra önemlidir: bağımlılık bilgisi yoksa nesneler bu sırayla oluşturulur, ters sırayla silinir.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ObjectKind>))]
public enum ObjectKind
{
    Role, Schema, Extension, Type, Sequence, Function, Package, Table, View, MaterializedView, Procedure, PackageBody, Trigger, Permission
}

public readonly record struct ObjectKey(ObjectKind Kind, string Schema, string Name)
{
    public override string ToString() => string.IsNullOrEmpty(Schema) ? Name : $"{Schema}.{Name}";
}

public sealed class DbSchema
{
    public DbEngine Engine { get; set; }
    public string ServerVersion { get; set; } = "";
    public List<TableDef> Tables { get; set; } = [];
    public List<ScriptObject> Objects { get; set; } = [];
    /// <summary>Hedefte var olan roller/kullanıcılar; yetki aktarımında uyarı üretmek için.</summary>
    public HashSet<string> Principals { get; set; } = [];
    public List<string> Warnings { get; set; } = [];

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static DbSchema FromJson(string json) => JsonSerializer.Deserialize<DbSchema>(json, Json)!;

    public TableDef? FindTable(string schema, string name) =>
        Tables.FirstOrDefault(t => t.Schema == schema && t.Name == name);
}

public sealed class TableDef
{
    public string Schema { get; set; } = "";
    public string Name { get; set; } = "";
    public List<ColumnDef> Columns { get; set; } = [];
    public List<ConstraintDef> Constraints { get; set; } = [];
    public List<IndexDef> Indexes { get; set; } = [];
    public List<ObjectKey> Dependencies { get; set; } = [];
    /// <summary>PostgreSQL: "RANGE (created_at)" gibi.</summary>
    public string? PartitionBy { get; set; }
    /// <summary>PostgreSQL: "PARTITION OF ana FOR VALUES ..." ifadesinin tamamı.</summary>
    public string? PartitionOf { get; set; }
    /// <summary>Oracle geçici tablosu: "ON COMMIT DELETE ROWS" ya da "ON COMMIT PRESERVE ROWS".</summary>
    public string? Temporary { get; set; }
    /// <summary>Dolu ise tablo gösterilir ama otomatik script üretilmez.</summary>
    public string? UnsupportedReason { get; set; }

    [JsonIgnore] public ObjectKey Key => new(ObjectKind.Table, Schema, Name);
}

public sealed class ColumnDef
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Nullable { get; set; }
    public string? Default { get; set; }
    public string? DefaultName { get; set; }
    public bool DefaultNameIsSystem { get; set; }
    /// <summary>PG: "BY DEFAULT" / "ALWAYS"; MSSQL: "1,1".</summary>
    public string? Identity { get; set; }
    /// <summary>Hesaplanan kolon ifadesi (PG: STORED/VIRTUAL, MSSQL: PERSISTED dahil).</summary>
    public string? Generated { get; set; }
    public string? Collation { get; set; }
    /// <summary>Yalnızca MySQL: MODIFY tanımın tamamını yeniden yazar, açıklama verilmezse silinir.</summary>
    public string? Comment { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<ConstraintKind>))]
public enum ConstraintKind { PrimaryKey, Unique, Check, Exclusion, ForeignKey }

public sealed class ConstraintDef
{
    public string Name { get; set; } = "";
    public bool IsSystemNamed { get; set; }
    public ConstraintKind Kind { get; set; }
    /// <summary>"PRIMARY KEY (id)" gibi, CONSTRAINT adı hariç.</summary>
    public string Definition { get; set; } = "";
    public List<string> Columns { get; set; } = [];
    public string? RefSchema { get; set; }
    public string? RefTable { get; set; }
    public List<string> RefColumns { get; set; } = [];
    public bool Cascades { get; set; }
    public bool Deferrable { get; set; }
    public bool IsDisabled { get; set; }
    public bool IsNotTrusted { get; set; }

    /// <summary>MSSQL'in ürettiği rastgele adlar ortamlar arasında farklıdır; onları tanımlarıyla eşleştiririz.</summary>
    [JsonIgnore] public string MatchKey => IsSystemNamed ? "~" + Definition : Name;
}

public sealed class IndexDef
{
    public string Name { get; set; } = "";
    public string Definition { get; set; } = "";
    public bool IsUnique { get; set; }
    /// <summary>Filtreli/ifadeli index, satır eşleştirme anahtarı olamaz.</summary>
    public bool IsPartial { get; set; }
    public List<string> KeyColumns { get; set; } = [];
    public List<string> AllColumns { get; set; } = [];
}

/// <summary>Tablo dışındaki her nesne: tam CREATE ve DROP ifadesiyle temsil edilir.</summary>
public sealed class ScriptObject
{
    public ObjectKind Kind { get; set; }
    public string Schema { get; set; } = "";
    public string Name { get; set; } = "";
    public string Definition { get; set; } = "";
    public string DropSql { get; set; } = "";
    /// <summary>CREATE OR REPLACE/ALTER ile değiştirilemeyecek imza (dönüş tipi, parametre adları). Değişirse DROP + CREATE gerekir.</summary>
    public string? Signature { get; set; }
    public List<ObjectKey> Dependencies { get; set; } = [];
    /// <summary>Trigger ve yetkinin bağlı olduğu nesne.</summary>
    public ObjectKey? Parent { get; set; }
    public bool IsSchemaBound { get; set; }
    /// <summary>PG sequence: ALTER SEQUENCE ... OWNED BY ...</summary>
    public string? OwnedBySql { get; set; }
    public List<string>? EnumLabels { get; set; }
    /// <summary>Yetkinin verildiği rol/kullanıcı.</summary>
    public string? Principal { get; set; }

    [JsonIgnore] public ObjectKey Key => new(Kind, Schema, Name);
}
