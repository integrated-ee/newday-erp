using System.Globalization;
using System.Text.RegularExpressions;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.Il;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// The invariants of docs/specs/invoice-line-person-names.md: IL100 (no name outside <c>personText</c>, and
/// <c>personText</c> only where the effective value was <c>name</c> and the resource was not erased), IL101 (the setting
/// does not change money) and IL102 (no binding, no change to the composition). Plus the kernel invariants
/// (<see cref="KernelProperties.Check"/>: simulate equals execute, a refused plan changes nothing, replay rebuilds
/// identical state, one audit record per committed step) over random sequences of the new commands with billing and
/// crediting. The generators keep resource names out of entry descriptions and role names (IL100).
/// </summary>
public sealed class InvoiceLinePersonPropertyTests
{
    private static readonly string[] NamePool = ["Mari Maasikas", "Jaan Tamm", "Kati Karu", "Mai Mets"];

    private static readonly string[] RoleNamePool = ["Analüütik", "Arendaja", "Projektijuht", "Testija"];

    private static readonly string[] DescriptionPool = ["Workshop", "Checkout page", "Code review", "Taxi to client", "Hotel"];

    private static readonly DateOnly[] Days = [Nov2, Nov3, Nov4, Nov5];

    private static readonly InvoiceLinePerson?[] Values = [null, InvoiceLinePerson.Name, InvoiceLinePerson.Role, InvoiceLinePerson.None];

    private static readonly string?[] RoleCodes = [null, RoleAnalyst, RoleDev];

    /// <summary>Whole words, case-insensitive: the leak test of decision 10, written independently of the product.</summary>
    private static bool Names(string text, string name) =>
        Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(name) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // ==== IL100 ==========================================================================================================

    /// <summary>One entry of a random month: time or expense, its resource (an expense may have none), day, hours, text.</summary>
    private sealed record EntrySpec(bool Time, int Resource, DateOnly Day, decimal Hours, string Description);

    /// <summary>A random company: setting, override, roles, names, erasures, entries, and whether SI-1 is credited after.</summary>
    private sealed record World(
        InvoiceLinePerson? Company,
        InvoiceLinePerson? Override,
        string? R1Role,
        string? R2Role,
        string AnalystName,
        string DevName,
        string R1Name,
        string R2Name,
        bool EraseR1Before,
        bool EraseR2Before,
        bool EraseR1After,
        EntrySpec[] Entries);

    private static readonly Gen<EntrySpec> EntryGen =
        Gen.Select(Gen.Bool, Gen.Int[0, 2], Gen.OneOf(Days), Gen.OneOf(0.25m, 1m, 2.5m), Gen.OneOf(DescriptionPool), (time, resource, day, hours, description) =>
            new EntrySpec(time, time ? Math.Min(resource, 1) : resource, day, hours, description));

    private static readonly Gen<World> WorldGen =
        Gen.Select(
            Gen.OneOf(Values), Gen.OneOf(Values), Gen.OneOf(RoleCodes), Gen.OneOf(RoleCodes),
            Gen.OneOf(RoleNamePool).Array[2].Where(a => a[0] != a[1]),
            Gen.OneOf(NamePool).Array[2].Where(a => a[0] != a[1]),
            Gen.Bool.Array[3],
            EntryGen.Array[1, 6],
            (company, over, r1Role, r2Role, roles, names, erase, entries) =>
                new World(company, over, r1Role, r2Role, roles[0], roles[1], names[0], names[1], erase[0], erase[1], erase[2] && !erase[0], entries));

    private static Guid ResourceOf(int index) => index == 0 ? R1 : R2;

