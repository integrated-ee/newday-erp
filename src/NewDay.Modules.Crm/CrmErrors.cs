using NewDay.Kernel;
namespace NewDay.Modules.Crm;

/// <summary>
/// The stable error codes of the CRM module (spec R1–R43). Never rename or reuse a shipped code. Every
/// error also carries the offending field (JSON path, camelCase), the rule and, where one exists, the
/// command that fixes it. Handlers also pass on the codes of the lookups they use: <c>customer.not-found</c>
/// (sales), <c>currency.not-found</c>, <c>tax.*</c>, <c>dimension.*</c> and <c>company.not-found</c> (finance),
/// and the kernel's.
/// </summary>
public static class CrmErrors
{
    // --- contacts --------------------------------------------------------------------------------

    /// <summary>The new contact's id is empty.</summary>
    [Text("en", "The new contact needs an id.")]
    [Text("et", "Uuel kontaktil peab olema tunnus.")]
    public const string ContactIdRequired = "contact.id-required";

    /// <summary>A contact with this id already exists.</summary>
    [Text("en", "A contact with this id already exists.")]
    [Text("et", "Selle tunnusega kontakt on juba olemas.")]
    [NextStep("en", "Change the existing contact instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat kontakti.")]
    public const string ContactExists = "contact.exists";

    /// <summary>The contact's name is empty.</summary>
    [Text("en", "The contact needs a name.")]
    [Text("et", "Kontaktil peab olema nimi.")]
    public const string ContactNameRequired = "contact.name-required";

    /// <summary>The contact does not exist.</summary>
    [Text("en", "The contact does not exist.")]
    [Text("et", "Sellist kontakti pole.")]
    [NextStep("en", "Create the contact first.")]
    [NextStep("et", "Loo kõigepealt kontakt.")]
    public const string ContactNotFound = "contact.not-found";

    /// <summary>The email address has no '@'.</summary>
    [Text("en", "The email address is not valid.")]
    [Text("et", "E-posti aadress ei sobi.")]
    public const string ContactEmailInvalid = "contact.email-invalid";

    /// <summary>The company contact a person should belong to does not exist.</summary>
    [Text("en", "The company contact does not exist.")]
    [Text("et", "Sellist ettevõtte kontakti pole.")]
    [NextStep("en", "Create the company contact first.")]
    [NextStep("et", "Loo kõigepealt ettevõtte kontakt.")]
    public const string ContactCompanyNotFound = "contact.company-not-found";

    /// <summary>The contact a person should belong to is a person, not a company.</summary>
    [Text("en", "A person can only belong to a company contact.")]
    [Text("et", "Isik saab kuuluda ainult ettevõtte kontakti juurde.")]
    public const string ContactNotACompany = "contact.not-a-company";

    /// <summary>Only persons belong to a company contact.</summary>
    [Text("en", "Only persons belong to a company.")]
    [Text("et", "Ettevõtte juurde kuuluvad ainult isikud.")]
    public const string ContactCompanyForPersonsOnly = "contact.company-for-persons-only";

    /// <summary>Only company contacts have a registration number.</summary>
    [Text("en", "Only company contacts have a registration number.")]
    [Text("et", "Registrikood on ainult ettevõtte kontaktil.")]
    public const string ContactRegistrationNumberForCompaniesOnly = "contact.registration-number-for-companies-only";

