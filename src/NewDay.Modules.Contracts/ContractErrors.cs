using NewDay.Kernel;

namespace NewDay.Modules.Contracts;

/// <summary>
/// The stable error codes of the contracts module (spec docs/specs/slice-4/contracts.md). Never rename or reuse a shipped
/// code. Handlers also pass on the codes of the lookups they use: <c>customer.not-found</c> (sales),
/// <c>currency.not-found</c>, <c>posting.group-not-found</c>, <c>tax.*</c>, <c>dimension.*</c> (finance), and the codes
/// of <c>sales.post-invoice</c> and the kernel (e.g. <c>period.closed</c>) when a billing step is refused.
/// </summary>
public static class ContractErrors
{
    /// <summary>The code is not 1–20 of <c>A–Z 0–9 . - _</c>.</summary>
    [Text("en", "The contract code may have only capital letters, digits, dots, hyphens and underscores (at most 20).")]
    [Text("et", "Lepingu koodis võivad olla ainult suurtähed, numbrid, punktid, sidekriipsud ja alakriipsud (kuni 20).")]
    public const string CodeInvalid = "contract.code-invalid";

    /// <summary>A contract with this code already exists. Suggests <c>contract.update</c>.</summary>
    [Text("en", "A contract with this code already exists.")]
    [Text("et", "Selle koodiga leping on juba olemas.")]
    [NextStep("en", "Change the existing contract instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat lepingut.")]
    public const string Exists = "contract.exists";

    /// <summary>No contract has this code. Suggests <c>contract.create</c>.</summary>
    [Text("en", "There is no contract with this code.")]
    [Text("et", "Selle koodiga lepingut pole.")]
    [NextStep("en", "Create the contract first.")]
    [NextStep("et", "Loo kõigepealt leping.")]
    public const string NotFound = "contract.not-found";

    /// <summary>The description is blank.</summary>
    [Text("en", "The contract needs a description.")]
    [Text("et", "Lepingul peab olema kirjeldus.")]
    public const string DescriptionRequired = "contract.description-required";

    /// <summary>The contract has no lines.</summary>
    [Text("en", "The contract needs at least one line.")]
    [Text("et", "Lepingul peab olema vähemalt üks rida.")]
    public const string LinesRequired = "contract.lines-required";

    /// <summary>A line's description is blank.</summary>
    [Text("en", "Every contract line needs a description.")]
    [Text("et", "Igal lepingu real peab olema kirjeldus.")]
    public const string LineDescriptionRequired = "contract.line-description-required";

    /// <summary>A line's quantity is not more than 0 or has more than 6 decimals.</summary>
    [Text("en", "The quantity must be more than 0, with at most 6 decimals.")]
    [Text("et", "Kogus peab olema suurem kui 0 ja kuni 6 komakohaga.")]
    public const string LineQuantityInvalid = "contract.line-quantity-invalid";

    /// <summary>A line's unit price is negative or has more than 6 decimals.</summary>
    [Text("en", "The unit price must be 0 or more, with at most 6 decimals.")]
    [Text("et", "Ühikuhind peab olema 0 või rohkem ja kuni 6 komakohaga.")]
    public const string LineUnitPriceInvalid = "contract.line-unit-price-invalid";

    /// <summary>The end date is before the start date.</summary>
    [Text("en", "The end date cannot be before the start date.")]
    [Text("et", "Lõppkuupäev ei saa olla enne alguskuupäeva.")]
    public const string EndDateInvalid = "contract.end-date-invalid";

    /// <summary>The end date is not the last day of a billing period.</summary>
    [Text("en", "The end date must be the last day of a billing period.")]
    [Text("et", "Lõppkuupäev peab olema arveldusperioodi viimane päev.")]
    public const string EndDateNotPeriodEnd = "contract.end-date-not-period-end";

    /// <summary>The end date is before the end of a period that is invoiced. Suggests <c>sales.post-credit-memo</c>.</summary>
    [Text("en", "A period after this end date is already invoiced.")]
    [Text("et", "Pärast seda lõppkuupäeva on periood juba arveldatud.")]
    [NextStep("en", "Credit the invoice of that period first.")]
    [NextStep("et", "Tee selle perioodi arvele kõigepealt kreeditarve.")]
    public const string EndDateBilled = "contract.end-date-billed";

    /// <summary>The contract changed since the version the caller edited.</summary>
    [Text("en", "The contract was changed in the meantime.")]
    [Text("et", "Lepingut on vahepeal muudetud.")]
    [NextStep("en", "Open the contract again and repeat the change.")]
    [NextStep("et", "Ava leping uuesti ja tee muudatus uuesti.")]
    public const string VersionConflict = "contract.version-conflict";

    /// <summary>The percent is 0, not more than −100, more than 100, or has more than 4 decimals.</summary>
    [Text("en", "The percent must be more than −100 and at most 100, not 0, with at most 4 decimals.")]
    [Text("et", "Protsent peab olema suurem kui −100 ja kuni 100, mitte 0, ning kuni 4 komakohaga.")]
    public const string IndexPercentInvalid = "contract.index-percent-invalid";

