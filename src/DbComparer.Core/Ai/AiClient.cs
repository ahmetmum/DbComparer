using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbComparer.Core.Workspaces;

namespace DbComparer.Core.Ai;

/// <summary>OpenAI uyumlu bir sunucunun (vLLM, Ollama, LM Studio, LiteLLM…) adresi. İsteğe bağlıdır; anahtar burada değil parola deposundadır.</summary>
public sealed record AiSettings
{
    /// <summary>API anahtarının parola deposundaki yeri.</summary>
    public static readonly Guid KeyId = new("6f0d1c52-3b0e-4c55-9a5e-0a1d5e7c41a1");

    public string Url { get; init; } = "";
    public string Model { get; init; } = "";
    public bool TrustServerCertificate { get; init; }

    public bool IsConfigured => NormalizeUrl(Url) != null && Model != "";

    /// <summary>Yalnızca sunucu yazıldıysa /v1 eklenir; tam uç adresi yapıştırıldıysa köküne indirilir. Geçersizse null.</summary>
    public static string? NormalizeUrl(string? url)
    {
        url = url?.Trim().TrimEnd('/') ?? "";
        foreach (var end in new[] { "/chat/completions", "/models" }) if (url.EndsWith(end, StringComparison.OrdinalIgnoreCase)) url = url[..^end.Length];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host == "" || u.Query != "" || u.UserInfo != "") return null;
        return u.AbsolutePath == "/" ? url + "/v1" : url;
    }

    static string FilePath => Path.Combine(AppPaths.Root, "ai.json");

    public static AiSettings Load()
    {
        try { return JsonSerializer.Deserialize<AiSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.Root);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }
}

public sealed class AiException(string message, Exception? inner = null) : Exception(message, inner);

public sealed partial class AiClient(AiSettings settings, string? key)
{
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(3); // yerel modeller yavaş olabilir

    public async Task<List<string>> ModelsAsync(CancellationToken ct = default) =>
        [.. ((await SendAsync(HttpMethod.Get, "models", null, ct))["data"] as JsonArray ?? []).Select(x => x?["id"]?.GetValue<string>()).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)];

    public async Task<string> AskAsync(string system, string user, CancellationToken ct = default)
    {
        JsonNode Message(string role, string text) => new JsonObject { ["role"] = role, ["content"] = text };
        var r = await SendAsync(HttpMethod.Post, "chat/completions", new JsonObject { ["model"] = settings.Model, ["stream"] = false, ["messages"] = new JsonArray(Message("system", system), Message("user", user)) }, ct);
        string? text = null;
        try { text = r["choices"]?[0]?["message"]?["content"]?.GetValue<string>(); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentOutOfRangeException) { }
        // Bazı modeller düşünme adımını yanıta karıştırır.
        text = Thinking().Replace(text ?? "", "").Trim();
        return text != "" ? text : throw new AiException(L.T("Model boş yanıt verdi."));
    }

    async Task<JsonNode> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        var root = AiSettings.NormalizeUrl(settings.Url) ?? throw new AiException(L.T("Yapay zekâ sunucusunun adresi geçersiz."));
        using var handler = new HttpClientHandler { AllowAutoRedirect = false }; // anahtar ve şema bilgisi başka adrese gitmesin
        if (settings.TrustServerCertificate) handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        using var http = new HttpClient(handler) { Timeout = Limit };
        using var q = new HttpRequestMessage(method, $"{root}/{path}");
        if (!string.IsNullOrEmpty(key)) q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body != null) q.Content = JsonContent.Create(body);
        try
        {
            using var r = await http.SendAsync(q, ct);
            var text = await r.Content.ReadAsStringAsync(ct);
            if (!r.IsSuccessStatusCode) throw new AiException($"HTTP {(int)r.StatusCode}: {ErrorOf(text) ?? r.ReasonPhrase}");
            return JsonNode.Parse(text) is JsonObject o ? o : throw new JsonException();
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new AiException(L.T("Yapay zekâ sunucusu zamanında yanıt vermedi."), e); }
        catch (HttpRequestException e) { throw new AiException(e.InnerException?.Message ?? e.Message, e); }
        catch (FormatException e) { throw new AiException(L.T("API anahtarı geçersiz karakter içeriyor."), e); }
        catch (JsonException e) { throw new AiException(L.T("Yanıt OpenAI biçiminde değil; adresi kontrol et."), e); }
    }

    static string? ErrorOf(string text)
    {
        try
        {
            var e = (JsonNode.Parse(text) as JsonObject)?["error"];
            var m = (e is JsonObject o ? o["message"] : e)?.ToString();
            return m is { Length: > 300 } ? m[..300] + "…" : m;
        }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"<think(?:ing)?>.*?</think(?:ing)?>|^.*?</think(?:ing)?>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex Thinking();
}
