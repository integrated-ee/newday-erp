using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.InvoiceDrafts.DraftKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>
/// docs/specs/sales-invoice-drafts.md section 1 (#350), DR1–DR17 and DR19–DR19b: <c>sales.save-invoice-draft</c> stores what
/// was typed, posts nothing, names the version it changes, and writes nothing when nothing changed. DR18 (the API reader)
/// is in the contract tests.
/// </summary>
public sealed class SaveInvoiceDraftTests
{
    [Fact]
    public void DR1_a_new_draft_takes_the_commands_id_and_posts_nothing()
    {
        // [SCENARIO] DR1.
        var kernel = DraftBooks();
        var outside = Outside(kernel);

        var result = Ok(kernel, SaveD());

        Assert.Equal(
            Json(new SalesInvoiceDraftSaved(D, C1, NameOne, Dec21, XLines(), null, null, null, null, null, null, null, null, null, 350.00m, Eur)),
            Json(Saved(result, D)));
        Assert.Empty(result.JournalEntries);
        Assert.Empty(result.Numbers);
        AssertOpen(kernel, D);
        Assert.Equal(outside, Outside(kernel));
    }

    [Fact]
    public void DR1_the_stream_is_keyed_by_company_and_draft_and_every_given_member_is_stored()
    {
        // [SCENARIO] DR1 with every member given: nothing the caller typed is dropped or worked out.
        var kernel = DraftBooks(new CreateDimension(Id(), "DEPARTMENT", "Department"), new CreateDimensionValue(Id(), "DEPARTMENT", "SALES", "Sales"));
        var quote = Id();
        SalesInvoiceDraftLine[] lines =
        [
            new("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new DimensionValueRef("DEPARTMENT", "SALES")], "SH-1", 2, new DateOnly(2026, 12, 3)),
        ];
        var save = new SaveSalesInvoiceDraft(
            D, C1, lines, new DateOnly(2026, 12, 31), new DateOnly(2026, 12, 30), new DateOnly(2026, 12, 29), new DateOnly(2027, 2, 1), Eur, "PO 7", quote, null, "MA-7");

        var saved = Saved(Ok(kernel, save), D);

        Assert.Equal("sales.invoice-draft/" + Company.Value.ToString("D") + ":" + D.ToString("D"), Stream(D).ToString());
        Assert.Equal(
            Json(new SalesInvoiceDraftSaved(
                D, C1, NameOne, Dec21, lines, new DateOnly(2026, 12, 31), new DateOnly(2026, 12, 30), new DateOnly(2026, 12, 29), new DateOnly(2027, 2, 1), Eur, "PO 7", quote, null, "MA-7", 300.00m, Eur)),
            Json(saved));
    }

    [Fact]
    public void DR2_a_customer_alone_is_enough()
    {
        // [SCENARIO] DR2.
        var kernel = DraftBooks();

        var saved = Saved(Ok(kernel, new SaveSalesInvoiceDraft(D, C1)), D);

        Assert.Empty(saved.Lines);
        Assert.Equal((0m, Eur, (string?)null), (saved.Net, saved.NetCurrency, saved.Currency));
    }

    [Fact]
    public void DR3_unfinished_lines_are_kept_and_the_net_adds_amounts_rounded_line_by_line()
    {
        // [SCENARIO] DR3: 3 × 0.335 = 1.005, rounded to 1.01 on each line: 2.02, not 2.01 on the sum.
        var kernel = DraftBooks();
        SalesInvoiceDraftLine[] lines = [new("Consulting"), new(Quantity: 3m, UnitPrice: 0.335m), new(Quantity: 3m, UnitPrice: 0.335m), new(UnitPrice: 5m), new()];

        var saved = Saved(Ok(kernel, new SaveSalesInvoiceDraft(D, C1, lines)), D);

        Assert.Equal(Json(lines), Json(saved.Lines));
        Assert.Equal(2.02m, saved.Net);
    }

    [Fact]
    public void Blank_texts_are_stored_as_none_and_others_as_typed()
    {
        // [SCENARIO] section "Save": blank texts are stored as null, others as typed.
        var kernel = DraftBooks();
        var save = new SaveSalesInvoiceDraft(D, C1, [new("  ", 1m, 10m, " ", "")], Reference: "   ", IssuedNo: "");

        var saved = Saved(Ok(kernel, save), D);

        Assert.Equal(((string?)null, (string?)null), (saved.Reference, saved.IssuedNo));
        Assert.Equal(Json(new SalesInvoiceDraftLine(Quantity: 1m, UnitPrice: 10m)), Json(Assert.Single(saved.Lines)));

        var typed = Saved(Ok(kernel, new SaveSalesInvoiceDraft(E, C1, [new(" Consulting ")], Reference: " PO 7 ")), E);
        Assert.Equal((" PO 7 ", " Consulting "), (typed.Reference, Assert.Single(typed.Lines).Description));
    }

    [Fact]
    public void DR4_an_unknown_customer_and_one_of_another_company_are_refused()
    {
        // [SCENARIO] DR4.
        var kernel = DraftBooks();
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000350c2")) };
        var theirs = Id();
        Given(kernel, other, new CreateCompany(Id(), other.Company.Value, "Other OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)), ApplyPack(), NewCustomer(theirs, name: "Their Customer"));

        Only(Refused(kernel, SaveX(D, Id())), SalesErrors.CustomerNotFound, "customerId", "customer-exists");
        Only(Refused(kernel, SaveX(D, theirs)), SalesErrors.CustomerNotFound, "customerId", "customer-exists");
    }

    [Fact]
    public void A_company_that_does_not_exist_is_refused_alone()
    {
        // [SCENARIO] sections "Save" and "Discard": the company check comes first, whatever else is wrong.
        var kernel = DraftBooks();
        var nowhere = TestContexts.Default with { Company = new CompanyId(Id()) };

        Assert.Equal(FinanceErrors.CompanyNotFound, Assert.Single(Refused(kernel, nowhere, new SaveSalesInvoiceDraft(Id(), Id(), [new(Quantity: 0m)]))).Code);
        Assert.Equal(FinanceErrors.CompanyNotFound, Assert.Single(Refused(kernel, nowhere, Discard(Id()))).Code);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.0000001")]
    [InlineData("1000000000000")]
    public void DR5_a_given_quantity_keeps_the_posting_limits(string quantity) =>
        Only(Refused(DraftBooks(), new SaveSalesInvoiceDraft(D, C1, [new(Quantity: Dec(quantity))])), SalesErrors.InvoiceQuantityInvalid, "lines[0].quantity");

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.0000001")]
    [InlineData("1000000000000")]
    public void DR5_a_given_unit_price_keeps_the_posting_limits(string price) =>
        Only(Refused(DraftBooks(), new SaveSalesInvoiceDraft(D, C1, [new(UnitPrice: Dec(price))])), SalesErrors.InvoiceUnitPriceInvalid, "lines[0].unitPrice");

    [Fact]
    public void DR5_the_limits_themselves_and_a_price_of_zero_are_accepted()
    {
        // [SCENARIO] DR5, the other side of each limit: decision 7.
        var kernel = DraftBooks();

        var saved = Saved(Ok(kernel, new SaveSalesInvoiceDraft(D, C1, [new(Quantity: 0.000001m, UnitPrice: 0m), new(Quantity: 999_999_999_999m), new(UnitPrice: 999_999_999_999.999999m)])), D);

        Assert.Equal((3, 0m), (saved.Lines.Count, saved.Net));
    }

    [Fact]
    public void DR5_a_null_line_is_refused_and_several_broken_values_are_reported_together()
    {
        // [SCENARIO] DR5: the customer, every line and the currency in one answer.
        var kernel = DraftBooks();

        Only(Refused(kernel, new SaveSalesInvoiceDraft(D, C1, [null!])), SalesErrors.InvoiceLineRequired, "lines[0]");

        var errors = Refused(kernel, new SaveSalesInvoiceDraft(D, Id(), [new(Quantity: 0m, UnitPrice: -1m), DLine(1m, 1m), new(Quantity: -1m)], Currency: "XXX"));
        Assert.Equal(
            new[]
            {
                (FinanceErrors.CurrencyNotFound, "currency"),
                (SalesErrors.CustomerNotFound, "customerId"),
                (SalesErrors.InvoiceQuantityInvalid, "lines[0].quantity"),
                (SalesErrors.InvoiceQuantityInvalid, "lines[2].quantity"),
                (SalesErrors.InvoiceUnitPriceInvalid, "lines[0].unitPrice"),
            },
            errors.Select(e => (e.Code, e.Field!)).OrderBy(e => e.Code, StringComparer.Ordinal).ThenBy(e => e.Item2, StringComparer.Ordinal));
    }

    [Fact]
    public void DR6_a_currency_needs_no_rate_an_empty_one_stays_empty_and_an_unknown_one_is_refused()
    {
        // [SCENARIO] DR6.
        var kernel = DraftBooks(CreateUsd());

        var usd = Saved(Ok(kernel, SaveX(D) with { Currency = Usd }), D);
        var none = Saved(Ok(kernel, SaveX(E)), E);

        Assert.Equal((Usd, Usd, 350.00m), (usd.Currency, usd.NetCurrency, usd.Net));
        Assert.Equal((null, Eur, 350.00m), (none.Currency, none.NetCurrency, none.Net));
        Only(Refused(kernel, SaveX() with { Currency = "XXX" }), FinanceErrors.CurrencyNotFound, "currency");
    }

    [Fact]
    public void DR6_the_net_is_rounded_to_the_decimals_of_the_drafts_currency()
    {
        // [SCENARIO] section "Save": Net rounds to the currency's decimals. A currency without decimals: 2 × 1.25 = 2.5 → 3.
        var kernel = DraftBooks(new CreateCurrency(Id(), "JPY", "Yen", 0));

        var saved = Saved(Ok(kernel, new SaveSalesInvoiceDraft(D, C1, [new(Quantity: 2m, UnitPrice: 1.25m)], Currency: "JPY")), D);

        Assert.Equal((3m, "JPY"), (saved.Net, saved.NetCurrency));
    }

    [Fact]
    public void DR7_a_blocked_customer_is_accepted()
    {
        // [SCENARIO] DR7.
        var kernel = DraftBooks(new UpdateCustomer(Id(), C1, Blocked: true));

        Assert.Equal(350.00m, Saved(Ok(kernel, SaveD()), D).Net);
    }

    [Fact]
    public void DR8_what_posting_checks_is_not_checked_at_the_save()
    {
        // [SCENARIO] DR8.
        var kernel = DraftBooks(V1Invoice() with { IssuedNo = "MA-1" });
        var save = new SaveSalesInvoiceDraft(
            D, C1, [new("Consulting", 1m, 10m, "NO-GROUP", "NO-CATEGORY", [new DimensionValueRef("NO-DIM", "X")], "SH-404", 9)],
            PostingDate: new DateOnly(2031, 1, 1), DocumentDate: Dec21, DueDate: new DateOnly(2026, 12, 1), QuoteId: Id(), IssuedNo: "MA-1");

        var saved = Saved(Ok(kernel, save), D);

        Assert.Equal(
            (save.PostingDate, save.DueDate, save.QuoteId, "MA-1", "NO-GROUP", "NO-CATEGORY", "SH-404"),
            (saved.PostingDate, saved.DueDate, saved.QuoteId, saved.IssuedNo, saved.Lines[0].ProductGroup, saved.Lines[0].TaxCategory, saved.Lines[0].ShipmentNo));
    }

    [Fact]
    public async Task DR9_a_change_writes_the_whole_content_as_the_next_version_of_the_same_draft()
    {
        // [SCENARIO] DR9.
        var kernel = DraftBooks(SaveD());

        var saved = Saved(Ok(kernel, Resave(D, 1, first: 4m)), D);

        Assert.Equal((Json(XLines(4m)), 450.00m, NameOne, D), (Json(saved.Lines), saved.Net, saved.CustomerName, saved.DraftId));
        AssertOpen(kernel, D, version: 2, net: 450.00m);
        Assert.Equal([D], await ListedAsync(kernel));
    }

    [Fact]
    public void DR10_a_member_left_out_of_a_change_is_empty_afterwards()
    {
        // [SCENARIO] DR10: the command is the whole content.
        var kernel = DraftBooks(SaveD() with { Reference = "PO 7", DueDate = new DateOnly(2027, 1, 31), IssuedNo = "MA-1" });

        var saved = Saved(Ok(kernel, Resave(D, 1)), D);

        Assert.Equal(((string?)null, (DateOnly?)null, (string?)null), (saved.Reference, saved.DueDate, saved.IssuedNo));
        Assert.Null(StateOf(kernel, D).Content.Reference);
        Assert.Empty(Saved(Ok(kernel, new SaveSalesInvoiceDraft(Id(), C1, DraftId: D, DraftVersion: 2)), D).Lines);
    }

    [Fact]
    public void DR11_a_draft_can_move_to_another_customer()
    {
        // [SCENARIO] DR11.
        var kernel = DraftBooks(SaveD());

        var saved = Saved(Ok(kernel, Resave(D, 1, customer: C2)), D);

        Assert.Equal((C2, NameTwo), (saved.CustomerId, saved.CustomerName));
    }

    [Fact]
    public void DR12_a_save_that_changes_nothing_writes_nothing_even_a_day_later()
    {
        // [SCENARIO] DR12: the saving date and the name are not content.
        var clock = Clock();
        var kernel = DraftBooks(clock, SaveD());
        clock.Now = clock.Now.AddDays(1);

        Assert.Empty(Ok(kernel, Resave(D, 1)).Events);
        // 3.00 is 3, blank is none: the server sees no difference (DR74a).
        Assert.Empty(Ok(kernel, new SaveSalesInvoiceDraft(Id(), C1, [DLine(3.00m, 100m, "Consulting"), DLine(1m, 50.0m, "Travel")], Reference: " ", DraftId: D, DraftVersion: 1)).Events);

        AssertOpen(kernel, D);
        Assert.Equal(Dec21, StateOf(kernel, D).Content.SavedOn);

        // The other side: the same day's real change does carry the new date.
        Assert.Equal(Dec22, Saved(Ok(kernel, Resave(D, 1, first: 4m)), D).SavedOn);
    }

    [Fact]
    public void DR12_the_order_of_lines_is_content()
    {
        // [SCENARIO] decision 14: only an equal content is no change.
        var kernel = DraftBooks(SaveD());

        var swapped = Ok(kernel, new SaveSalesInvoiceDraft(Id(), C1, [.. XLines().Reverse()], DraftId: D, DraftVersion: 1));

        Assert.Equal(["Travel", "Consulting"], Saved(swapped, D).Lines.Select(l => l.Description));
    }

    [Fact]
    public void DR13_a_change_names_the_current_version()
    {
        // [SCENARIO] DR13; the draft check is reported alone, also when the content is broken.
        var kernel = DraftBooks(SaveD(), Resave(D, 1, first: 4m));

        Conflict(Refused(kernel, Resave(D, 1)), 2);
        Conflict(Refused(kernel, Resave(D, 3)), 2);
        VersionRequired(Refused(kernel, Resave(D, null)));
        Conflict(Refused(kernel, Resave(D, 1, first: -1m, customer: Id())), 2);
        AssertOpen(kernel, D, version: 2, net: 450.00m);
    }

    [Fact]
    public void Decision_6_a_version_without_a_draft_is_ignored()
    {
        // [SCENARIO] decision 6: without a draftId, draftVersion is ignored; a new draft is saved.
        var kernel = DraftBooks();

        Ok(kernel, SaveD() with { DraftVersion = 7 });

        AssertOpen(kernel, D);
    }

    [Fact]
    public void DR14_a_draft_nobody_saved_and_one_of_another_company_are_not_found()
    {
        // [SCENARIO] DR14.
        var kernel = DraftBooks();
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000350c2")) };
        var theirCustomer = Id();
        Given(
            kernel, other, new CreateCompany(Id(), other.Company.Value, "Other OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)), ApplyPack(),
            NewCustomer(theirCustomer, name: "Their Customer"), new SaveSalesInvoiceDraft(E, theirCustomer));

        NotFound(Refused(kernel, Resave(Id(), 1)));
        NotFound(Refused(kernel, Resave(E, 1)));
        NotFound(Refused(kernel, Discard(E)));
        NotFound(Refused(kernel, PostX(E)));
    }

    [Fact]
    public void DR15_a_closed_draft_cannot_be_changed()
    {
        // [SCENARIO] DR15; closed comes before the version (a missing one here).
        var kernel = DraftBooks(SaveD(), SaveX(E), PostX(D), Discard(E));

        Closed(Refused(kernel, Resave(D, 2)), "posted", "SI-1");
        Closed(Refused(kernel, Resave(D, null)), "posted", "SI-1");
        Closed(Refused(kernel, Resave(E, 2)), "discarded");
    }

    [Fact]
    public async Task DR16_a_retry_the_next_day_returns_the_original_result()
    {
        // [SCENARIO] DR16: the server's date is not part of the caller's intent.
        var clock = Clock();
        var kernel = DraftBooks(clock);
        var save = SaveD();
        var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(save));
        Assert.True(first.Committed, Json(first.Errors));
        clock.Now = clock.Now.AddDays(1);

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(save));

        Assert.True(again.Committed && again.Duplicate, Json(again.Errors));
        Assert.Equal(Json(first.Events), Json(again.Events));
        AssertOpen(kernel, D);
        Assert.Equal([D], await ListedAsync(kernel));
    }

    [Fact]
    public void DR17_a_required_custom_field_may_be_missing_but_not_emptied()
    {
        // [SCENARIO] DR17.
        var kernel = DraftBooks(InvoiceField("region", required: true));

        AssertCustom(null, Saved(Ok(kernel, SaveX(E)), E).Custom);
        AssertCustom(V("""{"region":"north"}"""), Saved(Ok(kernel, SaveD() with { Custom = V("""{"region":"north"}""") }), D).Custom);
        Assert.Empty(Ok(kernel, Resave(D, 1)).Events); // left out: kept, so nothing changed
        AssertCustom(V("""{"region":"north"}"""), Saved(Ok(kernel, Resave(D, 1, first: 4m)), D).Custom);
        Only(Refused(kernel, Resave(D, 2) with { Custom = V("""{"region":null}""") }), "schema.value-required", "custom.region");
    }

    [Fact]
    public void Decision_9_no_default_is_filled_into_a_draft_and_a_value_is_still_checked()
    {
        // [SCENARIO] decision 9: the slot is partial, so a default waits for the posting; an unknown field is refused.
        var kernel = DraftBooks(InvoiceField("region") with { Default = J("\"north\"") });

        AssertCustom(null, Saved(Ok(kernel, SaveD()), D).Custom);
        Assert.Equal("custom.colour", Assert.Single(Refused(kernel, SaveX() with { Custom = V("""{"colour":"red"}""") })).Field);

        var posted = Ok(kernel, PostX(D));
        AssertCustom(V("""{"region":"north"}"""), Assert.Single(posted.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).Custom);
    }

    [Fact]
    public void DR19_a_custom_field_left_out_is_kept_and_one_given_as_null_is_cleared()
    {
        // [SCENARIO] DR19.
        var kernel = DraftBooks(InvoiceField("region"), InvoiceField("note"), SaveD() with { Custom = V("""{"region":"north","note":"call first"}""") });

        Ok(kernel, Resave(D, 1) with { Custom = V("""{"note":null}""") });

        Assert.Equal(2, VersionOf(kernel, D));
        AssertCustom(V("""{"region":"north"}"""), StateOf(kernel, D).Content.Custom);
    }

    [Fact]
    public async Task DR19a_a_removed_field_is_left_out_of_the_record_so_the_content_can_be_sent_back()
    {
        // [SCENARIO] DR19a.
        var kernel = DraftBooks(
            InvoiceField("region"), InvoiceField("note"), SaveD() with { Custom = V("""{"region":"north","note":"call first"}""") },
            Resave(D, 1) with { Custom = V("""{"note":"call twice"}""") }, Remove("region", InvoiceEntity));

        var (record, version) = await RecordAsync(kernel, D);

        Assert.Equal(["note"], record["custom"]!.AsObject().Select(p => p.Key));
        Assert.Empty(Ok(kernel, SaveBack(record, version)).Events);
        Only(Refused(kernel, Resave(D, 2) with { Custom = V("""{"region":"south"}""") }), "schema.field-removed", "custom.region");
    }

    [Fact]
    public async Task DR19b_a_renamed_customer_shows_the_old_name_until_a_save_changes_something()
    {
        // [SCENARIO] DR19b.
        const string renamed = "Test Customer Renamed";
        var kernel = DraftBooks(SaveD(), new UpdateCustomer(Id(), C1, Name: renamed));

        Assert.Empty(Ok(kernel, Resave(D, 1)).Events);
        Assert.Equal(NameOne, Text(Assert.Single(await ListAsync(kernel))["customerName"]));

        Assert.Equal(renamed, Saved(Ok(kernel, Resave(D, 1) with { Reference = "PO 8" }), D).CustomerName);
        Assert.Equal(2, VersionOf(kernel, D));
        Assert.Equal(renamed, Text(Assert.Single(await ListAsync(kernel))["customerName"]));
    }

    [Fact]
    public void Decision_13_the_saving_date_is_the_kernels_whatever_the_command_says()
    {
        // [SCENARIO] decision 13: [ServerFilled, ClockDate] replaces what in-process code sets.
        var kernel = DraftBooks();

        Assert.Equal(Dec21, Saved(Ok(kernel, SaveD() with { On = new DateOnly(2020, 1, 1) }), D).SavedOn);
    }
}
