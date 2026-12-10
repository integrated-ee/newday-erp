using System.Reflection;
using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-2/crm.md</c> R28a–R28f (#230): a quote that can never be invoiced is refused. Quote lines
/// check the sales account through the posting setup as the invoice does, with the invoice's codes on the same field
/// (R28a, at issue too: R28b); an all-zero quote is refused at issue with <c>quote.nothing-to-invoice</c> (R28c); a
/// quote line resolves its tax category as an invoice line (R28d); "Create invoice" is not offered for a quote that
/// can never be invoiced, as a UI gate only (R28e); as a property, a quote is issued exactly when an invoice with its
/// lines posts and gets the quote's lines, and every issued quote becomes an invoice that posts (R28f); and issue
/// refuses a draft whose lines are out of date with <c>quote.lines-outdated</c> (R28g).
/// </summary>
public sealed class QuoteInvoiceabilityTests
{
    /// <summary>A product group with no general posting setup row for DOMESTIC, and no default tax category.</summary>
    private const string Licences = "LICENCES";

    /// <summary>A product group whose DOMESTIC row has a purchase account but no sales account.</summary>
    private const string Rental = "RENTAL";

    /// <summary>A product group whose DOMESTIC sales account (3010) is blocked.</summary>
    private const string Hardware = "HARDWARE";

    /// <summary>A product group code that no record and no setup row knows.</summary>
    private const string NoSuch = "NOSUCH";

    private const string BlockedRevenue = "3010";
    private const string Department = "DEPARTMENT";
    private const string SalesDept = "SALES";
    private const string Jpy = "JPY";
    private const string SetGeneralSetup = "posting.set-general-setup";

    private static readonly StreamId Q = CrmStreams.Quote(Company, QuoteQ);

    /// <summary>The setup gaps of R28a: LICENCES (no row), RENTAL (no sales account), HARDWARE (blocked sales account).</summary>
    private static Command[] SetupGaps() =>
    [
        new CreateProductPostingGroup(Id(), Licences, "Licences"),
        new CreateProductPostingGroup(Id(), Rental, "Rental", EstonianTaxCategories.Standard),
        new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, Rental, SalesAccount: null, PurchaseAccount: EstonianAccounts.Purchases),
        new CreateAccount(Id(), BlockedRevenue, "Old revenue", AccountCategory.Income),
        new CreateProductPostingGroup(Id(), Hardware, "Hardware", EstonianTaxCategories.Standard),
        new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, Hardware, BlockedRevenue, EstonianAccounts.Purchases),
        new UpdateAccount(Id(), BlockedRevenue, Blocked: true),
        new CreateDimension(Id(), Department, "Department"),
        new CreateDimensionValue(Id(), Department, SalesDept, "Sales"),
    ];

    private static Command[] Currencies() =>
    [
        CreateUsd(), UsdRate(Day("2026-01-01"), 0.92m),
        new CreateCurrency(Id(), Jpy, "Japanese yen", 0), new SetExchangeRate(Id(), Jpy, Day("2026-01-01"), 0.0061m),
    ];

    private static InMemoryKernel GapKernel() => NewKernel([.. Currencies(), .. SetupGaps()]);

    /// <summary>The invoice with exactly these lines, without a quote (what the quote would become).</summary>
    private static PostSalesInvoice InvoiceWith(IReadOnlyList<SalesLine> lines, string? currency = null) =>
        new(Id(), CustomerC, Nov5, lines, Currency: currency);

    private static ExecutionResult SimulateInvoice(InMemoryKernel kernel, IReadOnlyList<SalesLine> lines, string? currency = null) =>
        kernel.Simulate(TestContexts.Default, CommandPlan.Of(InvoiceWith(lines, currency)));

    /// <summary>
    /// The shared (setup, account, tax, dimension) errors on the lines of a refusal: code, field, rule and the suggested
    /// command, without the document's own codes (<c>quote.*</c> or <c>invoice.*</c>), as a sorted set.
    /// </summary>
    private static string[] SharedLineErrors(ExecutionResult result, string ownPrefix) =>
        [.. result.Errors
            .Where(e => e.Field is not null && e.Field.StartsWith("lines[", StringComparison.Ordinal) && !e.Code.StartsWith(ownPrefix, StringComparison.Ordinal))
            .Select(e => $"{e.Code} @ {e.Field} rule {e.Rule} -> {e.Suggestion?.Command}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    private static SalesLine GroupLine(string productGroup, string description, decimal unitPrice = 100.00m, string? taxCategory = EstonianTaxCategories.Standard) =>
        new(description, 1m, unitPrice, productGroup, taxCategory);

    private static SalesQuoteState QuoteState(InMemoryKernel kernel, Guid? quote = null) =>
        Assert.IsType<SalesQuoteState>(State<SalesQuoteState>(kernel, CrmStreams.Quote(Company, quote ?? QuoteQ)));

    // --- R28a: the sales account is checked when the lines are built -------------------------------------------

    [Fact]
    public void R28a_a_quote_line_without_a_usable_sales_account_is_refused_with_the_invoices_code_on_the_product_group()
    {
        // [SCENARIO] R28a: one line per gap; each gets the error the invoice gives, on lines[i].productGroup.
        var kernel = GapKernel();
        SalesLine[] lines = [GroupLine(Licences, "Licence"), GroupLine(Rental, "Rental"), GroupLine(Hardware, "Hardware"), GroupLine(EstonianPostingGroups.Services, "Consulting")];

        var result = Try(kernel, NewQuote(lines: lines));

        Assert.Equal(SetGeneralSetup, Refused(result, FinanceErrors.SetupMissingPostingSetup, "lines[0].productGroup").Suggestion?.Command);
        Assert.Equal(SetGeneralSetup, Refused(result, FinanceErrors.SetupMissingAccount, "lines[1].productGroup").Suggestion?.Command);
        Refused(result, FinanceErrors.AccountBlocked, "lines[2].productGroup");
        Assert.DoesNotContain(result.Errors, e => e.Field is not null && e.Field.StartsWith("lines[3]", StringComparison.Ordinal));
        Assert.Null(State<SalesQuoteState>(kernel, Q));
    }

    [Fact]
    public void R28a_the_quotes_line_errors_are_exactly_the_invoices_for_the_same_lines()
    {
        // [SCENARIO] R28a: same code family, same field, same rule, same suggested fix as sales.post-invoice.
        var kernel = GapKernel();
        SalesLine[] lines = [GroupLine(Hardware, "Hardware"), GroupLine(NoSuch, "Unknown"), GroupLine(Rental, "Rental"), GroupLine(Licences, "Licence")];

        var quote = Try(kernel, NewQuote(lines: lines));
        var invoice = SimulateInvoice(kernel, lines);

        Assert.False(invoice.Succeeded);
        var expected = SharedLineErrors(invoice, "invoice.");
        Assert.Equal(4, expected.Length);
        Assert.Equal(expected, SharedLineErrors(quote, "quote."));
    }

    [Fact]
    public void R28a_a_setup_error_comes_together_with_the_quotes_own_line_errors()
    {
        // [SCENARIO] R28a, R28: every line error at once.
        var kernel = GapKernel();
        SalesLine[] lines = [Line(0m, 100.00m), GroupLine(Licences, "Licence")];

        var result = Try(kernel, NewQuote(lines: lines));

        Refused(result, CrmErrors.QuoteQuantityInvalid, "lines[0].quantity");
        Refused(result, FinanceErrors.SetupMissingPostingSetup, "lines[1].productGroup");
    }

    [Fact]
    public void R28a_updating_a_draft_with_a_line_without_a_sales_account_is_refused_and_keeps_the_draft()
    {
        // [SCENARIO] R28a on sales.update-quote.
        var kernel = GapKernel();
        Run(kernel, NewQuote());
        var before = Json(QuoteState(kernel));

        var result = Try(kernel, new UpdateSalesQuote(Id(), QuoteQ, Lines: [Line(2m, 100.00m), GroupLine(Rental, "Rental")]));

        Assert.Equal(SetGeneralSetup, Refused(result, FinanceErrors.SetupMissingAccount, "lines[1].productGroup").Suggestion?.Command);
        Assert.Equal(before, Json(QuoteState(kernel)));
    }

    [Fact]
    public void R28a_a_line_of_a_group_with_a_working_sales_account_is_accepted_beside_the_new_groups()
    {
        // Control: the check must not refuse groups the invoice posts (SERVICES and GOODS go to 3000).
        var kernel = GapKernel();

        var result = Try(kernel, NewQuote(lines: [Line(1m, 100.00m), GroupLine(EstonianPostingGroups.Goods, "Chair", 50.00m)]));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(186.00m, QuoteState(kernel).Total);
    }

    // --- R28b: and again at issue -------------------------------------------------------------------------------

    [Fact]
    public void R28b_a_draft_whose_sales_account_was_removed_is_refused_at_issue_without_drawing_a_number()
    {
        // [SCENARIO] R28b: the setup changed after the draft; issue checks again. The field names the quote's line.
        var kernel = NewKernel(NewQuote());
        Run(kernel, new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, EstonianPostingGroups.Services, SalesAccount: null, PurchaseAccount: EstonianAccounts.Purchases));

        var refused = Try(kernel, Issue());

        var error = Refused(refused, FinanceErrors.SetupMissingAccount, "lines[0].productGroup");
        Assert.Equal(SetGeneralSetup, error.Suggestion?.Command);
        Assert.Contains(refused.Errors, e => e.Code == FinanceErrors.SetupMissingAccount && e.Field == "lines[1].productGroup");
        Assert.Empty(refused.Numbers);
        var draft = QuoteState(kernel);
        Assert.Equal((QuoteStatus.Draft, (string?)null), (draft.Status, draft.No));

        // Fixed: the issue draws SQ-1 (the refusal used no number).
        Run(kernel, new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, EstonianPostingGroups.Services, EstonianAccounts.Revenue, EstonianAccounts.Purchases));
        var issued = Try(kernel, Issue());
        Assert.True(issued.Committed, Json(issued.Errors));
        Assert.Equal("SQ-1", Assert.Single(issued.Events.Select(e => e.Event).OfType<SalesQuoteIssued>()).No);
    }

    [Fact]
    public void R28b_a_draft_whose_sales_account_was_blocked_is_refused_at_issue()
    {
        // [SCENARIO] R28b with a blocked account: the same account checks as the invoice's posting rule.
        var kernel = NewKernel(NewQuote());
        Run(kernel, new UpdateAccount(Id(), EstonianAccounts.Revenue, Blocked: true));

        var refused = Try(kernel, Issue());

        Refused(refused, FinanceErrors.AccountBlocked, "lines[0].productGroup");
        Assert.Equal(QuoteStatus.Draft, QuoteState(kernel).Status);
    }

    // --- R28c: an all-zero quote is refused at issue -------------------------------------------------------------

    [Fact]
    public void R28c_an_all_zero_draft_is_created_but_refused_at_issue_with_quote_nothing_to_invoice()
    {
        // [SCENARIO] R28c: a draft may be unfinished; price 0 and 1 × 0.004 (0.00 at two decimals) are both zero.
        var kernel = NewKernel();
        var created = Try(kernel, NewQuote(lines: [Line(2m, 0m, "Setup"), Line(1m, 0.004m, "Rounding")]));
        Assert.True(created.Committed, Json(created.Errors));
        Assert.Equal((0m, 0m, 0m), (QuoteState(kernel).Net, QuoteState(kernel).Tax, QuoteState(kernel).Total));

        var refused = Try(kernel, Issue());

        var error = Refused(refused, CrmErrors.QuoteNothingToInvoice, "lines");
        Assert.Equal("amount-not-zero", error.Rule);
        Assert.Equal("sales.update-quote", error.Suggestion?.Command);
        Assert.Empty(refused.Numbers);
        Assert.Equal((QuoteStatus.Draft, (string?)null), (QuoteState(kernel).Status, QuoteState(kernel).No));

        // The refusal drew no number: the next quote issued is SQ-1.
        Run(kernel, NewQuote(quoteId: QuoteQ2));
        var next = Try(kernel, Issue(QuoteQ2));
        Assert.Equal("SQ-1", Assert.Single(next.Events.Select(e => e.Event).OfType<SalesQuoteIssued>()).No);
    }

    [Fact]
    public void R28c_a_jpy_quote_whose_lines_round_to_zero_yen_is_refused_at_issue()
    {
        // [SCENARIO] R28c at the currency's precision: 1 × 0.4 JPY is 0 yen (R53's rounding).
        var kernel = NewKernel(Currencies());
        Run(kernel, NewQuote(lines: [Line(1m, 0.4m)], currency: Jpy));

        Refused(Try(kernel, Issue()), CrmErrors.QuoteNothingToInvoice, "lines");
    }

    [Fact]
    public void R28c_a_revision_changed_to_all_zero_lines_is_refused_at_issue_and_stays_a_draft()
    {
        // [SCENARIO] R28c on a revision: SQ-1 revised, its lines priced at zero, issued.
        var kernel = NewKernel(NewQuote(), Issue(), new ReviseSalesQuote(Id(), QuoteQ));
        Run(kernel, new UpdateSalesQuote(Id(), QuoteQ, Lines: [Line(3m, 0m, "Consulting")]));

        var refused = Try(kernel, Issue());

        Refused(refused, CrmErrors.QuoteNothingToInvoice, "lines");
        var quote = QuoteState(kernel);
        Assert.Equal((QuoteStatus.Draft, 2, "SQ-1"), (quote.Status, quote.Revision, quote.No));
    }

    [Fact]
    public void R28c_a_quote_with_one_zero_line_and_one_priced_line_issues_and_its_invoice_posts()
    {
        // [SCENARIO] R28c: only an all-zero quote is refused; a free line beside a priced one is fine.
        var kernel = NewKernel(NewQuote(lines: [Line(1m, 0m, "Free setup"), Line(1m, 100.00m, "Consulting")]));

        var issued = Try(kernel, Issue());
        Assert.True(issued.Committed, Json(issued.Errors));
        Run(kernel, Accept(Nov5));
        var invoice = Try(kernel, InvoiceFromQuote());

        Assert.True(invoice.Committed, Json(invoice.Errors));
        Assert.Equal(124.00m, Assert.Single(invoice.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).Total);
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void R28c_quote_nothing_to_invoice_has_en_and_et_texts_and_next_steps()
    {
        var field = typeof(CrmErrors).GetField(nameof(CrmErrors.QuoteNothingToInvoice), BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal("quote.nothing-to-invoice", field.GetRawConstantValue());
        var texts = field.GetCustomAttributes<TextAttribute>().ToArray();
        var steps = field.GetCustomAttributes<NextStepAttribute>().ToArray();
        Assert.All(new[] { "en", "et" }, language =>
        {
            Assert.False(string.IsNullOrWhiteSpace(Assert.Single(texts, t => t.Language == language).Text));
            Assert.Single(steps, s => s.Language == language);
        });
    }

    // --- R28d: tax category as the invoice resolves it -----------------------------------------------------------

    [Fact]
    public void R28d_a_quote_line_without_a_category_in_a_group_without_a_default_is_refused_like_the_invoice()
    {
        // [SCENARIO] R28d: vat-from-item T24 for a group with no default category.
        var kernel = GapKernel();
        SalesLine[] lines = [GroupLine(Licences, "Licence", taxCategory: null)];

        var quote = Try(kernel, NewQuote(lines: lines));
        var invoice = SimulateInvoice(kernel, lines);

        Assert.Equal("posting.update-product-group", Refused(quote, FinanceErrors.TaxNoDefaultCategory, "lines[0].taxCategory").Suggestion?.Command);
        Assert.Contains(invoice.Errors, e => e.Code == FinanceErrors.TaxNoDefaultCategory && e.Field == "lines[0].taxCategory");
        Assert.Equal(SharedLineErrors(invoice, "invoice."), SharedLineErrors(quote, "quote."));
    }

    // --- R28e: "Create invoice" is not offered for a quote that can never be invoiced ----------------------------

    /// <summary>The record action rule of the web app (web/src/records/recordModel.ts <c>actionsFor</c>).</summary>
    private static bool Offered(RecordAction action, JsonElement values)
    {
        static JsonElement? Value(JsonElement values, string field) =>
            values.TryGetProperty(field, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? v : null;

        static string Text(JsonElement? value) => value switch
        {
            null => "",
            { ValueKind: JsonValueKind.String } v => v.GetString() ?? "",
            { ValueKind: JsonValueKind.True } => "true",
            { ValueKind: JsonValueKind.False } => "false",
            { ValueKind: JsonValueKind.Object } v => v.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String
                ? l.GetString() ?? ""
                : v.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "",
            { } v => v.GetRawText(),
        };

        var when = action.WhenField is null || Text(Value(values, action.WhenField)) == action.WhenEquals;
        var unless = action.UnlessField is null || Text(Value(values, action.UnlessField)) == "";
        return when && unless;
    }

    private static async Task<bool> CreateInvoiceOfferedAsync(InMemoryKernel kernel, Guid quote)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == CrmReadNames.Quote);
        var snapshot = await record.Read(new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()), quote.ToString("D"), Ct);
        Assert.NotNull(snapshot);
        var values = Wire(snapshot.Values);
        var invoiceActions = record.Actions.Where(a => a.Command == "sales.post-invoice").ToArray();
        Assert.NotEmpty(invoiceActions);
        return invoiceActions.Any(a => Offered(a, values));
    }

    [Fact]
    public async Task R28e_create_invoice_is_not_offered_for_an_accepted_all_zero_quote_stored_before_the_rule()
    {
        // [SCENARIO] R28e: Q was issued and accepted with zero lines before #230 (seeded events); Q2 is a normal
        // accepted quote. The invoice from Q would be refused invoice.nothing-to-post, so the action must not show.
        var kernel = NewKernel(NewQuote(quoteId: QuoteQ2), Issue(QuoteQ2), Accept(Nov5, QuoteQ2));
        QuotedLine[] zero = [new(1, "Setup", 1m, 0m, 0m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, 24m, 0m, null)];
        kernel.Seed(
            Q,
            new SalesQuoteCreated(QuoteQ, CustomerC, CustomerName, Nov5, Nov30, Eur, null, null, null, zero, 0m, 0m, 0m),
            new SalesQuoteIssued(QuoteQ, "SQ-99", 1),
            new SalesQuoteAccepted(QuoteQ, Nov5));
        Assert.Equal(QuoteStatus.Accepted, QuoteState(kernel).Status);
        Refused(kernel.Simulate(TestContexts.Default, CommandPlan.Of(InvoiceFromQuote())), SalesErrors.InvoiceNothingToPost);

        Assert.False(await CreateInvoiceOfferedAsync(kernel, QuoteQ));
        Assert.True(await CreateInvoiceOfferedAsync(kernel, QuoteQ2));

        // And Q2's is offered once (R47): gone after the invoice.
        Run(kernel, InvoiceFromQuote(quoteId: QuoteQ2));
        Assert.False(await CreateInvoiceOfferedAsync(kernel, QuoteQ2));
    }

    [Fact]
    public void R28e_hiding_create_invoice_is_a_ui_gate_only_an_api_caller_giving_lines_invoices_the_all_zero_quote()
    {
        // [SCENARIO] R28e (#230 review): the hidden action blocks nothing in the API. sales.post-invoice from the
        // all-zero accepted Q with lines given (R40: given lines win) posts and links to Q.
        var kernel = NewKernel();
        QuotedLine[] zero = [new(1, "Setup", 1m, 0m, 0m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, 24m, 0m, null)];
        kernel.Seed(
            Q,
            new SalesQuoteCreated(QuoteQ, CustomerC, CustomerName, Nov5, Nov30, Eur, null, null, null, zero, 0m, 0m, 0m),
            new SalesQuoteIssued(QuoteQ, "SQ-99", 1),
            new SalesQuoteAccepted(QuoteQ, Nov5));

        var result = Try(kernel, InvoiceFromQuote(lines: [Line(1m, 100.00m, "Setup")]));

        Assert.True(result.Committed, Json(result.Errors));
        var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
        Assert.Equal(((Guid?)QuoteQ, 124.00m), (posted.QuoteId, posted.Total));
        Assert.Equal(posted.No, QuoteState(kernel).InvoiceNo);
    }

    // --- R28g: issue refuses a draft whose lines are out of date -----------------------------------------------

    private static SalesLine[] R27Defaulted() =>
        [new("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, TaxCategory: null), new("Travel", 1m, 50.00m, EstonianPostingGroups.Services, TaxCategory: null)];

    private static UpdateProductPostingGroup ServicesDefault(string category) =>
        new(Id(), EstonianPostingGroups.Services, DefaultTaxCategory: Optional.Of(category));

    [Fact]
    public void R28g_a_draft_whose_default_category_changed_is_refused_at_issue_until_updated()
    {
        // [SCENARIO] R28g: the draft defaulted SERVICES to STANDARD (84.00 tax); the group now defaults to REDUCED-9,
        // so the invoice would carry 31.50. Issue refuses rather than sending totals the invoice will not have.
        var kernel = NewKernel(NewQuote(lines: R27Defaulted()));
        Assert.Equal(84.00m, QuoteState(kernel).Tax);
        Run(kernel, ServicesDefault(EstonianTaxCategories.Reduced9));

        var refused = Try(kernel, Issue());

        var error = Refused(refused, CrmErrors.QuoteLinesOutdated, "lines");
        Assert.Equal("lines-current", error.Rule);
        Assert.Equal("sales.update-quote", error.Suggestion?.Command);
        Assert.Empty(refused.Numbers);
        var draft = QuoteState(kernel);
        Assert.Equal((QuoteStatus.Draft, (string?)null, 84.00m), (draft.Status, draft.No, draft.Tax));

        // The update with the same lines recalculates them; then the issue draws SQ-1 and the invoice posts the quote's total.
        var updated = Try(kernel, new UpdateSalesQuote(Id(), QuoteQ, Lines: R27Defaulted()));
        var changed = Assert.Single(updated.Events.Select(e => e.Event).OfType<SalesQuoteUpdated>());
        Assert.Equal((350.00m, 31.50m, 381.50m), (changed.Net, changed.Tax, changed.Total));
        Assert.All(changed.Lines, l => Assert.Equal((EstonianTaxCategories.Reduced9, 9m), (l.TaxCategory, l.TaxRate)));

        var issued = Try(kernel, Issue());
        Assert.Equal("SQ-1", Assert.Single(issued.Events.Select(e => e.Event).OfType<SalesQuoteIssued>()).No);
        Run(kernel, Accept(Nov5));
        var invoice = Try(kernel, InvoiceFromQuote());
        Assert.Equal(381.50m, Assert.Single(invoice.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).Total);
    }

    [Fact]
    public void R28g_lines_that_name_their_category_are_not_outdated_by_a_default_change()
    {
        // [SCENARIO] R28g control: R27's lines name STANDARD, so the new default does not touch them.
        var kernel = NewKernel(NewQuote());
        Run(kernel, ServicesDefault(EstonianTaxCategories.Reduced9));

        var issued = Try(kernel, Issue());

        Assert.True(issued.Committed, Json(issued.Errors));
        Assert.Equal(434.00m, QuoteState(kernel).Total);
    }

    [Fact]
    public void R28g_a_dimension_setup_change_that_leaves_the_quotes_lines_as_they_are_does_not_refuse_issue()
    {
        // [SCENARIO] R28g, dimension variant (open question 16): there are no dimension defaults; a quote line keeps
        // its dimension values as given, so moving DEPARTMENT into a global slot after the draft changes no quote line.
        var kernel = GapKernel();
        SalesLine[] lines = [new("Consulting", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new DimensionValueRef(Department, SalesDept)])];
        Run(kernel, NewQuote(lines: lines));
        Run(kernel, new SetGlobalDimensions(Id(), Department, null, null, null));

        var issued = Try(kernel, Issue());

        Assert.True(issued.Committed, Json(issued.Errors));
        Run(kernel, Accept(Nov5));
        var invoice = Try(kernel, InvoiceFromQuote());
        Assert.True(invoice.Committed, Json(invoice.Errors));
        Assert.Equal(124.00m, Assert.Single(invoice.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).Total);
    }

    [Fact]
    public void R28g_quote_lines_outdated_has_en_and_et_texts_and_next_steps()
    {
        var field = typeof(CrmErrors).GetField(nameof(CrmErrors.QuoteLinesOutdated), BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal("quote.lines-outdated", field.GetRawConstantValue());
        Assert.All(new[] { "en", "et" }, language =>
        {
            Assert.False(string.IsNullOrWhiteSpace(Assert.Single(field.GetCustomAttributes<TextAttribute>(), t => t.Language == language).Text));
            Assert.Single(field.GetCustomAttributes<NextStepAttribute>(), s => s.Language == language);
        });
    }

    // --- R28f: properties -------------------------------------------------------------------------------------

    private static readonly string[] Categories =
    [
        EstonianTaxCategories.Standard,
        EstonianTaxCategories.Reduced9,
        EstonianTaxCategories.Zero,
        EstonianTaxCategories.Exempt,
    ];

    private static readonly string[] Groups = [EstonianPostingGroups.Services, EstonianPostingGroups.Goods, EstonianPostingGroups.Services, Licences, Rental, Hardware, NoSuch];

    /// <summary>A unit price: zero, sub-cent (rounds to zero at two decimals, and to zero yen), or a normal price.</summary>
    private static readonly Gen<decimal> PriceGen = Gen.OneOf(
        Gen.Const(0m),
        Gen.Int[1, 4].Select(n => n / 1000m),
        Gen.Long[1, 500_000_000L].Select(p => p / 10_000m));

    /// <summary>A named category, or none (the product group's default, switched by the customer's treatment).</summary>
    private static readonly Gen<string?> CategoryGen = Gen.OneOf<string?>([null, null, .. Categories]);

    /// <summary>No dimensions, or DEPARTMENT=SALES.</summary>
    private static readonly Gen<IReadOnlyList<DimensionValueRef>?> DimensionsGen =
        Gen.OneOf<IReadOnlyList<DimensionValueRef>?>(null, null, [new DimensionValueRef(Department, SalesDept)]);

    private static readonly Gen<SalesLine> LineGen =
        Gen.Select(Gen.Int[1, 5_000], PriceGen, CategoryGen, Gen.OneOf(Groups), DimensionsGen, (q, price, category, group, dimensions) =>
            new SalesLine("Line", q / 1000m, price, group, category, dimensions));

    private static readonly Gen<SalesLine[]> LinesGen = LineGen.Array[1, 4];

    private static readonly Gen<string?> CurrencyGen = Gen.OneOf<string?>(null, Usd, Jpy);

    /// <summary>A setup change between draft and issue (R28f, R28g); it may be refused, which changes nothing.</summary>
    private static readonly Gen<Command> SetupChangeGen = Gen.OneOf(
        Gen.Select(Gen.OneOf(EstonianPostingGroups.Services, EstonianPostingGroups.Goods), Gen.OneOf(EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Zero), (group, category) =>
            (Command)new UpdateProductPostingGroup(Id(), group, DefaultTaxCategory: Optional.Of(category))),
        Gen.OneOf<string?>(null, EstonianAccounts.Revenue).Select(account =>
            (Command)new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, EstonianPostingGroups.Services, account, EstonianAccounts.Purchases)),
        Gen.Bool.Select(blocked => (Command)new UpdateAccount(Id(), EstonianAccounts.Revenue, Blocked: blocked)),
        Gen.OneOf<string?>(null, Department).Select(global => (Command)new SetGlobalDimensions(Id(), global, null, null, null)));

    /// <summary>What the invoice and the quote must agree on, line by line, as canonical JSON.</summary>
    private static string QuoteLines(SalesQuoteState quote) =>
        Json(quote.Lines.Select(l => new { l.LineNo, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxCategory, l.TaxRate, l.TaxAmount }).ToArray());

    private static string InvoiceLines(SalesInvoicePosted invoice) =>
        Json(invoice.Lines.Select(l => new { l.LineNo, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxCategory, l.TaxRate, l.TaxAmount }).ToArray());

    private static readonly string[] IssueRefusalFamilies = ["quote.nothing-to-invoice", "quote.lines-outdated", "setup.", "account.", "tax.", "dimension."];

    [Fact]
    public void R28f_with_setup_changes_between_draft_and_issue_a_quote_is_issued_exactly_when_its_lines_are_current_and_invoiceable()
    {
        // [PROPERTY] R28f + R28g (#230 review): after random setup changes, issue commits exactly when an invoice with the
        // same lines posts *and* gets the lines the quote stored; then the invoice from the quote posts the quote's
        // lines and totals. Changes happen only between draft and issue (after issue, open question 14).
        Gen.Select(LinesGen, CurrencyGen, SetupChangeGen.Array[0, 3]).Sample((lines, currency, changes) =>
        {
            var kernel = GapKernel();
            if (!kernel.Execute(TestContexts.Default, CommandPlan.Of(NewQuote(lines: lines, currency: currency))).Committed)
            {
                return; // refused creates: the property below
            }

            foreach (var change in changes)
            {
                kernel.Execute(TestContexts.Default, CommandPlan.Of(change));
            }

            var draft = QuoteState(kernel);
            var invoice = SimulateInvoice(kernel, lines, currency);
            var invoicedLines = invoice.Succeeded ? InvoiceLines(Assert.Single(invoice.Events.Select(e => e.Event).OfType<SalesInvoicePosted>())) : null;
            var current = invoicedLines == QuoteLines(draft);

            var issued = Try(kernel, Issue());

            Assert.True(
                current == issued.Committed,
                $"Issue committed: {issued.Committed} ({Json(issued.Errors)}); the invoice posts with the quote's lines: {current} (invoice {invoicedLines ?? Json(invoice.Errors)}, quote {QuoteLines(draft)}).");
            if (!issued.Committed)
            {
                Assert.NotEmpty(issued.Errors);
                Assert.All(issued.Errors, e => Assert.Contains(IssueRefusalFamilies, f => e.Code.StartsWith(f, StringComparison.Ordinal)));
                if (invoice.Succeeded)
                {
                    Refused(issued, CrmErrors.QuoteLinesOutdated, "lines");
                }

                Assert.Empty(issued.Numbers);
                return;
            }

            Run(kernel, Accept(Nov5));
            var quote = QuoteState(kernel);
            var fromQuote = Try(kernel, InvoiceFromQuote(postingDate: Nov30));

            Assert.True(fromQuote.Committed, $"Issued quote {Json(quote)} could not be invoiced: {Json(fromQuote.Errors)}");
            var posted = Assert.Single(fromQuote.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
            Assert.Equal(QuoteLines(quote), InvoiceLines(posted));
            Assert.Equal((quote.Currency, quote.Net, quote.Tax, quote.Total), (posted.Currency, posted.Net, posted.Tax, posted.Total));
            LedgerAssert.Balanced(kernel);
        }, iter: 150, threads: 1);
    }

    [Fact]
    public void R28f_a_quote_is_issued_exactly_when_an_invoice_with_its_lines_posts_and_then_its_invoice_posts()
    {
        // [PROPERTY] R28f: issued ⇔ invoiceable (setup fixed, period open, rates known); a refused quote names the
        // invoice's line errors; an issued quote, accepted, always becomes an invoice that commits with its totals.
        Gen.Select(LinesGen, CurrencyGen).Sample((lines, currency) =>
        {
            var kernel = GapKernel();
            var invoice = SimulateInvoice(kernel, lines, currency);

            var created = kernel.Execute(TestContexts.Default, CommandPlan.Of(NewQuote(lines: lines, currency: currency)));
            if (!created.Committed)
            {
                Assert.False(invoice.Succeeded, $"The quote was refused ({Json(created.Errors)}) but an invoice with its lines posts.");
                var shared = SharedLineErrors(created, "quote.");
                Assert.NotEmpty(shared);
                Assert.Equal(SharedLineErrors(invoice, "invoice."), shared);
                return;
            }

            var issued = Try(kernel, Issue());
            Assert.True(
                invoice.Succeeded == issued.Committed,
                $"Issue committed: {issued.Committed} ({Json(issued.Errors)}); an invoice with the same lines posts: {invoice.Succeeded} ({Json(invoice.Errors)}).");
            if (!issued.Committed)
            {
                Refused(issued, CrmErrors.QuoteNothingToInvoice, "lines");
                Assert.Contains(invoice.Errors, e => e.Code == SalesErrors.InvoiceNothingToPost);
                return;
            }

            Run(kernel, Accept(Nov5));
            var quote = QuoteState(kernel);
            var fromQuote = Try(kernel, InvoiceFromQuote(postingDate: Nov30));

            Assert.True(fromQuote.Committed, $"Issued quote {Json(quote)} could not be invoiced: {Json(fromQuote.Errors)}");
            var posted = Assert.Single(fromQuote.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
            Assert.Equal((quote.Currency, quote.Net, quote.Tax, quote.Total), (posted.Currency, posted.Net, posted.Tax, posted.Total));
            LedgerAssert.Balanced(kernel);
        }, iter: 120, threads: 1);
    }

    private static readonly Guid[] Quotes = [QuoteQ, QuoteQ2];

    private static readonly Gen<Command> QuoteCommand = Gen.OneOf(
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), LinesGen, CurrencyGen, (id, q, lines, currency) => (Command)new CreateSalesQuote(id, q, CustomerC, Nov5, Nov30, lines, currency)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), LinesGen, (id, q, lines) => (Command)new UpdateSalesQuote(id, q, Lines: lines)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), (id, q) => (Command)new IssueSalesQuote(id, q)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), (id, q) => (Command)new IssueSalesQuote(id, q)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), Gen.Int[5, 30], (id, q, day) => (Command)new AcceptSalesQuote(id, q, new DateOnly(2026, 11, day))),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), Gen.Int[5, 30], (id, q, day) => (Command)new DeclineSalesQuote(id, q, new DateOnly(2026, 11, day))),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), (id, q) => (Command)new ReviseSalesQuote(id, q)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), (id, q) => (Command)new PostSalesInvoice(id, CustomerC, Nov30, [], QuoteId: q)));

    [Fact]
    public void R28f_after_any_quote_commands_every_sent_or_accepted_quote_can_still_be_accepted_and_invoiced()
    {
        // [PROPERTY] R28f over random sequences (with the kernel invariants of KernelProperties.Check): whatever the
        // order of creates, updates, issues and revisions, a quote that is sent or accepted and not yet invoiced
        // simulates accept-then-invoice (or invoice) successfully. Simulate writes nothing, so the check is free.
        KernelProperties.Check(GapKernel, QuoteCommand, kernel =>
        {
            foreach (var id in Quotes)
            {
                var quote = State<SalesQuoteState>(kernel, CrmStreams.Quote(Company, id));
                if (quote is null || quote.InvoiceNo is not null || quote.Status is not (QuoteStatus.Sent or QuoteStatus.Accepted))
                {
                    continue;
                }

                var invoice = new PostSalesInvoice(Id(), CustomerC, Nov30, [], QuoteId: id);
                var plan = quote.Status == QuoteStatus.Sent
                    ? CommandPlan.Of(new AcceptSalesQuote(Id(), id, quote.QuoteDate), invoice)
                    : CommandPlan.Of(invoice);
                var simulated = kernel.Simulate(TestContexts.Default, plan);

                Assert.True(simulated.Succeeded, $"{quote.Status} quote {Json(quote)} cannot be invoiced: {Json(simulated.Errors)}");
                var posted = Assert.Single(simulated.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
                Assert.Equal(quote.Total, posted.Total);
            }
        }, iterations: 50, maxLength: 12);
    }
}