    /// <summary>The effective-from date is not the first day of a billing period of the contract.</summary>
    [Text("en", "An indexation must start on the first day of a billing period.")]
    [Text("et", "Indekseerimine peab algama arveldusperioodi esimesel päeval.")]
    public const string IndexDateNotPeriodStart = "contract.index-date-not-period-start";

    /// <summary>A period from the effective-from date on is already invoiced.</summary>
    [Text("en", "A period from this date on is already invoiced.")]
    [Text("et", "Alates sellest kuupäevast on periood juba arveldatud.")]
    public const string IndexDateBilled = "contract.index-date-billed";

    /// <summary>The contract already has an indexation from this date.</summary>
    [Text("en", "The contract already has an indexation from this date.")]
    [Text("et", "Lepingul on sellest kuupäevast juba indekseerimine.")]
    public const string IndexExists = "contract.index-exists";

    /// <summary>The date is not the start of a billing period of the contract within its end date.</summary>
    [Text("en", "The contract has no billing period starting on this date.")]
    [Text("et", "Lepingul pole sel kuupäeval algavat arveldusperioodi.")]
    public const string PeriodNotFound = "contract.period-not-found";

    /// <summary>The period has an invoice that is not credited. Suggests <c>sales.post-credit-memo</c>.</summary>
    [Text("en", "This period is already invoiced.")]
    [Text("et", "See periood on juba arveldatud.")]
    [NextStep("en", "Credit the period's invoice first to bill it again.")]
    [NextStep("et", "Uuesti arveldamiseks tee perioodi arvele kõigepealt kreeditarve.")]
    public const string PeriodAlreadyInvoiced = "contract.period-already-invoiced";

    /// <summary>The bill-from date is not the first day of a billing period of the contract (spec C42).</summary>
    [Text("en", "Billing must start on the first day of a billing period.")]
    [Text("et", "Arveldus peab algama arveldusperioodi esimesel päeval.")]
    public const string BillFromNotPeriodStart = "contract.bill-from-not-period-start";

    /// <summary>
    /// The first period to bill ends before the company's first open accounting period (spec C42–C44): a mistyped year,
    /// or a contract already billed elsewhere without a bill-from date. On <c>billFrom</c> when given, else <c>startDate</c>.
    /// </summary>
    [Text("en", "The first period to bill ends before the first open accounting period. Check the year, or set the first period to bill.")]
    [Text("et", "Esimene arveldatav periood lõpeb enne esimest avatud raamatupidamisperioodi. Kontrolli aastat või määra esimene arveldatav periood.")]
    public const string FirstPeriodNotOpen = "contract.first-period-not-open";

    /// <summary>The period ends before the contract's bill-from date (spec C41).</summary>
    [Text("en", "This period is before the contract's first period to bill.")]
    [Text("et", "See periood on enne lepingu esimest arveldatavat perioodi.")]
    public const string PeriodBeforeBillFrom = "contract.period-before-bill-from";

    /// <summary>A schedule has more than one <c>contract.run-billing</c> step (spec C45: the plan step budget).</summary>
    [Text("en", "A schedule can run contract billing only once.")]
    [Text("et", "Ajakava saab lepinguid arveldada ainult ühe korra.")]
    public const string RunBillingOncePerSchedule = "contract.run-billing-once-per-schedule";

    /// <summary>
    /// A credit memo with lines credits part of a contract invoice (docs/specs/orders.md S4); a contract invoice is credited
    /// whole, so its period can be billed again.
    /// </summary>
    [Text("en", "A contract invoice is credited whole.")]
    [Text("et", "Lepingu arve krediteeritakse tervikuna.")]
    [NextStep("en", "Leave the lines out to credit the whole invoice.")]
    [NextStep("et", "Jäta read välja, et krediteerida kogu arve.")]
    public const string PartialCreditNotAllowed = "contract.partial-credit-not-allowed";

    /// <summary>
    /// A <c>contract.run-billing</c> lists refused contracts but is not the scheduler's (a client id, or together with a
    /// contract code: rule <c>refused-list-from-scheduler</c>), or the list is invalid (two entries for one code, an entry
    /// without errors, more than 50 entries: rule <c>refused-list-invalid</c>). Spec contracts §9 decision 4, #304.
    /// </summary>
    [Text("en", "Only the scheduler can list contracts to leave out of a billing run.")]
    [Text("et", "Arveldusest välja jäetavaid lepinguid saab loetleda ainult ajastaja.")]
    public const string RefusedListSchedulerOnly = "contract.refused-list-scheduler-only";

    /// <summary>
    /// Warning of a scheduled billing run: it left a refused contract out and recorded <c>contract.billing-refused</c>
    /// (spec contracts §9 decision 3, #304). Args: <c>contract</c>, <c>periodStart</c>, <c>error</c> (the first error's code).
    /// </summary>
    [Text("en", "Contract {contract} was not billed for the period from {periodStart:date}.")]
    [Text("et", "Lepingut {contract} ei arveldatud perioodi eest alates {periodStart:date}.")]
    [NextStep("en", "Fix what the error names; the next billing run bills the period.")]
    [NextStep("et", "Paranda vea põhjus; järgmine arveldus arveldab perioodi.")]
    public const string PeriodNotBilled = "contract.period-not-billed";
}
