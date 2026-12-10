using Npgsql;
using Overlay.Contracts;
using Overlay.Fields;
using Overlay.Tenancy;

namespace Overlay.Tests;

[Collection("postgres")]
public class IndexTests(PostgresFixture pg)
{
    private static readonly Labels L = new("Silt", "Label");

    private static async Task<List<string>> IndexesAsync(TenantStore store)
    {
        await using var cmd = store.Db.CreateCommand("select indexname from pg_indexes where tablename = 'customer' order by 1");
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<string>();
        while (await r.ReadAsync()) list.Add(r.GetString(0));
        return list;
    }

    private static async Task<string> ExplainAsync(TenantStore store, string where, object value)
    {
        await using var cmd = store.Db.CreateCommand($"explain (format json) select customer_no from customer where {where}");
        cmd.Parameters.Add(new NpgsqlParameter("v", value));
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<(TenantStore Store, Dictionary<string, FieldDefinition> Fields)> SeededAsync()
    {
        var store = await pg.NewTenantAsync();
        var cache = new OverlayCache();
        var fields = new Dictionary<string, FieldDefinition>();
        foreach (var add in new[]
                 {
                     new AddField(Entities.Customer, "region", L, FieldType.Option,
                         Options: [new("north", L), new("south", L), new("east", L)], Filterable: true),
                     new AddField(Entities.Customer, "credit_limit", L, FieldType.Money, Filterable: true),
                     new AddField(Entities.Customer, "contract_end", L, FieldType.Date, Filterable: true),
                     new AddField(Entities.Customer, "notes", L, FieldType.Text),
                 })
        {
            var r = await store.ExecuteSchemaCommandAsync(add, cache);
            Assert.True(r.Decision.Accepted);
            Assert.Equal(add.Filterable ? IndexManager.IndexName(r.Decision.Definition!) : null, r.IndexCreated);
            fields[add.Name] = r.Decision.Definition!;
        }

        // Bulk test data (a test fixture, not a business write): 50,000 customers, 1% in the north,
        // 1% with a high credit limit, 1% with a contract ending in 2026.
        await using var seed = store.Db.CreateCommand("""
            insert into customer (customer_no, name, currency, custom, schema_version)
            select 'C' || i, 'Customer ' || i, 'EUR',
                   jsonb_build_object(
                       'region', case when i % 100 = 0 then 'north' when i % 2 = 0 then 'south' else 'east' end,
                       'credit_limit', case when i % 100 = 1 then 900000.00 else (i % 500) * 10.50 end,
                       'contract_end', case when i % 100 = 2 then '2026-06-30' else '2030-01-01' end,
                       'notes', 'note ' || i),
                   4
            from generate_series(1, 50000) i;
            """);
        await seed.ExecuteNonQueryAsync();
        // VACUUM also flushes the GIN pending list; without it the planner prices the GIN index out.
        await using var vacuum = store.Db.CreateCommand("vacuum analyze customer");
        await vacuum.ExecuteNonQueryAsync();
        return (store, fields);
    }

    [Fact]
    public async Task Filterable_fields_get_an_index_and_others_do_not()
    {
        var (store, _) = await SeededAsync();
        Assert.Equal(
            ["customer_pkey", "ix_customer_cf_contract_end", "ix_customer_cf_credit_limit", "ix_customer_cf_region", "ix_customer_custom_gin"],
            await IndexesAsync(store));
    }

    [Fact]
    public async Task Filters_built_from_the_field_definition_use_the_expression_indexes()
    {
        var (store, f) = await SeededAsync();

        var eq = await ExplainAsync(store, CustomFilter.Compare(f["region"], "=", "v"), "north");
        Assert.Contains("\"Index Name\": \"ix_customer_cf_region\"", eq, StringComparison.Ordinal);

        var range = await ExplainAsync(store, CustomFilter.Compare(f["credit_limit"], ">=", "v"), "800000");
        Assert.Contains("\"Index Name\": \"ix_customer_cf_credit_limit\"", range, StringComparison.Ordinal);

        var date = await ExplainAsync(store, CustomFilter.Compare(f["contract_end"], "<", "v"), "2027-01-01");
        Assert.Contains("\"Index Name\": \"ix_customer_cf_contract_end\"", date, StringComparison.Ordinal);

        // The filters return the right rows, not just a nice plan.
        await using var count = store.Db.CreateCommand($"select count(*) from customer where {CustomFilter.Compare(f["credit_limit"], ">=", "v")}");
        count.Parameters.Add(new NpgsqlParameter("v", "800000"));
        Assert.Equal(500L, await count.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Containment_filters_use_the_gin_index_and_unindexed_fields_scan()
    {
        var (store, f) = await SeededAsync();
        var gin = await ExplainAsync(store, "custom @> @v::jsonb", """{"region":"north"}""");
        Assert.True(gin.Contains("\"Index Name\": \"ix_customer_custom_gin\"", StringComparison.Ordinal), gin);

        // Control: a field nobody marked filterable has no index, so the planner scans.
        var scan = await ExplainAsync(store, CustomFilter.Compare(f["notes"], "=", "v"), "note 7");
        Assert.Contains("\"Node Type\": \"Seq Scan\"", scan, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Making_a_field_filterable_later_builds_its_index()
    {
        var store = await pg.NewTenantAsync();
        var cache = new OverlayCache();
        await store.ExecuteSchemaCommandAsync(new AddField(Entities.Customer, "segment", L, FieldType.Text), cache);
        Assert.Equal(["customer_pkey"], await IndexesAsync(store));
        var r = await store.ExecuteSchemaCommandAsync(new ChangeField(Entities.Customer, "segment", Filterable: true), cache);
        Assert.Equal("ix_customer_cf_segment", r.IndexCreated);
        Assert.Contains("ix_customer_cf_segment", await IndexesAsync(store));
    }
}
