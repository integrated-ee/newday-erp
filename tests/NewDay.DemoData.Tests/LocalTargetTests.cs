using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The <c>local</c> target on PostgreSQL 17 (docs/specs/demo-data.md 1.2, 2.6, 9): DD11 (local half), DD14, DD20 on
/// local, DD34 (local half), DD52, DD74 (the audit half) and DD75, plus every <c>verify</c> check on local (the local
/// half of DD30–DD38 and DD79). Needs Docker.
/// </summary>
[Collection(LocalSmallRunGroup.Name)]
public sealed class LocalTargetTests(LocalSmallRunFixture local, SmallRunFixture memory)
{
    private TargetRun Run => local.Run.AssertComplete();

    [Fact]
    public void Verify_on_local_runs_every_check_of_section_7_and_they_all_pass()
    {
        var ids = new[] { "V1", "V2", "V3", "V4", "V5", "V6", "V7", "V8", "V9", "V10", "key-figures", "smoke" };
        Assert.Equal(ids.Order(StringComparer.Ordinal), local.Verify.Checks.Select(c => c.Id).Order(StringComparer.Ordinal));
        Assert.All(local.Verify.Checks, c => Assert.True(c.Passed, $"{c.Id}: {string.Join("; ", c.Findings)}"));
        Assert.Equal(DemoTargetKind.Local, Run.Report.Target);
        Assert.Equal(Demo.Canonical(local.Verify), Demo.Canonical(Run.Report.Verification));
    }

    [Fact]
    public void DD14_local_and_memory_give_equal_plan_ledger_and_state_fingerprints()
    {
        // [SCENARIO] DD14: the small run on local (here --parallel 8), then on memory (the shared run, --parallel 4).
        var m = memory.Run.AssertComplete().Report.Fingerprints;
        DeterminismTests.AssertFingerprintsComplete(Run.Report.Fingerprints);
        Assert.Equal(m, Run.Report.Fingerprints);
        // On PostgreSQL the lanes run in parallel, so plans complete in another order: compare the sets.
        Assert.Equal(memory.Run.Plans.Count, Run.Plans.Count);
        Assert.Equal(memory.Run.Plans.Select(p => p.Plan.PlanId).Order(), Run.Plans.Select(p => p.Plan.PlanId).Order());
        Assert.Equal(memory.Run.Report.PlansCommitted, Run.Report.PlansCommitted);
        Assert.Equal(memory.Run.Report.Steps, Run.Report.Steps);
    }

    [Fact]
    public async Task DD11_local_parallel_1_gives_the_fingerprints_of_parallel_8_and_of_memory()
    {
        // [SCENARIO] DD11, local half: two fresh PostgreSQL 17 databases, --parallel 1 and --parallel 8 (the shared run).
        var db = await DevDatabase.CreateAsync(local.Postgres);
        await using var target = db.Target();

        var one = (await TargetRun.RunAsync(db.SmallRun(parallel: 1), target, Demo.Settings())).AssertComplete();

        Assert.Equal(Run.Report.Fingerprints, one.Report.Fingerprints);
        Assert.Equal(memory.Run.AssertComplete().Report.Fingerprints, one.Report.Fingerprints);
        Assert.NotEqual("demo.lane-overlap", one.Report.Error?.Code);
        Assert.NotEqual("demo.lane-overlap", Run.Report.Error?.Code);
    }

    [Fact]
    public void DD34_V5_on_local_the_rebuild_equals_the_stored_state_and_the_state_fingerprint_is_unchanged()
    {
        var v5 = Assert.Single(local.Verify.Checks, c => c.Id == "V5");
        Assert.True(v5.Passed, string.Join("; ", v5.Findings));
        Assert.NotNull(Run.Report.Fingerprints?.State);
    }

