using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Review m4 of PR #836 (#358, ADR 0061): the contract record shows its bill-from, the record's <i>Change</i> prefills it,
/// and <c>contract.update</c> checks a bill-from (spec C42–C44: a period start of the contract, and the first period to bill
/// not ending before the first open accounting period) only when it differs from the stored one, as <c>project.update</c>
/// checks only the lines that changed (#360). For a bill-from that changes, C44 and open question 15 ("the check runs only
/// when bill-from is given, so closing a year never blocks other changes") hold as before. The scenarios, quoted for the PR:
/// <list type="bullet">
/// <item><b>CE6.</b> Given CT-1 (monthly from 1 Nov 2026) billed from 1 Dec 2026. When its record is read. Then it shows
/// bill-from 2026-12-01, the Edit action prefills <c>billFrom</c> from it, and the Edit sent unchanged carries bill-from
/// 1 Dec and saves nothing. CT-2, without a bill-from, reads none, and its Edit leaves bill-from out.</item>
/// <item><b>CE7.</b> Given CT-T (monthly from 1 Dec 2025) billed from 1 Jan 2026, January closed since (C44). When Edit is
/// sent with the bill-from it prefilled, unchanged or with only the description changed, or <c>contract.update</c> gives
/// just the stored bill-from. Then the unchanged one and the bare bill-from save nothing and the description change is
/// accepted (version 2, still billed from 1 Jan 2026): a bill-from sent back as stored is not checked again. Changed, it is
/// checked: 1 Dec 2025 → <c>contract.first-period-not-open</c> on <c>billFrom</c>; 1 Feb 2026 → accepted. Sent as stored
/// is the same as left out: on CT-1 billed from 1 Dec 2026, an Edit ending the contract on 30 Nov 2026 (before billing
/// starts) is accepted, and the 1 Dec run bills nothing.</item>
/// <item><b>CE8.</b> Given CT-1 billed from 1 Dec 2026. When Edit clears bill-from (sends null). Then it is accepted
/// (version 2, no bill-from, the record shows none) and the 1 Nov run bills November. Clearing is a change and is checked:
/// on CT-T it is refused <c>contract.first-period-not-open</c> on <c>billFrom</c> (the first period, December 2025, ends
/// before the first open period) and nothing changes.</item>
/// </list>
/// <para>
/// The "form" is <see cref="AsTheEditFormSendsIt"/>, the helper of <see cref="ContractEditTests"/>: it copies each prefill
/// source by name, keeps only the command's line members, sends a reference as its id and leaves out what the record does
/// not have. The web half is web/src/shell/contractBillFrom.test.tsx.
/// </para>
/// </summary>
public sealed class ContractEditBillFromTests
{
    private const string CtT = "CT-T";

    /// <summary>CT-1 of the contracts spec, billed from 1 Dec 2026.</summary>
    private static CreateContract Ct1BilledFromDecember() => Ct1Contract() with { BillFrom = Dec(1) };

    /// <summary>CT-T of C44: monthly from 1 Dec 2025, onboarded with bill-from 1 Jan 2026.</summary>
    private static CreateContract CtTContract() =>
        new(Id(), CtT, CustomerC, "Onboarded hosting", D(2025, 12, 1), BillingInterval.Monthly, BillingTiming.InAdvance, [Line("Hosting", 1m, 49.90m)], BillFrom: D(2026, 1, 1));

    /// <summary>CT-T with January 2026 closed: its stored bill-from's period now ends before the first open period.</summary>
    private static InMemoryKernel ClosedJanuaryKernel() => NewKernel(CtTContract(), new ClosePeriod(Id(), D(2026, 1, 1)));

    // --- CE6: the record shows bill-from and Edit prefills it ------------------------------------------------------------

