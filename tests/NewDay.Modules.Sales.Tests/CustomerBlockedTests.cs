using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P36–P40, customers: <c>customer.update</c> blocks and unblocks; a blocked
/// customer gets no new invoice (<c>customer.blocked</c> on <c>customerId</c>, suggesting <c>customer.update</c>), but its
/// invoices can still be credited and every customer command still works; a restore never changes the blocked flag.
/// Payments from a blocked customer are in the payments tests.
/// </summary>
public sealed class CustomerBlockedTests
{
    [Fact]
    public void P36_an_update_blocks_the_customer_in_a_new_version_and_a_new_customer_is_not_blocked()
    {
        var kernel = Books(NewCustomer());
        Assert.False(StateOf(kernel, C).Blocked);

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Blocked: true));

        Assert.Equal((true, 2L), (StateOf(kernel, C).Blocked, StateOf(kernel, C).Version));
        Assert.Empty(Ok(kernel, new UpdateCustomer(Id(), CustomerC, Blocked: true)).Records); // already blocked: nothing to save
    }

    [Fact]
    public void P37_an_invoice_for_a_blocked_customer_is_refused_on_the_customer_and_draws_no_number()
    {
        var kernel = Books(NewCustomer(), new UpdateCustomer(Id(), CustomerC, Blocked: true));
        var lastInvoice = kernel.LastSequence(Company, SalesNumberSeries.Invoice);

        var error = Refused(kernel, SalesErrors.CustomerBlocked, "customerId", V1Invoice());

        Assert.Equal("customer-not-blocked", error.Rule);
        Assert.Equal("customer.update", error.Suggestion?.Command);
        Assert.Empty(kernel.Journal);
        Assert.Equal(lastInvoice, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void P37_a_plan_that_blocks_the_customer_and_then_invoices_it_is_refused_as_a_whole()
    {
        var kernel = Books(NewCustomer());

        var result = PartyKit.Run(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerC, Blocked: true), V1Invoice());

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == SalesErrors.CustomerBlocked);
        Assert.False(StateOf(kernel, C).Blocked);
    }

    [Fact]
    public void P38_the_invoices_of_a_blocked_customer_can_still_be_credited()
    {
        var kernel = Books(NewCustomer(), V1Invoice(), new UpdateCustomer(Id(), CustomerC, Blocked: true));

        var credited = Ok(kernel, CreditMemo("SI-1", Nov5));

        Assert.Single(credited.JournalEntries);
        Assert.Equal("SC-1", Assert.Single(credited.Numbers).Value);
    }

    [Fact]
    public void P39_a_change_that_leaves_blocked_out_keeps_it_and_an_unblocked_customer_is_invoiced_again()
    {
        var kernel = Books(NewCustomer(), new UpdateCustomer(Id(), CustomerC, Blocked: true));

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"));
        Assert.True(StateOf(kernel, C).Blocked);
        Refused(kernel, SalesErrors.CustomerBlocked, "customerId", V1Invoice());

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Blocked: false));
        var posted = Ok(kernel, V1Invoice());

        Assert.False(StateOf(kernel, C).Blocked);
        Assert.Equal("SI-1", Assert.Single(posted.Numbers).Value);
    }

    [Fact]
    public void P40_a_restore_never_unblocks_or_blocks_a_customer()
    {
        // [SCENARIO] P40, decision 7: restoring last year's data must not silently undo a block (or block again).
        var kernel = Books(NewCustomer(), new UpdateCustomer(Id(), CustomerC, Blocked: true), new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"));

        Ok(kernel, new RestoreCustomerVersion(Id(), CustomerC, 1));
        Assert.Equal((CustomerName, true, 4L), (StateOf(kernel, C).Name, StateOf(kernel, C).Blocked, StateOf(kernel, C).Version));

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Blocked: false));            // v5
        Ok(kernel, new RestoreCustomerVersion(Id(), CustomerC, 3));                // v6: version 3 was blocked
        Assert.Equal(("Acme Group OÜ", false), (StateOf(kernel, C).Name, StateOf(kernel, C).Blocked));
    }

    [Fact]
    public void Blocking_one_customer_does_not_stop_invoices_to_another()
    {
        var kernel = Books(NewCustomer(), Customer(CustomerD, "Beta AS"), new UpdateCustomer(Id(), CustomerC, Blocked: true));

        var posted = Ok(kernel, new PostSalesInvoice(Id(), CustomerD, Nov5, [Line(1m, 100m)]));

        Assert.Equal("SI-1", Assert.Single(posted.Numbers).Value);
    }
}