    /// <summary>The command expected another version of the contact than the current one.</summary>
    [Text("en", "The contact was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Kontakti on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string ContactVersionConflict = "contact.version-conflict";

    /// <summary>The version to restore does not exist.</summary>
    [Text("en", "This version of the contact does not exist.")]
    [Text("et", "Kontakti sellist versiooni pole.")]
    public const string ContactVersionNotFound = "contact.version-not-found";

    /// <summary>The kernel's generic <c>record.restore-version</c> was used on a contact; use <c>contact.restore-version</c>.</summary>
    [Text("en", "Restore a contact's version with the contact's own command.")]
    [Text("et", "Kontakti versiooni taastamiseks kasuta kontakti enda käsku.")]
    [NextStep("en", "Restore the contact version with the contact's own command.")]
    [NextStep("et", "Taasta kontakti versioon kontakti enda käsuga.")]
    public const string ContactRestoreThroughContactCommand = "contact.restore-through-contact-command";

    /// <summary>The party kind is neither <c>customer</c> nor <c>vendor</c>.</summary>
    [Text("en", "The party must be a customer or a vendor.")]
    [Text("et", "Osapool peab olema klient või hankija.")]
    public const string ContactPartyKindUnknown = "contact.party-kind-unknown";

    /// <summary>The party to unlink is not linked to the contact.</summary>
    [Text("en", "The party is not linked to this contact.")]
    [Text("et", "Osapool pole selle kontaktiga seotud.")]
    public const string ContactPartyNotLinked = "contact.party-not-linked";

    // --- pipeline --------------------------------------------------------------------------------

    /// <summary>The pipeline has no stages.</summary>
    [Text("en", "The pipeline has no stages.")]
    [Text("et", "Müügilehtril pole etappe.")]
    public const string PipelineNoStages = "pipeline.no-stages";

    /// <summary>A stage code is empty or not 1–20 uppercase letters, digits, '-' or '_'.</summary>
    [Text("en", "A stage code must be 1–20 uppercase letters, digits, '-' or '_'.")]
    [Text("et", "Etapi kood peab olema 1–20 suurtähte, numbrit, '-' või '_'.")]
    public const string PipelineStageCodeInvalid = "pipeline.stage-code-invalid";

    /// <summary>Two stages have the same code.</summary>
    [Text("en", "Two stages have the same code.")]
    [Text("et", "Kahel etapil on sama kood.")]
    public const string PipelineDuplicateStage = "pipeline.duplicate-stage";

    /// <summary>A stage has no name.</summary>
    [Text("en", "Every stage needs a name.")]
    [Text("et", "Igal etapil peab olema nimi.")]
    public const string PipelineStageNameRequired = "pipeline.stage-name-required";

    /// <summary>A stage's probability is outside 0–100.</summary>
    [Text("en", "A stage's probability must be from 0 to 100.")]
    [Text("et", "Etapi tõenäosus peab olema vahemikus 0–100.")]
    public const string PipelineProbabilityInvalid = "pipeline.probability-invalid";

    // --- opportunities ---------------------------------------------------------------------------

    /// <summary>The new opportunity's id is empty.</summary>
    [Text("en", "The new opportunity needs an id.")]
    [Text("et", "Uuel müügivõimalusel peab olema tunnus.")]
    public const string OpportunityIdRequired = "opportunity.id-required";

    /// <summary>An opportunity with this id already exists.</summary>
    [Text("en", "An opportunity with this id already exists.")]
    [Text("et", "Selle tunnusega müügivõimalus on juba olemas.")]
    [NextStep("en", "Change the existing opportunity instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat müügivõimalust.")]
    public const string OpportunityExists = "opportunity.exists";

    /// <summary>The opportunity does not exist.</summary>
    [Text("en", "The opportunity does not exist.")]
    [Text("et", "Sellist müügivõimalust pole.")]
    [NextStep("en", "Create the opportunity first.")]
    [NextStep("et", "Loo kõigepealt müügivõimalus.")]
    public const string OpportunityNotFound = "opportunity.not-found";

    /// <summary>The opportunity's name is empty.</summary>
    [Text("en", "The opportunity needs a name.")]
    [Text("et", "Müügivõimalusel peab olema nimi.")]
    public const string OpportunityNameRequired = "opportunity.name-required";

    /// <summary>The amount is negative or has more decimals than the currency.</summary>
    [Text("en", "The amount cannot be negative or have more decimals than the currency.")]
    [Text("et", "Summa ei tohi olla negatiivne ega sisaldada rohkem komakohti, kui valuuta lubab.")]
    public const string OpportunityAmountInvalid = "opportunity.amount-invalid";

    /// <summary>The stage is not a stage of the current pipeline.</summary>
    [Text("en", "The stage is not in the pipeline.")]
    [Text("et", "Seda etappi müügilehtris pole.")]
    [NextStep("en", "Pick a stage of the pipeline, or add the stage to it.")]
    [NextStep("et", "Vali müügilehtri etapp või lisa see etapp lehtrisse.")]
    public const string OpportunityStageNotFound = "opportunity.stage-not-found";

    /// <summary>The opportunity is won or lost; reopen it first.</summary>
    [Text("en", "The opportunity is won or lost; reopen it first.")]
    [Text("et", "Müügivõimalus on võidetud või kaotatud; ava see kõigepealt uuesti.")]
    [NextStep("en", "Reopen the opportunity first.")]
    [NextStep("et", "Ava müügivõimalus kõigepealt uuesti.")]
    public const string OpportunityClosed = "opportunity.closed";

    /// <summary>The opportunity is open, so it cannot be reopened.</summary>
    [Text("en", "The opportunity is still open.")]
    [Text("et", "Müügivõimalus on veel avatud.")]
    public const string OpportunityNotClosed = "opportunity.not-closed";

    /// <summary>Losing an opportunity needs a reason.</summary>
    [Text("en", "Give a reason for losing the opportunity.")]
    [Text("et", "Märgi müügivõimaluse kaotamise põhjus.")]
    public const string OpportunityReasonRequired = "opportunity.reason-required";

    // --- interactions ----------------------------------------------------------------------------

    /// <summary>The new interaction's id is empty.</summary>
    [Text("en", "The new interaction needs an id.")]
    [Text("et", "Uuel suhtlusel peab olema tunnus.")]
    public const string InteractionIdRequired = "interaction.id-required";

    /// <summary>An interaction with this id already exists.</summary>
    [Text("en", "An interaction with this id already exists.")]
    [Text("et", "Selle tunnusega suhtlus on juba olemas.")]
    public const string InteractionExists = "interaction.exists";

    /// <summary>The interaction does not exist.</summary>
    [Text("en", "The interaction does not exist.")]
    [Text("et", "Sellist suhtlust pole.")]
    public const string InteractionNotFound = "interaction.not-found";

    /// <summary>The subject is empty.</summary>
    [Text("en", "The interaction needs a subject.")]
    [Text("et", "Suhtlusel peab olema teema.")]
    public const string InteractionSubjectRequired = "interaction.subject-required";

    /// <summary>The interaction names neither a contact nor an opportunity.</summary>
    [Text("en", "Name a contact or an opportunity.")]
    [Text("et", "Märgi kontakt või müügivõimalus.")]
    public const string InteractionContactOrOpportunityRequired = "interaction.contact-or-opportunity-required";

    /// <summary>A call, meeting or email has no time.</summary>
    [Text("en", "A call, meeting or email needs a time.")]
    [Text("et", "Kõnel, kohtumisel või e-kirjal peab olema aeg.")]
    public const string InteractionOccurredAtRequired = "interaction.occurred-at-required";

    /// <summary>Only tasks have a due date.</summary>
    [Text("en", "Only tasks have a due date.")]
    [Text("et", "Tähtaeg on ainult ülesandel.")]
    public const string InteractionDueDateForTasksOnly = "interaction.due-date-for-tasks-only";

    /// <summary>The interaction is not a task.</summary>
    [Text("en", "This interaction is not a task.")]
    [Text("et", "See suhtlus pole ülesanne.")]
    public const string InteractionNotATask = "interaction.not-a-task";

    /// <summary>The task is already completed.</summary>
    [Text("en", "The task is already completed.")]
    [Text("et", "Ülesanne on juba tehtud.")]
    public const string InteractionTaskAlreadyCompleted = "interaction.task-already-completed";

    // --- quotes ----------------------------------------------------------------------------------

    /// <summary>The new quote's id is empty.</summary>
    [Text("en", "The new quote needs an id.")]
    [Text("et", "Uuel pakkumisel peab olema tunnus.")]
    public const string QuoteIdRequired = "quote.id-required";

    /// <summary>A quote with this id already exists.</summary>
    [Text("en", "A quote with this id already exists.")]
    [Text("et", "Selle tunnusega pakkumine on juba olemas.")]
    [NextStep("en", "Change the existing quote instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat pakkumist.")]
    public const string QuoteExists = "quote.exists";

    /// <summary>The quote does not exist.</summary>
    [Text("en", "The quote does not exist.")]
    [Text("et", "Sellist pakkumist pole.")]
    public const string QuoteNotFound = "quote.not-found";

    /// <summary>The quote has no lines.</summary>
    [Text("en", "The quote has no lines.")]
    [Text("et", "Pakkumisel pole ridu.")]
    public const string QuoteNoLines = "quote.no-lines";

    /// <summary>A line of the quote is missing (null).</summary>
    [Text("en", "A line of the quote is empty.")]
    [Text("et", "Pakkumise rida on tühi.")]
    public const string QuoteLineRequired = "quote.line-required";

    /// <summary>
    /// A quote line carries a person text (spec invoice-line-person-names decision 9, M6): a quote is an offer, not an
    /// accounting document. Field <c>lines[i].personText</c>, rule <c>quote-no-person-text</c>.
    /// </summary>
    [Text("en", "A quote line cannot carry a person's name text.")]
    [Text("et", "Pakkumise real ei saa olla isiku nimega teksti.")]
    public const string QuotePersonTextNotAllowed = "quote.person-text-not-allowed";

    /// <summary>A line has no description.</summary>
    [Text("en", "Every line needs a description.")]
    [Text("et", "Igal real peab olema kirjeldus.")]
    public const string QuoteDescriptionRequired = "quote.description-required";

    /// <summary>A line's quantity is not greater than zero, is 1 000 000 000 000 or more, or has more than 6 decimals.</summary>
    [Text("en", "The quantity must be greater than 0 and less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Kogus peab olema suurem kui 0 ja väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string QuoteQuantityInvalid = "quote.quantity-invalid";

    /// <summary>A line's unit price is negative, is 1 000 000 000 000 or more, or has more than 6 decimals.</summary>
    [Text("en", "The unit price cannot be negative and must be less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Ühikuhind ei tohi olla negatiivne ja peab olema väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string QuoteUnitPriceInvalid = "quote.unit-price-invalid";

    /// <summary>The valid-until date is before the quote date.</summary>
    [Text("en", "The quote cannot expire before its date.")]
    [Text("et", "Pakkumine ei saa aeguda enne oma kuupäeva.")]
    public const string QuoteValidUntilBeforeQuoteDate = "quote.valid-until-before-quote-date";

    /// <summary>The quote is not a draft (it can no longer be changed or issued).</summary>
    [Text("en", "The quote is no longer a draft, so it cannot be changed or issued.")]
    [Text("et", "Pakkumine pole enam mustand, seega seda ei saa muuta ega välja anda.")]
    [NextStep("en", "Make a new version of the quote to change it.")]
    [NextStep("et", "Muutmiseks tee pakkumisest uus versioon.")]
    public const string QuoteNotDraft = "quote.not-draft";

    /// <summary>The quote is not sent (only a sent quote can be accepted, declined or expired).</summary>
    [Text("en", "Only a sent quote can be accepted, declined or expired.")]
    [Text("et", "Ainult saadetud pakkumist saab aktsepteerida, tagasi lükata või aegunuks märkida.")]
    public const string QuoteNotSent = "quote.not-sent";

    /// <summary>The quote is a draft or accepted, so it cannot be revised.</summary>
    [Text("en", "A draft or accepted quote cannot get a new version.")]
    [Text("et", "Mustandist või aktsepteeritud pakkumisest ei saa uut versiooni teha.")]
    public const string QuoteNotRevisable = "quote.not-revisable";

    /// <summary>The acceptance date is after the valid-until date.</summary>
    [Text("en", "The quote is no longer valid.")]
    [Text("et", "Pakkumine ei kehti enam.")]
    [NextStep("en", "Make a new version of the quote with a new validity and issue it again.")]
    [NextStep("et", "Tee pakkumisest uue kehtivusega versioon ja anna see uuesti välja.")]
    public const string QuoteValidityPassed = "quote.validity-passed";

    /// <summary>The acceptance date is before the quote date.</summary>
    [Text("en", "The acceptance date is before the quote date.")]
    [Text("et", "Aktsepteerimise kuupäev on enne pakkumise kuupäeva.")]
    public const string QuoteAcceptedBeforeQuoteDate = "quote.accepted-before-quote-date";

    /// <summary>The quote cannot expire yet: the date is on or before the valid-until date.</summary>
    [Text("en", "The quote is still valid, so it cannot expire yet.")]
    [Text("et", "Pakkumine kehtib veel, seega see ei saa veel aeguda.")]
    public const string QuoteStillValid = "quote.still-valid";

    /// <summary>An invoice names a quote that is not accepted.</summary>
    [Text("en", "The quote has not been accepted.")]
    [Text("et", "Pakkumist pole aktsepteeritud.")]
    [NextStep("en", "Record the customer's acceptance first.")]
    [NextStep("et", "Märgi kõigepealt kliendi nõusolek.")]
    public const string QuoteNotAccepted = "quote.not-accepted";

    /// <summary>An invoice names a quote that is already invoiced.</summary>
    [Text("en", "The quote is already invoiced.")]
    [Text("et", "Pakkumise kohta on arve juba koostatud.")]
    public const string QuoteAlreadyInvoiced = "quote.already-invoiced";

    /// <summary>An invoice names a quote of another customer.</summary>
    [Text("en", "The quote is for another customer.")]
    [Text("et", "Pakkumine on teisele kliendile.")]
    public const string QuoteCustomerMismatch = "quote.customer-mismatch";

    /// <summary>An invoice names a quote in another currency.</summary>
    [Text("en", "The quote is in another currency.")]
    [Text("et", "Pakkumine on teises valuutas.")]
    public const string QuoteCurrencyMismatch = "quote.currency-mismatch";

    /// <summary>
    /// Every line of the quote amounts to zero, so the invoice it would become could not be posted (spec R28c, #230);
    /// refused at <c>sales.issue-quote</c>, field <c>lines</c>, rule <c>amount-not-zero</c>, suggesting <c>sales.update-quote</c>.
    /// </summary>
    [Text("en", "Every line of the quote amounts to zero, so it could never be invoiced.")]
    [Text("et", "Pakkumise kõigi ridade summa on null, seega selle põhjal ei saaks kunagi arvet koostada.")]
    [NextStep("en", "Give the lines their prices, then issue the quote.")]
    [NextStep("et", "Lisa ridadele hinnad ja anna pakkumine siis välja.")]
    public const string QuoteNothingToInvoice = "quote.nothing-to-invoice";

    /// <summary>
    /// Recalculated as the invoice would be, the draft's lines differ from the stored ones (e.g. a product group's
    /// default tax category changed since the draft; spec R28g); refused at <c>sales.issue-quote</c>, field
    /// <c>lines</c>, rule <c>lines-current</c>, suggesting <c>sales.update-quote</c>.
    /// </summary>
    [Text("en", "The quote's lines are out of date: the setup changed since the draft, so its tax or totals would differ on the invoice.")]
    [Text("et", "Pakkumise read on aegunud: seadistus on pärast mustandit muutunud, seega erineksid arvel maks või summad.")]
    [NextStep("en", "Change the quote to recalculate its lines, check the totals, then issue it.")]
    [NextStep("et", "Muuda pakkumist, et read uuesti arvutada, kontrolli summasid ja anna see siis välja.")]
    public const string QuoteLinesOutdated = "quote.lines-outdated";
}