    [Fact]
    public async Task CE6_the_record_shows_the_stored_bill_from_and_edit_prefills_it()
    {
        // [SCENARIO] CE6
        var kernel = NewKernel(Ct1BilledFromDecember(), Ct2Contract());
        var snapshot = await ReadAsync(kernel, Ct1);

        Assert.Equal("2026-12-01", Values(snapshot).GetProperty("billFrom").GetString());
        Assert.Equal(Dec(1), Assert.IsType<ContractView>(snapshot.Values).BillFrom);
        Assert.Equal("billFrom", Assert.Single(ContractRecord(kernel).Actions, a => a.Command == "contract.update").Prefill["billFrom"]);

        var update = AsTheEditFormSendsIt(kernel, snapshot, Ct1);

        Assert.True(update.BillFrom is { } billFrom && billFrom.Value == Dec(1), "Edit must send the bill-from as stored.");
        AssertSavesNothing(kernel, update, Ct1);
    }

    [Fact]
    public async Task CE6_a_contract_without_bill_from_reads_none_and_its_edit_leaves_bill_from_out()
    {
        var kernel = NewKernel(Ct2Contract());
        var snapshot = await ReadAsync(kernel, Ct2);

        Assert.True(
            !Values(snapshot).TryGetProperty("billFrom", out var billFrom) || billFrom.ValueKind == JsonValueKind.Null,
            $"CT-2 has no bill-from; its record says {billFrom}.");
        Assert.Null(Assert.IsType<ContractView>(snapshot.Values).BillFrom);

        var update = AsTheEditFormSendsIt(kernel, snapshot, Ct2);

        Assert.Null(update.BillFrom);
        AssertSavesNothing(kernel, update, Ct2);
    }

    // --- CE7: a bill-from sent back as stored is not checked again ----------------------------------------------------

