using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance.Tests;
using Npgsql;
using static NewDay.Modules.Sales.Tests.BuyerAddressKit;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> BA1–BA5 (#503): a customer has a second address line and a region,
/// trimmed and blank-is-none like its other address fields, versioned and restored with the record, and null on a record
/// stored before they existed.
/// </summary>
public sealed class CustomerAddressPartsTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    [Fact]
    public void BA1_a_new_customer_keeps_its_second_line_trimmed_and_its_region_and_the_simulation_shows_that_record_and_writes_nothing()
    {
        // [SCENARIO] BA1
        var kernel = Books();
        var create = Create(CFull with { Street2 = "  Korpus B ", Region = " Harju maakond " });

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(create));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Null(kernel.State<CustomerState>(C));
        Assert.DoesNotContain(kernel.RecordVersions, v => v.Record == C);

        Ok(kernel, create);

        var state = StateOf(kernel, C);
        Assert.Equal(CFullStreet2, PartsOf(state));
        Assert.Equal(1L, state.Version);
        var shown = Assert.Single(simulated.Records, r => r.Record == C);
        Assert.Equal((1L, Json(state)), (shown.Version, Json(shown.State)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BA2_a_blank_second_line_or_region_is_none(string blank)
    {
        // [SCENARIO] BA2, on create and on update ("null or blank clears", Public signatures).
        var kernel = Books(Create(CFull with { Street2 = blank, Region = blank }), Create(CFullStreet2, CustomerD));

        Ok(kernel, new UpdateCustomer(Id(), CustomerD, Street2: Optional.Of(blank), Region: Optional.Of(blank)));

        var (created, updated) = (StateOf(kernel, C), StateOf(kernel, D));
        Assert.Equal(((string?)null, (string?)null), (created.Street2, created.Region));
        Assert.Equal(((string?)null, (string?)null, 2L), (updated.Street2, updated.Region, updated.Version));
    }

    [Fact]
    public void BA3_an_update_changes_the_field_it_gives_clears_on_null_and_keeps_what_it_leaves_out()
    {
        // [SCENARIO] BA3
        var kernel = Books(Create(CFullStreet2));
        var v1 = StateOf(kernel, C);
        Assert.Equal(CFullStreet2, PartsOf(v1)); // guards the setup

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Region: Optional.Of(" Tartu maakond ")));
        Assert.Equal(v1 with { Region = "Tartu maakond", Version = 2 }, StateOf(kernel, C));

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Street2: Optional.Clear<string?>()));
        Assert.Equal(v1 with { Region = "Tartu maakond", Street2 = null, Version = 3 }, StateOf(kernel, C));

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Phone: Optional.Of("5123 4567")));
        Assert.Equal(v1 with { Region = "Tartu maakond", Street2 = null, Phone = "5123 4567", Version = 4 }, StateOf(kernel, C));
    }

    [Fact]
    public void BA4_restoring_a_version_brings_back_its_second_line_and_region_as_a_new_version()
    {
        // [SCENARIO] BA4
        var kernel = Books(Create(CFullStreet2));
        var v1 = StateOf(kernel, C);
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Street2: Optional.Clear<string?>(), Region: Optional.Clear<string?>()));
        Assert.Equal(CFull with { Region = null }, PartsOf(StateOf(kernel, C)));

        Ok(kernel, new RestoreCustomerVersion(Id(), CustomerC, 1));

        Assert.Equal(v1 with { Version = 3 }, StateOf(kernel, C));
        Assert.Equal(CFullStreet2, PartsOf(StateOf(kernel, C)));
    }

    /// <summary>A customer's record exactly as the event store held it before this change (no <c>street2</c>, no <c>region</c>). Never edit: it is the old contract.</summary>
    private const string StoredOldCustomerJson = """
        {"customerId":"00000000-0000-4000-8000-00000000c0c1","name":"Acme OÜ","postingGroup":"DOMESTIC","paymentTermsDays":14,"registrationNumber":"10000001","vatNumber":"EE100000001","address":"Tartu mnt 1","version":1,"vatTreatment":"domestic","pendingVatTreatment":null,"number":"C-0001","email":null,"phone":null,"contactName":null,"postalCode":"10115","city":"Tallinn","countryCode":"EE","languageCode":null,"blocked":false,"custom":null,"naturalPerson":null}
        """;

    [Fact]
    public void BA5_a_record_stored_before_this_change_reads_with_both_null_and_its_other_values_as_stored()
    {
        // [SCENARIO] BA5, the read: nothing is migrated.
        var read = JsonSerializer.Deserialize<CustomerState>(StoredOldCustomerJson, KernelJson.Options)!;

        Assert.Equal(new BuyerParts("Tartu mnt 1", null, "10115", "Tallinn", null, "EE"), PartsOf(read));
        Assert.Equal((CustomerName, "10000001", "EE100000001", "C-0001", 1L), (read.Name, read.RegistrationNumber, read.VatNumber, read.Number, read.Version));
    }

    [Fact]
    public async Task BA5_on_postgresql_an_update_of_the_phone_of_an_old_record_changes_only_the_phone()
    {
        // [SCENARIO] BA5 on the real store: the two members are taken out of the stored record, as a record written before
        // the upgrade has it.
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var given in new Command[] { NewCompany(), ApplyPack(), Create(CFullStreet2) })
        {
            await ExecAsync(pg, given);
        }

        var written = (await pg.StateAsync<CustomerState>(C, Ct))!;
        Assert.Equal(CFullStreet2, PartsOf(written)); // guards the setup: the new record holds both, so taking them out matters
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var strip = new NpgsqlCommand("UPDATE stream SET state = state - 'street2' - 'region' WHERE category = @category AND key = @key", connection);
            strip.Parameters.AddWithValue("category", C.Category);
            strip.Parameters.AddWithValue("key", C.Key);
            Assert.Equal(1, await strip.ExecuteNonQueryAsync(Ct));
        }

        var old = (await pg.StateAsync<CustomerState>(C, Ct))!;
        Assert.Equal(written with { Street2 = null, Region = null }, old);

        await ExecAsync(pg, new UpdateCustomer(Id(), CustomerC, Phone: Optional.Of("5123 4567")));

        Assert.Equal(old with { Phone = "5123 4567", Version = 2 }, await pg.StateAsync<CustomerState>(C, Ct));
    }

    private static async Task ExecAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
    }
}
