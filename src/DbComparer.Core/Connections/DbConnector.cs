using System.Data.Common;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

namespace DbComparer.Core.Connections;

/// <summary>Açılmaya hazır bağlantı bilgisi. Parola yalnızca bellekte tutulur.</summary>
public sealed partial class DbConnector(DbEngine engine, string connectionString)
{
    public DbEngine Engine => engine;
    /// <summary>Dolu ise sunucu yoktur; yalnızca şema okunabilir.</summary>
    public string? SnapshotFile { get; private init; }
    /// <summary>Oracle: oturumun CURRENT_SCHEMA'sı; boşsa kullanıcının kendi şeması.</summary>
    public string? Schema { get; init; }

    /// <param name="folder">Workspace'in klasörü; anlık görüntü yolu buna göre görelidir.</param>
    public static DbConnector From(DbEngine engine, EnvironmentConfig env, string? password, string? folder = null)
    {
        if (env.SnapshotFile is { } snap) return new(engine, "") { SnapshotFile = folder == null ? snap : Path.GetFullPath(snap, folder) };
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
        if (engine == DbEngine.MySql)
        {
            var m = new MySqlConnectionStringBuilder
            {
                Server = env.Host, Port = (uint)(env.Port ?? 3306), Database = env.Database, UserID = env.User, Password = password ?? "",
                Pooling = false, DefaultCommandTimeout = 0, ConnectionTimeout = 15, ApplicationName = "DbComparer", AllowUserVariables = true, TreatTinyAsBoolean = false,
                SslMode = !env.Encrypt ? MySqlSslMode.Preferred : env.TrustServerCertificate ? MySqlSslMode.Required : MySqlSslMode.VerifyFull,
                AllowPublicKeyRetrieval = env.TrustServerCertificate,
            };
            return new(engine, m.ConnectionString);
        }
        if (engine == DbEngine.Oracle)
        {
            var listener = env.Port ?? (env.Encrypt ? 2484 : 1521);
            var o = new OracleConnectionStringBuilder
            {
                DataSource = $"(DESCRIPTION=(ADDRESS=(PROTOCOL={(env.Encrypt ? "TCPS" : "TCP")})(HOST={env.Host})(PORT={listener}))(CONNECT_DATA=(SERVICE_NAME={env.Database}))"
                    + (env.Encrypt ? $"(SECURITY=(SSL_SERVER_DN_MATCH={(env.TrustServerCertificate ? "NO" : "YES")}))" : "") + ")",
                UserID = env.User, Password = password ?? "", Pooling = false, ConnectionTimeout = 15,
            };
            return new(engine, o.ConnectionString) { Schema = env.Schema };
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
    public DbConnector WithDatabase(string database) => new(engine, engine switch
    {
        DbEngine.PostgreSql => new NpgsqlConnectionStringBuilder(connectionString) { Database = database }.ConnectionString,
        DbEngine.SqlServer => new SqlConnectionStringBuilder(connectionString) { InitialCatalog = database }.ConnectionString,
        DbEngine.MySql => new MySqlConnectionStringBuilder(connectionString) { Database = database }.ConnectionString,
        _ => throw new NotSupportedException(),
    });

    /// <summary>
    /// Metin kaçışı ve saat dilimi bilinen değerde olsun; '0000-00-00' gibi eski tarihler ve 0 kimlikler olduğu gibi taşınsın.
    /// </summary>
    public const string MySqlSession = "SET NAMES utf8mb4; SET time_zone='+00:00', net_write_timeout=3600, "
        + "sql_mode=CONCAT_WS(',', REPLACE(REPLACE(REPLACE(REPLACE(@@sql_mode,'NO_BACKSLASH_ESCAPES',''),'ANSI_QUOTES',''),'NO_ZERO_IN_DATE',''),'NO_ZERO_DATE',''), 'STRICT_TRANS_TABLES,NO_AUTO_VALUE_ON_ZERO')";

    public static readonly string[] OracleSession =
    [
        "ALTER SESSION SET NLS_LANGUAGE='AMERICAN' NLS_TERRITORY='AMERICA' NLS_NUMERIC_CHARACTERS='.,' NLS_SORT='BINARY' NLS_COMP='BINARY' NLS_DATE_FORMAT='SYYYY-MM-DD HH24:MI:SS'",
        "ALTER SESSION SET TIME_ZONE='+00:00'",
        "ALTER SESSION SET DDL_LOCK_TIMEOUT=15",
    ];

    public async Task<DbConnection> OpenAsync(CancellationToken ct = default)
    {
        if (SnapshotFile != null) throw new InvalidOperationException(L.T("Bu ortam bir anlık görüntü; yalnızca şeması karşılaştırılabilir."));
        DbConnection c = engine switch
        {
            DbEngine.PostgreSql => new NpgsqlConnection(connectionString),
            DbEngine.SqlServer => new SqlConnection(connectionString),
            DbEngine.MySql => new MySqlConnection(connectionString),
            _ => new OracleConnection(connectionString),
        };
        try
        {
            await c.OpenAsync(ct);
            if (engine == DbEngine.Oracle)
            {
                foreach (var x in OracleSession) await ExecAsync(c, null, x, ct);
                // Tırnaksız yazılan ad Oracle'da büyük harfe çevrilir; kullanıcı da öyle yazmaya alışıktır.
                if (!string.IsNullOrWhiteSpace(Schema)) await ExecAsync(c, null, $"ALTER SESSION SET CURRENT_SCHEMA = {(PlainName().IsMatch(Schema) ? Schema : SqlDialect.Oracle.Quote(Schema.Trim('"')))}", ct);
                return c;
            }
            // Metin gösterimleri ve tanımlar iki ortamda da aynı oturum ayarıyla üretilsin.
            await ExecAsync(c, null, engine == DbEngine.MySql ? MySqlSession : engine == DbEngine.PostgreSql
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
        if (c is not OracleConnection) cmd.Transaction = tx; // Oracle'da işlem bağlantıya aittir
        cmd.CommandTimeout = 0;
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z][\w$#]*$")]
    private static partial System.Text.RegularExpressions.Regex PlainName();

    [System.Text.RegularExpressions.GeneratedRegex(@"\bBEGIN\s+ATOMIC\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex AtomicBody();

    public static async Task QueryAsync(DbConnection c, string sql, Action<Row> onRow, CancellationToken ct = default)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 0;
        var sqlStart = DateTime.UtcNow;
        if (cmd is OracleCommand o) o.InitialLONGFetchSize = -1; // varsayılan değer ve view metinleri LONG kolondadır
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var sqlLog = System.Diagnostics.Stopwatch.StartNew();
        var row = new Row(r);
        while (await r.ReadAsync(ct)) onRow(row);
        if (Environment.GetEnvironmentVariable("DBCT_SQL_LOG") is { } lf) lock (typeof(Row)) File.AppendAllText(lf, $"{(DateTime.UtcNow - sqlStart).TotalMilliseconds:0} {sqlLog.ElapsedMilliseconds} {string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))[..Math.Min(90, string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Length)]}\n");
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
