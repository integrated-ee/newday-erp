using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Regressions from the review of PR #223: vendor document numbers are capped at 50 characters (P34, P46) and the
/// duplicate-check row is keyed on a hash, so a long or accented number can never make a key the PostgreSQL index
/// refuses.
/// </summary>
public sealed class PurchaseReviewRegressionTests(PurchasePostgres postgres) : IClassFixture<PurchasePostgres>
{
    /// <summary>50 accented letters: 300 characters once URI-escaped, 100 bytes in UTF-8.</summary>
    private static readonly string Accented50 = new('õ', 50);

    [Fact]
    public void P34_a_vendor_invoice_number_longer_than_50_characters_is_refused_and_draws_no_number()
    {
        var result = WithVendor()
            .When(P21Invoice(vendorInvoiceNo: new string('A', 51)))
            .ThenRefused(PurchaseErrors.InvoiceVendorInvoiceNoTooLong, "vendorInvoiceNo");

        Assert.Equal("purchase-invoice.vendor-invoice-no-too-long", PurchaseErrors.InvoiceVendorInvoiceNoTooLong);
        Assert.Equal(0L, result.Kernel.LastSequence(Company, PurchaseNumberSeries.Invoice));
    }

    [Fact]
    public void P34_the_length_is_counted_after_trimming() =>
        WithVendor()
            .When(P21Invoice(vendorInvoiceNo: "  " + Accented50 + "  "))
            .ThenNumbers("PI-1");

    [Fact]
    public void P46_a_vendor_credit_memo_number_longer_than_50_characters_is_refused() =>
        WithVendor()
            .GivenExecuted(P21Invoice())
            .When(CreditMemo("PI-1", Nov5, new string('K', 51)))
            .ThenRefused(PurchaseErrors.CreditMemoVendorCreditMemoNoTooLong, "vendorCreditMemoNo");

    [Fact]
    public void The_duplicate_check_row_key_has_the_same_length_whatever_the_number()
    {
        var short1 = PurchaseStreams.VendorNumberKey(VendorV, "A");
        var accented = PurchaseStreams.VendorNumberKey(VendorV, Accented50);

        Assert.Equal(short1.Length, accented.Length);
        Assert.Equal(PurchaseStreams.VendorNumberKey(VendorV, " a "), short1); // trimmed, case-insensitive
        Assert.NotEqual(PurchaseStreams.VendorNumberKey(VendorW, "A"), short1);
    }

    [Fact]
    public async Task P34_P46_fifty_accented_characters_post_on_postgres_and_are_still_checked_for_duplicates()
    {
        // [SCENARIO] Before the fix the row key was the URI-escaped number, so ~450 accented characters exceeded the
        // PostgreSQL index limit at commit while simulate and the in-memory kernel accepted them.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewVendor() })
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        var invoice = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(P21Invoice(vendorInvoiceNo: Accented50)), Ct);
        var again = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(P21Invoice(vendorInvoiceNo: " " + Accented50.ToUpperInvariant())), Ct);
        var memo = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(CreditMemo("PI-1", Nov5, Accented50)), Ct);

        Assert.True(invoice.Committed && invoice.Succeeded, Json(invoice.Errors));
        Assert.Equal(Accented50, Assert.Single(invoice.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>()).VendorInvoiceNo);
        Assert.False(again.Committed);
        Assert.Contains(again.Errors, e => e.Code == PurchaseErrors.InvoiceDuplicateVendorInvoice);
        Assert.True(memo.Committed && memo.Succeeded, Json(memo.Errors));
    }
}
