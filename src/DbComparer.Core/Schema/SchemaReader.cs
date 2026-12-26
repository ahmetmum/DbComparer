using DbComparer.Core.Connections;

namespace DbComparer.Core.Schema;

public static class SchemaReader
{
    public static async Task<DbSchema> ReadAsync(DbConnector k, CancellationToken ct = default)
    {
        if (k.SnapshotFile is { } f) return SchemaSnapshot.Load(f, k.Engine).Schema;
        await using var c = await k.OpenAsync(ct);
        return k.Engine switch
        {
            DbEngine.PostgreSql => await PgSchemaReader.ReadAsync(c, ct),
            DbEngine.SqlServer => await MsSchemaReader.ReadAsync(c, ct),
            DbEngine.MySql => await MySchemaReader.ReadAsync(c, ct),
            _ => await OraSchemaReader.ReadAsync(c, ct),
        };
    }
}
