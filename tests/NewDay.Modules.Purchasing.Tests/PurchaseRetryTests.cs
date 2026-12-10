using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Idempotent retries (CLAUDE.md invariants; spec purchases "Invariants"): a caller that did not hear back retries
/// the same command id. The retry must return the stored result - the same number, the same entry - and change
/// nothing. In particular the purchasing checks that refuse a second, different command (a duplicate vendor invoice
/// number, an invoice already credited, a vendor that exists, nothing pending) must never refuse the retry of the
/// command that already did it.
/// </summary>
public sealed class PurchaseRetryTests
{
    /// <summary>What a retry must not change: the log, the journal, the record versions, the audit and both series.</summary>
    private static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Versions = kernel.RecordVersions.Count,
        Audit = kernel.Audit.Count,
        Invoices = kernel.LastSequence(Company, PurchaseNumberSeries.Invoice),
        CreditMemos = kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo),
    });

    /// <summary>The same command again: once as the same plan, once alone in a new plan (a client that lost the plan id).</summary>
    private static ExecutionResult[] Retry(InMemoryKernel kernel, CommandContext context, Command command) =>
    [
        kernel.Execute(context, CommandPlan.Of(command)),
        kernel.Execute(context, new CommandPlan(Guid.NewGuid(), [command])),
    ];

    private static void AssertStoredResult(ExecutionResult first, ExecutionResult retry, string what)
    {
        Assert.True(retry.Committed && retry.Succeeded, $"The retry of {what} must succeed, but got {Json(retry.Errors)}");
        Assert.True(retry.Duplicate, $"The retry of {what} must be reported as a duplicate.");
        Assert.Equal(Json(first.Numbers), Json(retry.Numbers));
        Assert.Equal(Json(first.JournalEntries), Json(retry.JournalEntries));
        Assert.Equal(Json(first.Events.Select(e => e.Event)), Json(retry.Events.Select(e => e.Event)));
    }

    [Fact]
    public void Retrying_a_posted_invoice_returns_PI_1_again_instead_of_refusing_its_own_vendor_invoice_number()
    {
        // [SCENARIO] P25 must refuse a second invoice A-1001 of vendor V, but not the retry of the one that posted it.
        var kernel = NewKernel(null, NewVendor());
        var invoice = P21Invoice();
        var first = Run(kernel, TestContexts.Default, invoice);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, TestContexts.Default, invoice))
        {
            AssertStoredResult(first, retry, "purchase.post-invoice");
            Assert.Equal("PI-1", Assert.Single(retry.Numbers).Value);
        }

        Assert.Equal(before, Snapshot(kernel));
        Assert.Single(kernel.Journal);
        Assert.Equal("PI-2", Assert.Single(Run(kernel, TestContexts.Default, P21Invoice(vendorInvoiceNo: "A-1002")).Numbers).Value);
    }

    [Fact]
    public void A_new_command_with_the_same_content_is_not_a_retry_and_is_refused_as_a_duplicate_vendor_invoice()
    {
        // [SCENARIO] The command id decides what a retry is, never the content: otherwise a vendor's invoice entered
        // twice by two people would silently be taken as one.
        var kernel = NewKernel(null, NewVendor());
        _ = Run(kernel, TestContexts.Default, P21Invoice());
        var before = Snapshot(kernel);

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(P21Invoice()));

        Assert.False(again.Committed);
        Assert.False(again.Duplicate);
        Assert.Equal("vendorInvoiceNo", Assert.Single(again.Errors, e => e.Code == PurchaseErrors.InvoiceDuplicateVendorInvoice).Field);
        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public void Retrying_a_credit_memo_returns_PC_1_again_instead_of_refusing_the_invoice_as_already_credited()
    {
        var kernel = NewKernel(null, NewVendor());
        _ = Run(kernel, TestContexts.Default, P21Invoice());
        var creditMemo = CreditMemo("PI-1", new DateOnly(2026, 11, 20), "KR-5");
        var first = Run(kernel, TestContexts.Default, creditMemo);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, TestContexts.Default, creditMemo))
        {
            AssertStoredResult(first, retry, "purchase.post-credit-memo");
            Assert.Equal("PC-1", Assert.Single(retry.Numbers).Value);
        }

        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal(0m, Balance(kernel, NewDay.Localization.EE.EstonianAccounts.Payables, VendorV));
    }

    [Fact]
    public void Retrying_vendor_create_returns_version_1_again_instead_of_refusing_with_vendor_exists()
    {
        var kernel = NewKernel(null);
        var create = NewVendor(bankAccounts: [new VendorBankAccount(IbanA)]);
        var first = Run(kernel, TestContexts.Default, create);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, TestContexts.Default, create))
        {
            AssertStoredResult(first, retry, "vendor.create");
            Assert.Equal(Json(first.Records), Json(retry.Records));
        }

        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal(1L, kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorV))?.Version);
    }

    [Fact]
    public void Retrying_a_confirmation_returns_its_result_instead_of_refusing_with_nothing_pending()
    {
        // [SCENARIO] P12 retried: the person's browser lost the reply. The retry must not be refused with
        // vendor.no-pending-bank-account-change (it was this very command that cleared it) nor save a version 3.
        var kernel = NewKernel(null, NewVendor(bankAccounts: [new VendorBankAccount(IbanA)]));
        var confirmId = Id();
        var first = FourEyes.Confirm(kernel, 1, commandId: confirmId);
        var confirm = new ConfirmVendorBankAccountChange(confirmId, VendorV, 1);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, FourEyes.R, confirm))
        {
            AssertStoredResult(first, retry, "vendor.confirm-bank-account-change");
        }

        Assert.Equal(before, Snapshot(kernel));
        var state = kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorV));
        Assert.Equal(2L, state?.Version);
        Assert.Equal(IbanA, Assert.Single(state!.BankAccounts).Iban);
        Assert.Null(state.PendingBankAccounts);
    }

    [Fact]
    public void Retrying_a_bank_account_request_does_not_refuse_it_as_already_pending()
    {
        // [SCENARIO] P15 refuses a second request while one is pending; the retry of the first one is not a second request.
        var kernel = NewKernel(null, NewVendor());
        var request = new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(IbanB)]);
        var first = Run(kernel, TestContexts.AgentForUser, request);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, TestContexts.AgentForUser, request))
        {
            AssertStoredResult(first, retry, "vendor.request-bank-account-change");
        }

        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal(IbanB, Assert.Single(kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorV))!.PendingBankAccounts!).Iban);
    }
}
