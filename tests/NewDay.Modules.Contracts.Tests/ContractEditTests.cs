using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Issue #358 (spec services open question 20): <i>Edit</i> on a contract opened "Change contract" with an empty Lines grid,
/// the class of #352. The same fix as spec services §11 (J75–J80): the record carries every line field
/// <c>contract.update</c> takes, the Edit action prefills the lists, a form view gives the form its section headings, and
/// the form submitted unchanged saves nothing (spec slice-4/contracts C4: "an update that changes nothing saves nothing";
/// C39: the record and its actions). docs/specs/slice-4/contracts.md has no rows for it yet; the scenarios, quoted for the
/// PR:
/// <list type="bullet">
/// <item><b>CE1.</b> Given CT-1 with L1 "Hosting" 1 × 49.90 (SERVICES, STANDARD, dimension PROJECT = WEB) and L2 "Support
/// hours" 5 × 60.00 (SERVICES, no tax category, no dimensions), end date 31 Dec 2026, reference PO-4711. When its record is
/// read (<c>GET /records/contract/CT-1</c>). Then each line carries every member of <c>contract.update</c>'s line, named
/// as the command names it: description, quantity, unitPrice (the base price), productGroup, taxCategory (null on L2) and
/// dimensions (the codes the command takes: [{ PROJECT, WEB }] on L1, none on L2); endDate and reference as stored.</item>
/// <item><b>CE2.</b> When <c>contract.update</c> is sent exactly as the record's Edit prefills it (the form submitted
/// unchanged; also with amounts written at another scale, 49.9 for 49.90; also after November is invoiced and prices are
/// indexed from December). Then it is accepted, simulated and executed alike, and nothing is saved: no events, no new
/// record version, the state unchanged. The Edit carries the lines, the end date, the reference and the version.</item>
/// <item><b>CE3.</b> When Edit adds a line L3 and is submitted. Then version 2 has L1 and L2 unchanged and in order and L3
/// last; description, end date, reference and bill-from unchanged.</item>
/// <item><b>CE4.</b> The contracts module ships a form view for <c>contract.update</c> laid out like "New contract"
/// (<c>contract.create</c>): a first section with code, description, end date and reference in the create form's order, and
/// bill from; then the lines under the create form's heading "Lines" / "Read". Every member of the command is on it once,
/// except the expected version, which is sent but not shown.</item>
/// <item><b>CE5.</b> Given CT-T billed from 1 Jan 2026 with January closed (C44). When Edit is submitted unchanged, or with
/// only the description changed. Then the unchanged one saves nothing and the change is accepted (version 2): a bill-from
/// the person did not touch is not checked again against the closed period (C44: "the check runs only when bill-from is
/// given").</item>
/// </list>
/// <para>
/// The "form" here is <see cref="AsTheEditFormSendsIt"/>, as in the projects module's ProjectEditTests (#352): it copies each
/// prefill source by name, keeps only the command's line members, sends a reference as its id and leaves out what the
/// record does not have. The web half is web/src/shell/contractEdit.test.tsx.
/// </para>
/// </summary>
public sealed class ContractEditTests
{
    private const string ProjectDimension = "PROJECT";
    private const string WebValue = "WEB";
    private const string Reference = "PO-4711";

    private static Command[] DimensionSetup() =>
    [
        new CreateDimension(Id(), ProjectDimension, "Project"),
        new CreateDimensionValue(Id(), ProjectDimension, WebValue, "Web shop"),
    ];

    /// <summary>L1 "Hosting" 1 × 49.90, SERVICES at STANDARD, dimension PROJECT = WEB.</summary>
    private static ContractLine Hosting() => L1 with { Dimensions = [new DimensionValueRef(ProjectDimension, WebValue)] };

    /// <summary>L2 "Support hours" 5 × 60.00, SERVICES, no tax category (the sales defaulter decides it), no dimensions.</summary>
    private static ContractLine Support() => Line("Support hours", 5m, 60.00m, taxCategory: null);

    /// <summary>CT-1 of CE1: monthly from 1 Nov 2026, in advance, ending 31 Dec 2026, reference PO-4711.</summary>
    private static CreateContract FullCt1() => Ct1Contract(endDate: Dec(31), reference: Reference) with { Lines = [Hosting(), Support()] };

    private static InMemoryKernel Ct1Kernel(params Command[] more) => NewKernel([.. DimensionSetup(), FullCt1(), .. more]);

