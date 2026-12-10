using System.Text.Json.Nodes;
using Npgsql;
using Overlay.Contracts;
using Overlay.Fields;
using Overlay.Tenancy;

namespace Overlay.Tests;

[Collection("postgres")]
public class StoreTests(PostgresFixture pg)
{
    private static readonly Labels L = new("Silt", "Label");

    private static CreateCustomer Customer(string no, JsonObject? custom = null) => new(no, "Name", null, "EUR", custom);

    private static async Task Accept(TenantStore store, object command, OverlayCache cache)
    {
        var r = await store.ExecuteSchemaCommandAsync(command, cache);
        Assert.True(r.Decision.Accepted, string.Join("; ", r.Decision.Errors));
    }

    /// <summary>The overlay as it was at a given tenant schema version, rebuilt from the version history.</summary>
    private static TenantOverlay OverlayAt(string tenant, IReadOnlyList<FieldDefinition> history, long version) =>
        new(tenant, version, SchemaDecider.Latest(history.Where(d => d.SchemaVersion <= version)));

    [Fact]
    public async Task Add_field_invalidates_the_cache_and_the_next_command_sees_the_field()
    {
        var store = await pg.NewTenantAsync();
        var cache = new OverlayCache();
        Assert.Equal("custom.unknown-field",
            (await store.CreateCustomerAsync(Customer("C1", new JsonObject { ["tier"] = "gold" }), cache)).Errors.Single().Code);
        Assert.True(cache.TryGet(store.Tenant, out var before));
        Assert.Equal(0, before.Version);

        await Accept(store, new AddField(Entities.Customer, "tier", L, FieldType.Text), cache);
        Assert.False(cache.TryGet(store.Tenant, out _));

        var r = await store.CreateCustomerAsync(Customer("C1", new JsonObject { ["tier"] = "gold" }), cache);
        Assert.True(r.Committed, string.Join("; ", r.Errors));
        Assert.Equal((1L, 0), (r.SchemaVersion, r.Revalidations));
        Assert.True(cache.TryGet(store.Tenant, out var after));
        Assert.Equal(1, after.Version);
        Assert.Equal("gold", (await store.CustomersAsync()).Single().Custom["tier"]!.GetValue<string>());
    }

    [Fact]
    public async Task Field_versions_are_kept_and_removing_a_field_hides_it_but_keeps_the_data()
    {
        var store = await pg.NewTenantAsync();
        var cache = new OverlayCache();
        await Accept(store, new AddField(Entities.Customer, "tier", L, FieldType.Text), cache);
        Assert.True((await store.CreateCustomerAsync(Customer("C1", new JsonObject { ["tier"] = "gold" }), cache)).Committed);
        await Accept(store, new ChangeField(Entities.Customer, "tier", Labels: new("Tase", "Tier")), cache);
        await Accept(store, new RemoveField(Entities.Customer, "tier"), cache);

        var history = await store.HistoryAsync();
        Assert.Equal([(1, false, 1L), (2, false, 2L), (3, true, 3L)], history.Select(d => (d.Version, d.Hidden, d.SchemaVersion)));
        Assert.Equal("Tier", history[1].Labels.En);

        // Hidden: out of the schema, new values refused, the stored value is still there.
        var overlay = await store.LoadOverlayAsync();
        Assert.Empty(overlay.CommandSchema(typeof(CreateCustomer))["properties"]!["custom"]!["properties"]!.AsObject());
        var refused = await store.CreateCustomerAsync(Customer("C2", new JsonObject { ["tier"] = "silver" }), cache);
        Assert.Equal("custom.field-hidden", refused.Errors.Single().Code);
        Assert.Equal("gold", (await store.CustomersAsync()).Single().Custom["tier"]!.GetValue<string>());

        // Restore brings it back with its old type and the name was never reusable meanwhile.
        Assert.Equal("schema.field-name-reserved",
            (await store.ExecuteSchemaCommandAsync(new AddField(Entities.Customer, "tier", L, FieldType.Number), cache)).Decision.Errors.Single().Code);
        await Accept(store, new RestoreField(Entities.Customer, "tier"), cache);
        Assert.True((await store.CreateCustomerAsync(Customer("C2", new JsonObject { ["tier"] = "silver" }), cache)).Committed);
    }

