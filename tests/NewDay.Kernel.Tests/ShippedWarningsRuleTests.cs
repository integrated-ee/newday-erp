using CsCheck;
using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests;

/// <summary>The codes the rule tests warn with, with en/et texts, so only the rule under test can fail (not the texts invariant).</summary>
public static class WarningRuleTestCodes
{
    [Text("en", "Another customer[ ({number})] already has this VAT number.")]
    [Text("et", "Selle KMKR numbriga klient on juba olemas[: {number}].")]
    public const string DuplicateVat = "customer.duplicate-vat-number";

    [Text("en", "Not listed anywhere.")]
    [Text("et", "Pole kuskil loetletud.")]
    public const string Unlisted = "warnfx.unlisted";

    /// <summary>Listed in <see cref="ShippedWarningsRuleTests.UntextedTable"/> but without any text: the texts check must fail.</summary>
    public const string Untexted = "warnrule.untexted";

    [Text("en", "Saved.")]
    [Text("et", "Salvestatud.")]
    public const string Saved = "warnrule.saved";
}

/// <summary>Which warning <see cref="WarnRuleModule"/> adds.</summary>
public enum WarnRuleVariant
{
    /// <summary><c>customer.duplicate-vat-number</c> with <c>number</c> C-0001 and <c>customerId</c>: listed, every arg of its kind.</summary>
    Valid,

    /// <summary>CW59: the valid warning plus an arg <c>name</c> "Acme OÜ" the table does not list.</summary>
    ExtraName,

    /// <summary>CW60: <c>warnfx.unlisted</c>, a code the table does not list.</summary>
    Unlisted,

    /// <summary>CW61: <c>number</c> "Acme OÜ", not of the number form (white space).</summary>
    NameAsNumber,

    /// <summary>A listed code (in <see cref="ShippedWarningsRuleTests.UntextedTable"/>) without a text in any language.</summary>
    Untexted,
}

[ContractName("warnrule.save")]
public sealed record WarnRuleSave(Guid CommandId, Guid ThingId) : Command(CommandId);

[ContractName("warnrule.saved")]
public sealed record WarnRuleSaved(Guid ThingId) : Event;

/// <summary>A module whose one command saves a thing and warns as <paramref name="variant"/> says.</summary>
public sealed class WarnRuleModule(WarnRuleVariant variant) : IModule
{
    public static readonly Guid OtherCustomer = new("00000000-0000-4000-8000-00000000c0c1");

    public string Name => "warnrule";

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<WarnRuleSaved>()
            .Projection<WarnRuleSaved>("warnrule.thing", (state, e) => e as WarnRuleSaved ?? state)
            .Handle<WarnRuleSave>((c, _) => Decision.Emit(StreamId.For("warnrule.thing", c.ThingId), new WarnRuleSaved(c.ThingId)).AndWarn(Warning()));

    private TypedError Warning() => variant switch
    {
        WarnRuleVariant.ExtraName => Duplicate(("number", "C-0001"), ("customerId", OtherCustomer.ToString("D")), ("name", "Acme OÜ")),
        WarnRuleVariant.Unlisted => new TypedError(WarningRuleTestCodes.Unlisted, "Not listed anywhere.", "amount", "unlisted"),
        WarnRuleVariant.NameAsNumber => Duplicate(("number", "Acme OÜ"), ("customerId", OtherCustomer.ToString("D"))),
        WarnRuleVariant.Untexted => new TypedError(WarningRuleTestCodes.Untexted, "No text.", null, "untexted"),
        _ => Duplicate(("number", "C-0001"), ("customerId", OtherCustomer.ToString("D"))),
    };

