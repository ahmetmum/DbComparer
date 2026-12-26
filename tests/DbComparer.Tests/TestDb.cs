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

    public static string? Server(DbEngine e) => Environment.GetEnvironmentVariable(e switch { DbEngine.PostgreSql => "DBCOMPARER_TEST_PG", DbEngine.SqlServer => "DBCOMPARER_TEST_MSSQL", DbEngine.Oracle => "DBCOMPARER_TEST_ORACLE", _ => "DBCOMPARER_TEST_MYSQL" });

    public static async Task<TestDb> CreateAsync(DbEngine e, string sql)
    {
        var name = "dbct_" + Guid.NewGuid().ToString("N")[..12];
        if (e == DbEngine.Oracle) return await CreateOracleAsync(name.ToUpperInvariant(), sql);
        string With(string db) => Server(e)! + (e == DbEngine.SqlServer ? ";Initial Catalog=" : ";Database=") + db;
        var admin = new DbConnector(e, With(e switch { DbEngine.PostgreSql => "postgres", DbEngine.SqlServer => "master", _ => "mysql" }));
        await using (var c = await admin.OpenAsync())
            await DbConnector.ExecAsync(c, null, $"CREATE DATABASE {name}");
        var db = new TestDb { Name = name, Admin = admin, K = new(e, With(name)) };
        await db.RunAsync(sql);
        return db;
    }

    /// <summary>Oracle'da her test veritabanı ayrı bir kullanıcıdır.</summary>
    static async Task<TestDb> CreateOracleAsync(string name, string sql)
    {
        var admin = new DbConnector(DbEngine.Oracle, Server(DbEngine.Oracle)!);
        await using (var c = await admin.OpenAsync())
        {
            await DbConnector.ExecAsync(c, null, $"CREATE USER {name} IDENTIFIED BY \"x\" QUOTA UNLIMITED ON USERS DEFAULT TABLESPACE USERS");
            await DbConnector.ExecAsync(c, null, $"GRANT CREATE SESSION, CREATE TABLE, CREATE VIEW, CREATE SEQUENCE, CREATE PROCEDURE, CREATE TRIGGER, CREATE TYPE, CREATE MATERIALIZED VIEW TO {name}");
        }
        var cs = new Oracle.ManagedDataAccess.Client.OracleConnectionStringBuilder(Server(DbEngine.Oracle)!) { UserID = name, Password = "x" }.ConnectionString;
        var db = new TestDb { Name = name, Admin = admin, K = new(DbEngine.Oracle, cs) };
        await db.RunAsync(sql);
        return db;
    }

    /// <summary>23ai öncesi Oracle çok satırlı VALUES tanımaz.</summary>
    static IEnumerable<string> SingleRows(string sql)
    {
        var at = sql.IndexOf("VALUES", StringComparison.Ordinal);
        if (!sql.TrimStart().StartsWith("INSERT INTO") || at < 0) { yield return sql; yield break; }
        var (head, depth, quoted, start) = (sql[..(at + 6)], 0, false, at + 6);
        for (var i = at + 6; i < sql.Length; i++)
        {
            if (sql[i] == '\'') quoted = !quoted;
            else if (quoted) continue;
            else if (sql[i] == '(' && depth++ == 0) start = i;
            else if (sql[i] == ')' && --depth == 0) yield return $"{head} {sql[start..(i + 1)]}";
        }
    }

    /// <summary>Tırnaksız adlar Oracle'da büyük harfe çevrilir.</summary>
    public static string Id(DbEngine e, string name) => e == DbEngine.Oracle ? name.ToUpperInvariant() : name;

    /// <summary>MSSQL için "GO" satırlarından böler.</summary>
    public async Task RunAsync(string sql)
    {
        await using var c = await K.OpenAsync();
        if (K.Engine == DbEngine.PostgreSql) await DbConnector.ExecAsync(c, null, "RESET search_path");
        if (K.Engine == DbEngine.Oracle)
        {
            foreach (var x in Core.Deploy.OracleScript.Split(sql).SelectMany(SingleRows))
                try { await DbConnector.ExecAsync(c, null, x); }
                catch (Exception e) { throw new InvalidOperationException($"{e.Message}\n{x}", e); }
            return;
        }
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
        if (K.Engine == DbEngine.Oracle)
        {
            for (var i = 0; ; i++)
                try { await DbConnector.ExecAsync(c, null, $"DROP USER {Name} CASCADE"); return; }
                catch (Oracle.ManagedDataAccess.Client.OracleException) when (i < 5) { await Task.Delay(500); } // kapanan oturum sunucuda bir an daha görünür
        }
        await DbConnector.ExecAsync(c, null, K.Engine == DbEngine.PostgreSql ? $"DROP DATABASE {Name} WITH (FORCE)"
            : K.Engine == DbEngine.MySql ? $"DROP DATABASE {Name}" : $"ALTER DATABASE {Name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Name}");
    }
}
