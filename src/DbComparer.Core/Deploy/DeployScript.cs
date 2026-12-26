using System.Text;
using DbComparer.Core.Connections;
using DbComparer.Core.Schema;

namespace DbComparer.Core.Deploy;

/// <param name="ExpectedRows">Dolu ise daha az satır etkilenirse işlem geri alınır (hedef bu arada değişmiştir).</param>
public sealed record DeployStatement(string Sql, int? ExpectedRows = null);

public sealed partial class DeployScript(DbEngine engine, List<DeployStatement> statements, List<string> warnings)
{
    public DbEngine Engine => engine;
    public List<DeployStatement> Statements => statements;
    public List<string> Warnings => warnings;
    /// <summary>Ana işlemden önce tek tek kesinleşen adımlar (PG: enum'a değer ekleme; yeni değer aynı işlemde kullanılamaz).</summary>
    public List<string> PreStatements { get; init; } = [];
    /// <summary>MySQL her yapısal ifadeyi kendiliğinden kesinleştirir; hata olursa öncekiler kalır.</summary>
    public bool IsAtomic => engine != DbEngine.MySql || !statements.Any(s => Ddl().IsMatch(s.Sql));
    public bool IsEmpty => statements.Count == 0 && PreStatements.Count == 0;

    const string MsSettings = "SET XACT_ABORT ON;\nSET QUOTED_IDENTIFIER ON;\nSET ANSI_NULLS ON;\nSET ANSI_PADDING ON;\nSET ANSI_WARNINGS ON;\nSET ARITHABORT ON;\nSET CONCAT_NULL_YIELDS_NULL ON;\nSET NUMERIC_ROUNDABORT OFF;\nSET NOCOUNT OFF;";
    const string PgSettings = "SET LOCAL check_function_bodies = off;\nSET LOCAL standard_conforming_strings = on;";

    public void WriteTo(TextWriter w, string? title = null, long maxChars = long.MaxValue)
    {
        w.Write($"-- DbComparer {DateTime.Now:yyyy-MM-dd HH:mm}\n");
        if (title != null) w.Write($"-- {title.ReplaceLineEndings(" ")}\n");
        foreach (var x in warnings) w.Write(L.F($"-- UYARI: {x.ReplaceLineEndings(" ")}\n"));
        // psql, Windows'ta dosyayı yerel kod sayfasıyla okur; Türkçe karakterler bozulmasın.
        if (engine == DbEngine.PostgreSql) w.Write("\nSET client_encoding = 'UTF8';\n");
        else if (engine == DbEngine.MySql) w.Write($"\n{DbConnector.MySqlSession};\n");
        else w.Write(L.T("-- sqlcmd ile çalıştırırken -x ver (verideki $(...) değişken sanılmasın) ve -b ile hata kodunu al.\n"));
        foreach (var x in PreStatements) w.Write($"\n{x};\n");
        // GO ile ayrılan batch'lerde hata sonrası kalanlar işlem dışında çalışmasın diye her adımda işlem kontrol edilir.
        w.Write(engine == DbEngine.MySql ? "\nSTART TRANSACTION;\n" : engine == DbEngine.PostgreSql ? $"\nBEGIN;\n{PgSettings}\n" : $"\n{MsSettings}\nBEGIN TRANSACTION;\nGO\n");
        long n = 0;
        var i = 0;
        foreach (var s in statements)
        {
            if (n > maxChars) { w.Write(L.F($"\n-- … önizleme kısaltıldı, {statements.Count - i} ifade daha var. Tamamı için dosyaya kaydet.\n")); break; }
            i++;
            n += s.Sql.Length;
            w.Write('\n');
            if (engine == DbEngine.MySql && Routine().IsMatch(s.Sql)) { w.Write($"DELIMITER $$\n{s.Sql}\n$$\nDELIMITER ;\n"); continue; }
            w.Write(s.Sql);
            w.Write(engine != DbEngine.SqlServer ? (s.Sql.EndsWith(';') ? "\n" : ";\n") : "\nGO\nIF @@TRANCOUNT = 0 SET NOEXEC ON;\nGO\n");
        }
        w.Write(engine != DbEngine.SqlServer ? "\nCOMMIT;\n" : "\nCOMMIT TRANSACTION;\nGO\nSET NOEXEC OFF;\nGO\n");
    }

    public string ToText(string? title = null, long maxChars = long.MaxValue)
    {
        var w = new StringWriter(new StringBuilder());
        WriteTo(w, title, maxChars);
        return w.ToString();
    }

    public void Save(string path, string? title = null)
    {
        // BOM: SSMS/sqlcmd Türkçe karakterleri doğru okusun; psql BOM'u sorunsuz atlar.
        using var w = new StreamWriter(path, false, new UTF8Encoding(true));
        WriteTo(w, title);
    }

    /// <summary>Tümünü tek işlemde çalıştırır; hata olursa <see cref="PreStatements"/> dışında hiçbir değişiklik kalmaz.</summary>
    public async Task ExecuteAsync(DbConnector connector, IProgress<(int done, int total)>? progress = null, CancellationToken ct = default)
    {
        if (connector.Engine != engine) throw new InvalidOperationException(L.T("Script ile bağlantının motoru farklı."));
        await using var c = await connector.OpenAsync(ct);
        // Trigger ve fonksiyonlar uygulamanın alışık olduğu search_path ile çalışsın; bizim SQL'imiz hep tam adlıdır.
        if (engine != DbEngine.MySql) await DbConnector.ExecAsync(c, null, engine == DbEngine.PostgreSql ? "RESET search_path" : MsSettings, ct);
        foreach (var x in PreStatements) await DbConnector.ExecAsync(c, null, x, ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (engine == DbEngine.PostgreSql) await DbConnector.ExecAsync(c, tx, PgSettings, ct);
        for (var i = 0; i < statements.Count; i++)
        {
            var s = statements[i];
            int rows;
            try { rows = await DbConnector.ExecAsync(c, tx, s.Sql, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new DeployException(L.F($"{e.Message}\n\nHata veren ifade ({i + 1}/{statements.Count}):\n{Short(s.Sql)}") + (IsAtomic || i == 0 ? "" : "\n\n" + L.F($"MySQL yapısal değişiklikleri geri almaz: önceki {i} ifade uygulanmış durumda. Yeniden karşılaştırıp kaldığın yerden devam et.")), e);
            }
            if (s.ExpectedRows is { } want && rows >= 0 && rows < want)
                throw new DeployException(L.F($"{want} satır etkilenmeliydi, {rows} satır etkilendi. Hedef, karşılaştırmadan sonra değişmiş olabilir; yeniden karşılaştır.\n\n{Short(s.Sql)}"));
            progress?.Report((i + 1, statements.Count));
        }
        await tx.CommitAsync(ct);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(?:--[^\n]*\n\s*)*(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Ddl();
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(?:--[^\n]*\n\s*)*CREATE\s+(?:OR\s+REPLACE\s+)?(?:DEFINER\S+\s+)?(?:AGGREGATE\s+)?(PROCEDURE|FUNCTION|TRIGGER)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Routine();

    static string Short(string s) => s.Length > 1500 ? s[..1500] + " …" : s;
}

public sealed class DeployException(string message, Exception? inner = null) : Exception(message, inner);
