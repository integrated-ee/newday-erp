using System.Reflection;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>
/// The actor table of docs/specs/demo-data.md 1.4 and the in-process access check of 1.2: every step is checked before
/// its plan is sent, so <c>memory</c> fails where <c>api</c> would.
/// </summary>
internal static class DemoAccess
{
    /// <summary>What only the owner sends (setup, VAT, periods, rates, approvals, the four-eyes confirmation).</summary>
    private static readonly HashSet<string> OwnerCommands = new(StringComparer.Ordinal)
    {
        "company.create", "countrypack.apply", "company.open-fiscal-year", "company.set-details", "bank-account.create",
        "schedule.pause", "identity.assign-role", "calendar.create", "currency.create", "currency.set-exchange-rate",
        "payment-setup.set", "project.set-posting-setup", "vat.set-first-period", "vat.file-return", "vat.amend-return", "period.close",
        "period.reopen", "resource.create", "resource.update", "resource.set-price", "project-entry.approve",
        "resource-role.create", "project.set-invoice-line-person", // #508: the roles of 3.2 and the name override of 3.x
        "vendor.confirm-bank-account-change", "approval.approve",
    };

    /// <summary>The owner's D2 rows (1.4, decision 32): items, locations and every stock document.</summary>
    private static readonly HashSet<string> OwnerStockCommands = new(StringComparer.Ordinal)
    {
        "item.create", "location.create", "stock.post-receipt", "stock.post-transfer", "stock.move-bins", "stock.post-count", "stock.post-issue",
    };

    /// <summary>
    /// The owner's D3 rows (1.4, decision 32): the plant's master data, standard cost, planning and production. Its
    /// <c>production.create-order</c> and <c>purchase.create-order</c> steps are the acceptance's follow-ups (4b.6), which the
    /// kernel adds to the owner's plan; the engine never sends them as the owner.
    /// </summary>
    private static readonly HashSet<string> OwnerManufacturingCommands = new(StringComparer.Ordinal)
    {
        "work-center.create", "work-center.update", "overhead-rule.set", "bom.save-version", "bom.certify", "bom.close-version",
        "routing.save-version", "routing.certify", "standard-cost.create-version", "standard-cost.set", "standard-cost.roll-up",
        "standard-cost.activate", "planning.set-item-parameters", "planning.set-sourcing", "planning.save-proposals",
        "planning.accept-proposals", "production.release-order", "production.post-consumption", "production.post-time",
        "production.post-output", "production.close-order", "production.reverse-posting",
    };

    /// <summary>The accountant's D2 rows (1.4): returns and their credits.</summary>
    private static readonly HashSet<string> AccountantStockCommands = new(StringComparer.Ordinal)
    {
        "purchase.post-return-shipment", "purchase.post-standalone-credit-memo", "sales.post-return-receipt",
    };

    /// <summary>The agent's seven order commands (1.4, decision 23, approved by Villem on 7 Dec 2026).</summary>
    private static readonly HashSet<string> AgentStockCommands = new(StringComparer.Ordinal)
    {
        "purchase.create-order", "purchase.issue-order", "purchase.post-receipt", "sales.create-order", "sales.release-order",
        "sales.post-shipment", "sales.post-invoice",
    };

    /// <summary>The person-only commands Bookkeeping covers and the accountant's judgement calls.</summary>
    private static readonly HashSet<string> AccountantCommands = new(StringComparer.Ordinal)
    {
        "journal.post", "journal.create-recurring", "journal.update-recurring", "journal.post-recurring", "journal.reverse",
        "customer.accept-vat-treatment", "vendor.accept-vat-treatment", "vendor.set-callback-phone",
        "vendor.record-bank-account-callback", "sales.post-credit-memo", "settlement.apply-credit-memo",
        "project-entry.reverse", "contract.index-prices",
    };

    /// <summary>The agent's ceiling (1.4, 1.5): exactly these and <c>crm.*</c>.</summary>
    private static readonly HashSet<string> AgentCommands = new(StringComparer.Ordinal)
    {
        "customer.create", "vendor.create", "vendor.request-bank-account-change", "contact.create", "contact.link-party",
        "sales.create-quote", "sales.issue-quote", "sales.accept-quote", "sales.decline-quote", "sales.expire-quote",
        "project.create", "project.update", "project.complete-milestone", "project.invoice-time-and-expenses",
        "project.invoice-billing-plan", "project.post-wip", "project-entry.record-time", "project-entry.record-expense",
        "contract.create", "contract.run-billing", "purchase.post-invoice", "bank-statement.import",
        "payment.record-received", "payment.record-made", "bank-entry.post-to-account", "settlement.write-off",
        "revaluation.post",
    };

    private static readonly Lazy<IReadOnlyDictionary<string, string[]>> Seeded = new(() => LoadSeeded());

    /// <summary>The dev seed's permission sets (name, patterns), read from the seed itself so the two never differ.</summary>
    public static IReadOnlyDictionary<string, string[]> PermissionSets => Seeded.Value;

    /// <summary>The actor 1.4 gives a command; the re-invoice of 3.6 is the one command the accountant shares with the agent.</summary>
    public static bool Allowed(DemoActorRole role, string command) => role switch
    {
        DemoActorRole.Owner => OwnerCommands.Contains(command) || OwnerStockCommands.Contains(command) || OwnerManufacturingCommands.Contains(command),
        DemoActorRole.Accountant => AccountantCommands.Contains(command) || AccountantStockCommands.Contains(command) || command == "project.invoice-time-and-expenses",
        _ => AgentCommands.Contains(command) || AgentStockCommands.Contains(command) || command.StartsWith("crm.", StringComparison.Ordinal),
    };

