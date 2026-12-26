using DbComparer.Core.Ai;
using DbComparer.Core.Deploy;
using DbComparer.Core.Reports;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.App.ViewModels;

public sealed record PasswordAnswer(string Password, bool Remember);
/// <param name="Password">null: değiştirilmedi.</param>
public sealed record EnvironmentAnswer(EnvironmentConfig Env, string? Password, bool Remember);

/// <param name="Schedule">null: zamanlamayı kaldır.</param>
public sealed record ScheduleAnswer(CheckSchedule? Schedule);

/// <summary>Yapay zekâdan sonradan gelen metin; ayarlanmamışsa null geçilir.</summary>
public delegate Task<string> AiText(CancellationToken ct);
/// <param name="Explain">Yalnızca başarısızsa ve yapay zekâ ayarlıysa dolu.</param>
public sealed record TestResult(string Text, AiText? Explain = null);

/// <param name="Key">null: değiştirilmedi.</param>
public sealed record SettingsAnswer(string Language, AppSettings App, AiSettings Ai, string? Key);

public interface IDialogs
{
    Task Error(string text, AiText? explain);
    /// <param name="test">Modelleri listeler; adres ya da anahtar yanlışsa hata verir.</param>
    Task<SettingsAnswer?> Settings(AppSettings app, AiSettings ai, bool hasKey, Func<AiSettings, string?, Task<List<string>>> test);
    Task Message(string title, string text);
    Task<bool> Confirm(string title, string text, string ok);
    /// <summary>Kullanıcının ortam adını elle yazmasını ister.</summary>
    Task<bool> ConfirmProduction(string environment, string text);
    Task<PasswordAnswer?> AskPassword(EnvironmentConfig env);
    Task<EnvironmentAnswer?> EditEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<TestResult>> test);
    Task<(string name, DbEngine engine)?> NewWorkspace();
    /// <summary>true: uygulanması istendi. canApply false ise yalnızca kaydedilebilir.</summary>
    Task<bool> PreviewScript(string title, DeployScript script, string target, bool isProduction, bool canApply = true, AiText? summary = null);
    Task<string?> PickOpen(string title, string extension = Workspace.Extension, string? folder = null);
    Task<string?> PickSave(string title, string suggested, string extension, string? folder = null);
    Task<string?> PickFolder(string title);
    /// <param name="exists">Kayıtlı bir zamanlama var mı.</param>
    /// <param name="missing">Parolası kayıtlı olmayan ortamlar.</param>
    /// <returns>null: vazgeçildi.</returns>
    Task<ScheduleAnswer?> Schedule(string reference, bool exists, IReadOnlyList<string> missing);
    /// <summary>Dosyayı varsayılan uygulamasında açar.</summary>
    Task OpenFile(string path);
}
