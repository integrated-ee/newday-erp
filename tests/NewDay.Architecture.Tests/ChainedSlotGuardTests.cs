using System.Reflection;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md erratum #909: in the chained slots whose answers protect something, a provider keeps
/// what the providers before it answered; in every other one it may replace the answer. That the kernel asks
/// <see cref="ProviderSlot{TRequest, TResult}.CheckKept"/> after each step is in <c>CloseBlockersKeptScenarios</c>.
/// </summary>
public sealed class ChainedSlotGuardTests
{
    private static readonly string[] Guarded =
    [
        "account.uses", "company.member", "finance.party-numbers", "inventory.document-sources", "period.close-blockers",
        "person-data.subjects", "purchase.receipt-match", "purchase.subcontract-link", "sales.shipment-match", "tax-returns.period-status",
    ];

    /// <summary>Decisions, content, display and "is the module installed": another module may answer differently.</summary>
    private static readonly string[] Replaceable =
    [
        "bank.entry-proposal", "company.collation", "company.default-time-zone", "company.time-zone",
        "e-invoicing.electronic-address", "e-invoicing.providers", "e-invoicing.purchase-tax-category", "e-invoicing.vat-code",
        "finance.company-bank-account", "finance.country-codes", "finance.due-date", "finance.exchange-rate-calendar",
        "finance.party-registration-number", "finance.party-vat-treatment", "finance.public-holidays", "finance.setup-pack",
        "finance.tax-point", "finance.tax-rate", "finance.tax-reporting-date", "follow-up.signals", "inventory.cycle-members",
        "inventory.cycle-plans",
        "inventory.document-records", "inventory.pack-setups", "inventory.party-names", "inventory.registered", "ledger.pack-setup",
        "ledger.registered", "manufacturing.registered", "manufacturing.reserve-material", "numbering.series", "order.registered",
        "payments.pack-setup", "payments.party", "payments.reference-schemes", "planning.cut-candidate-order", "planning.demand-order",
        "planning.draft-order-join", "planning.lot-size", "planning.registered", "planning.sourcing-choice", "planning.supply-order",
        "projects.invoice-line-text", "purchase.price", "reporting.annual-report-definitions", "reporting.annual-report-format",
        "reporting.annual-report-line", "sales.price", "tax-returns.channels", "tax-returns.definitions",
        "tax-returns.first-period-changes", "tax-returns.format", "tax-returns.legacy-first-period", "tax-returns.period-warnings",
        "tax-returns.settlement",
    ];