    /// <summary>Whether the table of 1.4 lists the command (a module's own actor entries cannot change a listed command's actor).</summary>
    public static bool Listed(string command) =>
        OwnerCommands.Contains(command) || AccountantCommands.Contains(command) || AgentCommands.Contains(command)
        || OwnerStockCommands.Contains(command) || AccountantStockCommands.Contains(command) || AgentStockCommands.Contains(command)
        || OwnerManufacturingCommands.Contains(command) || command.StartsWith("crm.", StringComparison.Ordinal);

    /// <summary>Whether the seeded permission sets let the actor run the command (1.2): Admin = Everything, Accountant = Bookkeeping, the agent its ceiling within its owner's Bookkeeping.</summary>
    public static bool Permitted(DemoActorRole role, string command)
    {
        var sets = PermissionSets;
        return role switch
        {
            DemoActorRole.Owner => Matches(sets["Everything"], command),
            DemoActorRole.Accountant => Matches(sets["Bookkeeping"], command),
            _ => Matches(sets["Bookkeeping"].Where(p => p != "payment-file.*"), command)
                && (AgentCommands.Contains(command) || AgentStockCommands.Contains(command) || command.StartsWith("crm.", StringComparison.Ordinal)),
        };
    }

    /// <summary>Checks every step of a plan: <c>demo.actor-not-allowed</c>, then <c>demo.not-permitted</c>; null when it may be sent.</summary>
    public static TypedError? Check(DemoPlan plan)
    {
        foreach (var command in plan.Plan.Commands)
        {
            var name = ContractNameAttribute.Of(command.GetType()) ?? command.GetType().Name;
            var allowed = Listed(name)
                ? Allowed(plan.Actor, name)
                : plan.ModuleActors is { } own && own.TryGetValue(name, out var role) && role == plan.Actor;
            if (!allowed)
            {
                return new TypedError(
                    "demo.actor-not-allowed",
                    "This command is not sent as this actor.",
                    name,
                    "actor-table",
                    args: new Dictionary<string, string> { ["actor"] = plan.Actor.ToString(), ["planKey"] = plan.Key });
            }

            if (!Permitted(plan.Actor, name))
            {
                return new TypedError(
                    "demo.not-permitted",
                    "The actor may not run every command the scenario needs.",
                    args: new Dictionary<string, string> { ["actor"] = plan.Actor.ToString(), ["commands"] = name });
            }
        }

        return null;
    }

    /// <summary>
    /// The commands the table of 1.4 gives an actor in a run (the agent's <c>crm.*</c> as the pattern itself), sorted; the
    /// D2 rows only for a scenario that moves stock, so a <c>projects-company</c> run needs what it needed before D2.
    /// </summary>
    public static IReadOnlyList<string> Needed(DemoActorRole role, DemoRun run) =>
        Makes(run) && role == DemoActorRole.Owner
            ? [.. Needed(role, stock: true).Concat(OwnerManufacturingCommands).Order(StringComparer.Ordinal)]
            : Needed(role, MovesStock(run));

    /// <summary>The commands the table of 1.4 gives an actor, with or without the D2 rows, sorted.</summary>
    public static IReadOnlyList<string> Needed(DemoActorRole role, bool stock) => role switch
    {
        DemoActorRole.Owner => [.. OwnerCommands.Concat(stock ? OwnerStockCommands : []).Order(StringComparer.Ordinal)],
        DemoActorRole.Accountant => [.. AccountantCommands.Concat(stock ? AccountantStockCommands : []).Append("project.invoice-time-and-expenses").Order(StringComparer.Ordinal)],
        _ => [.. AgentCommands.Concat(stock ? AgentStockCommands : []).Append("crm.*").Order(StringComparer.Ordinal)],
    };

    /// <summary>Whether the run's scenario moves stock (D2, D3).</summary>
    public static bool MovesStock(DemoRun run) =>
        run.Scenario.StartsWith("trading-company@", StringComparison.Ordinal) || run.Scenario.StartsWith("manufacturing-company@", StringComparison.Ordinal);

    /// <summary>Whether the run's scenario makes what it sells (D3).</summary>
    public static bool Makes(DemoRun run) => run.Scenario.StartsWith("manufacturing-company@", StringComparison.Ordinal);

    /// <summary>Whether any of the permission patterns (<c>*</c>, <c>x.*</c> or a command name) covers the command.</summary>
    public static bool Covers(IEnumerable<string> patterns, string command) => Matches(patterns, command);

    private static bool Matches(IEnumerable<string> patterns, string command) =>
        patterns.Any(p => p == "*" || p == command || (p.EndsWith(".*", StringComparison.Ordinal) && command.StartsWith(p[..^1], StringComparison.Ordinal)));

    private static Dictionary<string, string[]> LoadSeeded()
    {
        var startup = typeof(DevTenant).Assembly.GetType("NewDay.Host.Identity.IdentityStartup", throwOnError: true)!;
        var field = startup.GetField("SeededPermissionSets", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("The dev seed's permission sets are not where the demo tool reads them.");
        var sets = ((string Name, string[] Commands)[])field.GetValue(null)!;
        return sets.ToDictionary(s => s.Name, s => s.Commands, StringComparer.Ordinal);
    }
}
