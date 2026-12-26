using System.Diagnostics;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using DbComparer.Core.Connections;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.Core.Reports;

/// <param name="EveryHours">null: günde bir, <paramref name="At"/> saatinde.</param>
public sealed record CheckSchedule(TimeOnly At, int? EveryHours);

/// <param name="Changed">Son kontrolden bu yana farklar (ya da hatalar) değişti mi.</param>
public sealed record CheckResult(string Report, bool Changed, int Different, List<string> Errors);

/// <summary>Zamanlanmış kontrol: yalnızca okur, raporu yazar ve bir önceki sonuçla karşılaştırır.</summary>
public static class ScheduledCheck
{
    const int Keep = 30;
    public static string Folder => Path.Combine(AppPaths.Root, "reports");

    public static async Task<CheckResult> RunAsync(string path, Guid reference, PasswordStore passwords, CancellationToken ct = default)
    {
        var w = Workspace.Load(path);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var source = w.Environments.FirstOrDefault(e => e.Id == reference) ?? throw new InvalidOperationException(L.T("Referans ortam workspace'te yok; kontrolü yeniden zamanla."));
        async Task<DbSchema> Read(EnvironmentConfig e)
        {
            var password = passwords.Get(e.Id);
            if (e.SnapshotFile == null && !e.UseWindowsAuth && password == null)
                throw new InvalidOperationException(L.T("Parola kayıtlı değil. Uygulamada ortamı düzenleyip parolayı 'hatırla' ile kaydet."));
            return await SchemaReader.ReadAsync(DbConnector.From(w.Engine, e, password, folder), ct);
        }
        var options = new CompareOptions { IgnoreWhitespace = true, RejectedRenames = w.RejectedRenames };
        DbSchema? s = null;
        string? sourceError = null;
        try { s = await Read(source); }
        catch (Exception e) when (e is not OperationCanceledException) { sourceError = $"{source.Name}: {e.Message}"; }
        var targets = await Task.WhenAll(w.Environments.Where(e => e != source).Select(async e =>
        {
            if (s == null) return new ReportTarget(e.Name, e.IsProduction, null, sourceError);
            try { return new ReportTarget(e.Name, e.IsProduction, SchemaComparer.Compare(s, await Read(e), options), null); }
            catch (Exception x) when (x is not OperationCanceledException) { return new ReportTarget(e.Name, e.IsProduction, null, x.Message); }
        }));

        // Hata metinleri süre gibi değişken bilgi taşıyabilir; iz için yalnızca hangi ortamın okunamadığı sayılır.
        var trace = string.Join('\n', targets.Select(t => t.Error != null ? $"{t.Name}!" : string.Join('\n', t.Comparison!.Diffs.Select(d => $"{t.Name}|{d.Key.Kind}|{d.Key}|{d.State}|{d.SourceSql}|{d.TargetSql}"))));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trace)));
        Directory.CreateDirectory(Folder);
        var name = string.Concat(w.Name.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + "_" + w.Id.ToString("N")[..8];
        var state = Path.Combine(Folder, name + ".last");
        var before = File.Exists(state) ? await File.ReadAllTextAsync(state, ct) : null;
        var report = Path.Combine(Folder, $"{name}_{DateTime.Now:yyyyMMdd-HHmmss}.html");
        await File.WriteAllTextAsync(report, HtmlReport.Schema(w.Name, source.Name, targets), new UTF8Encoding(true), ct);
        await File.WriteAllTextAsync(state, hash, ct);
        foreach (var old in Directory.GetFiles(Folder, name + "_*.html").OrderDescending(StringComparer.Ordinal).Skip(Keep)) File.Delete(old);

        var different = targets.Count(t => t.Comparison?.Diffs.Count > 0);
        var errors = sourceError != null ? [sourceError] : targets.Where(t => t.Error != null).Select(t => $"{t.Name}: {t.Error}").ToList();
        // İlk çalışmada fark yoksa haber verecek bir şey de yoktur.
        return new(report, before == null ? different > 0 || errors.Count > 0 : before != hash, different, errors);
    }
}

/// <summary>Windows Görev Zamanlayıcı'daki kayıt. Yalnızca bu kullanıcı oturum açıkken, onun yetkisiyle çalışır.</summary>
public static class CheckTask
{
    public const string Argument = "--scheduled-check";
    static string Name(Guid workspace) => $"DbComparer-{workspace:N}";

    internal static string Xml(CheckSchedule s, string exe, string workspace, Guid reference, string user)
    {
        string X(string v) => SecurityElement.Escape(v);
        var start = DateTime.Today.Add(s.At.ToTimeSpan()).ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var repeat = s.EveryHours is { } h ? $"<Repetition><Interval>PT{h}H</Interval><Duration>P1D</Duration></Repetition>" : "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>DbComparer</Description></RegistrationInfo>
              <Triggers><CalendarTrigger>{repeat}<StartBoundary>{start}</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{X(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><ExecutionTimeLimit>PT1H</ExecutionTimeLimit></Settings>
              <Actions Context="Author"><Exec><Command>{X(exe)}</Command><Arguments>{X($"{Argument} \"{workspace}\" {reference}")}</Arguments></Exec></Actions>
            </Task>
            """;
    }

    public static async Task CreateAsync(Guid id, CheckSchedule s, string workspace, Guid reference)
    {
        var file = Path.Combine(Path.GetTempPath(), $"dbcomparer-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(file, Xml(s, Environment.ProcessPath!, Path.GetFullPath(workspace), reference, $"{Environment.UserDomainName}\\{Environment.UserName}"), Encoding.Unicode);
            var (code, text) = await Run("/Create", "/TN", Name(id), "/XML", file, "/F");
            if (code != 0) throw new InvalidOperationException(L.F($"Görev oluşturulamadı: {text}"));
        }
        finally { File.Delete(file); }
    }

    public static async Task DeleteAsync(Guid id)
    {
        if (!await ExistsAsync(id)) return;
        var (code, text) = await Run("/Delete", "/TN", Name(id), "/F");
        if (code != 0) throw new InvalidOperationException(L.F($"Görev silinemedi: {text}"));
    }

    public static async Task<bool> ExistsAsync(Guid id) => OperatingSystem.IsWindows() && (await Run("/Query", "/TN", Name(id))).code == 0;

    static async Task<(int code, string text)> Run(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        var (o, e) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        await p.WaitForExitAsync();
        return (p.ExitCode, ((await e) + (await o)).Trim());
    }
}