    /// <summary>Every chained slot declared as a static field in the product, by name, with whether it guards earlier answers.</summary>
    private static Dictionary<string, bool> ChainedSlots()
    {
        var slots = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "NewDay.*.dll").Where(f => !f.EndsWith("Tests.dll", StringComparison.Ordinal)))
        {
            foreach (var type in Assembly.Load(AssemblyName.GetAssemblyName(file)).GetTypes().Where(t => !t.ContainsGenericParameters))
            {
                foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!field.FieldType.IsGenericType || field.FieldType.GetGenericTypeDefinition() != typeof(ProviderSlot<,>))
                    {
                        continue;
                    }

                    var slot = field.GetValue(null)!;
                    if ((SlotMode)field.FieldType.GetProperty("Mode")!.GetValue(slot)! == SlotMode.Chained)
                    {
                        var name = (string)field.FieldType.GetProperty("Name")!.GetValue(slot)!;
                        slots[name] = slots.GetValueOrDefault(name) | (bool)field.FieldType.GetProperty("KeepsEarlierAnswers")!.GetValue(slot)!;
                    }
                }
            }
        }

        return slots;
    }

    [Fact]
    public void Every_chained_slot_is_said_to_be_replaceable_or_guarded()
    {
        // A new chained slot fails here until someone has decided what a later provider may do with an earlier answer.
        Assert.Equal(Guarded.Concat(Replaceable).Order(StringComparer.Ordinal), ChainedSlots().Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Exactly_the_slots_that_protect_something_guard_the_earlier_answers()
    {
        Assert.Equal(Guarded, ChainedSlots().Where(s => s.Value).Select(s => s.Key).Order(StringComparer.Ordinal));
    }

    private static void Kept<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TResult before, TResult after) =>
        Assert.Null(slot.CheckKept(before, after));

    private static void Lost<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TResult before, TResult after, string names)
    {
        var problem = slot.CheckKept(before, after);
        Assert.NotNull(problem);
        Assert.Contains(names, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Account_uses_keep_every_use_and_its_protection()
    {
        var stock = new AccountUse("1500", "inventory", "inventory", NoDirectPosting: true);
        var sales = new AccountUse("1200", "receivables", "finance");
        var slot = FinanceSlots.AccountUses;

        Kept(slot, [stock, sales], [new AccountUse("1700", "own", "other"), sales, stock]);
        Kept(slot, [sales], [sales with { NoDirectPosting = true }]);
        Lost(slot, [stock, sales], [sales], "1500");
        Lost(slot, [stock], [stock with { NoDirectPosting = false }], "1500");

        // The same account and use of another owner does not stand in for it.
        Lost(slot, [stock], [stock with { Owner = "other" }], "1500");
    }

    [Fact]
    public void Party_number_problems_stay()
    {
        var registration = new PartyNumberProblem(PartyNumber.RegistrationNumber, "test.invalid-number", "Not a number.", "test-number");
        var vat = registration with { Number = PartyNumber.VatNumber };

        Kept(PartySlots.Numbers, [registration], [vat, registration with { Message = "Said better." }]);
        Lost(PartySlots.Numbers, [registration], [], "test.invalid-number");
        Lost(PartySlots.Numbers, [registration, vat], [vat], "test.invalid-number");
    }

    [Fact]
    public void A_filed_tax_period_is_not_open_again()
    {
        var slot = TaxReturnSlots.PeriodStatus;

        Kept(slot, TaxPeriodStatus.Open, TaxPeriodStatus.Filed);
        Kept(slot, TaxPeriodStatus.Filed, TaxPeriodStatus.Filed);
        Kept(slot, TaxPeriodStatus.Filed, TaxPeriodStatus.Amended);
        Lost(slot, TaxPeriodStatus.Filed, TaxPeriodStatus.Open, "");
        Lost(slot, TaxPeriodStatus.Amended, TaxPeriodStatus.Open, "");
        Lost(slot, TaxPeriodStatus.Amended, TaxPeriodStatus.Filed, "");
    }

    [Fact]
    public void A_natural_person_and_the_subjects_linked_to_them_stay()
    {
        var customer = new PersonalDataSubject("customer", new Guid("11111111-1111-1111-1111-111111111111"));
        var contact = new PersonalDataSubject("contact", new Guid("22222222-2222-2222-2222-222222222222"));
        var slot = PersonalDataSlots.Subjects;

        Kept(slot, null, null);
        Kept(slot, null, new PersonalDataSubjectFacts(false, []));
        Kept(slot, new PersonalDataSubjectFacts(false, [customer]), new PersonalDataSubjectFacts(true, [contact, customer]));
        Lost(slot, new PersonalDataSubjectFacts(true, []), new PersonalDataSubjectFacts(false, []), "");
        Lost(slot, new PersonalDataSubjectFacts(true, []), null, "");
        Lost(slot, new PersonalDataSubjectFacts(true, [customer, contact]), new PersonalDataSubjectFacts(true, [customer]), "");
    }

    [Fact]
    public void A_revoked_member_does_not_become_active()
    {
        var active = new CompanyMembership("p", MembershipStatus.Active);
        var revoked = new CompanyMembership("p", MembershipStatus.Revoked);
        var slot = KernelSlots.CompanyMember;

        Kept(slot, null, active);
        Kept(slot, active, revoked);
        Kept(slot, revoked, revoked);
        Lost(slot, revoked, active, "");
    }

    [Fact]
    public void A_source_document_stays_with_its_source()
    {
        var slot = InventorySlots.DocumentSources;

        Kept(slot, null, "purchase.reverse-receipt");
        Kept(slot, "purchase.reverse-receipt", "purchase.reverse-receipt");
        Lost(slot, "purchase.reverse-receipt", null, "purchase.reverse-receipt");
        Lost(slot, "purchase.reverse-receipt", "other.reverse", "purchase.reverse-receipt");
    }

    [Fact]
    public void The_errors_of_a_line_match_stay()
    {
        var one = new TypedError("test.not-received", "Not received.", "lines[0].receipt");
        var two = new TypedError("test.not-received", "Not received.", "lines[1].receipt");

        Kept(PurchasingSlots.ReceiptMatch, null, new ReceiptMatchAnswer([], []));
        Kept(PurchasingSlots.ReceiptMatch, new ReceiptMatchAnswer([], [one]), new ReceiptMatchAnswer([], [two, one]));
        Lost(PurchasingSlots.ReceiptMatch, new ReceiptMatchAnswer([], [one, two]), new ReceiptMatchAnswer([], [one]), "test.not-received");
        Lost(PurchasingSlots.ReceiptMatch, new ReceiptMatchAnswer([], [one]), null, "test.not-received");

        Kept(SalesSlots.ShipmentMatch, new ShipmentMatchAnswer([], [one]), new ShipmentMatchAnswer([], [two, one]));
        Lost(SalesSlots.ShipmentMatch, new ShipmentMatchAnswer([], [one]), new ShipmentMatchAnswer([new ShipmentMatch(0, new DateOnly(2026, 11, 2))], []), "test.not-received");

        Kept(OrderSlots.SubcontractLink, new SubcontractLinkAnswer([], [one]), new SubcontractLinkAnswer([], [one]));
        Lost(OrderSlots.SubcontractLink, new SubcontractLinkAnswer([], [one]), new SubcontractLinkAnswer([], []), "test.not-received");
    }
}
