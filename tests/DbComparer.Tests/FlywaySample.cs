using DbComparer.Core.Schema;

namespace DbComparer.Tests;

public static class FlywaySample
{
    /// <summary>Flyway'in kendi kurduğu tablo yapısı.</summary>
    public static string FlywayTable(DbEngine e) => e switch
    {
        DbEngine.PostgreSql => "CREATE TABLE public.flyway_schema_history (installed_rank int PRIMARY KEY, version varchar(50), description varchar(200) NOT NULL, type varchar(20) NOT NULL, script varchar(1000) NOT NULL, checksum int, installed_by varchar(100) NOT NULL, installed_on timestamp NOT NULL DEFAULT now(), execution_time int NOT NULL, success boolean NOT NULL);",
        DbEngine.SqlServer => "CREATE TABLE dbo.flyway_schema_history (installed_rank int NOT NULL PRIMARY KEY, version nvarchar(50), description nvarchar(200), type nvarchar(20) NOT NULL, script nvarchar(1000) NOT NULL, checksum int, installed_by nvarchar(100) NOT NULL, installed_on datetime NOT NULL DEFAULT GETDATE(), execution_time int NOT NULL, success bit NOT NULL);",
        DbEngine.MySql => "CREATE TABLE flyway_schema_history (installed_rank int NOT NULL PRIMARY KEY, version varchar(50), description varchar(200) NOT NULL, type varchar(20) NOT NULL, script varchar(1000) NOT NULL, checksum int, installed_by varchar(100) NOT NULL, installed_on timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP, execution_time int NOT NULL, success bool NOT NULL);",
        _ => "CREATE TABLE \"flyway_schema_history\" (\"installed_rank\" int NOT NULL PRIMARY KEY, \"version\" varchar2(50), \"description\" varchar2(200), \"type\" varchar2(20) NOT NULL, \"script\" varchar2(1000) NOT NULL, \"checksum\" int, \"installed_by\" varchar2(100) NOT NULL, \"installed_on\" timestamp DEFAULT CURRENT_TIMESTAMP NOT NULL, \"execution_time\" int NOT NULL, \"success\" number(1) NOT NULL);",
    };

    public static string FlywayRow(DbEngine e, int rank, string? version, string description, int checksum, bool ok = true)
    {
        string[] cols = ["installed_rank", "version", "description", "type", "script", "checksum", "installed_by", "execution_time", "success"];
        var d = SqlDialect.For(e);
        return $"INSERT INTO {d.Name(e switch { DbEngine.PostgreSql => "public", DbEngine.SqlServer => "dbo", _ => "" }, "flyway_schema_history")} ({string.Join(", ", cols.Select(d.Quote))}) VALUES ({rank}, {(version == null ? "NULL" : $"'{version}'")}, '{description}', 'SQL', 'x.sql', {checksum}, 'app', 5, {(e == DbEngine.PostgreSql ? ok ? "true" : "false" : ok ? "1" : "0")});";
    }
}
