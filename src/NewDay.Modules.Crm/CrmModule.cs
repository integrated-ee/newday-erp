using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>
/// The CRM module (spec <c>docs/specs/slice-2/crm.md</c>): contacts and the pipeline (versioned records),
/// interactions, opportunities and quotes (event-sourced). Country-neutral; never posts to the ledger.
/// Quotes become sales invoices through the sales module's <c>sales.post-invoice</c>: this module adds a
/// defaulter, a validator and a contributor to it for the invoice's <c>quoteId</c>.
/// </summary>
public sealed class CrmModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "crm";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "CRM", "Kliendisuhted", "Contacts, leads, opportunities and activities.", "Kontaktid, müügivihjed, müügivõimalused ja tegevused."));

        builder
            .Provide(PersonalDataSlots.Subjects, new ContactPersonalData())
            .Event<OpportunityCreated>()
            .Event<OpportunityUpdated>()
            .Event<OpportunityStageChanged>()
            .Event<OpportunityWon>()
            .Event<OpportunityLost>()
            .Event<OpportunityReopened>()
            .Event<InteractionLogged>()
            .Event<TaskCompleted>()
            .Event<SalesQuoteCreated>()
            .Event<SalesQuoteUpdated>()
            .Event<SalesQuoteIssued>()
            .Event<SalesQuoteAccepted>()
            .Event<SalesQuoteDeclined>()
            .Event<SalesQuoteExpired>()
            .Event<SalesQuoteRevised>()
            .Event<SalesQuoteInvoiced>()
            .Record<ContactState>(CrmStreams.ContactCategory)
            .Record<PipelineState>(CrmStreams.PipelineCategory)
            .Projection<OpportunityState>(CrmStreams.OpportunityCategory, OpportunityHandlers.Apply)
            .Projection<InteractionState>(CrmStreams.InteractionCategory, InteractionHandlers.Apply)
            .Projection<SalesQuoteState>(CrmStreams.QuoteCategory, QuoteHandlers.Apply)
            .Handle<CreateContact>(ContactHandlers.Create)
            .Handle<UpdateContact>(ContactHandlers.Update)
            .Handle<RestoreContactVersion>(ContactHandlers.Restore)
            .Handle<LinkContactParty>(ContactHandlers.Link)
            .Handle<UnlinkContactParty>(ContactHandlers.Unlink)
            .Validate(new ContactHandlers.GenericRestoreGuard())
            .Handle<DefinePipeline>(OpportunityHandlers.DefinePipeline)
            .Handle<CreateOpportunity>(OpportunityHandlers.Create)
            .Handle<UpdateOpportunity>(OpportunityHandlers.Update)
            .Handle<MoveOpportunity>(OpportunityHandlers.Move)
            .Handle<WinOpportunity>(OpportunityHandlers.Win)
            .Handle<LoseOpportunity>(OpportunityHandlers.Lose)
            .Handle<ReopenOpportunity>(OpportunityHandlers.Reopen)
            .Handle<LogInteraction>(InteractionHandlers.Log)
            .Handle<CompleteTask>(InteractionHandlers.Complete)
            .Handle<CreateSalesQuote>(QuoteHandlers.Create)
            .Handle<UpdateSalesQuote>(QuoteHandlers.Update)
            .Handle<IssueSalesQuote>(QuoteHandlers.Issue)
            .Handle<AcceptSalesQuote>(QuoteHandlers.Accept)
            .Handle<DeclineSalesQuote>(QuoteHandlers.Decline)
            .Handle<ExpireSalesQuote>(QuoteHandlers.Expire)
            .Handle<ReviseSalesQuote>(QuoteHandlers.Revise)

            // An invoice from a quote (open question 1): fill from the quote, check it, link it.
            .Default(new QuoteHandlers.InvoiceDefaulter())
            .Validate(new QuoteHandlers.InvoiceValidator())
            .Contribute(new QuoteHandlers.InvoiceContributor());
        CrmReads.Register(builder);
    }
}