    [Fact]
    public async Task Field_history_is_append_only()
    {
        var store = await pg.NewTenantAsync();
        await Accept(store, new AddField(Entities.Customer, "tier", L, FieldType.Text), new OverlayCache());
        await using var update = store.Db.CreateCommand("update custom_field set hidden = true");
        var e = await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync());
        Assert.Contains("append-only", e.MessageText, StringComparison.Ordinal);
        await using var delete = store.Db.CreateCommand("delete from custom_field");
        await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task A_refused_schema_command_changes_nothing()
    {
        var store = await pg.NewTenantAsync();
        var cache = new OverlayCache();
        var r = await store.ExecuteSchemaCommandAsync(new AddField(Entities.Customer, "Bad Name", L, FieldType.Text), cache);
        Assert.False(r.Decision.Accepted);
        Assert.Equal(0, r.SchemaVersion);
        Assert.Empty(await store.HistoryAsync());
        Assert.Equal(0, (await store.LoadOverlayAsync()).Version);
    }

    [Fact]
    public async Task Another_process_with_a_stale_cache_revalidates_at_commit()
    {
        var store = await pg.NewTenantAsync();
        var nodeA = new OverlayCache();
        var nodeB = new OverlayCache(); // never told about schema changes
        await Accept(store, new AddField(Entities.Customer, "tier", L, FieldType.Text), nodeA);
        Assert.True((await store.CreateCustomerAsync(Customer("C1"), nodeB)).Committed); // B caches version 1

        // A adds a required field. B's cached overlay does not know it.
        await Accept(store, new AddField(Entities.Customer, "vat_group", L, FieldType.Text, new FieldConstraints(Required: true)), nodeA);
        var refused = await store.CreateCustomerAsync(Customer("C2"), nodeB);
        Assert.Equal("custom.required", refused.Errors.Single().Code);
        Assert.Equal((2L, 1, 1), (refused.SchemaVersion, refused.Revalidations, refused.InsertMismatches));

        // A adds another field; B's cache is stale again and must not refuse a value for it.
        await Accept(store, new AddField(Entities.Customer, "segment", L, FieldType.Text), nodeA);
        var ok = await store.CreateCustomerAsync(Customer("C3", new JsonObject { ["vat_group"] = "A", ["segment"] = "retail" }), nodeB);
        Assert.True(ok.Committed, string.Join("; ", ok.Errors));
        // Caught when confirming the refusal, before any insert.
        Assert.Equal((3L, 1, 0), (ok.SchemaVersion, ok.Revalidations, ok.InsertMismatches));
        Assert.True(nodeB.TryGet(store.Tenant, out var b));
        Assert.Equal(3, b.Version);
    }

    [Fact]
    public async Task Stale_overlay_is_caught_by_the_version_check_on_insert()
    {
        var store = await pg.NewTenantAsync();
        var cache = new OverlayCache();
        await Accept(store, new AddField(Entities.Customer, "tier", L, FieldType.Text), cache);
        // Plant an outdated overlay (version 0, no fields) as if the cache had missed the invalidation.
        var stale = new OverlayCache();
        stale.Offer(TenantOverlay.Empty(store.Tenant));
        await Accept(store, new AddField(Entities.Customer, "region", L, FieldType.Text, new FieldConstraints(Required: true)), cache);

        // Valid under the stale overlay, invalid under the current one: must be refused.
        var r = await store.CreateCustomerAsync(Customer("C1"), stale);
        Assert.Equal("custom.required", r.Errors.Single().Code);
        Assert.Equal(1, r.InsertMismatches);
        Assert.Empty(await store.CustomersAsync());
    }

