using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DbComparer.Core.Ef;

/// <param name="Project">Migration'ların bulunduğu proje klasörü ya da .csproj.</param>
/// <param name="StartupProject">Boşsa proje kendisi başlangıç projesidir.</param>
/// <param name="Context">Projede birden çok DbContext varsa adı.</param>
public sealed record EfProject(string Project, string? StartupProject = null, string? Context = null);

public sealed class EfToolException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>`dotnet ef` sarmalayıcısı. Projeyi derler ve tasarım zamanı kodunu çalıştırır; veritabanına bağlanmaz.</summary>
public static class EfTool
{
    public static async Task<List<string>> ListMigrationsAsync(EfProject p, CancellationToken ct)
    {
        var json = await RunAsync(p, ["migrations", "list", "--no-connect", "--json"], ct);
        using var doc = JsonDocument.Parse(json);
        return [.. doc.RootElement.EnumerateArray().Select(m => m.GetProperty("id").GetString()!)];
    }

    /// <summary>from (hariç) ile to (dahil) arasındaki migration'ların SQL'i. from "0" ise baştan.</summary>
    public static async Task<string> ScriptAsync(EfProject p, string from, string to, CancellationToken ct, bool transactions = true)
    {
        var file = Path.Combine(Path.GetTempPath(), $"dbcomparer-{Guid.NewGuid():N}.sql");
        try
        {
            // Proje, listeleme adımında az önce derlendi.
            await RunAsync(p, ["migrations", "script", from, to, "--no-build", "--output", file, .. transactions ? Array.Empty<string>() : ["--no-transactions"]], ct);
            return await File.ReadAllTextAsync(file, ct);
        }
        finally { File.Delete(file); }
    }

    static async Task<string> RunAsync(EfProject p, string[] args, CancellationToken ct)
    {
        var dir = Directory.Exists(p.Project) ? p.Project : Path.GetDirectoryName(p.Project)!;
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in (string[])["ef", .. args, "--prefix-output", "--no-color", "--project", p.Project]) info.ArgumentList.Add(a);
        if (!string.IsNullOrWhiteSpace(p.StartupProject)) { info.ArgumentList.Add("--startup-project"); info.ArgumentList.Add(p.StartupProject); }
        if (!string.IsNullOrWhiteSpace(p.Context)) { info.ArgumentList.Add("--context"); info.ArgumentList.Add(p.Context.Trim()); }

        Process proc;
        try { proc = Process.Start(info)!; }
        catch (Win32Exception e) { throw new EfToolException(L.T(".NET SDK bulunamadı (dotnet komutu çalışmıyor)."), e); }
        using (proc)
        {
            var stdout = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderr = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            try { await proc.WaitForExitAsync(ct); }
            catch (OperationCanceledException) { proc.Kill(entireProcessTree: true); throw; }
            var lines = (await stdout).ReplaceLineEndings("\n").Split('\n');
            if (proc.ExitCode == 0) return string.Join('\n', Prefixed(lines, "data:"));
            var all = lines.Concat((await stderr).ReplaceLineEndings("\n").Split('\n')).ToArray();
            var text = string.Join('\n', all);
            if (text.Contains("dotnet-ef") && !Prefixed(all, "error:").Any())
                throw new EfToolException(L.T("'dotnet ef' aracı kurulu değil. Kurmak için: dotnet tool install --global dotnet-ef"));
            var errors = Prefixed(all, "error:").Where(x => x.Trim() != "").ToList();
            throw new EfToolException(L.T("dotnet ef başarısız oldu:\n") + (errors.Count > 0 ? string.Join('\n', errors) : text.Trim()));
        }
    }

    static IEnumerable<string> Prefixed(IEnumerable<string> lines, string prefix) =>
        lines.Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).Select(l => l[prefix.Length..].TrimStart());
}
