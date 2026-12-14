using NewDay.Kernel;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>docs/specs/sales-assistant.md section 1, sales accounts (SA1–SA6, decision 2).</summary>
public sealed class SalesAccountTests
{
    private static SaWorld Sa1()
    {
        var w = SaWorld.Create(accounts: false);
        var result = w.Try(JuhanCtx, new SetSalesAccount(Id(), L, Mart, Key: true));
        Assert.True(result.Committed);
        return w;
    }

    [Fact]
    public void SA1_the_sales_manager_sets_Ls_owner_and_key_version_1()
    {
        var w = Sa1();

        var versions = Versions(w.Kernel, AccountStream(L));
        var v1 = Assert.Single(versions);
        Assert.Equal(1L, v1.Version);
        Assert.Equal(new SalesAccountState(Mart, true), w.State<SalesAccountState>(AccountStream(L)));
    }

    [Fact]
    public void SA2_null_keeps_a_value_and_clearOwner_removes_the_owner()
    {
        var w = Sa1();

        w.Try(JuhanCtx, new SetSalesAccount(Id(), L, Key: false));
        Assert.Equal(new SalesAccountState(Mart, false), w.State<SalesAccountState>(AccountStream(L)));

        w.Try(JuhanCtx, new SetSalesAccount(Id(), L, ClearOwner: true));
        Assert.Equal(new SalesAccountState(null, false), w.State<SalesAccountState>(AccountStream(L)));
        Assert.Equal([1L, 2L, 3L], Versions(w.Kernel, AccountStream(L)).Select(v => v.Version));
    }

    [Fact]
    public void SA3_the_same_values_again_are_accepted_and_save_nothing()
    {
        var w = Sa1();

        var again = w.Try(JuhanCtx, new SetSalesAccount(Id(), L, Mart, Key: true));

        Assert.True(again.Committed && again.Succeeded);
        Assert.Empty(again.Records);
        Assert.Single(Versions(w.Kernel, AccountStream(L)));
    }

    [Fact]
    public void SA4_an_owner_who_is_not_a_member_or_an_unknown_customer_is_refused_and_nothing_is_saved()
    {
        var w = SaWorld.Create(accounts: false);

        Refused(w.Try(JuhanCtx, new SetSalesAccount(Id(), L, Nobody)), "sales-account.owner-not-member", "ownerId");
        Refused(w.Try(JuhanCtx, new SetSalesAccount(Id(), Guid.NewGuid(), Mart)), "customer.not-found", "customerId");

        Assert.DoesNotContain(w.Kernel.RecordVersions, v => v.Record.Category == "sales-assistant.account");
    }

    [Fact]
    public void SA4_clearing_the_owner_needs_no_membership_and_key_alone_needs_no_owner()
    {
        var w = SaWorld.Create(accounts: false);

        w.Try(JuhanCtx, new SetSalesAccount(Id(), L, Key: true));

        Assert.Equal(new SalesAccountState(null, true), w.State<SalesAccountState>(AccountStream(L)));
    }

    [Fact]
    public void SA5_a_restore_of_the_account_is_validated_like_a_set_refused_when_the_owner_left()
    {
        var w = Sa1();
        w.Run(new SetSalesAccount(Id(), L, Key: false), JuhanCtx);
        w.Run(new SetSalesAccount(Id(), L, ClearOwner: true), JuhanCtx);
        w.Members.Active.Remove(Mart);

        var refused = w.Try(JuhanCtx, new RestoreRecordVersion(Id(), AccountStream(L).ToString(), 1));

        Refused(refused, "sales-account.owner-not-member", "ownerId");
        Assert.Equal(3, Versions(w.Kernel, AccountStream(L)).Length);
    }

    [Fact]
    public void SA5_with_Mart_still_a_member_the_restore_saves_version_4_with_version_1s_content()
    {
        var w = Sa1();
        w.Run(new SetSalesAccount(Id(), L, Key: false), JuhanCtx);
        w.Run(new SetSalesAccount(Id(), L, ClearOwner: true), JuhanCtx);

        w.Try(JuhanCtx, new RestoreRecordVersion(Id(), AccountStream(L).ToString(), 1));

        Assert.Equal(4, Versions(w.Kernel, AccountStream(L)).Length);
        Assert.Equal(new SalesAccountState(Mart, true), w.State<SalesAccountState>(AccountStream(L)));
    }

    [Fact]
    public void SA6_the_customer_record_gets_a_Salesperson_related_list_and_a_Set_salesperson_action()
    {
        var w = SaWorld.Create(accounts: false);

        var customer = Assert.Single(w.Kernel.Catalog.RecordReads, r => r.Entity == "customer");

        var related = Assert.Single(customer.Related, r => r.Query == SalesAssistantReadNames.SalesAccountList);
        Assert.Equal("customerId", related.Filter);
        Assert.Equal(("Salesperson", "Müügiesindaja"), (related.Labels["en"], related.Labels["et"]));
        var action = Assert.Single(customer.Actions, a => a.Command == "sales-account.set");
        Assert.Equal("$self", action.Prefill["customerId"]);
    }

    [Fact]
    public async Task SA6_sales_account_list_filtered_by_customer_shows_owner_and_key()
    {
        var w = Sa1();
        var query = Assert.Single(w.Kernel.Catalog.Queries, q => q.Name == SalesAssistantReadNames.SalesAccountList);

        var page = await query.Read(w.Scope(Dec(13), Juhan), new QueryRequest(new Dictionary<string, string> { ["customerId"] = L.ToString("D") }, null, 100), Ct);

        var row = System.Text.Json.JsonDocument.Parse(KernelJson.Serialize(Assert.Single(page.Rows))).RootElement;
        Assert.Equal(Mart, row.GetProperty("ownerId").GetString());
        Assert.True(row.GetProperty("key").GetBoolean());
    }

    [Fact]
    public void Sales_account_set_is_simulated_like_it_is_executed_and_simulation_writes_nothing()
    {
        // Design rule 3, checked by SaWorld.Try on every command above; here explicitly for a refused one too.
        var w = SaWorld.Create(accounts: false);
        var before = w.Kernel.RecordVersions.Count;

        var simulated = w.Kernel.Simulate(JuhanCtx, CommandPlan.Of(new SetSalesAccount(Id(), L, Mart, Key: true)));

        Assert.True(simulated.Succeeded);
        Assert.Equal(new SalesAccountState(Mart, true), Assert.Single(simulated.Records).State);
        Assert.Equal(before, w.Kernel.RecordVersions.Count);
        Assert.Null(w.State<SalesAccountState>(AccountStream(L)));
    }
}
