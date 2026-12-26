using DbComparer.Core.Ai;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;

namespace DbComparer.Tests;

public class AiTests
{
    [Theory]
    [InlineData("http://llm:8000", "http://llm:8000/v1"), InlineData(" https://llm/v1/ ", "https://llm/v1"), InlineData("http://llm/api/openai", "http://llm/api/openai")]
    [InlineData("http://llm/v1/chat/completions", "http://llm/v1"), InlineData("llm:8000", null), InlineData("ftp://llm", null), InlineData("", null), InlineData("http://u:p@llm", null)]
    public void Adres_duzeltilir(string url, string? expected) => Assert.Equal(expected, AiSettings.NormalizeUrl(url));

    [Fact]
    public async Task Istemci_openai_bicimiyle_konusur()
    {
        using var s = new FakeLlm();
        var settings = new AiSettings { Url = s.Url, Model = "qwen3-32b" };
        Assert.Equal(["gemma-3-27b", "qwen3-32b"], await new AiClient(settings, "gizli").ModelsAsync());
        s.Reply = _ => (200, FakeLlm.Answer("<think>\nuzun uzun\n</think>\n\nKısa yanıt ğüş"));
        Assert.Equal("Kısa yanıt ğüş", await new AiClient(settings, null).AskAsync("sistem", "soru \"ç\""));
        Assert.Equal(("/v1/models", "Bearer gizli"), (s.Requests[0].path, s.Requests[0].auth));
        Assert.Equal(("/v1/chat/completions", null), (s.Requests[1].path, s.Requests[1].auth));
        var q = System.Text.Json.Nodes.JsonNode.Parse(s.Requests[1].body)!;
        Assert.Equal("qwen3-32b", (string?)q["model"]);
        Assert.Equal("soru \"ç\"", (string?)q["messages"]![1]!["content"]);
    }

    [Fact]
    public async Task Istemci_hatalari_anlasilir()
    {
        using var s = new FakeLlm();
        var client = new AiClient(new() { Url = s.Url, Model = "m" }, "k");
        async Task<string> Fails(int status, string body)
        {
            s.Reply = _ => (status, body);
            return (await Assert.ThrowsAsync<AiException>(() => client.AskAsync("a", "b"))).Message;
        }
        Assert.Equal("HTTP 401: yanlış anahtar", await Fails(401, """{"error":{"message":"yanlış anahtar"}}"""));
        Assert.Equal("HTTP 404: yok", await Fails(404, """{"error":"yok"}"""));
        Assert.StartsWith("HTTP 502", await Fails(502, "<html>"));
        Assert.Contains("OpenAI", await Fails(200, "<html>"));
        Assert.Contains("boş yanıt", await Fails(200, """{"choices":[]}"""));
        Assert.Contains("boş yanıt", await Fails(200, """{"choices":[{"message":{"content":null}}]}"""));
        var before = s.Requests.Count;
        Assert.StartsWith("HTTP 302", await Fails(302, s.Url + "/baska")); // yönlendirme izlenmez
        Assert.Equal(before + 1, s.Requests.Count);
        await Assert.ThrowsAsync<AiException>(() => new AiClient(new() { Url = "http://localhost:1", Model = "m" }, null).ModelsAsync());
    }

    [Fact]
    public void Ozet_satir_degerlerini_icermez()
    {
        var script = new DeployScript(DbEngine.PostgreSql,
        [
            new("ALTER TABLE public.orders ADD COLUMN status varchar(20) DEFAULT 'yeni'"),
            new("INSERT INTO public.users (id, email) VALUES (1, 'ali@example.com')"),
            new("INSERT INTO public.users (id, email) VALUES (2, 'veli@example.com')"),
            new("UPDATE public.users SET phone = '5551112233' WHERE id = 3"),
            new("-- Migration: x\nCREATE TABLE t (id int); INSERT INTO t VALUES (7, 'sir;li'), (8, 'giz''li');"),
        ], ["dikkat"]);
        var (_, text) = AiPrompts.Summary("Şema: Dev → Prod", script, true);
        foreach (var x in new[] { "example.com", "555", "sir", "giz''li", "li')" }) Assert.DoesNotContain(x, text);
        foreach (var x in new[] { "DEFAULT 'yeni'", "INSERT INTO public.users: 2", "UPDATE public.users: 1", "dikkat", "Production target: yes" }) Assert.Contains(x, text);
    }

    [Theory]
    [InlineData("23505: duplicate key value violates unique constraint \"uq\"\n\nDETAIL: Key (email)=(ali@example.com) already exists.\n\nHata veren ifade (1/2):\nINSERT INTO public.users (email) VALUES ('ali@example.com')", "Key (email)=")]
    [InlineData("Cannot insert duplicate key in object 'dbo.users'. The duplicate key value is (ali@example.com).\n\nHata veren ifade (3/9):\nMERGE INTO [dbo].[users] AS t USING (VALUES ('ali@example.com'))", "MERGE INTO [dbo].[users]")]
    [InlineData("Duplicate entry 'ali@example.com' for key 'users.uq'", "users.uq")]
    [InlineData("ORA-00001\n\nHata veren ifade (1/1):\nBEGIN\n  INSERT INTO \"USERS\" VALUES ('ali@example.com');\nEND;", "INSERT INTO \"USERS\"")]
    [InlineData("String or binary data would be truncated in table 'db.dbo.users', column 'email'. Truncated value: 'ali@example.com'.", "column 'email'")]
    [InlineData("Conversion failed when converting the nvarchar value 'ali@example.com' to data type int.", "to data type int")]
    [InlineData("Incorrect integer value: 'ali@example.com' for column 'yas' at row 1", "for column 'yas'")]
    [InlineData("22P02: invalid input syntax for type integer: \"ali@example.com\"", "for type integer")]
    [InlineData("23514: new row violates check constraint \"c\"\nDETAIL: Failing row contains (1, ali@example.com).", "constraint \"c\"")]
    public void Hata_metninden_degerler_ayiklanir(string error, string kept)
    {
        var text = AiPrompts.WithoutValues(error);
        Assert.DoesNotContain("example.com", text);
        Assert.Contains(kept, text);
    }

    [Fact]
    public void Buyuk_script_kisaltilir()
    {
        var script = new DeployScript(DbEngine.SqlServer, [.. Enumerable.Range(0, 3000).Select(i => new DeployStatement($"ALTER TABLE dbo.t{i} ADD c int NULL"))], []);
        var (_, text) = AiPrompts.Summary("x", script, false);
        Assert.InRange(text.Length, 20_000, 30_000);
        Assert.Contains("summary is partial", text);
    }
}
