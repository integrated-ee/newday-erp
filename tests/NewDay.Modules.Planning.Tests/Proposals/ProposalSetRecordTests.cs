using NewDay.Kernel;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/planning.md §7 "The set record" and the list <c>planning.proposal-set-list</c> (MRP82, MRP83 on the read
/// side): the header, the record actions <i>Accept</i> / <i>Discard</i> (plain record actions, shown while the set is
/// <c>saved</c>), the list's filters (status, location, origin) and its order (newest first).
/// </summary>
public sealed class ProposalSetRecordTests
{
    [Fact]
    public void MRP83_the_set_record_offers_Accept_and_Discard_while_the_set_is_saved()
    {
        // [SCENARIO] MRP83: "Accept is a plain record action … Both actions are hidden once the set is not saved". Labels:
        // Accept / Kinnita, Discard / Loobu.
        var (k, _) = Mrp51();
        var record = k.Catalog.RecordReads.Single(r => r.Entity == SetEntity);

        var actions = record.Actions.ToDictionary(a => a.Command, StringComparer.Ordinal);

        Assert.Equal([AcceptName, DiscardName], actions.Keys.Order(StringComparer.Ordinal));
        foreach (var (command, en, et) in new[] { (AcceptName, "Accept", "Kinnita"), (DiscardName, "Discard", "Loobu") })
        {
            var action = actions[command];
            Assert.Equal(("status", "saved"), (action.WhenField, action.WhenEquals));
            Assert.Equal("setId", action.Prefill.GetValueOrDefault("setId"));
            Assert.Equal((en, et), (action.Labels?.GetValueOrDefault("en"), action.Labels?.GetValueOrDefault("et")));
            Assert.Null(action.Each);
        }
    }

    [Fact]
    public async Task MRP83_an_unknown_set_has_no_record()
    {
        // [SCENARIO] The set record: GET /records/planning-proposal-set/{id} of no set is not found.
        var (k, _) = Mrp51();

        Assert.Null(await SetRecordAsync(k, "NO-SUCH"));
    }

    [Fact]
    public async Task MRP82_the_record_header_shows_the_number_status_actor_date_location_scope_and_basis()
    {
        // [SCENARIO] MRP82 / The set record header.
        var (k, _, save, _) = await Mrp70Async();

        var record = await SetAsync(k, "S1");

        Assert.Equal(("S1", "PLN-1", "saved", "2026-12-07", Plant, save.Basis), (Txt(record, "setId"), Txt(record, "no"), Txt(record, "status"), Txt(record, "asOf"), Txt(record, "locationCode"), Opt(record, "basis")));
        var scope = record["scope"]!.AsObject();
        Assert.Equal(($"[\"{Door}\"]", 90m), (scope["itemNo"]!.ToJsonString(), Num(scope, "horizonDays")));
        Assert.Equal(["P-1", "P-2", "P-3"], Arr(record, "proposals").Select(p => Txt(p, "id")));
        Assert.Empty(Arr(record, "createdOrders"));
    }

    [Fact]
    public async Task MRP83_the_list_is_newest_first_and_filters_by_status_location_and_origin()
    {
        // [SCENARIO] The list planning.proposal-set-list: "filters status and location, newest first"; X2 adds origin.
        var (k, _, _, _) = await Mrp70Async();
        Commit(k, Save([DoorP1()], setId: "S2"), G);
        Commit(k, Save([Purchase("P-1", Coil1000, V1, 30m, Dec(7), Dec(17), 16.00m, "EUR")], setId: "ST", location: Store), G);
        Commit(k, Save([DoorP1()], setId: "X1", source: "acme-aps"), AcmeAps);
        Accept(k, "S1");
        Commit(k, new DiscardProposals(Id(), "S2"), PWithReason("re-plan"));

        Assert.Equal(["X1", "ST", "S2", "S1"], (await SetListAsync(k)).Select(r => Txt(r, "setId")));
        Assert.Equal(["X1 PLN-4 saved external", "ST PLN-3 saved external", "S2 PLN-2 discarded external", "S1 PLN-1 accepted plan"],
            (await SetListAsync(k)).Select(r => $"{Txt(r, "setId")} {Txt(r, "no")} {Txt(r, "status")} {Txt(r, "origin")}"));
        Assert.Equal(["X1", "ST"], (await SetListAsync(k, ("status", "saved"))).Select(r => Txt(r, "setId")));
        Assert.Equal(["S1"], (await SetListAsync(k, ("status", "accepted"))).Select(r => Txt(r, "setId")));
        Assert.Equal(["ST"], (await SetListAsync(k, ("locationCode", Store))).Select(r => Txt(r, "setId")));
        Assert.Equal(["X1", "S2", "S1"], (await SetListAsync(k, ("locationCode", Plant))).Select(r => Txt(r, "setId")));
    }
}
