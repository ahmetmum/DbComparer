using DbComparer.Core.Connections;
using DbComparer.Core.Schema;

namespace DbComparer.Tests;

/// <summary>Sunucusu açık olan motorlar için koşar; run-tests.ps1 bağlantı değişkenlerini ayarlar.</summary>
public sealed class DbTheoryAttribute : TheoryAttribute
{
    public DbTheoryAttribute()
    {
        if (!Engines.Available.Any()) Skip = "tests/run-tests.ps1 ile çalıştır";
    }
}

public sealed class Engines : TheoryData<DbEngine>
{
    public static IEnumerable<DbEngine> Available => Enum.GetValues<DbEngine>().Where(e => TestDb.Server(e) != null);
    public Engines() { foreach (var e in Available) Add(e); }
}

public sealed class TestDb : IAsyncDisposable
{
    public required DbConnector K { get; init; }
    public required DbConnector Admin { get; init; }
    public required string Name { get; init; }

    public static string? Server(DbEngine e) => Environment.GetEnvironmentVariable(e switch { DbEngine.PostgreSql => "DBCOMPARER_TEST_PG", DbEngine.SqlServer => "DBCOMPARER_TEST_MSSQL", _ => "DBCOMPARER_TEST_MYSQL" });

    public static async Task<TestDb> CreateAsync(DbEngine e, string sql)
    {
        var name = "dbct_" + Guid.NewGuid().ToString("N")[..12];
        string With(string db) => Server(e)! + (e == DbEngine.SqlServer ? ";Initial Catalog=" : ";Database=") + db;
        var admin = new DbConnector(e, With(e switch { DbEngine.PostgreSql => "postgres", DbEngine.SqlServer => "master", _ => "mysql" }));
        await using (var c = await admin.OpenAsync())
            await DbConnector.ExecAsync(c, null, $"CREATE DATABASE {name}");
        var db = new TestDb { Name = name, Admin = admin, K = new(e, With(name)) };
        await db.RunAsync(sql);
        return db;
    }

    /// <summary>MSSQL için "GO" satırlarından böler.</summary>
    public async Task RunAsync(string sql)
    {
        await using var c = await K.OpenAsync();
        if (K.Engine == DbEngine.PostgreSql) await DbConnector.ExecAsync(c, null, "RESET search_path");
        foreach (var b in K.Engine != DbEngine.SqlServer ? [sql] : sql.ReplaceLineEndings("\n").Split("\nGO\n"))
            if (b.Trim() != "") await DbConnector.ExecAsync(c, null, b);
    }

    public async Task<string?> ScalarAsync(string sql)
    {
        string? r = null;
        await using var c = await K.OpenAsync();
        await DbConnector.QueryAsync(c, sql, x => r = x.StrN(0));
        return r;
    }

    /// <summary>Şema adı öneki; MySQL'de şema yoktur.</summary>
    public static string Prefix(DbEngine e) => e switch { DbEngine.PostgreSql => "public.", DbEngine.SqlServer => "dbo.", _ => "" };

    public Task<DbSchema> SchemaAsync() => SchemaReader.ReadAsync(K);

    /// <summary>Roller sunucu geneline aittir ve paralel testlerde değişebilir; eşitlik karşılaştırmasına girmez.</summary>
    public async Task<string> SchemaJsonAsync()
    {
        var s = await SchemaAsync();
        s.Principals = [];
        s.Objects.RemoveAll(o => o.Key.Kind == ObjectKind.Role);
        return s.ToJson();
    }

    public async ValueTask DisposeAsync()
    {
        await using var c = await Admin.OpenAsync();
        await DbConnector.ExecAsync(c, null, K.Engine == DbEngine.PostgreSql ? $"DROP DATABASE {Name} WITH (FORCE)"
            : K.Engine == DbEngine.MySql ? $"DROP DATABASE {Name}" : $"ALTER DATABASE {Name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Name}");
    }
}
