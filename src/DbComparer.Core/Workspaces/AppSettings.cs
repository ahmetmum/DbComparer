using System.Text.Json;

namespace DbComparer.Core.Workspaces;

/// <summary>Bu bilgisayara ait tercihler; workspace dosyasına yazılmaz.</summary>
public sealed record AppSettings
{
    /// <summary>Workspace dosyalarının kök klasörü; boşsa her seferinde sorulur.</summary>
    public string? WorkspaceFolder { get; init; }

    static string FilePath => Path.Combine(AppPaths.Root, "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.Root);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }

    /// <summary>Kök klasördeki workspace'ler, ada göre. Ağ klasörü yavaş olabileceği için arka planda çağrılır.</summary>
    public List<string> FindWorkspaces()
    {
        if (WorkspaceFolder is not { } root) return [];
        try
        {
            return [.. Directory.EnumerateFiles(root, "*" + Workspace.Extension, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Take(200).OrderBy(Path.GetFileNameWithoutExtension, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } // klasöre şu an ulaşılamıyor
    }

    /// <summary>Yeni workspace'in yolu; klasör yoksa ya da aynı adda dosya varsa null, yani kullanıcıya sorulur.</summary>
    public string? PathFor(string name)
    {
        if (WorkspaceFolder is not { } root || !Directory.Exists(root)) return null;
        var path = Path.Combine(root, string.Join("_", name.Split(Path.GetInvalidFileNameChars())).TrimEnd('.', ' ') + Workspace.Extension);
        return File.Exists(path) ? null : path;
    }
}
