using DbComparer.Core.Schema;

namespace DbComparer.Core.Connections;

/// <summary>Bir ortam hakkında bağlanır bağlanmaz bilinmesi yararlı olanlar. Yalnızca katalog okunur.</summary>
public sealed record DbInfo
{
    public required DbEngine Engine { get; init; }
    public required string Version { get; init; }
    public required string Product { get; init; }
    public required string Edition { get; init; }
    public required long SizeBytes { get; init; }
    public required int Tables { get; init; }
    public required string Collation { get; init; }
    public required string User { get; init; }
    public required bool CanChangeSchema { get; init; }
    public required bool CanCreateDatabase { get; init; }
    public required bool ReadOnly { get; init; }
    public required bool HasEfHistory { get; init; }
    public IReadOnlyList<Migrations.MigrationTool> MigrationTools { get; init; } = [];

    public int Major => int.TryParse(Version.Split('.')[0], out var n) ? n : 0;
    /// <summary>Azure SQL sürüm numarası sabit 12'dir; ürün sürümüyle karşılaştırılamaz.</summary>
    public bool IsAzure => Product.StartsWith("Azure", StringComparison.Ordinal);
    public string Size => SizeBytes >= 1L << 30 ? (SizeBytes / (double)(1L << 30)).ToString("0.#", L.Culture) + " GB" : (SizeBytes / (double)(1L << 20)).ToString("0.#", L.Culture) + " MB";
    public string Short => L.F($"{Product} · {Tables} tablo · {Size}");

    List<string> Tools => [.. HasEfHistory ? ["EF Core"] : Array.Empty<string>(), .. MigrationTools.Select(t => t.ToString())];

    public string Details
    {
        get
        {
            var l = new List<string>
            {
                $"{Product} ({(Product.EndsWith(Version, StringComparison.Ordinal) ? Edition : $"{Version}, {Edition}")})",
                L.F($"Boyut: {Size} · {Tables} tablo"),
                $"Collation: {Collation}",
                L.F($"Kullanıcı: {User}"),
                CanChangeSchema ? L.T("Şemayı değiştirebilir") : L.T("Şemayı değiştiremez; yalnızca karşılaştırma için uygun olabilir"),
                CanCreateDatabase ? L.T("Geçici veritabanı açabilir (elle değişiklik denetimi için)") : L.T("Geçici veritabanı açamaz (elle değişiklik denetimi bu sunucuda çalışmaz)"),
                Tools.Count > 0 ? L.F($"Migration geçmişi: {string.Join(", ", Tools)}") : L.T("Migration geçmişi yok (EF Core, Flyway, Liquibase)"),
            };
            l.AddRange(Warnings.Select(w => "⚠ " + w));
            return string.Join("\n", l);
        }
    }

    public IEnumerable<string> Warnings
    {
        get
        {
            if (ReadOnly) yield return L.T("Veritabanı salt okunur (replika olabilir); hedef olarak kullanılamaz");
            if (Engine switch { DbEngine.PostgreSql => Major < 12, DbEngine.SqlServer => !IsAzure && Major < 13, DbEngine.Oracle => Major < 12, _ => Major < (Product.StartsWith("MariaDB", StringComparison.Ordinal) ? 10 : 8) }) yield return L.T("Bu sürüm desteklenen en düşük sürümden eski (PostgreSQL 12, SQL Server 2016 SP1, MySQL 8.0, MariaDB 10.5, Oracle 12.2)");
        }
    }
}

public static class DbDiscovery
{
    const string Pg = """
        SELECT current_setting('server_version'), split_part(version(), ' on ', 1),
          pg_database_size(current_database())::text,
          (SELECT count(*) FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r','p') AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%')::text,
          d.datcollate || ', ' || pg_encoding_to_char(d.encoding), current_user::text,
          CASE WHEN has_database_privilege(d.datname, 'CREATE') OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace n
            WHERE n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%' AND has_schema_privilege(n.oid, 'CREATE')) THEN '1' ELSE '0' END,
          (SELECT CASE WHEN rolsuper OR rolcreatedb THEN '1' ELSE '0' END FROM pg_catalog.pg_roles WHERE rolname = current_user),
          CASE WHEN pg_is_in_recovery() OR current_setting('default_transaction_read_only') = 'on' THEN '1' ELSE '0' END,
          CASE WHEN EXISTS (SELECT 1 FROM pg_catalog.pg_class WHERE relkind = 'r' AND lower(relname) IN ('__efmigrationshistory','__ef_migrations_history')) THEN '1' ELSE '0' END
        FROM pg_catalog.pg_database d WHERE d.datname = current_database()
        """;

    const string Ms = """
        SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)), CAST(SERVERPROPERTY('EngineEdition') AS nvarchar(10)),
          CAST((SELECT SUM(CAST(size AS bigint)) * 8192 FROM sys.database_files) AS nvarchar(30)),
          CAST((SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0) AS nvarchar(20)),
          CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128)), CAST(USER_NAME() AS nvarchar(128)),
          CAST(ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE'), 0) AS nvarchar(1)),
          CAST(ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'CREATE ANY DATABASE'), 0) AS nvarchar(1)),
          CASE WHEN CAST(DATABASEPROPERTYEX(DB_NAME(), 'Updateability') AS nvarchar(20)) = N'READ_ONLY' THEN N'1' ELSE N'0' END,
          CASE WHEN EXISTS (SELECT 1 FROM sys.tables WHERE LOWER(name) IN (N'__efmigrationshistory', N'__ef_migrations_history')) THEN N'1' ELSE N'0' END,
          CAST(SERVERPROPERTY('Edition') AS nvarchar(128))
        """;

