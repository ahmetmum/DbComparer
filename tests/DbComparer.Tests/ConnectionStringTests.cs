using DbComparer.Core.Connections;
using DbComparer.Core.Schema;
using static DbComparer.Core.Schema.DbEngine;

namespace DbComparer.Tests;

public class ConnectionStringTests
{
    static ImportedConnection C(string host, int? port, string? db, string? user, string? pass, bool? win = null, bool enc = false, bool trust = false) => new(host, port, db, user, pass, win, enc, trust);

    public static TheoryData<DbEngine, string, ImportedConnection> Valid => new()
    {
        { PostgreSql, "Host=db1;Port=5433;Database=shop;Username=app;Password='a;b=c'", C("db1", 5433, "shop", "app", "a;b=c") },
        { PostgreSql, "Server=db1:5434;Database=shop;User Id=app;Password=x;SSL Mode=Require;Trust Server Certificate=true", C("db1", 5434, "shop", "app", "x", enc: true, trust: true) },
        { PostgreSql, "Host=::1;Database=shop;SSL Mode=VerifyFull", C("::1", 5432, "shop", null, null, enc: true) },
        { PostgreSql, "Host=[::1]:5433", C("::1", 5433, null, null, null) },
        { PostgreSql, "postgresql://app:p%40ss%3A1@db_1:5433/shop?sslmode=verify-full&application_name=x", C("db_1", 5433, "shop", "app", "p@ss:1", enc: true) },
        { PostgreSql, "postgresql+psycopg2://app@[::1]/shop?sslmode=require", C("::1", 5432, "shop", "app", null, enc: true, trust: true) },
        { SqlServer, @"Server=srv\SQL2022;Database=Shop;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true", C(@"srv\SQL2022", null, "Shop", null, null, true, true, true) },
        { SqlServer, "Data Source=tcp:srv.example.com,1444;Initial Catalog=Shop;User ID=sa;Password=\"x;y\";Encrypt=False", C("srv.example.com", 1444, "Shop", "sa", "x;y", false) },
        { SqlServer, @"""Server=(localdb)\\MSSQLLocalDB;Database=Shop;Integrated Security=SSPI;Encrypt=Strict"",", C(@"(localdb)\MSSQLLocalDB", null, "Shop", null, null, true, true) },
        { SqlServer, "Server=.;Database=Shop;Encrypt=false", C(".", null, "Shop", null, null) },
        { MySql, "Server=db1;Port=3307;Database=shop;Uid=app;Pwd=x;SslMode=Required", C("db1", 3307, "shop", "app", "x", enc: true, trust: true) },
        { MySql, "Server=db1;Database=shop;User=app;Password=x;SslMode=None;AllowPublicKeyRetrieval=True", C("db1", 3306, "shop", "app", "x", trust: true) },
        { MySql, "Server=db1;Database=shop;SslMode=VerifyCA;AllowPublicKeyRetrieval=True", C("db1", 3306, "shop", null, null, enc: true) },
        { MySql, "mariadb://app:x@db1/shop?ssl-mode=VERIFY_IDENTITY", C("db1", 3306, "shop", "app", "x", enc: true) },
        { DbEngine.Oracle, "Data Source=db1:1522/ORCLPDB1;User Id=app;Password=x", C("db1", 1522, "ORCLPDB1", "app", "x") },
        { DbEngine.Oracle, "Data Source=//db1/orcl.example.com:dedicated;User Id=app;Password=x", C("db1", null, "orcl.example.com", "app", "x") },
        { DbEngine.Oracle, "Data Source=\"tcps://db1:2484/svc?ssl_server_dn_match=no\";User Id=app", C("db1", 2484, "svc", "app", null, enc: true, trust: true) },
        { DbEngine.Oracle, "User Id=app;Password=x;Data Source=(DESCRIPTION=(ADDRESS=(PROTOCOL = TCPS)(HOST = db1)(PORT = 2484))(CONNECT_DATA=(SERVER=DEDICATED)(SERVICE_NAME=svc)))", C("db1", 2484, "svc", "app", "x", enc: true) },
    };

    [Theory, MemberData(nameof(Valid))]
    public void Alanlar_okunur(DbEngine e, string text, ImportedConnection expected) => Assert.Equal(expected, ConnectionStringImport.Parse(e, text));

    [Theory]
    [InlineData(PostgreSql, "Server=.;Initial Catalog=x;Integrated Security=true;Password=GIZLI", "SQL Server")]
    [InlineData(PostgreSql, "mysql://app:GIZLI@db1/shop", "MySQL")]
    [InlineData(PostgreSql, "Data Source=(DESCRIPTION=(ADDRESS=(HOST=a)(PORT=1))(CONNECT_DATA=(SERVICE_NAME=s)));User Id=a;Password=GIZLI", "Oracle")]
    [InlineData(SqlServer, "Host=db1;Username=app;Password=GIZLI;Database=x", "PostgreSQL")]
    [InlineData(SqlServer, "Data Source=db1:1521/svc;User Id=a;Password=GIZLI", "Oracle")]
    [InlineData(SqlServer, "Server=db1;Uid=a;Pwd=GIZLI;AllowPublicKeyRetrieval=true", "MySQL")]
    [InlineData(MySql, "Data Source=db1:1521/svc;User Id=a;Password=GIZLI", "Oracle")]
    [InlineData(MySql, @"Server=.\X;Database=d;Trusted_Connection=True;Password=GIZLI", "SQL Server")]
    [InlineData(DbEngine.Oracle, "Host=db1;Username=app;Password=GIZLI;Search Path=x", "PostgreSQL")]
    [InlineData(DbEngine.Oracle, "Server=db1;Database=d;User Id=a;Password=GIZLI;Encrypt=true", "SQL Server")]
    public void Baska_motorun_metni_soylenir(DbEngine e, string text, string other)
    {
        var m = Assert.Throws<FormatException>(() => ConnectionStringImport.Parse(e, text)).Message;
        Assert.StartsWith("Bu metin", m);
        Assert.Contains(other, m[..m.IndexOf(';')]);
        Assert.DoesNotContain("GIZLI", m);
    }

    [Theory]
    [InlineData(PostgreSql, "Host=a,b;Database=x;Password=GIZLI", "Birden çok sunucu")]
    [InlineData(SqlServer, "Server=a;Database=x;Authentication=Active Directory Default", "Entra")]
    [InlineData(DbEngine.Oracle, "Data Source=PRODDB;User Id=a;Password=GIZLI", "tnsnames.ora")]
    [InlineData(DbEngine.Oracle, "Data Source=(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=a)(PORT=1521))(CONNECT_DATA=(SID=x)));User Id=a;Password=GIZLI", "SID")]
    [InlineData(DbEngine.Oracle, "Data Source=(DESCRIPTION=(ADDRESS_LIST=(ADDRESS=(PROTOCOL=TCP)(HOST=a)(PORT=1521))(ADDRESS=(PROTOCOL=TCP)(HOST=b)(PORT=1521)))(CONNECT_DATA=(SERVICE_NAME=x)))", "Birden çok sunucu")]
    public void Desteklenmeyen_ozellik_soylenir(DbEngine e, string text, string expected)
    {
        var m = Assert.ThrowsAny<FormatException>(() => ConnectionStringImport.Parse(e, text)).Message;
        Assert.Contains(expected, m);
        Assert.DoesNotContain("GIZLI", m);
    }

    [Fact]
    public void Gecersiz_metin_parolayi_sizdirmaz()
    {
        foreach (var e in Enum.GetValues<DbEngine>())
        {
            foreach (var s in new[] { null, "", "  ", "\"\"" })
                Assert.Equal("Connection string'i yapıştır.", Assert.Throws<FormatException>(() => ConnectionStringImport.Parse(e, s)).Message);
            foreach (var s in new[]
            {
                "GIZLI", "Password=GIZLI", "Server=a;Password=x;GIZLI;Database=d", "Server=a;Port=GIZLI;Password=GIZLI", "Server=a;Password='GIZLI",
                "host=a port=5432 dbname=d user=u password=GIZLI", "Server=a;Database=d Password=GIZLI", "postgresql://u:GIZLI@/d", "postgresql://u:GIZLI@a:99999/d", "mysql://", "https://u:GIZLI@a/d",
            })
            {
                var x = Assert.Throws<FormatException>(() => ConnectionStringImport.Parse(e, s));
                Assert.StartsWith("Connection string okunamadı", x.Message);
                Assert.Null(x.InnerException);
                Assert.DoesNotContain("GIZLI", x.ToString());
            }
        }
        Assert.DoesNotContain("GIZLI", ConnectionStringImport.Parse(PostgreSql, "Host=a;Password=GIZLI").ToString());
    }

    /// <summary>Uygulamanın kendi kurduğu metin geri okununca aynı alanları vermeli.</summary>
    [Fact]
    public void Kurulan_baglanti_geri_okunur()
    {
        foreach (var e in Enum.GetValues<DbEngine>())
            foreach (var (enc, trust) in new[] { (false, false), (true, false), (true, true) })
            {
                var env = new Core.Workspaces.EnvironmentConfig { Host = "db1", Port = 1234, Database = "shop", User = "app", Encrypt = enc, TrustServerCertificate = trust };
                Assert.Equal(C("db1", 1234, "shop", "app", "x;y", e == SqlServer ? false : null, enc, trust), ConnectionStringImport.Parse(e, Text(DbConnector.From(e, env, "x;y"))));
            }
        static string Text(DbConnector k) => (string)typeof(DbConnector).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Single(f => f.Name.Contains("connectionString")).GetValue(k)!;
    }
}