    private static RecordReadDefinition ContractRecord(InMemoryKernel kernel) =>
        Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ContractReadNames.Contract);

    private static async Task<RecordSnapshot> ReadAsync(InMemoryKernel kernel, string code = Ct1)
    {
        var scope = new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer());
        var snapshot = await ContractRecord(kernel).Read(scope, code, Ct);
        Assert.NotNull(snapshot);
        return snapshot;
    }

    private static JsonElement Values(RecordSnapshot snapshot) => JsonElement.Parse(KernelJson.Serialize(snapshot.Values));

    // --- CE1: the record carries the lines in the command's shape --------------------------------------------------------

    [Fact]
    public async Task CE1_each_record_line_carries_every_member_of_the_command_line()
    {
        // [SCENARIO] CE1: the Edit copies a line member by name, so a member the record line lacks (dimensions today) goes
        // back as null: the unchanged Edit would drop L1's dimension.
        var lines = Member(Values(await ReadAsync(Ct1Kernel())), "lines").EnumerateArray().ToArray();

        Assert.Equal(2, lines.Length);
        var members = Members(typeof(ContractLine));
        Assert.Equal(["description", "dimensions", "productGroup", "quantity", "taxCategory", "unitPrice"], members.Order(StringComparer.Ordinal).ToArray());
        foreach (var line in lines)
        {
            foreach (var member in members)
            {
                Member(line, member);
            }
        }
    }

    [Fact]
    public async Task CE1_the_lines_carry_their_values_l1_its_dimension_as_codes_l2_no_tax_category_and_no_dimensions()
    {
        var lines = Member(Values(await ReadAsync(Ct1Kernel())), "lines").EnumerateArray().ToArray();

        (string?, decimal, decimal, string?, string?)[] expected =
        [
            ("Hosting", 1m, 49.90m, "SERVICES", "STANDARD"),
            ("Support hours", 5m, 60.00m, "SERVICES", null),
        ];
        Assert.Equal(
            expected,
            lines.Select(l => (
                l.GetProperty("description").GetString(),
                l.GetProperty("quantity").GetDecimal(),
                l.GetProperty("unitPrice").GetDecimal(),
                Code(l.GetProperty("productGroup")),
                Code(l.GetProperty("taxCategory")))).ToArray());
        var dimension = Assert.Single(Member(lines[0], "dimensions").EnumerateArray());
        Assert.Equal((ProjectDimension, WebValue), (dimension.GetProperty("dimension").GetString(), dimension.GetProperty("value").GetString()));
        var none = Member(lines[1], "dimensions");
        Assert.True(
            none.ValueKind == JsonValueKind.Null || (none.ValueKind == JsonValueKind.Array && none.GetArrayLength() == 0),
            $"L2 has no dimensions; its record line says {none}.");
    }

    [Fact]
    public async Task CE1_a_line_shows_its_base_price_after_an_indexation()
    {
        // The command's unit price is the base price (indexations apply on top, contracts model): Edit must copy that one, or
        // an unchanged save would raise the base by the index.
        var lines = Member(Values(await ReadAsync(Ct1Kernel(Index(Ct1, 3.5m, Dec(1))))), "lines").EnumerateArray().ToArray();

        Assert.Equal([49.90m, 60.00m], lines.Select(l => l.GetProperty("unitPrice").GetDecimal()).ToArray());
    }

    [Fact]
    public async Task CE1_the_record_keeps_its_end_date_and_reference()
    {
        var values = Values(await ReadAsync(Ct1Kernel()));

        Assert.Equal("2026-12-31", Member(values, "endDate").GetString());
        Assert.Equal(Reference, Member(values, "reference").GetString());
    }

    // --- CE2: the Edit form submitted unchanged saves nothing -------------------------------------------------------------

    [Fact]
    public async Task CE2_the_edit_prefill_sent_unchanged_is_accepted_and_saves_nothing()
    {
        // [SCENARIO] CE2: what a person's form sends when they open Edit on CT-1 and save without a change.
        var kernel = Ct1Kernel();
        var update = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel));

        AssertCarriesEverything(update);
        AssertSavesNothing(kernel, update);
    }

    [Fact]
    public async Task CE2_amounts_equal_in_value_at_another_scale_are_unchanged()
    {
        // [SCENARIO] CE2 (J78 for projects): 49.9 is 49.90; a form showing "49.9" or an agent dropping trailing zeros changes
        // nothing, and a new version for it would be a change nobody made.
        var kernel = Ct1Kernel();
        var update = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel));
        AssertCarriesEverything(update);
        var rescaled = update with { Lines = [.. update.Lines!.Select(l => l with { Quantity = Trim(l.Quantity), UnitPrice = Trim(l.UnitPrice) })] };
        Assert.Equal("49.9", rescaled.Lines![0].UnitPrice.ToString(CultureInfo.InvariantCulture));

        AssertSavesNothing(kernel, rescaled);
    }

    [Fact]
    public async Task CE2_after_november_is_invoiced_and_prices_are_indexed_the_unchanged_edit_still_saves_nothing()
    {
        var kernel = Ct1Kernel(Run(Nov(1)), Index(Ct1, 3.5m, Dec(1)));
        Assert.Equal(1L, LastInvoiceNo(kernel));
        var update = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel));

        AssertCarriesEverything(update);
        Assert.Equal(49.90m, update.Lines![0].UnitPrice);
        AssertSavesNothing(kernel, update);
    }

    [Fact]
    public void CE2_the_stored_lines_sent_again_as_new_instances_save_nothing()
    {
        // "Nothing changed" is decided by value, not by reference: new line and dimension list instances with the same values,
        // and a line without dimensions given as [] rather than null (the command: "null or empty for none").
        var kernel = Ct1Kernel();
        var stored = Contract(kernel, Ct1)!;
        ContractLine[] lines = [.. stored.Lines.Select(l => l with { Dimensions = l.Dimensions is null ? [] : [.. l.Dimensions.Select(d => d with { })] })];

        AssertSavesNothing(kernel, new UpdateContract(Id(), Ct1, stored.Description, lines, Optional.Of(stored.EndDate), Optional.Of(stored.Reference), stored.Version));
    }

    // --- CE3: Add line adds to what exists -------------------------------------------------------------------------------

    [Fact]
    public async Task CE3_edit_with_a_line_added_keeps_the_others_and_adds_it_last()
    {
        // [SCENARIO] CE3 (J79 for projects): open Edit, Add line, submit.
        var kernel = Ct1Kernel();
        var before = Contract(kernel, Ct1)!;
        var edit = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel));
        AssertCarriesEverything(edit);
        var backups = Line("Backups", 2m, 15.00m);

        var result = Try(kernel, edit with { Lines = [.. edit.Lines!, backups] });

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.Equal(2L, Assert.Single(result.Records).Version);
        var after = Contract(kernel, Ct1)!;
        Assert.Equal(Json(Comparable([Hosting(), Support(), backups])), Json(Comparable(after.Lines)));
        Assert.Equal((before.Description, before.EndDate, before.Reference, before.BillFrom), (after.Description, after.EndDate, after.Reference, after.BillFrom));
    }

    // --- CE4: the update form has the create form's headings -------------------------------------------------------------

    [Fact]
    public void CE4_contract_update_has_a_form_view_with_the_create_forms_titled_sections()
    {
        // [SCENARIO] CE4 (J80 for projects): "New contract" shows its lines under "Lines"; "Change contract" showed a bare
        // grid because it had no view. Same rule: a designed form view with the same titled sections.
        var create = FormView("contract.create");
        var update = FormView("contract.update");

        var titled = Sections(create).Where(s => s.TryGetProperty("title", out _)).ToArray();
        Assert.NotEmpty(titled);
        foreach (var section in titled)
        {
            var title = section.GetProperty("title");
            var match = Sections(update).SingleOrDefault(s => s.TryGetProperty("title", out var t) && t.GetProperty("en").GetString() == title.GetProperty("en").GetString());
            Assert.True(match.ValueKind == JsonValueKind.Object, $"Change contract must have the section \"{title.GetProperty("en").GetString()}\".");
            Assert.Equal(title.GetProperty("et").GetString(), match.GetProperty("title").GetProperty("et").GetString());
            Assert.Equal(Fields(section), Fields(match));
        }

        Assert.Equal(["Lines"], Sections(update).Where(s => s.TryGetProperty("title", out _)).Select(s => s.GetProperty("title").GetProperty("en").GetString()).ToArray());
    }

    [Fact]
    public void CE4_the_first_section_has_the_header_fields_in_the_create_forms_order_and_bill_from()
    {
        var first = Fields(Sections(FormView("contract.update"))[0]);

        Assert.Equal(["code", "description", "endDate", "reference"], first.Where(f => f != "billFrom").ToArray());
        Assert.Contains("billFrom", first);
    }

    [Fact]
    public void CE4_the_update_view_names_every_member_of_contract_update_once_but_not_the_expected_version()
    {
        // The web app drops a view that names a field the contract does not have; a member left off the view cannot be
        // changed from the form (the generated "Change contract" shows bill from today, C44 and C64 change it).
        var named = Sections(FormView("contract.update")).SelectMany(Fields).ToArray();

        Assert.Equal(named.Length, named.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("expectedVersion", named);
        Assert.Equal(
            Members(typeof(UpdateContract)).Where(m => m != "expectedVersion").Order(StringComparer.Ordinal).ToArray(),
            named.Order(StringComparer.Ordinal).ToArray());
    }

    // --- CE5: a bill-from the person did not touch is not checked again -------------------------------------------------

    [Fact]
    public async Task CE5_a_closed_first_period_does_not_block_an_edit_that_leaves_bill_from_as_it_is()
    {
        // [SCENARIO] CE5 (C44 through the Edit form): whether or not Edit shows bill-from, saving it unchanged must not run
        // contract.first-period-not-open against January, closed since.
        var kernel = NewKernel(
            new CreateContract(Id(), "CT-T", CustomerC, "Onboarded hosting", D(2025, 12, 1), BillingInterval.Monthly, BillingTiming.InAdvance, [Line("Hosting", 1m, 49.90m)], BillFrom: D(2026, 1, 1)),
            new ClosePeriod(Id(), D(2026, 1, 1)));

        var unchanged = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel, "CT-T"), "CT-T");
        AssertSavesNothing(kernel, unchanged, "CT-T");

        var renamed = Try(kernel, unchanged with { CommandId = Id(), Description = "Onboarded hosting and support" });

        Assert.True(renamed.Committed && renamed.Succeeded, Json(renamed.Errors));
        var after = Contract(kernel, "CT-T")!;
        Assert.Equal(("Onboarded hosting and support", (DateOnly?)D(2026, 1, 1), 2L), (after.Description, after.BillFrom, after.Version));
    }

    // --- helpers --------------------------------------------------------------------------------------------------------

    private static JsonElement[] Views() => [.. ModuleCatalog.Build(AllModules()).Views.Select(v => JsonElement.Parse(v))];

    /// <summary>The one form view the contracts module ships for <paramref name="command"/>.</summary>
    private static JsonElement FormView(string command)
    {
        var views = Views().Where(v => Str(v, "kind") == "form" && Str(v, "command") == command).ToArray();
        Assert.True(views.Length == 1, $"Expected one form view for {command}; there are {views.Length} (#358: \"Change contract\" has none, so its lines have no heading).");
        return views[0];
    }

    private static JsonElement[] Sections(JsonElement view) =>
        view.TryGetProperty("sections", out var sections) ? [.. sections.EnumerateArray()] : [];

    private static string[] Fields(JsonElement section) => [.. section.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()!)];

    private static string? Str(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonElement Member(JsonElement owner, string name)
    {
        Assert.True(
            owner.TryGetProperty(name, out var value),
            $"The contract record must carry '{name}' (as contract.update names it); it has {string.Join(", ", owner.EnumerateObject().Select(p => p.Name))}.");
        return value;
    }

    /// <summary>A code as the record shows it: plain text, or a reference <c>{ id, label }</c> by its id; null for none.</summary>
    private static string? Code(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Object => value.GetProperty("id").GetString(),
        _ => value.GetString(),
    };

    private static decimal Trim(decimal value) =>
        decimal.Parse(value.ToString("G29", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>Lines with "no dimensions" written one way (the command reads null and [] alike).</summary>
    private static object Comparable(IEnumerable<ContractLine> lines) =>
        lines.Select(l => new { l.Description, l.Quantity, l.UnitPrice, l.ProductGroup, l.TaxCategory, Dimensions = l.Dimensions ?? [] }).ToArray();

    /// <summary>The command Edit builds for CT-1 must carry the lines, end date, reference and version, or "unchanged" proves nothing.</summary>
    private static void AssertCarriesEverything(UpdateContract update)
    {
        Assert.True(update.Lines is { Count: > 0 }, "Edit must send the contract's lines (#358: it prefilled only code, description and version).");
        Assert.Equal(2, update.Lines!.Count);
        Assert.Equal(new DimensionValueRef(ProjectDimension, WebValue), Assert.Single(update.Lines[0].Dimensions ?? []));
        Assert.Null(update.Lines[1].TaxCategory);
        Assert.Empty(update.Lines[1].Dimensions ?? []);
        Assert.True(update.EndDate is not null && update.EndDate.Value == Dec(31), "Edit must send the end date as stored.");
        Assert.True(update.Reference is not null && update.Reference.Value == Reference, "Edit must send the reference as stored.");
        Assert.Equal("Hosting and support", update.Description);
        Assert.NotNull(update.ExpectedVersion);
    }

    /// <summary>Simulated and executed: accepted, no events, no record version, no data written, the state unchanged.</summary>
    private static void AssertSavesNothing(InMemoryKernel kernel, UpdateContract update, string code = Ct1)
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
    /// What the web app sends for the record's Edit action (records/recordModel.ts <c>prefillFor</c>, api/serialize.ts):
    /// <c>$self</c> is the record's id, <c>$version</c> its version, a field name copies the record's value (left out when the
    /// record has none); a copied line keeps only the command's line members (one the record line lacks is sent as null, as a
    /// blank cell is); a reference <c>{ id, label }</c> is sent as its id.
    /// </summary>
    private static UpdateContract AsTheEditFormSendsIt(InMemoryKernel kernel, RecordSnapshot snapshot, string id = Ct1)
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

        return Members(type.GetGenericArguments()[0]);
    }

    private static string[] Members(Type record) =>
        [.. Constructor(record).GetParameters().Where(p => p.Name != nameof(Command.CommandId)).Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name!))];

    private static ConstructorInfo Constructor(Type record) => record.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
}