    [Fact]
    public async Task Without_the_version_check_a_stale_overlay_commits_and_the_audit_catches_it()
    {
        // Mutation test: proves the audit column used below is not circular.
        var store = await pg.NewTenantAsync();
        var cache = new OverlayCache();
        await Accept(store, new AddField(Entities.Customer, "tier", L, FieldType.Text), cache);
        await Accept(store, new AddField(Entities.Customer, "region", L, FieldType.Text, new FieldConstraints(Required: true)), cache);
        var stale = new OverlayCache();
        stale.Offer(TenantOverlay.Empty(store.Tenant));

        store.DisableVersionCheck = true;
        Assert.True((await store.CreateCustomerAsync(Customer("C1"), stale)).Committed);
        var row = (await store.CustomersAsync()).Single();
        Assert.Equal((0L, 2L), (row.SchemaVersion, row.VersionAtInsert));
    }

    [Fact]
    public async Task A_restored_database_that_reuses_a_version_number_is_still_caught()
    {
        var store = await pg.NewTenantAsync();
        var node = new OverlayCache();
        await Accept(store, new AddField(Entities.Customer, "tier", L, FieldType.Text), node);
        Assert.True((await store.CreateCustomerAsync(Customer("C1", new JsonObject { ["tier"] = "a" }), node)).Committed); // node caches v1 = {tier}

        // Point-in-time restore to before the add-field, then a different field becomes version 1.
        await using (var restore = store.Db.CreateCommand("""
            alter table custom_field disable trigger custom_field_append_only;
            delete from custom_field;
            alter table custom_field enable trigger custom_field_append_only;
            update schema_version set version = 0, change_id = gen_random_uuid();
            """))
            await restore.ExecuteNonQueryAsync();
        await Accept(store, new AddField(Entities.Customer, "segment", L, FieldType.Text), new OverlayCache());

        var r = await store.CreateCustomerAsync(Customer("C2", new JsonObject { ["tier"] = "b" }), node);
        Assert.Equal("custom.unknown-field", r.Errors.Single().Code);
        Assert.Equal(1, r.InsertMismatches);
        Assert.True(node.TryGet(store.Tenant, out var now));
        Assert.True(now.Entity(Entities.Customer).TryGetField("segment", out _));
    }

    [Fact]
    public async Task A_restore_to_a_lower_version_is_adopted_after_one_mismatch()
    {
        var store = await pg.NewTenantAsync();
        await Accept(store, new AddField(Entities.Customer, "tier", L, FieldType.Text), new OverlayCache());
        await Accept(store, new AddField(Entities.Customer, "segment", L, FieldType.Text), new OverlayCache());
        // This process last saw version 5 (with other fields) before the database was restored to version 2.
        var node = new OverlayCache();
        node.Offer(new TenantOverlay(store.Tenant, 5, [], Guid.NewGuid()));

        var first = await store.CreateCustomerAsync(Customer("C1", new JsonObject { ["tier"] = "a" }), node);
        Assert.True(first.Committed, string.Join("; ", first.Errors));
        Assert.True(node.TryGet(store.Tenant, out var adopted));
        Assert.Equal(2, adopted.Version);

        var second = await store.CreateCustomerAsync(Customer("C2", new JsonObject { ["segment"] = "b" }), node);
        Assert.True(second.Committed);
        Assert.Equal(0, second.InsertMismatches + second.Revalidations);
    }