    private static TypedError Duplicate(params (string Name, string? Value)[] args) =>
        new(WarningRuleTestCodes.DuplicateVat, "Another customer already has this VAT number.", "vatNumber", "unique-vat-number", args: ErrorArgs.Of(args));
}

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> section 8 (CW59–CW61, orchestrator decision 1, invariant "every warning is
/// listed, by kind, with its texts"): <see cref="KernelProperties.Check"/> fails on a warning whose code is not in
/// <see cref="ShippedWarnings"/> (or the table passed to it), whose args are not the table's, whose arg value does not
/// have its kind's form, or whose code has no text in a catalogue language. A warning that keeps the rule passes.
/// </summary>
public sealed class ShippedWarningsRuleTests
{
    /// <summary>The shipped table plus a listed code that has no text.</summary>
    public static IReadOnlyList<WarningRule> UntextedTable { get; } =
        [.. ShippedWarnings.All, new WarningRule(WarningRuleTestCodes.Untexted, [])];

    private static Gen<Command> Saves => Gen.Guid.Select(id => (Command)new WarnRuleSave(id, id));

    private static void CheckWith(WarnRuleVariant variant, IReadOnlyList<WarningRule>? table = null) =>
        KernelProperties.Check(() => new InMemoryKernel(new WarnRuleModule(variant)), Saves, iterations: 5, maxLength: 3, warnings: table ?? ShippedWarnings.All);

    /// <summary>The whole text of a failure, inner exceptions included (CsCheck wraps the property's exception).</summary>
    private static string Failure(Action check) => Assert.ThrowsAny<Exception>(check).ToString();

    [Fact]
    public void A_listed_warning_with_args_of_their_kinds_passes()
    {
        // The control: without it the failures below could come from anything.
        CheckWith(WarnRuleVariant.Valid);
    }

    [Fact]
    public void CW59_an_extra_arg_the_table_does_not_list_fails_naming_the_code_and_the_arg()
    {
        // [SCENARIO] CW59: a name smuggled into a listed warning.
        var failure = Failure(() => CheckWith(WarnRuleVariant.ExtraName));

        Assert.Contains("customer.duplicate-vat-number", failure, StringComparison.Ordinal);
        Assert.Contains("name", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void CW60_a_code_not_in_the_table_fails()
    {
        // [SCENARIO] CW60.
        var failure = Failure(() => CheckWith(WarnRuleVariant.Unlisted));

        Assert.Contains("warnfx.unlisted", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void CW61_an_arg_value_without_its_kinds_form_fails()
    {
        // [SCENARIO] CW61: "Acme OÜ" has white space, so it is no number.
        var failure = Failure(() => CheckWith(WarnRuleVariant.NameAsNumber));

        Assert.Contains("customer.duplicate-vat-number", failure, StringComparison.Ordinal);
        Assert.Contains("number", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void A_listed_code_without_a_text_in_every_language_fails()
    {
        // Section 8: "It also fails when a warning code has no [Text] in every catalogue language".
        var failure = Failure(() => CheckWith(WarnRuleVariant.Untexted, UntextedTable));

        Assert.Contains(WarningRuleTestCodes.Untexted, failure, StringComparison.Ordinal);
    }

    [Fact]
    public void The_fixture_passes_with_its_own_table_and_fails_with_the_shipped_one_alone()
    {
        // The fixture's codes (warnfx.*) are not shipped: a property run over the fixture passes its own table, which
        // the spec lets a fixture hand to Check, and fails on the shipped table alone.
        static InMemoryKernel Fixture()
        {
            var kernel = new InMemoryKernel(new WarningFixtureModule());
            kernel.Execute(TestContexts.Default, CommandPlan.Of(WarningFixture.DefineSeries()));
            kernel.Execute(TestContexts.Default, CommandPlan.Of(new WarnOpenAccount(Guid.NewGuid(), "A1", 0m)));
            return kernel;
        }

        // Always warns (above 10 000, with a receipt): the shipped-table run must meet a warning in every sample.
        var deposits = Gen.Select(Gen.Guid, Gen.Bool).Select((id, receipt) => (Command)new WarnDeposit(id, "A1", 12_000m, Receipt: receipt));

        KernelProperties.Check(Fixture, deposits, iterations: 10, maxLength: 4, warnings: WarningFixture.Warnings);
        var failure = Failure(() => KernelProperties.Check(Fixture, deposits, iterations: 3, maxLength: 2, warnings: ShippedWarnings.All));
        Assert.Contains(WarningFixtureErrors.LargeDeposit, failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(WarningArgKind.Id, "00000000-0000-4000-8000-00000000c0c1", true)]
    [InlineData(WarningArgKind.Id, "C-0001", false)]
    [InlineData(WarningArgKind.Number, "C-0001", true)]
    [InlineData(WarningArgKind.Number, "Acme OÜ", false)]
    [InlineData(WarningArgKind.Numbers, "SI-7, SI-8", true)]
    [InlineData(WarningArgKind.Numbers, "SI-7, Foxtrot Net OÜ", false)]
    [InlineData(WarningArgKind.Code, "INF-A:p:customer:00000000-0000-4000-8000-0000000c4001", true)]
    [InlineData(WarningArgKind.Code, "INF A", false)]
    [InlineData(WarningArgKind.Amount, "7378.00", true)]
    [InlineData(WarningArgKind.Amount, "-1.0832", true)]
    [InlineData(WarningArgKind.Amount, "7 378,00", false)]
    [InlineData(WarningArgKind.Amount, "Mari", false)]
    [InlineData(WarningArgKind.Date, "2026-11-05", true)]
    [InlineData(WarningArgKind.Date, "05.11.2026", false)]
    [InlineData(WarningArgKind.Dates, "2026-10-01, 2026-11-01", true)]
    [InlineData(WarningArgKind.Dates, "2026-10-01, soon", false)]
    [InlineData(WarningArgKind.Principal, "ann", true)]
    [InlineData(WarningArgKind.Principal, "Mari Maasikas", false)]
    public void Each_kind_has_its_form(WarningArgKind kind, string value, bool fits)
    {
        // Section 8: the kinds and their forms. A name with a space fits no kind.
        var rule = new WarningRule("warnrule.saved", [new WarningArg("x", kind)]);
        var warning = new TypedError("warnrule.saved", "Saved.", args: ErrorArgs.Of(("x", value)));

        var violation = ShippedWarnings.Violation(warning, [rule]);

        Assert.True(fits == violation is null, $"{kind} '{value}': expected {(fits ? "no violation" : "a violation")}, got {violation ?? "none"}.");
    }

    [Fact]
    public void An_enum_arg_takes_only_its_listed_values_and_an_arg_may_be_left_out()
    {
        var rule = new WarningRule("warnrule.saved", [new WarningArg("partyKind", WarningArgKind.Enum, ["customer", "vendor"]), new WarningArg("partyNumber", WarningArgKind.Number)]);

        Assert.Null(ShippedWarnings.Violation(new TypedError("warnrule.saved", "Saved.", args: ErrorArgs.Of(("partyKind", "vendor"))), [rule]));
        Assert.NotNull(ShippedWarnings.Violation(new TypedError("warnrule.saved", "Saved.", args: ErrorArgs.Of(("partyKind", "person"))), [rule]));
    }

    [Fact]
    public void The_shipped_table_lists_exactly_the_codes_of_section_8_with_their_args_and_kinds()
    {
        // Section 8's table, pinned: a row added or changed without the spec fails here.
        string Row(WarningRule r) => r.Code + "(" + string.Join(",", r.Args.Select(a => a.Name + ":" + a.Kind + (a.Values is null ? "" : "[" + string.Join("|", a.Values) + "]"))) + ")";

        var rows = ShippedWarnings.All.Where(r => r.Code != "kernel.reason-required").Select(Row).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(
            new[]
            {
                "company.sent-e-invoices-keep-country(previousCountry:Code)", // parties section 9, #1017
                "company.unarchive-depends-on-policy(policyRule:Code)", // company-archive, #994
                "contract.period-not-billed(contract:Code,periodStart:Date,error:Code)", // contracts §9 (#304): a refused contract left out of a scheduled run
                "cost.late-cost-first(item:Code,location:Code,version:Number)", // manufacturing "Forwarding is paged" (#943): movements given by hand wait
                "count.approver-is-counter(person:Principal)",
                "customer.duplicate-registration-number(number:Number,customerId:Id)",
                "customer.duplicate-vat-number(number:Number,customerId:Id)",
                "e-invoice.buyer-country-missing()", // e-invoice-channel-seams decision 9a (#84): a person sends to a customer without a country
                "follow-up.muted-ignored(count:Amount)", // sales-assistant SA50 (#582): how many signals feedback muted
                "payment.bank-rate-deviates(rate:Amount,tableRate:Amount)",
                "planning.proposal-skipped(id:Code,reason:Enum[no-vendor|depends-on-skipped])", // planning P3, args id and reason
                "policy.second-person-off()", // second-person-setting decision 8 (#1107)
                "vat.annex-identifier-missing(annex:Code,partyKind:Enum[customer|vendor],partyId:Id,partyNumber:Number,amount:Amount,threshold:Amount,documents:Numbers,confirmKey:Code)",
                "vat.bank-posting-without-vendor-document(annex:Code,documentNo:Number)",
                "vat.before-first-period(returnCode:Code,documentNo:Number,taxDate:Date,firstPeriod:Date,reverses:Number)",
                "vat.first-period-hides-periods(returnCode:Code,periods:Dates)",
                "vendor.callback-phone-same-person()", // second-person-setting decision 10 (#1107)
                "vendor.duplicate-registration-number(number:Number,vendorId:Id)",
                "vendor.duplicate-vat-number(number:Number,vendorId:Id)",
            },
            rows);
        Assert.Contains(ShippedWarnings.All, r => r.Code == "kernel.reason-required");
    }
}
