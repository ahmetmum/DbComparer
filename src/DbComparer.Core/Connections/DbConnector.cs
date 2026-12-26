using System.Data.Common;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace DbComparer.Core.Connections;

/// <summary>Açılmaya hazır bağlantı bilgisi. Parola yalnızca bellekte tutulur.</summary>
public sealed partial class DbConnector(DbEngine engine, string connectionString)
{
    public DbEngine Engine => engine;

    public static DbConnector From(DbEngine engine, EnvironmentConfig env, string? password)
    {
        if (engine == DbEngine.PostgreSql)
        {
            var b = new NpgsqlConnectionStringBuilder
            {
                Host = env.Host, Database = env.Database, Username = env.User, Password = password,
                Port = env.Port ?? 5432, Pooling = false, CommandTimeout = 0, Timeout = 15,
                ApplicationName = "DbComparer", IncludeErrorDetail = true,
                SslMode = !env.Encrypt ? SslMode.Prefer
                    : env.TrustServerCertificate ? SslMode.Require : SslMode.VerifyFull,
            };
            return new(engine, b.ConnectionString);
        }
        var s = new SqlConnectionStringBuilder
        {
            DataSource = env.Port is { } port ? $"{env.Host},{port}" : env.Host,
            InitialCatalog = env.Database, Pooling = false, ConnectTimeout = 15, ApplicationName = "DbComparer",
            Encrypt = env.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = env.TrustServerCertificate,
        };
        if (env.UseWindowsAuth) s.IntegratedSecurity = true;
        else { s.UserID = env.User; s.Password = password ?? ""; }
        return new(engine, s.ConnectionString);
    }

    /// <summary>Aynı sunucu ve kimlikle başka bir veritabanı.</summary>
    public DbConnector WithDatabase(string database) => new(engine, engine == DbEngine.PostgreSql
        ? new NpgsqlConnectionStringBuilder(connectionString) { Database = database }.ConnectionString
        : new SqlConnectionStringBuilder(connectionString) { InitialCatalog = database }.ConnectionString);

    public async Task<DbConnection> OpenAsync(CancellationToken ct = default)
    {
        DbConnection c = engine == DbEngine.PostgreSql
            ? new NpgsqlConnection(connectionString)
            : new SqlConnection(connectionString);
        try
        {
            await c.OpenAsync(ct);
            // Metin gösterimleri ve tanımlar iki ortamda da aynı oturum ayarıyla üretilsin.
            await ExecAsync(c, null, engine == DbEngine.PostgreSql
                ? "SET search_path = ''; SET TimeZone = 'UTC'; SET DateStyle = 'ISO, YMD'; SET IntervalStyle = 'postgres'; SET extra_float_digits = 1; SET standard_conforming_strings = on; SET bytea_output = 'hex'"
                : "SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF; SET NOCOUNT OFF", ct);
            return c;
        }
        catch { await c.DisposeAsync(); throw; }
    }

    public static async Task<int> ExecAsync(DbConnection c, DbTransaction? tx, string sql, CancellationToken ct = default)
    {
        // Npgsql komutu ';' üzerinden böler ama BEGIN ATOMIC gövdesini tanımaz; bölünmesin diye sunucuda çalıştırırız.
        if (c is NpgsqlConnection && AtomicBody().IsMatch(sql))
            sql = $"DO $dbcomparer$ BEGIN EXECUTE {SqlDialect.Postgres.Literal(sql)}; END $dbcomparer$";
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        cmd.CommandTimeout = 0;
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\bBEGIN\s+ATOMIC\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex AtomicBody();

    public static async Task QueryAsync(DbConnection c, string sql, Action<Row> onRow, CancellationToken ct = default)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 0;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var row = new Row(r);
        while (await r.ReadAsync(ct)) onRow(row);
    }
}

public readonly struct Row(DbDataReader r)
{
    public string Str(int i) => r.IsDBNull(i) ? "" : r.GetValue(i) switch
    {
        string s => s,
        var v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "",
    };
    public string? StrN(int i) => r.IsDBNull(i) ? null : Str(i);
    public long Long(int i) => r.IsDBNull(i) ? 0 : Convert.ToInt64(r.GetValue(i));
    public int Int(int i) => (int)Long(i);
    public bool Bool(int i) => !r.IsDBNull(i) && Convert.ToBoolean(r.GetValue(i));
    public string[] Arr(int i) => r.IsDBNull(i) ? [] : (string[])r.GetValue(i);
}