    [Fact]
    public void IL100_no_name_outside_person_text_and_person_text_only_where_the_effective_value_was_name_and_the_resource_was_not_erased() =>
        // [INVARIANT] IL100
        WorldGen.Sample(
            world =>
            {
                var clock = new IlClock(Start);
                var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
                var ids = world.Entries.Select((_, i) => new Guid($"00000000-0000-4000-8000-0000000c{i:D4}")).ToArray();
                Given(kernel, TestContexts.Default, [
                    .. Resources(), NewWeb1(),
                    new UpdateResource(Id(), R1, Name: world.R1Name), new UpdateResource(Id(), R2, Name: world.R2Name),
                    new CreateResourceRole(Id(), RoleAnalyst, world.AnalystName), new CreateResourceRole(Id(), RoleDev, world.DevName),
                    GiveRole(R1, world.R1Role), GiveRole(R2, world.R2Role),
                    .. world.Entries.Select((e, i) => e.Time
                        ? (Command)Time(ids[i], ResourceOf(e.Resource), Analysis, e.Day, e.Hours, e.Description)
                        : new RecordProjectExpense(Id(), ids[i], Web1, Analysis, e.Day, e.Description, 10m + i, ResourceId: e.Resource == 2 ? null : ResourceOf(e.Resource))),
                    Approve(ids),
                ]);
                if (world.Company is { } company)
                {
                    Given(kernel, Ann, Settings(company));
                }

                if (world.Override is { } over)
                {
                    Given(kernel, Ann, Override(Web1, over));
                }

                var erased = new HashSet<Guid>();
                if (world.EraseR1Before)
                {
                    Erase(kernel, clock, R1);
                    erased.Add(R1);
                }

                if (world.EraseR2Before)
                {
                    Erase(kernel, clock, R2);
                    erased.Add(R2);
                }

                var result = kernel.Execute(Ann, CommandPlan.Of(InvoiceWeb1()));
                Assert.True(result.Committed, Json(result.Errors));
                var effective = world.Override ?? world.Company ?? InvoiceLinePerson.Role;
                var request = Request(result);
                var invoice = Invoice(result);
                Assert.NotNull(request.LineRefs);
                Assert.Equal(invoice.Lines.Count, request.LineRefs.Count);
                string[] names = [world.R1Name, world.R2Name];

                for (var i = 0; i < invoice.Lines.Count; i++)
                {
                    var line = invoice.Lines[i];
                    var lineRef = request.LineRefs[i];
                    Assert.All(names, n => Assert.False(Names(line.Description, n), $"Line {i + 1} '{line.Description}' names {n} outside personText."));
                    Assert.All(names, n => Assert.False(Names(request.Lines[i].Description, n), $"Request line {i + 1} names {n}."));
                    Assert.Null(request.Lines[i].PersonText);
                    var named = effective == InvoiceLinePerson.Name && lineRef.Kind == ProjectEntryKind.Time
                        && lineRef.ResourceId is { } r && !erased.Contains(r);
                    if (named)
                    {
                        Assert.NotNull(line.PersonText);
                        Assert.Equal((ProjectReadNames.Resource, lineRef.ResourceId!.Value), (line.PersonText.SubjectKind, line.PersonText.SubjectId));
                        var name = lineRef.ResourceId == R1 ? world.R1Name : world.R2Name;
                        Assert.True(Names(line.PersonText.Text, name), $"Line {i + 1}'s person text '{line.PersonText.Text}' does not name {name}.");
                    }
                    else
                    {
                        Assert.Null(line.PersonText);
                    }
                }

                if (world.EraseR1After)
                {
                    clock.Now = Feb2027;
                    Erase(kernel, clock, R1);
                    var credit = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PostSalesCreditMemo(Id(), "SI-1", Nov30, Reason: "property")));
                    Assert.True(credit.Committed, Json(credit.Errors));
                    var memo = Assert.Single(Events<SalesCreditMemoPosted>(credit));
                    Assert.All(memo.Lines, l => Assert.All(names, n => Assert.False(Names(l.Description, n), $"Credit line '{l.Description}' names {n}.")));
                    Assert.DoesNotContain(memo.Lines, l => l.PersonText?.SubjectId == R1);
                    Assert.Equal(invoice.Lines.Count(l => l.PersonText?.SubjectId == R2), memo.Lines.Count(l => l.PersonText?.SubjectId == R2));
                }
            },
            iter: 60,
            threads: 1);

    // ==== the kernel invariants over random sequences of the new commands ================================================

    private static readonly Guid[] EntryPool = [.. Enumerable.Range(1, 5).Select(i => new Guid($"00000000-0000-4000-8000-0000000d{i:D4}"))];

    private static readonly Gen<Command> SequenceCommand = Gen.Frequency(
        (2, Gen.Select(Gen.Guid, Gen.OneOf(InvoiceLinePerson.Name, InvoiceLinePerson.Role, InvoiceLinePerson.None), (id, v) => (Command)new SetProjectBillingSettings(id, v))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf(Values), (id, v) => (Command)new SetProjectInvoiceLinePerson(id, Web1, v))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(RoleAnalyst, RoleDev), Gen.OneOf(RoleNamePool), (id, code, name) => (Command)new UpdateResourceRole(id, code, name))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(R1, R2), Gen.OneOf(RoleCodes), (id, r, code) => (Command)new UpdateResource(id, r, RoleCode: Optional.Of(code)))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(R1, R2), Gen.OneOf(NamePool), (id, r, name) => (Command)new UpdateResource(id, r, Name: name))),
        (3, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), Gen.OneOf(R1, R2), Gen.OneOf(Days), Gen.OneOf(DescriptionPool), (id, e, r, d, text) =>
            (Command)new RecordProjectTime(id, e, Web1, Analysis, r, d, 1m, text))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), Gen.OneOf(Days), (id, e, d) => (Command)new RecordProjectExpense(id, e, Web1, Analysis, d, "Taxi to client", 12m, ResourceId: R1))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool).Array[1, 3], (id, es) => (Command)new ApproveProjectEntries(id, [.. es.Distinct()]))),
        (2, Gen.Select(Gen.Guid, id => (Command)new InvoiceProjectTimeAndExpenses(id, Web1, Nov30, Nov30))),
        (1, Gen.Select(Gen.Guid, Gen.Int[1, 3], (id, no) => (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), Nov30, Reason: "property"))));

    private static InMemoryKernel SequenceKernel() =>
        NewKernel([NewWeb1(), Analyst(), DevRole(), GiveRole(R1, RoleAnalyst), GiveRole(R2, RoleDev)]);

    private static void NoNameOutsidePersonText(InMemoryKernel kernel)
    {
        foreach (var recorded in kernel.Log)
        {
            IEnumerable<string> plain = recorded.Event switch
            {
                ProjectBillingRequested r when r.LineRefs is not null => r.Lines.Select(l => l.Description),
                SalesInvoicePosted i => i.Lines.Select(l => l.Description),
                SalesCreditMemoPosted c => c.Lines.Select(l => l.Description),
                _ => [],
            };
            foreach (var text in plain)
            {
                Assert.All(NamePool.Concat([R1Name, R2Name]), n => Assert.False(Names(text, n), $"'{text}' in {recorded.ContractName} names {n} in plaintext."));
            }

            if (recorded.Event is SalesInvoicePosted invoice)
            {
                Assert.All(invoice.Lines.Where(l => l.PersonText is not null), l => Assert.Equal(ProjectReadNames.Resource, l.PersonText!.SubjectKind));
            }

            if (recorded.Event is ProjectBillingRequested { LineRefs: { } refs } request)
            {
                Assert.Equal(request.Lines.Count, refs.Count);
                Assert.Equal(request.EntryIds, refs.Select(r => r.EntryId));
            }
        }
    }

    [Fact]
    public void IL100_random_sequences_of_settings_roles_renames_billing_and_credits_keep_names_out_of_plaintext_and_the_kernel_invariants() =>
        // [INVARIANT] IL100 with the kernel's: simulate equals execute, refusals change nothing, replay equals state.
        KernelProperties.Check(SequenceKernel, SequenceCommand, NoNameOutsidePersonText, iterations: 60, maxLength: 18);

    // ==== IL101 ==========================================================================================================

    [Fact]
    public void IL101_the_setting_does_not_change_money() =>
        // [INVARIANT] IL101: the same random entries billed under name, role and none.
        EntryGen.Where(e => e.Resource < 2 || !e.Time).Array[1, 6].Sample(
            entries =>
            {
                string[] Money(InvoiceLinePerson value)
                {
                    var kernel = Il.Kernel(value);
                    var ids = entries.Select((_, i) => new Guid($"00000000-0000-4000-8000-0000000b{i:D4}")).ToArray();
                    Given(kernel, TestContexts.Default, [
                        .. entries.Select((e, i) => e.Time
                            ? (Command)Time(ids[i], ResourceOf(e.Resource), Dev, e.Day, e.Hours, e.Description)
                            : new RecordProjectExpense(Id(), ids[i], Web1, Dev, e.Day, e.Description, 7.77m + i, ResourceId: e.Resource == 2 ? null : ResourceOf(e.Resource))),
                        Approve(ids),
                    ]);
                    var result = Run(kernel, InvoiceWeb1(), Ann);
                    var invoice = Invoice(result);
                    return
                    [
                        Json(invoice.Lines.Select(l => new { l.LineNo, l.Quantity, l.UnitPrice, l.Amount, l.TaxCategory, l.TaxRate, l.TaxAmount, l.SalesAccount, l.Dimensions })),
                        Json(new { invoice.Net, invoice.Tax, invoice.Total, invoice.TotalAccounting, invoice.TaxLines }),
                        Json(result.JournalEntries),
                        Json(Events<ProjectInvoiced>(result)),
                        Json(Events<ProjectEntryInvoiced>(result).OrderBy(e => e.EntryId)),
                        Json(Position(kernel)),
                    ];
                }

                var name = Money(InvoiceLinePerson.Name);
                Assert.Equal(name, Money(InvoiceLinePerson.Role));
                Assert.Equal(name, Money(InvoiceLinePerson.None));
            },
            iter: 30,
            threads: 1);

    // ==== IL102 ==========================================================================================================

    /// <summary>The built-in rule as the spec words it (Model, "Built-in rule"), written independently of the product.</summary>
    private static InvoiceLineText Oracle(InvoiceLineTextRequest r)
    {
        var d = r.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (r.Kind == ProjectEntryKind.Expense)
        {
            return new($"{d} {r.Description}", null);
        }

        var roleText = r.RoleName is { } role ? $"{d} {role}: {r.Description}" : $"{d} {r.Description}";
        return r.Person switch
        {
            InvoiceLinePerson.None => new($"{d} {r.Description}", null),
            InvoiceLinePerson.Role => new(roleText, null),
            _ => new(roleText, r.ResourceName is { } name ? $"{d} {name}: {r.Description}" : null),
        };
    }

    private static readonly Gen<InvoiceLineTextRequest> RequestGen =
        Gen.Select(
            Gen.OneOf(ProjectEntryKind.Time, ProjectEntryKind.Expense),
            Gen.OneOf(InvoiceLinePerson.Name, InvoiceLinePerson.Role, InvoiceLinePerson.None),
            Gen.Date.Select(DateOnly.FromDateTime),
            Gen.OneOf(DescriptionPool),
            Gen.OneOf<string?>(null, "Mari Maasikas", "Jaan Tamm"),
            Gen.OneOf<string?>(null, "Analüütik", "Arendaja"),
            (kind, person, date, description, name, role) =>
                new InvoiceLineTextRequest(Company, Web1, kind, date, description, person, name is null ? null : R1, name, role is null ? null : RoleAnalyst, role));

    [Fact]
    public void IL102_the_built_in_rule_is_the_specs_function() =>
        // [INVARIANT] IL102, half 1: the slot's initial value is exactly the spec's built-in function.
        RequestGen.Sample(r => Assert.Equal(Oracle(r), ProjectSlots.InvoiceLineText.Initial(r)), iter: 500);

    [Fact]
    public async Task IL102_without_a_binding_the_slot_answers_the_built_in_function_even_with_providers_installed()
    {
        // [INVARIANT] IL102, half 2: no binding, no change (ADR 0041); the installed but unbound toy providers never run.
        var spy = new InvoiceLineTextSpy();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new InvoiceLineTextToys(spy)]));
        Given(kernel, TestContexts.Default, Setup());
        var requests = RequestGen.Array[50].Single();

        var answers = await kernel.ReadCommittedAsync(TestContexts.Default, reads => requests.Select(r => reads.Provide(ProjectSlots.InvoiceLineText, r)).ToArray(), Ct);

        Assert.Equal(requests.Select(Oracle), answers);
        Assert.Empty(spy.Calls);
    }
}
