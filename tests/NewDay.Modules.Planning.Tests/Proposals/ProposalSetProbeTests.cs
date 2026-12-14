using NewDay.Kernel;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// #745 review M1 on a real free-form record: a proposal set's id is free text keyed as sent (<c>{company}:{setId}</c>,
/// the id a lower-case GUID when the caller gives none). Its read finds the set by that id only, so the record
/// registry's existence probe must not normalise a GUID-shaped id for this type: an upper-case or "N" spelling is no
/// record, by the read and by the probe alike.
/// </summary>
public sealed class ProposalSetProbeTests
{
    [Fact]
    public async Task A_proposal_set_with_a_guid_id_is_located_by_that_id_and_not_by_another_spelling_of_the_guid()
    {
        // [SCENARIO] #745 review M1: save set "{lower-case GUID}"; the probe finds it by that id at the read's stream; in
        // upper case or "N" format the read finds nothing and the probe agrees (null).
        var (k, _, _, _) = await Mrp70Async();
        var guid = Guid.NewGuid();
        var setId = guid.ToString("D");
        Commit(k, Save([DoorP1()], setId: setId), G);
        var record = k.Catalog.RecordReads.Single(r => r.Entity == SetEntity);
        var scope = ScopeOf(k, AsOf);
        Assert.False(record.GuidIds);

        foreach (var asked in new[] { setId, setId.ToUpperInvariant(), guid.ToString("N") })
        {
            var read = await record.Read(scope, asked, PlanningKit.Ct);
            var located = await record.LocateAsync(scope, asked, PlanningKit.Ct);

            Assert.True(read?.Stream == located, $"Set id '{asked}': the read names {read?.Stream}, the probe {located}.");
        }

        Assert.Equal(SetStream(setId), await record.LocateAsync(scope, setId, PlanningKit.Ct));
        Assert.Null(await record.LocateAsync(scope, setId.ToUpperInvariant(), PlanningKit.Ct));
    }
}
