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

public interface IDialogs
{
    Task Message(string title, string text);
    Task<bool> Confirm(string title, string text, string ok);
    /// <summary>Kullanıcının ortam adını elle yazmasını ister.</summary>
    Task<bool> ConfirmProduction(string environment, string text);
    Task<PasswordAnswer?> AskPassword(EnvironmentConfig env);
    Task<EnvironmentAnswer?> EditEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<string>> test);
    Task<(string name, DbEngine engine)?> NewWorkspace();
    /// <summary>true: uygulanması istendi. canApply false ise yalnızca kaydedilebilir.</summary>
    Task<bool> PreviewScript(string title, DeployScript script, string target, bool isProduction, bool canApply = true);
    Task<string?> PickOpen(string title, string extension = Workspace.Extension);
    Task<string?> PickSave(string title, string suggested, string extension);
    Task<string?> PickFolder(string title);
    /// <param name="exists">Kayıtlı bir zamanlama var mı.</param>
    /// <param name="missing">Parolası kayıtlı olmayan ortamlar.</param>
    /// <returns>null: vazgeçildi.</returns>
    Task<ScheduleAnswer?> Schedule(string reference, bool exists, IReadOnlyList<string> missing);
    /// <summary>Dosyayı varsayılan uygulamasında açar.</summary>
    Task OpenFile(string path);
}
