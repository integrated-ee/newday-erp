using NewDay.Kernel;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Spec section 2 (IN10-IN13): completing, dismissing and reopening an inbox item.</summary>
public sealed class ItemLifecycleTests
{
    private static string PurchaseRecord(CompanyId? company = null) => $"purchase.invoice/{(company ?? Company).Value:D}:PI-1";

    private static InboxItemState NewP1() => new(
        ItemOf(P1), Sha(P1), P1.Length, "p1.pdf", InboundMediaTypes.Pdf, InboundKinds.Other, null, UploadProvenance(), InboxItemStatus.New, null, null);

    [Fact]
    public void IN10_complete_marks_the_item_done_with_the_record_it_became()
    {
        // [SCENARIO] IN10
        InboxScenario().GivenExecuted(Upload(P1))
            .When(new CompleteInboxItem(Id(), ItemOf(P1), PurchaseRecord()))
            .ThenEvents(new InboxItemCompleted(ItemOf(P1), PurchaseRecord()))
            .ThenState(StreamOf(P1), NewP1() with { Status = InboxItemStatus.Done, Record = PurchaseRecord() });
    }

    [Fact]
    public void IN10_complete_without_a_record_is_allowed()
    {
        InboxScenario().GivenExecuted(Upload(P1))
            .When(new CompleteInboxItem(Id(), ItemOf(P1)))
            .ThenEvents(new InboxItemCompleted(ItemOf(P1), null))
            .ThenState(StreamOf(P1), NewP1() with { Status = InboxItemStatus.Done });
    }

    [Fact]
    public void IN11_dismiss_sets_the_item_aside_with_its_reason()
    {
        // [SCENARIO] IN11
        InboxScenario().GivenExecuted(Upload(P1))
            .When(new DismissInboxItem(Id(), ItemOf(P1), "spam"))
            .ThenEvents(new InboxItemDismissed(ItemOf(P1), "spam"))
            .ThenState(StreamOf(P1), NewP1() with { Status = InboxItemStatus.Dismissed, Reason = "spam" });
    }

    [Fact]
    public void IN12_reopen_takes_a_dismissed_item_back_to_new_and_clears_the_reason()
    {
        // [SCENARIO] IN12
        InboxScenario().GivenExecuted(Upload(P1), new DismissInboxItem(Id(), ItemOf(P1), "spam"))
            .When(new ReopenInboxItem(Id(), ItemOf(P1), "wrong item"))
            .ThenEvents(new InboxItemReopened(ItemOf(P1), "wrong item"))
            .ThenState(StreamOf(P1), NewP1());
    }

    [Fact]
    public void IN12_reopen_takes_a_done_item_back_to_new_and_clears_the_record()
    {
        InboxScenario().GivenExecuted(Upload(P1), new CompleteInboxItem(Id(), ItemOf(P1), PurchaseRecord()))
            .When(new ReopenInboxItem(Id(), ItemOf(P1), "wrong item"))
            .ThenEvents(new InboxItemReopened(ItemOf(P1), "wrong item"))
            .ThenState(StreamOf(P1), NewP1());
    }

    [Fact]
    public void IN12_a_reopened_item_can_be_completed_again()
    {
        InboxScenario().GivenExecuted(Upload(P1), new DismissInboxItem(Id(), ItemOf(P1), "spam"), new ReopenInboxItem(Id(), ItemOf(P1), "not spam"))
            .When(new CompleteInboxItem(Id(), ItemOf(P1), PurchaseRecord()))
            .ThenEvents(new InboxItemCompleted(ItemOf(P1), PurchaseRecord()));
    }

    [Fact]
    public void IN13_an_unknown_item_is_not_found()
    {
        // [SCENARIO] IN13
        InboxScenario().When(new CompleteInboxItem(Id(), ItemOf(P1))).ThenRefused(InboxErrors.ItemNotFound, "itemId");
        InboxScenario().When(new DismissInboxItem(Id(), ItemOf(P1), "spam")).ThenRefused(InboxErrors.ItemNotFound, "itemId");
        InboxScenario().When(new ReopenInboxItem(Id(), ItemOf(P1), "why")).ThenRefused(InboxErrors.ItemNotFound, "itemId");
    }

    [Fact]
    public void IN13_another_companys_item_is_not_found()
    {
        var kernel = NewKernel();
        Given(kernel, Person with { Company = OtherCompany }, Upload(P1));

        var result = kernel.Execute(Person, CommandPlan.Of(new DismissInboxItem(Id(), ItemOf(P1, OtherCompany), "spam")));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == InboxErrors.ItemNotFound && e.Field == "itemId");
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("dismiss")]
    public void IN13_a_handled_item_is_not_new_and_the_refusal_suggests_reopen(string second)
    {
        Command command = second == "complete" ? new CompleteInboxItem(Id(), ItemOf(P1)) : new DismissInboxItem(Id(), ItemOf(P1), "spam");

        foreach (var first in new Command[] { new CompleteInboxItem(Id(), ItemOf(P1)), new DismissInboxItem(Id(), ItemOf(P1), "spam") })
        {
            var result = InboxScenario().GivenExecuted(Upload(P1), first).When(command).ThenRefused(InboxErrors.ItemNotNew, "itemId");

            var error = Assert.Single(result.Executed.Errors, e => e.Code == InboxErrors.ItemNotNew);
            Assert.Equal("inbox.reopen", error.Suggestion?.Command);
        }
    }

    [Fact]
    public void IN13_a_new_item_cannot_be_reopened() =>
        InboxScenario().GivenExecuted(Upload(P1)).When(new ReopenInboxItem(Id(), ItemOf(P1), "why")).ThenRefused(InboxErrors.ItemAlreadyNew, "itemId");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void IN13_dismiss_and_reopen_need_a_reason(string reason)
    {
        InboxScenario().GivenExecuted(Upload(P1)).When(new DismissInboxItem(Id(), ItemOf(P1), reason)).ThenRefused(InboxErrors.ReasonRequired, "reason");
        InboxScenario().GivenExecuted(Upload(P1), new DismissInboxItem(Id(), ItemOf(P1), "spam"))
            .When(new ReopenInboxItem(Id(), ItemOf(P1), reason))
            .ThenRefused(InboxErrors.ReasonRequired, "reason");
    }

    [Theory]
    [InlineData("PI-1")]
    [InlineData("purchase.invoice/")]
    [InlineData("purchase.invoice/00000000-0000-0000-0000-0000000000c2:PI-1")]
    public void IN13_the_record_must_be_one_of_the_company(string record) =>
        InboxScenario().GivenExecuted(Upload(P1)).When(new CompleteInboxItem(Id(), ItemOf(P1), record)).ThenRefused(InboxErrors.RecordInvalid, "record");
}
