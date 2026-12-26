using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DbComparer.Tests;

/// <summary>OpenAI uyumlu bir sunucunun yerel taklidi; gelen istekleri saklar.</summary>
public sealed class FakeLlm : IDisposable
{
    readonly HttpListener _http = new();
    public string Url { get; }
    public List<(string path, string? auth, string body)> Requests { get; } = [];
    public Func<string, (int status, string body)> Reply { get; set; } = path => path.EndsWith("/models")
        ? (200, """{"object":"list","data":[{"id":"qwen3-32b"},{"id":"gemma-3-27b"}]}""") : (200, Answer("tamam"));

    public static string Answer(string text) => "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":" + System.Text.Json.JsonSerializer.Serialize(text) + "}}]}";

    public FakeLlm()
    {
        var s = new TcpListener(IPAddress.Loopback, 0);
        s.Start();
        var port = ((IPEndPoint)s.LocalEndpoint).Port;
        s.Stop();
        Url = $"http://localhost:{port}";
        _http.Prefixes.Add(Url + "/");
        _http.Start();
        _ = Task.Run(async () =>
        {
            while (_http.IsListening)
            {
                HttpListenerContext c;
                try { c = await _http.GetContextAsync(); } catch (Exception) { return; }
                var body = await new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEndAsync();
                lock (Requests) Requests.Add((c.Request.Url!.AbsolutePath, c.Request.Headers["Authorization"], body));
                var (status, text) = Reply(c.Request.Url.AbsolutePath);
                c.Response.StatusCode = status;
                if (status is >= 300 and < 400) c.Response.RedirectLocation = text;
                await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text));
                c.Response.Close();
            }
        });
    }

    public void Dispose() => _http.Close();
}
