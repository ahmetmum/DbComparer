using DbComparer.Core.Connections;

namespace DbComparer.Core.Schema;

public static class SchemaReader
{
    public static async Task<DbSchema> ReadAsync(DbConnector k, CancellationToken ct = default)
    {
        await using var c = await k.OpenAsync(ct);
        return k.Engine == DbEngine.PostgreSql ? await PgSchemaReader.ReadAsync(c, ct) : await MsSchemaReader.ReadAsync(c, ct);
    }
}
