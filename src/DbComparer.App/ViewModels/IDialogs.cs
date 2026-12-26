using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.App.ViewModels;

public sealed record PasswordAnswer(string Password, bool Remember);
/// <param name="Password">null: değiştirilmedi.</param>
public sealed record EnvironmentAnswer(EnvironmentConfig Env, string? Password, bool Remember);

public interface IDialogs
{
    Task Message(string title, string text);
    Task<bool> Confirm(string title, string text, string ok);
    /// <summary>Kullanıcının ortam adını elle yazmasını ister.</summary>
    Task<bool> ConfirmProduction(string environment, string text);
    Task<PasswordAnswer?> AskPassword(EnvironmentConfig env);
    Task<EnvironmentAnswer?> EditEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<string>> test);
    Task<(string name, DbEngine engine)?> NewWorkspace();
    /// <summary>true: uygulanması istendi.</summary>
    Task<bool> PreviewScript(string title, DeployScript script, string target, bool isProduction);
    Task<string?> PickOpen(string title);
    Task<string?> PickSave(string title, string suggested, string extension);
    Task<string?> PickFolder(string title);
}