    [Fact]
    public async Task CE7_a_stored_bill_from_whose_period_is_closed_since_does_not_refuse_an_edit_that_sends_it_back()
    {
        // [SCENARIO] CE7: C44's "closing a period never blocks other changes", now that Edit sends the bill-from too.
        var kernel = ClosedJanuaryKernel();
        var unchanged = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel, CtT), CtT);
        Assert.True(unchanged.BillFrom is { } billFrom && billFrom.Value == D(2026, 1, 1), "Edit must send the stored bill-from (1 Jan 2026).");

        AssertSavesNothing(kernel, unchanged, CtT);

        var renamed = Try(kernel, unchanged with { CommandId = Id(), Description = "Onboarded hosting and support" });

        Assert.True(renamed.Committed && renamed.Succeeded, Json(renamed.Errors));
        var after = Contract(kernel, CtT)!;
        Assert.Equal(("Onboarded hosting and support", (DateOnly?)D(2026, 1, 1), 2L), (after.Description, after.BillFrom, after.Version));
    }

    [Fact]
    public void CE7_the_command_giving_only_the_stored_bill_from_saves_nothing()
    {
        // The API and MCP form of the same: the stored value given back is not a change, and is not checked.
        var kernel = ClosedJanuaryKernel();

        AssertSavesNothing(kernel, new UpdateContract(Id(), CtT, BillFrom: Optional.Of((DateOnly?)D(2026, 1, 1))), CtT);
    }

    [Fact]
    public void CE7_a_changed_bill_from_is_checked_as_before()
    {
        var kernel = ClosedJanuaryKernel();

        var closed = Try(kernel, new UpdateContract(Id(), CtT, BillFrom: Optional.Of((DateOnly?)D(2025, 12, 1))));
        Refused(closed, ContractErrors.FirstPeriodNotOpen, "billFrom");
        var notStart = Try(kernel, new UpdateContract(Id(), CtT, BillFrom: Optional.Of((DateOnly?)D(2026, 2, 15))));
        Refused(notStart, ContractErrors.BillFromNotPeriodStart, "billFrom");
        Assert.Equal((D(2026, 1, 1), 1L), (Contract(kernel, CtT)!.BillFrom, Contract(kernel, CtT)!.Version));

        var february = Try(kernel, new UpdateContract(Id(), CtT, BillFrom: Optional.Of((DateOnly?)D(2026, 2, 1))));

        Assert.True(february.Committed && february.Succeeded, Json(february.Errors));
        Assert.Equal((D(2026, 2, 1), 2L), (Contract(kernel, CtT)!.BillFrom, Contract(kernel, CtT)!.Version));
    }

    [Fact]
    public async Task CE7_edit_ending_the_contract_before_its_bill_from_is_accepted_as_when_bill_from_is_left_out()
    {
        // Sent as stored is the same as left out (ADR 0061): a contract ended before billing starts (terminated before its
        // bill-from) is accepted and bills nothing. The Edit sends the stored bill-from with the new end date; checked
        // again, that bill-from would be refused contract.bill-from-not-period-start (no period starts on it any more).
        var kernel = NewKernel(Ct1BilledFromDecember());
        var ended = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel, Ct1), Ct1, sent => sent["endDate"] = "2026-11-30");
        Assert.True(ended.BillFrom is { } billFrom && billFrom.Value == Dec(1), "Edit must send the stored bill-from (1 Dec 2026).");

        var result = Try(kernel, ended);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        var after = Contract(kernel, Ct1)!;
        Assert.Equal(((DateOnly?)Nov(30), (DateOnly?)Dec(1), 2L), (after.EndDate, after.BillFrom, after.Version));
        Assert.Empty(EventsOf<ContractPeriodInvoiced>(Try(kernel, Run(Dec(1)))));
    }

    // --- CE8: clearing bill-from -------------------------------------------------------------------------------------

    [Fact]
    public async Task CE8_edit_clearing_bill_from_bills_from_the_first_period()
    {
        // [SCENARIO] CE8: the person empties Bill from on "Change contract"; the form sends null, which clears.
        var kernel = NewKernel(Ct1BilledFromDecember());
        var cleared = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel, Ct1), Ct1, sent => sent["billFrom"] = null);
        Assert.True(cleared.BillFrom is { Value: null }, "The cleared bill-from must be sent as null (clear), not left out (keep).");

        var result = Try(kernel, cleared);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.Equal(((DateOnly?)null, 2L), (Contract(kernel, Ct1)!.BillFrom, Contract(kernel, Ct1)!.Version));
        Assert.Null(Assert.IsType<ContractView>((await ReadAsync(kernel, Ct1)).Values).BillFrom);
        var run = Try(kernel, Run(Nov(1)));
        Assert.Equal([Nov(1)], EventsOf<ContractPeriodInvoiced>(run).Select(e => e.PeriodStart).ToArray());
    }

    [Fact]
    public async Task CE8_clearing_is_a_change_and_is_checked()
    {
        var kernel = ClosedJanuaryKernel();
        var cleared = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel, CtT), CtT, sent => sent["billFrom"] = null);

        Refused(Try(kernel, cleared), ContractErrors.FirstPeriodNotOpen, "billFrom");

        Assert.Equal((D(2026, 1, 1), 1L), (Contract(kernel, CtT)!.BillFrom, Contract(kernel, CtT)!.Version));
    }

    // --- helpers --------------------------------------------------------------------------------------------------------

    private static RecordReadDefinition ContractRecord(InMemoryKernel kernel) =>
        Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ContractReadNames.Contract);

    private static async Task<RecordSnapshot> ReadAsync(InMemoryKernel kernel, string code)
    {
        var scope = new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer());
        var snapshot = await ContractRecord(kernel).Read(scope, code, Ct);
        Assert.NotNull(snapshot);
        return snapshot;
    }

    private static JsonElement Values(RecordSnapshot snapshot) => JsonElement.Parse(KernelJson.Serialize(snapshot.Values));

    /// <summary>Simulated and executed: accepted, no events, no record version, no data written, the state unchanged.</summary>
    private static void AssertSavesNothing(InMemoryKernel kernel, UpdateContract update, string code)
    {
        var state = Json(Contract(kernel, code));
        var data = Snapshot(kernel);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(update));
        Assert.True(simulated.Succeeded, "The simulation must accept the contract as it is; got " + Json(simulated.Errors));
        Assert.Empty(simulated.Events);
        Assert.Empty(simulated.Records);

        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(update));
        Assert.True(executed.Committed && executed.Succeeded, "The contract as it is must be accepted; got " + Json(executed.Errors));
        Assert.Empty(executed.Events);
        Assert.Empty(executed.Records);
        Assert.Equal(data, Snapshot(kernel));
        Assert.Equal(state, Json(Contract(kernel, code)));
    }

    /// <summary>
    /// What the web app sends for the record's Edit action (records/recordModel.ts <c>prefillFor</c>, api/serialize.ts), as
    /// <see cref="ContractEditTests"/> builds it: <c>$self</c> is the record's id, <c>$version</c> its version, a field name
    /// copies the record's value (left out when the record has none); a copied line keeps only the command's line members;
    /// a reference <c>{ id, label }</c> is sent as its id. <paramref name="change"/> edits the JSON as the person would on
    /// the form (a member set to null is emptied: sent as null).
    /// </summary>
    private static UpdateContract AsTheEditFormSendsIt(InMemoryKernel kernel, RecordSnapshot snapshot, string id, Action<JsonObject>? change = null)
    {
        var edit = Assert.Single(ContractRecord(kernel).Actions, a => a.Command == "contract.update");
        var values = JsonNode.Parse(KernelJson.Serialize(snapshot.Values))!.AsObject();
        var command = new JsonObject { ["commandId"] = Id().ToString("D") };
        foreach (var (target, source) in edit.Prefill)
        {
            if (source == "$self")
            {
                command[target] = id;
            }
            else if (source == "$version")
            {
                command[target] = snapshot.Version;
            }
            else if (source.StartsWith('$') || source.StartsWith('='))
            {
                throw new Xunit.Sdk.XunitException($"Edit prefills '{target}' from '{source}', which an edit of the record as it is should not need.");
            }
            else if (values.TryGetPropertyValue(source, out var value) && value is not null)
            {
                command[target] = AsSent(value, LineMembers(target));
            }
        }

        change?.Invoke(command);
        return JsonSerializer.Deserialize<UpdateContract>(command.ToJsonString(), KernelJson.Options)
            ?? throw new Xunit.Sdk.XunitException("The Edit payload did not read as contract.update.");
    }

    private static JsonNode? AsSent(JsonNode value, string[]? lineMembers) => value switch
    {
        JsonObject reference when reference.ContainsKey("id") && reference.ContainsKey("label") => reference["id"]?.DeepClone(),
        JsonArray lines when lineMembers is not null => new JsonArray([.. lines.Select(l => (JsonNode?)SentLine(Assert.IsType<JsonObject>(l), lineMembers))]),
        _ => value.DeepClone(),
    };

    private static JsonObject SentLine(JsonObject line, string[] members)
    {
        var sent = new JsonObject();
        foreach (var member in members)
        {
            sent[member] = line.TryGetPropertyValue(member, out var value) && value is not null ? AsSent(value, null) : null;
        }

        return sent;
    }

    /// <summary>The JSON member names of the line type of <c>contract.update</c>'s list <paramref name="member"/>; null when it is not a list.</summary>
    private static string[]? LineMembers(string member)
    {
        var parameter = Constructor(typeof(UpdateContract)).GetParameters().SingleOrDefault(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name!) == member);
        var type = parameter?.ParameterType;
        if (type is null || !type.IsGenericType || type.GetGenericTypeDefinition() != typeof(IReadOnlyList<>))
        {
            return null;
        }

        return [.. Constructor(type.GetGenericArguments()[0]).GetParameters().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name!))];
    }

    private static ConstructorInfo Constructor(Type record) => record.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
}
