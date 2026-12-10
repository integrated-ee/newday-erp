using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>
/// DUE-DATE RULE PENDING MEMBERS (test-first, #549). docs/specs/reservation-due-date-numbering-rules.md adds members to
/// types that already exist: the slot <c>FinanceSlots.DueDate</c> (Model §2), the event members
/// <c>SalesInvoicePosted.DueDateRule</c> and <c>PurchaseInvoicePosted.DueDateRule</c> (decision 14, last, default null)
/// and the explain fact code <c>PostingLineFacts.DueDateRule</c>. A test project cannot add them, so the tests reach them
/// through these helpers. Each body throws until the member exists. THE IMPLEMENTATION REPLACES EACH BODY WITH THE
/// EXPRESSION IN ITS COMMENT and changes nothing else in the tests.
/// </summary>
public static class PendingDueDate
{
    /// <summary>The slot name.</summary>
    public const string SlotName = "finance.due-date";

    /// <summary><c>PostingLineFacts.DueDateRule</c>: the spec names its value, <c>document.due-date-rule</c>.</summary>
    public const string DueDateRuleFact = "document.due-date-rule";

    private static NotImplementedException Pending(string member) => new($"Due-date rule pending member: {member} (#549).");

    /// <summary><c>FinanceSlots.DueDate</c></summary>
    public static ProviderSlot<DueDateRequest, DueDateResult> Slot => FinanceSlots.DueDate;

    /// <summary><c>posted.DueDateRule</c></summary>
    public static string? DueDateRuleOf(SalesInvoicePosted posted) => posted.DueDateRule;

    /// <summary><c>posted.DueDateRule</c></summary>
    public static string? DueDateRuleOf(PurchaseInvoicePosted posted) => posted.DueDateRule;
}