    // Yetki kontrolü doğrudan verilen haklara bakar; rol üzerinden gelen hak görünmez.
    const string My = """
        SELECT VERSION(), @@version_comment,
          CAST(COALESCE((SELECT SUM(data_length + index_length) FROM information_schema.tables WHERE table_schema = DATABASE()), 0) AS UNSIGNED),
          (SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_type = 'BASE TABLE'),
          @@collation_database, CURRENT_USER(),
          EXISTS (SELECT 1 FROM information_schema.user_privileges WHERE privilege_type = 'CREATE') OR EXISTS (SELECT 1 FROM information_schema.schema_privileges WHERE privilege_type = 'CREATE' AND DATABASE() LIKE table_schema),
          EXISTS (SELECT 1 FROM information_schema.user_privileges WHERE privilege_type = 'CREATE'),
          @@global.read_only,
          EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = DATABASE() AND LOWER(table_name) IN ('__efmigrationshistory','__ef_migrations_history'))
        """;

    const string Ora = """
        SELECT (SELECT MAX(version) FROM product_component_version WHERE product LIKE 'Oracle%'), (SELECT MAX(TRIM(product)) FROM product_component_version WHERE product LIKE 'Oracle%'),
          TO_CHAR(CASE WHEN x.cs = x.su THEN (SELECT NVL(SUM(bytes), 0) FROM user_segments) ELSE (SELECT NVL(SUM(blocks), 0) * 8192 FROM all_tables WHERE owner = x.cs) END),
          TO_CHAR((SELECT COUNT(*) FROM all_tables t WHERE t.owner = x.cs AND t.nested = 'NO' AND t.secondary = 'N' AND t.dropped = 'NO' AND NOT EXISTS (SELECT 1 FROM all_mviews m WHERE m.owner = t.owner AND m.container_name = t.table_name))),
          (SELECT MAX(value) FROM nls_database_parameters WHERE parameter = 'NLS_CHARACTERSET'), x.su || CASE WHEN x.cs <> x.su THEN ' → ' || x.cs END,
          CASE WHEN EXISTS (SELECT 1 FROM session_privs WHERE privilege = CASE WHEN x.cs = x.su THEN 'CREATE TABLE' ELSE 'CREATE ANY TABLE' END) THEN '1' ELSE '0' END,
          '0', CASE WHEN SYS_CONTEXT('USERENV', 'DATABASE_ROLE') = 'PRIMARY' THEN '0' ELSE '1' END,
          CASE WHEN EXISTS (SELECT 1 FROM all_tables WHERE owner = x.cs AND LOWER(table_name) IN ('__efmigrationshistory', '__ef_migrations_history')) THEN '1' ELSE '0' END
        FROM (SELECT SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') cs, SYS_CONTEXT('USERENV', 'SESSION_USER') su FROM dual) x
        """;

    public static async Task<DbInfo> ReadAsync(DbConnector k, CancellationToken ct = default)
    {
        await using var c = await k.OpenAsync(ct);
        var (pg, my, ora) = (k.Engine == DbEngine.PostgreSql, k.Engine == DbEngine.MySql, k.Engine == DbEngine.Oracle);
        var v = new string[11];
        await DbConnector.QueryAsync(c, pg ? Pg : my ? My : ora ? Ora : Ms, r => { for (var i = 0; i < (pg || my || ora ? 10 : 11); i++) v[i] = r.Str(i); }, ct);
        // "18.1 (Debian …)" → "18.1"
        var version = v[0].Split(' ')[0];
        if (my) version = version.Split('-')[0]; // "10.11.6-MariaDB-ubu2204"
        return new()
        {
            Engine = k.Engine, Version = version, SizeBytes = long.Parse(v[2]), Tables = int.Parse(v[3]), Collation = v[4], User = v[5],
            // Fork'lar (EDB vb.) kendi adını version() içinde söyler.
            Product = pg ? $"PostgreSQL {version}" : my ? $"{(v[0].Contains("MariaDB", StringComparison.OrdinalIgnoreCase) ? "MariaDB" : "MySQL")} {version}" : ora ? "Oracle " + (System.Text.RegularExpressions.Regex.Match(v[1], @"\b\d+(?:c|g|ai)\b") is { Success: true } m ? m.Value : version.Split('.')[0]) : MsProduct(v[1], version),
            Edition = pg || my || ora ? v[1] : v[10],
            CanChangeSchema = v[6] == "1", CanCreateDatabase = v[7] == "1", ReadOnly = v[8] == "1", HasEfHistory = v[9] == "1",
            MigrationTools = await Migrations.MigrationHistories.DetectAsync(c, k.Engine, ct),
        };
    }

    static string MsProduct(string engineEdition, string version) => engineEdition switch
    {
        "5" => "Azure SQL Database",
        "8" => "Azure SQL Managed Instance",
        _ => version.Split('.')[0] switch
        {
            "17" => "SQL Server 2025", "16" => "SQL Server 2022", "15" => "SQL Server 2019", "14" => "SQL Server 2017",
            "13" => "SQL Server 2016", "12" => "SQL Server 2014", "11" => "SQL Server 2012", _ => $"SQL Server {version}",
        },
    };
}