    [Fact]
    public async Task DD20_on_local_running_again_is_all_duplicates_and_appends_no_row()
    {
        // The idempotent rerun of 2.6 on PostgreSQL: the same plans, every one a duplicate, no event row added.
        var before = await local.Db.EventCountAsync();
        var audit = (await local.Db.AuditAsync(Run.Company)).Count;
        await using var target = local.Db.Target();

        var again = (await TargetRun.RunAsync(Run.Options, target, Demo.Settings())).AssertComplete();

        Assert.Equal(before, await local.Db.EventCountAsync());
        Assert.Equal(audit, (await local.Db.AuditAsync(Run.Company)).Count);
        Assert.Equal(Run.Plans.Select(p => p.Plan.PlanId).Order(), again.Executions.Select(s => s.Plan.Plan.PlanId).Order());
        Assert.All(again.Executions, s => Assert.True(s.Result.Duplicate, $"Plan {s.Plan.Key} was not a duplicate."));
        Assert.Equal(Run.Report.Fingerprints, again.Report.Fingerprints);
    }

    [Fact]
    public async Task DD52_no_resource_or_contact_name_is_in_the_event_table_in_plaintext()
    {
        // [SCENARIO] DD52: the names went through the normal commands, so the kernel sealed them (pd1:) like any person's.
        var names = Run.Log.CommandsNamed("resource.create").Select(c => c.Str("name"))
            .Concat(Run.Log.CommandsNamed("contact.create").Where(c => c.Str("kind") == "person").Select(c => c.Str("name")))
            .Distinct()
            .ToArray();
        Assert.True(names.Length >= 6, "The run created fewer than six named persons.");
        var events = await local.Db.EventTextsAsync(Run.Company);
        Assert.Contains(events, e => e.Data.Contains("pd1:", StringComparison.Ordinal));

        // The whole table, not only the company's rows: a person's name may sit in a tenant-level event too. Nothing is left
        // out: #508 restored DD52 for the line texts of time-and-expense invoices, their credit memos and e-invoices.
        var all = (await local.Db.RowsAsync("SELECT contract_name, data::text FROM event"))
            .Select(r => (Contract: (string)r[0]!, Data: (string)r[1]!))
            .ToArray();

        // The surnames alone are not in plaintext either (a partial leak of the name).
        var leaks = Leaks(names, all);
        Assert.True(leaks.Length == 0, "Names in plaintext in the event table:\n" + string.Join("\n", leaks.Take(10)));
    }

    /// <summary>Every full name and every surname of five or more letters (quoted, as a JSON value) found in <paramref name="rows"/>.</summary>
    private static string[] Leaks(IReadOnlyList<string> names, IReadOnlyList<(string Where, string Data)> rows)
    {
        var surnames = names.Select(n => n[(n.LastIndexOf(' ') + 1)..]).Where(s => s.Length >= 5).Select(s => $"\"{s}\"");
        return [.. names.Concat(surnames).Distinct()
            .SelectMany(n => rows.Where(e => e.Data.Contains(n, StringComparison.Ordinal)).Select(e => $"{n} in {e.Where}: {Around(e.Data, n)}"))];

        static string Around(string data, string name)
        {
            var at = data.IndexOf(name, StringComparison.Ordinal);
            var from = Math.Max(0, at - 80);
            return data[from..Math.Min(data.Length, at + name.Length + 40)];
        }
    }

    // ---- invoice-line-person-names (#508) IL41, IL42 ----------------------------------------------------------------------

    /// <summary>The six resource roles of demo-data 3.2 as amended by #508 (Estonian names).</summary>
    private static readonly string[] RoleNames = ["Partner", "Projektijuht", "Vanemkonsultant", "Konsultant", "Nooremkonsultant", "Kontor ja finants"];