    /// <summary>
    /// Concurrent add-field from 4 writers while 8 command writers on two "processes" create
    /// customers with values for fields that may or may not exist yet. Process A's cache is
    /// invalidated by its own add-fields; process B's never is. Every stored row must have been
    /// validated against the schema version its insert statement saw (recorded by a trigger,
    /// independently of the command path), and both caches must reach the final version.
    /// </summary>
    [Fact]
    public async Task Concurrent_add_field_never_lets_a_command_commit_against_the_wrong_schema()
    {
        var store = await pg.NewTenantAsync();
        var nodeA = new OverlayCache();
        var nodeB = new OverlayCache();
        const int adders = 4, fieldsEach = 10, writers = 8, commandsEach = 60;

        AddField Plan(int w, int i) => (i % 3) switch
        {
            0 => new AddField(Entities.Customer, $"f{w}_{i}", L, FieldType.Number, new FieldConstraints(Max: 100, Scale: 0)),
            1 => new AddField(Entities.Customer, $"f{w}_{i}", L, FieldType.YesNo, new FieldConstraints(Required: true), Default: false),
            _ => new AddField(Entities.Customer, $"f{w}_{i}", L, FieldType.Text, new FieldConstraints(MaxLength: 5)),
        };

        using var start = new ManualResetEventSlim();
        var addTasks = Enumerable.Range(0, adders).Select(w => Task.Run(async () =>
        {
            start.Wait();
            for (var i = 0; i < fieldsEach; i++) await Accept(store, Plan(w, i), nodeA);
        }));
        var mismatches = 0;
        var committed = 0;
        var cmdTasks = Enumerable.Range(0, writers).Select(w => Task.Run(async () =>
        {
            start.Wait();
            var rnd = new Random(w);
            var cache = w % 2 == 0 ? nodeA : nodeB;
            for (var i = 0; i < commandsEach; i++)
            {
                // Every fifth command has no custom values: valid under any overlay, so a stale
                // one reaches the insert and must be caught there.
                var custom = new JsonObject();
                for (var k = 0; k < (i % 5 == 0 ? 0 : 3); k++)
                {
                    int fw = rnd.Next(adders), fi = rnd.Next(fieldsEach);
                    custom[$"f{fw}_{fi}"] = (fi % 3) switch { 0 => rnd.Next(0, 101), 1 => true, _ => "abc" };
                }
                var r = await store.CreateCustomerAsync(Customer($"W{w}-{i}", custom), cache);
                Interlocked.Add(ref mismatches, r.InsertMismatches);
                if (r.Committed) Interlocked.Increment(ref committed);
                else Assert.All(r.Errors, e => Assert.Equal("custom.unknown-field", e.Code));
            }
        }));
        start.Set();
        await Task.WhenAll([.. addTasks, .. cmdTasks]);

        // One more command per process after the last add-field: both must see the final version.
        Assert.True((await store.CreateCustomerAsync(Customer("final-a"), nodeA)).Committed);
        var finalB = await store.CreateCustomerAsync(Customer("final-b"), nodeB);
        Assert.True(finalB.Committed);
        Assert.Equal(adders * fieldsEach, finalB.SchemaVersion);

        var history = await store.HistoryAsync();
        Assert.Equal(adders * fieldsEach, history.Count);
        Assert.Equal(Enumerable.Range(1, adders * fieldsEach).Select(i => (long)i), history.Select(d => d.SchemaVersion).Order());

        var rows = await store.CustomersAsync();
        Assert.Equal(committed + 2, rows.Count);
        foreach (var row in rows)
        {
            // The property: validated against the schema the insert statement saw.
            Assert.True(row.SchemaVersion == row.VersionAtInsert,
                $"{row.CustomerNo} validated at v{row.SchemaVersion}, inserted at v{row.VersionAtInsert}");
            // And the stored value is valid at that version with defaults filled in (snapshot-consistent loads).
            var at = OverlayAt(store.Tenant, history, row.SchemaVersion);
            var check = CommandValidator.Validate(Customer(row.CustomerNo, row.Custom), at);
            Assert.True(check.IsValid, $"{row.CustomerNo} at v{row.SchemaVersion}: {string.Join("; ", check.Errors)}");
            foreach (var f in at.Entity(Entities.Customer).Active.Where(f => f.Definition.Default is not null))
                Assert.True(row.Custom.ContainsKey(f.Name), $"{row.CustomerNo} at v{row.SchemaVersion} lacks defaulted {f.Name}");
        }
        Assert.True(mismatches > 0, "the insert-time version check never fired: the race was not exercised");
        Assert.True(committed > 0 && committed < writers * commandsEach, $"committed {committed}");
    }
}

