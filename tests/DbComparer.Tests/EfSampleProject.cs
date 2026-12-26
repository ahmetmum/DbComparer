using DbComparer.Core.Ef;
using DbComparer.Core.Schema;

namespace DbComparer.Tests;

/// <summary>tests/EfSample'ın geçici kopyası; paralel test koşuları aynı bin/obj klasörünü paylaşmasın.</summary>
public sealed class EfSampleProject : IDisposable
{
    public string Folder { get; } = Directory.CreateTempSubdirectory("dbct-ef").FullName;
    public EfSampleProject()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(d!.FullName, "tests", "EfSample"))) d = d.Parent;
        foreach (var f in Directory.GetFiles(Path.Combine(d.FullName, "tests", "EfSample"))) File.Copy(f, Path.Combine(Folder, Path.GetFileName(f)));
    }
    public const string Init = "20260101000000_Init", Price = "20260201000000_Price", View = "20260301000000_View";

    static readonly Dictionary<DbEngine, Lazy<Task<string[]>>> Cache = Enum.GetValues<DbEngine>().ToDictionary(e => e, e => new Lazy<Task<string[]>>(async () =>
    {
        using var s = new EfSampleProject();
        var p = s.Project(e);
        Assert.Equal([Init, Price, View], await EfTool.ListMigrationsAsync(p, default));
        var parts = EfDeploy.Split(await EfTool.ScriptAsync(p, "0", View, default, transactions: false), [Init, Price, View]);
        Assert.Equal([Init, Price, View], parts.Select(x => x.migration));
        return [.. parts.Select(x => x.sql)];
    }));
    /// <summary>Üç migration'ın ayrı ayrı SQL'i; test ortamlarını kurmak için süreç başına bir kez üretilir.</summary>
    public static Task<string[]> ScriptsAsync(DbEngine e) => Cache[e].Value;

    public static string Context(DbEngine e) => e == DbEngine.PostgreSql ? "PgContext" : "MsContext";
    public EfProject Project(DbEngine e) => new(Folder, null, Context(e));
    public void Dispose() { try { Directory.Delete(Folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
