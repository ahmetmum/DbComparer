using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;

namespace DbComparer.Tests;

public class RenameTests
{
    [Theory]
    [InlineData("customer_name", "customer_phone", false)]
    [InlineData("first_name", "last_name", false)]
    [InlineData("address1", "address2", false)]
    [InlineData("created_at", "updated_at", false)]
    [InlineData("CustomerName", "customer_name", true)]
    [InlineData("adress", "address", true)]
    [InlineData("email", "email_address", true)]
    [InlineData("qty", "quantity", false)]
    [InlineData("order", "orders", true)]
    public void Ad_benzerligi(string a, string b, bool similar) => Assert.Equal(similar, Renames.Similar(a, b) >= 0.6);

    static string Old(DbEngine e) => e switch
    {
        DbEngine.PostgreSql => """
            CREATE TABLE customer (id serial CONSTRAINT customer_pkey PRIMARY KEY, name varchar(50) NOT NULL, adress varchar(80) DEFAULT 'yok', qty int CONSTRAINT ck_qty CHECK (qty > 0), qty2 int GENERATED ALWAYS AS (qty * 2) STORED);
            CREATE INDEX ix_customer_adress ON customer (adress) WHERE adress <> 'adress';
            CREATE TABLE sale (id int PRIMARY KEY, customer_id int CONSTRAINT fk_sale REFERENCES customer(id));
            CREATE FUNCTION tf() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END';
            CREATE TRIGGER tr BEFORE UPDATE ON customer FOR EACH ROW EXECUTE FUNCTION tf();
            GRANT SELECT ON customer TO PUBLIC;
            INSERT INTO customer (name, adress, qty) VALUES ('Ayşe', 'İzmir', 3);
            """,
        DbEngine.SqlServer => """
            CREATE TABLE customer (id int IDENTITY CONSTRAINT customer_pkey PRIMARY KEY, name varchar(50) NOT NULL, adress nvarchar(80) CONSTRAINT df_a DEFAULT 'yok', qty int CONSTRAINT ck_qty CHECK (qty > 0));
            CREATE INDEX ix_customer_adress ON customer (adress);
            CREATE TABLE sale (id int CONSTRAINT pk_s PRIMARY KEY, customer_id int CONSTRAINT fk_sale REFERENCES customer(id));
            GRANT SELECT ON customer TO public;
            INSERT INTO customer (name, adress, qty) VALUES ('Ay', 'Izmir', 3);
            """,
        _ => """
            CREATE TABLE customer (id int AUTO_INCREMENT PRIMARY KEY, name varchar(50) NOT NULL, adress varchar(80) DEFAULT 'yok', qty int);
            CREATE INDEX ix_customer_adress ON customer (adress);
            CREATE TABLE sale (id int PRIMARY KEY, customer_id int, CONSTRAINT fk_sale FOREIGN KEY (customer_id) REFERENCES customer(id));
            INSERT INTO customer (name, adress, qty) VALUES ('Ayşe', 'İzmir', 3);
            """,
    };

    /// <summary>Aynı şema, yeni adlarla; address ayrıca genişliyor, qty NOT NULL oluyor.</summary>
    static string New(DbEngine e) => Old(e).Split("INSERT INTO")[0]
        .Replace("customer_id", "@fk").Replace("customer", "customers").Replace("@fk", "customer_id").Replace("adress", "address")
        .Replace("<> 'address'", "<> 'adress'").Replace("char(80)", "char(120)").Replace("qty int", "qty int NOT NULL");

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Yeniden_adlandirma_veriyi_korur_ve_geri_alinir(DbEngine e)
    {
        await using var a = await TestDb.CreateAsync(e, New(e));
        await using var b = await TestDb.CreateAsync(e, Old(e));
        var before = await b.SchemaJsonAsync();
        var cmp = SchemaComparer.Compare(await a.SchemaAsync(), await b.SchemaAsync());
        Assert.Equal(["adress>address"], cmp.Renames.Where(r => r.Kind == RenameKind.Column).Select(r => $"{r.From}>{r.To}"));
        Assert.Contains(cmp.Renames, r => r is { Kind: RenameKind.Table, From: "customer", To: "customers" });
        if (e == DbEngine.PostgreSql) Assert.Contains(cmp.Renames, r => r is { Kind: RenameKind.Sequence, To: "customers_id_seq" });
        Assert.DoesNotContain(cmp.Diffs, d => d.State != DiffState.Different && d.Key.Kind != ObjectKind.Function);

        await SchemaScriptBuilder.Build(cmp).ExecuteAsync(b.K);
        Assert.Equal("1", await b.ScalarAsync($"SELECT COUNT(*) FROM {(e == DbEngine.PostgreSql ? "public." : "")}customers WHERE address LIKE '%zmir' AND id = 1"));
        var left = SchemaComparer.Compare(await a.SchemaAsync(), await b.SchemaAsync());
        Assert.Empty(left.Diffs.SelectMany(d => d.Changes.Select(c => $"{d.Key}: {c.Description}")));

        var applied = cmp.Diffs.SelectMany(d => d.Changes).Where(c => c is { Type: ChangeType.Rename, Selected: true }).Select(c => c.Rename!).ToList();
        var undo = SchemaComparer.Compare(cmp.OriginalTarget, await b.SchemaAsync(), new() { KnownRenames = [.. applied.Select(r => r.Inverse(applied))] });
        foreach (var c in undo.Diffs.SelectMany(d => d.Changes)) c.Selected = !c.IsManual;
        await SchemaScriptBuilder.Build(undo).ExecuteAsync(b.K);
        Assert.Equal(before, await b.SchemaJsonAsync());
        Assert.Equal("1", await b.ScalarAsync($"SELECT COUNT(*) FROM {(e == DbEngine.PostgreSql ? "public." : "")}customer WHERE adress LIKE '%zmir'"));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Reddedilen_ve_secilmeyen_adlandirma(DbEngine e)
    {
        await using var a = await TestDb.CreateAsync(e, "CREATE TABLE t (id int PRIMARY KEY, email_address varchar(50), extra int)");
        await using var b = await TestDb.CreateAsync(e, "CREATE TABLE t (id int PRIMARY KEY, email varchar(50))");
        var (s, t) = (await a.SchemaAsync(), await b.SchemaAsync());
        var cmp = SchemaComparer.Compare(s, t);
        var r = Assert.Single(cmp.Renames);
        cmp.Diffs.SelectMany(d => d.Changes).First(c => c.Rename != null).Selected = false;
        var script = SchemaScriptBuilder.Build(cmp);
        Assert.True(script.IsEmpty);
        Assert.Single(script.Warnings);
        var no = SchemaComparer.Compare(s, t, new() { RejectedRenames = [r.Id] });
        Assert.Empty(no.Renames);
        Assert.Contains(no.Diffs.SelectMany(d => d.Changes), c => c.Type == ChangeType.DropColumn);
        await SchemaScriptBuilder.Build(no).ExecuteAsync(b.K);
        Assert.Equal(4, (await b.SchemaAsync()).Tables[0].Columns.Count);
    }
}
