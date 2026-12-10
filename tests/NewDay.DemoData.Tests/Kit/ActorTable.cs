namespace NewDay.DemoData.Tests;

/// <summary>
/// docs/specs/demo-data.md 1.4, written out from the spec: which actor sends which command. <c>crm.*</c> is the agent's.
/// The one command with two actors is <c>project.invoice-time-and-expenses</c>: the agent invoices, the accountant sends
/// the re-invoice of the credit memo story (3.6); see the open question in SCENARIOS.md.
/// </summary>
internal static class ActorTable
{
    public static readonly IReadOnlySet<string> Owner = new HashSet<string>(StringComparer.Ordinal)
    {
        "company.create", "countrypack.apply", "company.open-fiscal-year", "company.set-details", "bank-account.create",
        "schedule.pause", "identity.assign-role", "calendar.create", "currency.create", "currency.set-exchange-rate",
        "payment-setup.set", "project.set-posting-setup", "vat.set-first-period", "vat.file-return", "vat.amend-return", "period.close",
        "period.reopen", "resource.create", "resource.update", "resource.set-price", "project-entry.approve",
        "resource-role.create", "project.set-invoice-line-person", // #508: demo-data 1.4 as amended
        "vendor.confirm-bank-account-change", "approval.approve",
    };

    public static readonly IReadOnlySet<string> Accountant = new HashSet<string>(StringComparer.Ordinal)
    {
        "journal.post", "journal.create-recurring", "journal.update-recurring", "journal.post-recurring", "journal.reverse",
        "customer.accept-vat-treatment", "vendor.accept-vat-treatment", "vendor.set-callback-phone",
        "vendor.record-bank-account-callback", "sales.post-credit-memo", "settlement.apply-credit-memo",
        "project-entry.reverse", "contract.index-prices",
    };

    public static readonly IReadOnlySet<string> Agent = new HashSet<string>(StringComparer.Ordinal)
    {
        "customer.create", "vendor.create", "vendor.request-bank-account-change", "contact.create", "contact.link-party",
        "sales.create-quote", "sales.issue-quote", "sales.accept-quote", "sales.decline-quote", "sales.expire-quote",
        "project.create", "project.update", "project.complete-milestone", "project.invoice-time-and-expenses",
        "project.invoice-billing-plan", "project.post-wip", "project-entry.record-time", "project-entry.record-expense",
        "contract.create", "contract.run-billing", "purchase.post-invoice", "bank-statement.import",
        "payment.record-received", "payment.record-made", "bank-entry.post-to-account", "settlement.write-off",
        "revaluation.post",
    };

    /// <summary>The actor 1.4 gives <paramref name="command"/>; null when the table does not list it.</summary>
    public static DemoActorRole? RoleOf(string command) =>
        Owner.Contains(command) ? DemoActorRole.Owner
        : Accountant.Contains(command) ? DemoActorRole.Accountant
        : Agent.Contains(command) || command.StartsWith("crm.", StringComparison.Ordinal) ? DemoActorRole.Agent
        : null;

    public static NewDay.Kernel.Actor ActorOf(DemoActorRole role) => role switch
    {
        DemoActorRole.Owner => DemoActors.Owner,
        DemoActorRole.Accountant => DemoActors.Accountant,
        _ => DemoActors.Agent,
    };
}
