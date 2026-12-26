using System.Text.Json;

namespace DbComparer.Core.Schema;

/// <summary>Bir ortamın şemasının dosyadaki kopyası. Veri ve parola içermez.</summary>
public sealed class SchemaSnapshot
{
    public const string Extension = ".dbsnap";

    public int FormatVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public DateTime TakenAt { get; set; }
    public required DbSchema Schema { get; set; }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }

    public static SchemaSnapshot Load(string path, DbEngine? engine = null)
    {
        SchemaSnapshot? s;
        try { s = JsonSerializer.Deserialize<SchemaSnapshot>(File.ReadAllText(path), Json); }
        catch (JsonException e) { throw new InvalidDataException(L.F($"Anlık görüntü dosyası okunamadı: {Path.GetFileName(path)}"), e); }
        if (s is null or { FormatVersion: not 1 }) throw new InvalidDataException(L.F($"Anlık görüntü dosyası okunamadı: {Path.GetFileName(path)}"));
        if (engine is { } e2 && s.Schema.Engine != e2) throw new InvalidDataException(L.F($"Anlık görüntü başka bir motora ait: {SqlDialect.EngineName(s.Schema.Engine)}"));
        return s;
    }
}