    /// <summary>
    /// Every <c>project.billing-requested</c> of the company with the <c>sales.invoice-posted</c> its plan wrote right after
    /// it (the reactor's step of the same plan), as stored.
    /// </summary>
    private async Task<IReadOnlyList<(JsonObject Request, JsonObject Invoice)>> BillingsAsync()
    {
        var events = await local.Db.EventTextsAsync(Run.Company);
        var pairs = new List<(JsonObject, JsonObject)>();
        JsonObject? request = null;
        foreach (var (contract, data) in events)
        {
            if (contract == "project.billing-requested")
            {
                request = JsonNode.Parse(data)!.AsObject();
            }
            else if (contract == "sales.invoice-posted" && request is not null)
            {
                pairs.Add((request, JsonNode.Parse(data)!.AsObject()));
                request = null;
            }
        }

        return pairs;
    }

    private static bool IsTime(JsonNode? lineRef) =>
        string.Equals((string?)lineRef?["kind"], "time", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task IL41_the_first_time_and_materials_project_with_billed_time_has_the_name_override_and_its_names_are_sealed()
    {
        // [SCENARIO] IL41: projects-company@2 on local. The owner sets the override once, with the reason "Client asks for
        // names", before the project's first invoice; its time lines keep the role text in description and the name sealed
        // (pd1:d:) in personText. Every other time line names a role and has no personText.
        var tm = Run.Log.CommandsNamed("project.create")
            .Where(c => string.Equals(c.Str("billingMethod").Replace("-", "", StringComparison.Ordinal), "timeandmaterials", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Str("projectCode"))
            .ToHashSet(StringComparer.Ordinal);
        var billings = await BillingsAsync();
        Assert.NotEmpty(billings);
        var billedTime = billings
            .Where(b => (b.Request["lineRefs"] as JsonArray ?? []).Any(IsTime))
            .Select(b => (string)b.Request["projectCode"]!)
            .Where(tm.Contains)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(billedTime);
        var first = billedTime[0];

        var overrides = Run.Plans
            .Where(p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "project.set-invoice-line-person"))
            .ToArray();
        var plan = Assert.Single(overrides);
        var command = Demo.Json(Assert.Single(plan.Plan.Commands, c => Demo.ContractName(c) == "project.set-invoice-line-person"));
        Assert.Equal((first, "name"), (command.Str("projectCode"), command.Str("personOnInvoiceLines")));
        Assert.Equal(DemoActorRole.Owner, plan.Actor);
        Assert.Equal("Client asks for names", plan.Provenance.Reason);

        var namedLines = 0;
        // Only time-and-materials requests carry line refs; a billing plan's request has empty lineRefs (IL18).
        foreach (var (request, invoice) in billings.Where(b =>
                     tm.Contains((string)b.Request["projectCode"]!) && (b.Request["planLineCodes"] as JsonArray ?? []).Count == 0))
        {
            var refs = request["lineRefs"] as JsonArray ?? [];
            var lines = (JsonArray)invoice["lines"]!;
            Assert.Equal(refs.Count, lines.Count);
            for (var i = 0; i < lines.Count; i++)
            {
                if (!IsTime(refs[i]))
                {
                    Assert.Null(lines[i]?["personText"]);
                    continue;
                }

                var description = (string)lines[i]!["description"]!;
                Assert.True(RoleNames.Any(r => description.Contains(r, StringComparison.Ordinal)), $"Time line '{description}' names no role.");
                if ((string)request["projectCode"]! == first)
                {
                    var text = (string?)lines[i]?["personText"]?["text"];
                    Assert.True(text is not null && text.StartsWith("pd1:d:", StringComparison.Ordinal), $"{first}'s time line has personText '{text}'.");
                    namedLines++;
                }
                else
                {
                    Assert.Null(lines[i]?["personText"]);
                }
            }
        }

        Assert.True(namedLines > 0, $"{first} has no time line under name.");
    }

    [Fact]
    public async Task IL42_no_resource_name_is_in_plaintext_in_record_versions_or_read_models()
    {
        // [SCENARIO] IL42 (PD52 extended to invoice lines): every base table but the event table (DD52 covers it).
        var names = Run.Log.CommandsNamed("resource.create").Select(c => c.Str("name")).Distinct().ToArray();
        Assert.True(names.Length >= 6, "The run created fewer than six resources.");
        var tables = (await local.Db.RowsAsync(
                "select format('%I.%I', table_schema, table_name) from information_schema.tables where table_type = 'BASE TABLE' and table_schema not in ('pg_catalog', 'information_schema') and table_name <> 'event' order by 1"))
            .Select(r => (string)r[0]!)
            .ToArray();
        Assert.Contains(tables, t => t.EndsWith(".record_version", StringComparison.Ordinal));

        var rows = new List<(string, string)>();
        foreach (var table in tables)
        {
            rows.AddRange((await local.Db.RowsAsync($"select t::text from {table} t")).Select(r => (table, (string)r[0]!)));
        }

        var leaks = Leaks(names, rows);
        Assert.True(leaks.Length == 0, "Resource names in plaintext outside the event table:\n" + string.Join("\n", leaks.Take(10)));
    }

    [Fact]
    public async Task DD74_every_agent_row_is_the_demo_agent_on_behalf_of_the_accountant()
    {
        // [SCENARIO] DD74 (audit half): agent rows carry DevTenant.DemoDataAgentId on behalf of accountant@dev. The name and
        // tag shown for it are proven by the principal read in NewDay.Host.Tests (DemoDataHostTests).
        var audit = await local.Db.AuditAsync(Run.Company);
        var agentRows = audit.Where(a => a.ActorKind == "agent").ToArray();
        Assert.True(agentRows.Length * 4 >= audit.Count * 3, $"Only {agentRows.Length} of {audit.Count} audit records are by the agent (DD8: at least 75 %).");
        Assert.All(agentRows, a =>
        {
            Assert.Equal(DevTenant.DemoDataAgentId.ToString("D"), a.ActorId);
            Assert.NotNull(a.OnBehalfOf);
            Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), AuditRow.Prop(a.OnBehalfOf!.Value, "id"));
        });
        Assert.Equal(DevTenant.DemoDataAgentId, DemoActors.AgentId);
        Assert.DoesNotContain(audit, a => a.ActorId == DevTenant.McpAgentId.ToString("D"));
    }

    [Fact]
    public void DD75_the_server_seeded_Demo_OU_passes_the_guard_and_is_unchanged()
    {
        // [SCENARIO] DD75: Demo OÜ (registration 12345678) is exempt by id; the run completes and leaves it as it was.
        Assert.False(string.IsNullOrEmpty(local.DemoCompanyBefore));
        Assert.Equal(local.DemoCompanyBefore, local.DemoCompanyAfter);
        Assert.NotEqual(DevTenant.DemoCompanyId, Run.Company);
        Assert.Equal(DemoRunStatus.Complete, Run.Report.Status);
    }

    [Fact]
    public async Task Every_command_on_local_was_committed_with_its_plan_s_demo_source_and_reason()
    {
        // 1.6 on local: every audit record of the company has a reason and exactly one source of kind demo, vouched.
        var audit = await local.Db.AuditAsync(Run.Company);
        Assert.NotEmpty(audit);
        Assert.All(audit, a =>
        {
            var reason = AuditRow.Member(a.Provenance, "reason");
            Assert.False(reason is null || string.IsNullOrWhiteSpace(reason.Value.GetString()), $"{a.CommandName} has no reason.");
            var sources = AuditRow.Member(a.Provenance, "sources")!.Value.EnumerateArray().ToArray();
            var source = Assert.Single(sources);
            Assert.Equal("demo", AuditRow.Prop(source, "kind"));
            Assert.StartsWith("projects-company@2/", AuditRow.Prop(source, "id"), StringComparison.Ordinal);
        });
        var planIds = Run.Plans.Select(p => p.Plan.PlanId).ToHashSet();
        Assert.All(audit, a => Assert.Contains(a.PlanId, planIds));
    }
}
