using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Crm;

/// <summary>
/// The CRM module's read surface (spec R44–R47, ADR 0008): contact, opportunity, interaction and quote records,
/// their lists, the lookups and the designed views. Reads only; lists and lookups read list indexes a page at a time
/// (docs/specs/paged-read-models.md): contacts by name; opportunities, interactions and quotes newest first.
/// </summary>
internal static class CrmReads
{
    /// <summary>Contacts by name ignoring case; per company, kind and company contact.</summary>
    internal const string ContactIndex = "crm.contact-list";

    /// <summary>Version 2 (list-usability-2 section 7, #327): the name in the company's collation.</summary>
    private const int ContactIndexVersion = 2;

    /// <summary>
    /// Opportunities by expected close date, latest first, then name A to Z, then id (read ascending; ADR 0015 item 8); per
    /// company, contact, stage, status and owner; and by name (<c>{company}|sort:name</c>), then id.
    /// </summary>
    internal const string OpportunityIndex = "crm.opportunity-list";

    /// <summary>
    /// Version 4 (list-usability-2 section 7, #327): names in the company's collation. Version 3 (docs/specs/list-usability-2.md): the
    /// name sort partition (version 2 had another default key).
    /// </summary>
    private const int OpportunityIndexVersion = 4;

    /// <summary>Interactions by when they happened or are due (read descending: newest first); per company, contact and opportunity.</summary>
    internal const string InteractionIndex = "crm.interaction-list";

    /// <summary>
    /// Quotes by quote date then number (read descending: newest first); per company, customer, opportunity and status; and
    /// by number, customer name and validity (<c>{company}|sort:{column}</c>), each then number.
    /// </summary>
    internal const string QuoteIndex = "crm.quote-list";

    /// <summary>
    /// Version 4 (list-usability-2 section 7, #327): the customer name sort in the company's collation. Version 3
    /// (docs/specs/list-usability-2.md): the sort partitions, each then number and revision (version 2 had the shown number on
    /// this branch).
    /// </summary>
    private const int QuoteIndexVersion = 4;

    internal const string ContactLookupIndex = "crm.contact-lookup";

    /// <summary>
    /// Version 3 (list-usability-2 section 7, #327): the display order in the company's collation. Version 2: word keys folded (marks
    /// off), so a search without accents is a prefix read.
    /// </summary>
    private const int ContactLookupVersion = 3;

    internal const string OpportunityLookupIndex = "crm.opportunity-lookup";

    /// <summary>
    /// Version 3 (list-usability-2 section 7, #327): the display order in the company's collation. Version 2: word keys folded (marks
    /// off), so a search without accents is a prefix read.
    /// </summary>
    private const int OpportunityLookupVersion = 3;

    internal const string InteractionLookupIndex = "crm.interaction-lookup";

    /// <summary>
    /// Version 3 (list-usability-2 section 7, #327): the display order in the company's collation. Version 2: word keys folded (marks
    /// off), so a search without accents is a prefix read.
    /// </summary>
    private const int InteractionLookupVersion = 3;

    internal const string QuoteLookupIndex = "crm.quote-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int QuoteLookupVersion = 2;

    private const string Open = "open";
    private const string Done = "done";

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .ListIndex<ContactState>(ContactIndex, ContactIndexVersion, CrmStreams.ContactCategory, (stream, c, collation) => Entries(
                stream, ListKeys.PersonalText(c.Name, collation), ("kind", Kind(c.Kind)), ("company-contact", c.CompanyContactId?.ToString("D"))))
            .ListIndex<OpportunityState>(OpportunityIndex, OpportunityIndexVersion, CrmStreams.OpportunityCategory, (stream, o, collation) => [
                .. Entries(stream, OpportunityKey(o, collation), ("contact", o.ContactId.ToString("D")), ("stage", o.Stage), ("status", Status(o.Status)), ("owner", o.OwnerId)),
                new ListIndexEntry(ListKeys.Sort(ListKeys.Company(stream), "name"), ListKeys.Text(o.Name, collation)),
            ])
            .ListIndex<InteractionState>(InteractionIndex, CrmStreams.InteractionCategory, (stream, i) => Entries(
                stream, InteractionKey(i), ("contact", i.ContactId?.ToString("D")), ("opportunity", i.OpportunityId?.ToString("D"))))
            .ListIndex<SalesQuoteState>(QuoteIndex, QuoteIndexVersion, CrmStreams.QuoteCategory, (stream, q, collation) => [
                .. Entries(stream, QuoteKey(q), ("customer", q.CustomerId.ToString("D")), ("opportunity", q.OpportunityId?.ToString("D")), ("status", Status(q.Status))),
                new ListIndexEntry(ListKeys.Sort(ListKeys.Company(stream), "number"), QuoteNumberKey(q)),
                new ListIndexEntry(ListKeys.Sort(ListKeys.Company(stream), "customerName"), ListKeys.Join(ListKeys.PersonalText(q.CustomerName, collation), QuoteNumberKey(q))),
                new ListIndexEntry(ListKeys.Sort(ListKeys.Company(stream), "validUntil"), ListKeys.Join(ListKeys.Date(q.ValidUntil), QuoteNumberKey(q))),
            ])
            .ListIndex<ContactState>(ContactLookupIndex, ContactLookupVersion, CrmStreams.ContactCategory, (stream, c, collation) => ListKeys.PersonalLookup(ListKeys.Company(stream), ListKeys.PersonalText(c.Name, collation), ContactOption(c)))
            .ListIndex<OpportunityState>(OpportunityLookupIndex, OpportunityLookupVersion, CrmStreams.OpportunityCategory, (stream, o, collation) => ListKeys.Lookup(ListKeys.Company(stream), OpportunityLookupKey(o, collation), OpportunityOption(o)))
            .ListIndex<InteractionState>(InteractionLookupIndex, InteractionLookupVersion, CrmStreams.InteractionCategory, (stream, i, collation) => ListKeys.Lookup(ListKeys.Company(stream), InteractionLookupKey(i, collation), InteractionOption(i)))
            .ListIndex<SalesQuoteState>(QuoteLookupIndex, QuoteLookupVersion, CrmStreams.QuoteCategory, (stream, q) => ListKeys.PersonalLookup(ListKeys.Company(stream), QuoteLookupKey(q), QuoteOption(q)))
            .RecordRead(RecordReadDefinition.For<ContactView>(CrmReadNames.Contact, CrmStreams.ContactCategory, ReadContactAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "name",
                History = true,
                Related =
                [
                    new RelatedList("persons", CrmReadNames.ContactList, "companyContactId", Labels("Persons", "Isikud"), ["name", "jobTitle", "email", "phone"]),
                    new RelatedList("opportunities", CrmReadNames.OpportunityList, "contactId", Labels("Opportunities", "Müügivõimalused"), ["name", "stageName", "amount", "expectedCloseDate", "status"]),
                    new RelatedList("interactions", CrmReadNames.InteractionList, "contactId", Labels("Interactions", "Suhtlused"), ["kind", "subject", "when", "status"]),
                ],
                Actions =
                [
                    new RecordAction("crm.log-interaction", new Dictionary<string, string> { ["contactId"] = "$self" }, Labels("Log interaction", "Lisa suhtlus")),
                    new RecordAction("crm.create-opportunity", new Dictionary<string, string> { ["contactId"] = "$self" }, Labels("New opportunity", "Uus müügivõimalus")),
                    new RecordAction(
                        "contact.update",
                        new Dictionary<string, string>
                        {
                            ["contactId"] = "$self",
                            ["name"] = "name",
                            ["jobTitle"] = "jobTitle",
                            ["email"] = "email",
                            ["phone"] = "phone",
                            ["registrationNumber"] = "registrationNumber",
                            ["address"] = "address",
                            ["expectedVersion"] = "$version",
                        },
                        Labels("Edit", "Muuda")),
                    new RecordAction("contact.link-party", new Dictionary<string, string> { ["contactId"] = "$self" }),
                ],

                // History's "Restore this version" (slice-1-hardening H17).
                Restore = new RecordAction(
                    "contact.restore-version",
                    new Dictionary<string, string> { ["contactId"] = "$self", ["version"] = "$historyVersion", ["expectedVersion"] = "$version" },
                    Labels("Restore this version", "Taasta see versioon")),
            })
            .RecordRead(RecordReadDefinition.For<OpportunityView>(CrmReadNames.Opportunity, CrmStreams.OpportunityCategory, ReadOpportunityAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "name",
                StatusField = "status",
                History = true,
                Related =
                [
                    new RelatedList("quotes", CrmReadNames.QuoteList, "opportunityId", Labels("Quotes", "Pakkumised"), ["number", "customerName", "quoteDate", "total", "status"]),
                    new RelatedList("interactions", CrmReadNames.InteractionList, "opportunityId", Labels("Interactions", "Suhtlused"), ["kind", "subject", "when", "status"]),
                ],
                Actions =
                [
                    new RecordAction("crm.move-opportunity", new Dictionary<string, string> { ["opportunityId"] = "$self" }, WhenField: "status", WhenEquals: Open),
                    new RecordAction("crm.win-opportunity", new Dictionary<string, string> { ["opportunityId"] = "$self", ["closedOn"] = "$today" }, WhenField: "status", WhenEquals: Open),
                    new RecordAction("crm.lose-opportunity", new Dictionary<string, string> { ["opportunityId"] = "$self", ["closedOn"] = "$today" }, WhenField: "status", WhenEquals: Open),
                    new RecordAction("sales.create-quote", new Dictionary<string, string> { ["opportunityId"] = "$self", ["quoteDate"] = "$today" }, Labels("New quote", "Uus pakkumine"), WhenField: "status", WhenEquals: Open),
                    new RecordAction("crm.log-interaction", new Dictionary<string, string> { ["opportunityId"] = "$self", ["contactId"] = "contact" }, Labels("Log interaction", "Lisa suhtlus")),
                    new RecordAction("crm.reopen-opportunity", new Dictionary<string, string> { ["opportunityId"] = "$self" }, WhenField: "status", WhenEquals: "won"),
                    new RecordAction("crm.reopen-opportunity", new Dictionary<string, string> { ["opportunityId"] = "$self" }, WhenField: "status", WhenEquals: "lost"),
                ],
            })
            .RecordRead(RecordReadDefinition.For<InteractionView>(CrmReadNames.Interaction, CrmStreams.InteractionCategory, ReadInteractionAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "subject",
                StatusField = "status",
                History = true,
                Actions =
                [
                    new RecordAction("crm.complete-task", new Dictionary<string, string> { ["interactionId"] = "$self" }, WhenField: "status", WhenEquals: Open),
                ],
            })
            .RecordRead(RecordReadDefinition.For<SalesQuoteView>(CrmReadNames.Quote, CrmStreams.QuoteCategory, ReadQuoteAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "title",
                NumberField = "number",
                StatusField = "status",
                History = true,
                Actions =
                [
                    new RecordAction("sales.issue-quote", new Dictionary<string, string> { ["quoteId"] = "$self" }, WhenField: "status", WhenEquals: Status(QuoteStatus.Draft)),
                    new RecordAction(
                        "sales.update-quote",
                        new Dictionary<string, string> { ["quoteId"] = "$self", ["validUntil"] = "validUntil", ["reference"] = "reference" },
                        WhenField: "status",
                        WhenEquals: Status(QuoteStatus.Draft)),
                    new RecordAction("sales.accept-quote", new Dictionary<string, string> { ["quoteId"] = "$self", ["acceptedOn"] = "$today" }, WhenField: "status", WhenEquals: Status(QuoteStatus.Sent)),
                    new RecordAction("sales.decline-quote", new Dictionary<string, string> { ["quoteId"] = "$self", ["declinedOn"] = "$today" }, WhenField: "status", WhenEquals: Status(QuoteStatus.Sent)),
                    new RecordAction("sales.revise-quote", new Dictionary<string, string> { ["quoteId"] = "$self" }, WhenField: "status", WhenEquals: Status(QuoteStatus.Sent)),
                    new RecordAction("sales.revise-quote", new Dictionary<string, string> { ["quoteId"] = "$self" }, WhenField: "status", WhenEquals: Status(QuoteStatus.Declined)),
                    new RecordAction("sales.revise-quote", new Dictionary<string, string> { ["quoteId"] = "$self" }, WhenField: "status", WhenEquals: Status(QuoteStatus.Expired)),

                    // The proposal of an accepted quote (spec R37, open question 2): simulate, then post. Offered once, and
                    // never for a quote whose invoice would be refused for having nothing to post (R28e).
                    new RecordAction(
                        "sales.post-invoice",
                        new Dictionary<string, string>
                        {
                            ["quoteId"] = "$self",
                            ["customerId"] = "customer",
                            ["postingDate"] = "$today",
                            ["currency"] = "currency",
                            ["reference"] = "reference",
                            ["lines"] = "lines",
                        },
                        Labels("Create invoice", "Koosta arve"),
                        WhenField: "status",
                        WhenEquals: Status(QuoteStatus.Accepted),
                        UnlessField: "notInvoiceable"),
                ],
            })
            .Query(QueryDefinition.For<ContactListRow>(CrmReadNames.ContactList, CrmReadNames.Contact, ContactListAsync))
            .Query(QueryDefinition.For<OpportunityListRow>(CrmReadNames.OpportunityList, CrmReadNames.Opportunity, OpportunityListAsync))
            .Query(QueryDefinition.For<InteractionListRow>(CrmReadNames.InteractionList, CrmReadNames.Interaction, InteractionListAsync))
            .Query(QueryDefinition.For<SalesQuoteListRow>(CrmReadNames.QuoteList, CrmReadNames.Quote, QuoteListAsync))
            .Lookup(new LookupDefinition(CrmReadNames.Contact, ContactLookupAsync))
            .Lookup(new LookupDefinition(CrmReadNames.Opportunity, OpportunityLookupAsync))
            .Lookup(new LookupDefinition(CrmReadNames.Interaction, InteractionLookupAsync))
            .Lookup(new LookupDefinition(CrmReadNames.Quote, QuoteLookupAsync))
            .Lookup(new LookupDefinition(CrmReadNames.Stage, StageLookupAsync));
        foreach (var view in CrmViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    // --- records ---------------------------------------------------------------------------------

    private static async Task<RecordSnapshot?> ReadContactAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var contactId))
        {
            return null;
        }

        var stream = CrmStreams.Contact(scope.Company, contactId);
        if (await StateAsync<ContactState>(scope, stream, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        var (c, version) = found;
        var company = c.CompanyContactId is { } companyId ? await ContactRefAsync(scope, companyId, cancellationToken).ConfigureAwait(false) : null;
        var parties = new List<ContactPartyView>();
        foreach (var party in c.Parties)
        {
            var label = party.Id;
            if (party.Kind == CrmPartyKinds.Customer && Guid.TryParse(party.Id, out var customerId)
                && await StateAsync<CustomerState>(scope, SalesStreams.Customer(scope.Company, customerId), cancellationToken).ConfigureAwait(false) is { } customer)
            {
                label = customer.State.Name;
            }

            parties.Add(new ContactPartyView(party.Kind, new RecordRef(party.Id, label)));
        }

        return new RecordSnapshot(stream, version, new ContactView(
            c.ContactId.ToString("D"), c.Name, Kind(c.Kind), company, c.JobTitle, c.Email, c.Phone, c.RegistrationNumber, c.Address, parties));
    }

    private static async Task<RecordSnapshot?> ReadOpportunityAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var opportunityId))
        {
            return null;
        }

        var stream = CrmStreams.Opportunity(scope.Company, opportunityId);
        if (await StateAsync<OpportunityState>(scope, stream, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        var (o, version) = found;
        var pipeline = await PipelineAsync(scope, cancellationToken).ConfigureAwait(false);
        var stage = pipeline.Stages.FirstOrDefault(s => s.Code == o.Stage);
        return new RecordSnapshot(stream, version, new OpportunityView(
            o.OpportunityId.ToString("D"),
            o.Name,
            await ContactRefAsync(scope, o.ContactId, cancellationToken).ConfigureAwait(false) ?? new RecordRef(o.ContactId.ToString("D"), o.ContactId.ToString("D")),
            Status(o.Status),
            o.Stage,
            stage?.Name ?? o.Stage,
            stage?.Probability,
            o.Amount,
            o.Currency,
            o.ExpectedCloseDate,
            o.OwnerId,
            o.ClosedOn,
            o.CloseReason));
    }

    private static async Task<RecordSnapshot?> ReadInteractionAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var interactionId))
        {
            return null;
        }

        var stream = CrmStreams.Interaction(scope.Company, interactionId);
        if (await StateAsync<InteractionState>(scope, stream, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        var (i, version) = found;
        var contact = i.ContactId is { } c ? await ContactRefAsync(scope, c, cancellationToken).ConfigureAwait(false) : null;
        RecordRef? opportunity = null;
        if (i.OpportunityId is { } o)
        {
            var state = await StateAsync<OpportunityState>(scope, CrmStreams.Opportunity(scope.Company, o), cancellationToken).ConfigureAwait(false);
            opportunity = new RecordRef(o.ToString("D"), state?.State.Name ?? o.ToString("D"));
        }

        return new RecordSnapshot(stream, version, new InteractionView(
            i.InteractionId.ToString("D"),
            i.Subject,
            Kind(i.Kind),
            InteractionStatus(i),
            Iso(i.OccurredAt),
            i.DueDate,
            contact,
            opportunity,
            i.OwnerId,
            i.Notes,
            Iso(i.CompletedAt),
            i.Outcome));
    }

    private static async Task<RecordSnapshot?> ReadQuoteAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var quoteId))
        {
            return null;
        }

        var stream = CrmStreams.Quote(scope.Company, quoteId);
        if (await StateAsync<SalesQuoteState>(scope, stream, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        var (q, version) = found;
        var contact = q.ContactId is { } c ? await ContactRefAsync(scope, c, cancellationToken).ConfigureAwait(false) : null;
        RecordRef? opportunity = null;
        if (q.OpportunityId is { } o)
        {
            var state = await StateAsync<OpportunityState>(scope, CrmStreams.Opportunity(scope.Company, o), cancellationToken).ConfigureAwait(false);
            opportunity = new RecordRef(o.ToString("D"), state?.State.Name ?? o.ToString("D"));
        }

        var number = Number(q);
        return new RecordSnapshot(stream, version, new SalesQuoteView(
            q.QuoteId.ToString("D"),
            number,
            number ?? q.CustomerName,
            Status(q.Status),
            new RecordRef(q.CustomerId.ToString("D"), q.CustomerName),
            q.QuoteDate,
            q.ValidUntil,
            q.Currency,
            q.Reference,
            contact,
            opportunity,
            [.. q.Lines.Select(l => new QuoteLineView(l.LineNo, l.Description, l.Quantity, l.UnitPrice, l.ProductGroup, l.TaxDefault is null ? l.TaxCategory : null, l.Dimensions, l.TaxCategory, l.TaxRate, l.Amount, l.TaxAmount))],
            q.Net,
            q.Tax,
            q.Total,
            q.AnsweredOn,
            q.DeclineReason,
            q.InvoiceNo is { } invoice ? new RecordRef(invoice, invoice) : null,
            q.InvoiceNo is not null ? "invoiced" : q.Lines.All(l => l.Amount == 0m) ? "nothing-to-invoice" : null));
    }

    // --- lists -----------------------------------------------------------------------------------

    /// <summary>
    /// Contacts by name (either direction); the company contact's or the kind's partition, the other checked on each row; a
    /// search matches the name, the e-mail (whose <c>@</c> and dots split words) and the company contact's name, checked on
    /// each row (docs/specs/list-usability-2.md LV32, open question 6: no e-mail in an index key).
    /// </summary>
    private static async Task<QueryPage> ContactListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var company = request.Filters.GetValueOrDefault("companyContactId");
        var kind = request.Filters.GetValueOrDefault("kind");
        Func<StateRow, bool> keep = r => r.State is ContactState c
            && (company is null || ListKeys.Id(c.CompanyContactId?.ToString("D") ?? "") == ListKeys.Id(company))
            && (kind is null || Kind(c.Kind) == kind);
        var contactNames = new Dictionary<Guid, string?>();
        var scan = ListIndexReads.ListScan(ListKeys.Company(scope.Company), request.Sort ?? new QuerySort("name", false), "name", null, false, keep, ("company-contact", company), ("kind", kind));
        if (ListKeys.SearchText(request.Search).Length > 0)
        {
            scan = scan with { KeepAsync = (r, ct) => SearchContactAsync(scope, (ContactState)r.State, request.Search, contactNames, ct) };
        }

        var page = await scope.PageAsync(request, ContactIndex, scan, cancellationToken).ConfigureAwait(false);
        var contacts = page.Rows.Select(r => (ContactState)r.State).ToArray();
        var names = await NamesAsync(scope, contacts.Select(c => c.CompanyContactId), contactNames, cancellationToken).ConfigureAwait(false);
        return new QueryPage(
            [.. contacts.Select(c => (object)new ContactListRow(
                c.ContactId.ToString("D"),
                c.Name,
                Kind(c.Kind),
                c.CompanyContactId?.ToString("D"),
                c.CompanyContactId is { } k ? names.GetValueOrDefault(k) : null,
                c.JobTitle,
                c.Email,
                c.Phone))],
            page.Next);
    }

    /// <summary>
    /// Opportunities latest expected close first (or by name): in that order the narrowest filter's partition with the date
    /// range as a key range, by name the name partition; other conditions checked on each row, a search on the name and the
    /// contact's name (docs/specs/list-usability-2.md LV33, LV35).
    /// </summary>
    private static async Task<QueryPage> OpportunityListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var contact = request.Filters.GetValueOrDefault("contactId");
        var owner = request.Filters.GetValueOrDefault("ownerId");
        var stage = request.Filters.GetValueOrDefault("stage");
        var status = request.Filters.GetValueOrDefault("status");
        var range = request.Ranges.GetValueOrDefault("expectedCloseDate");
        Func<StateRow, bool> keep = r => r.State is OpportunityState o
            && (contact is null || ListKeys.Id(o.ContactId.ToString("D")) == ListKeys.Id(contact))
            && (owner is null || ListKeys.Id(o.OwnerId) == ListKeys.Id(owner))
            && (stage is null || ListKeys.Id(o.Stage) == ListKeys.Id(stage))
            && (status is null || Status(o.Status) == status)
            && (range is null || ((range.From is not { } from || o.ExpectedCloseDate >= from) && (range.To is not { } to || o.ExpectedCloseDate <= to)));
        var contactNames = new Dictionary<Guid, string?>();
        var scan = OpportunityScan(ListKeys.Company(scope.Company), request.Sort ?? new QuerySort("expectedCloseDate", true), range, keep, ("contact", contact), ("owner", owner), ("stage", stage), ("status", status));
        if (ListKeys.SearchText(request.Search).Length > 0)
        {
            scan = scan with { KeepAsync = (r, ct) => SearchOpportunityAsync(scope, (OpportunityState)r.State, request.Search, contactNames, ct) };
        }

        var page = await scope.PageAsync(request, OpportunityIndex, scan, cancellationToken).ConfigureAwait(false);
        var opportunities = page.Rows.Select(r => (OpportunityState)r.State).ToArray();
        var names = await NamesAsync(scope, opportunities.Select(o => (Guid?)o.ContactId), contactNames, cancellationToken).ConfigureAwait(false);
        var pipeline = await PipelineAsync(scope, cancellationToken).ConfigureAwait(false);
        return new QueryPage(
            [.. opportunities.Select(o => (object)new OpportunityListRow(
                o.OpportunityId.ToString("D"),
                o.Name,
                o.ContactId.ToString("D"),
                names.GetValueOrDefault(o.ContactId) ?? o.ContactId.ToString("D"),
                o.Stage,
                pipeline.Stages.FirstOrDefault(s => s.Code == o.Stage)?.Name ?? o.Stage,
                o.Amount,
                o.Currency,
                o.ExpectedCloseDate,
                o.OwnerId,
                Status(o.Status)))],
            page.Next);
    }

    private static async Task<QueryPage> InteractionListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var page = await PageAsync(scope, request, InteractionIndex, descending: true, cancellationToken, ("opportunityId", "opportunity"), ("contactId", "contact")).ConfigureAwait(false);
        var interactions = page.Rows.Select(r => (InteractionState)r.State).ToArray();
        var names = await NamesAsync(scope, interactions.Select(i => i.ContactId), cancellationToken).ConfigureAwait(false);
        return new QueryPage(
            [.. interactions.Select(i => (object)new InteractionListRow(
                i.InteractionId.ToString("D"),
                Kind(i.Kind),
                i.Subject,
                Iso(i.OccurredAt) ?? i.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                i.ContactId?.ToString("D"),
                i.ContactId is { } k ? names.GetValueOrDefault(k) : null,
                i.OpportunityId?.ToString("D"),
                i.OwnerId,
                InteractionStatus(i)))],
            page.Next);
    }

    /// <summary>
    /// The scan of the opportunity list (docs/specs/list-usability-2.md LV33, LV35; ADR 0015 item 8). Its default key is the
    /// expected close date in reverse (<see cref="ListKeys.DateDescending"/>) then the name, read ascending: latest first,
    /// then name A to Z, then id; <c>sort=expectedCloseDate</c> reads the same key descending, its exact reverse. A close
    /// date range is a key range of that key (its ends swapped, the dates being reversed); the narrowest filter's partition
    /// is read and the other filters checked on each row. By name: the name partition, every condition checked on each row.
    /// </summary>
    private static ListIndexScan OpportunityScan(string company, QuerySort sort, QueryRange? range, Func<StateRow, bool> keep, params (string Filter, string? Value)[] filters)
    {
        if (sort.Field != "expectedCloseDate")
        {
            return ListIndexReads.ListScan(company, sort, "expectedCloseDate", range, false, keep, filters);
        }

        var set = filters.Where(f => f.Value is not null).ToArray();
        return new ListIndexScan(set.Length > 0 ? ListKeys.Filter(company, set[0].Filter, set[0].Value!) : company, Descending: !sort.Descending)
        {
            Low = range?.To is { } to ? ListKeys.DateDescending(to) : null,
            High = range?.From is { } from ? ListKeys.RangeEnd(ListKeys.DateDescending(from)) : null,
            Keep = set.Length > 1 ? keep : null,
        };
    }

    /// <summary>
    /// Quotes newest first (or by number, customer or validity): in quote date order the narrowest filter's partition with the
    /// quote date range as a key range, in another order that column's partition; other conditions checked on each row
    /// (docs/specs/list-usability-2.md LV34-LV36).
    /// </summary>
    private static async Task<QueryPage> QuoteListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var opportunity = request.Filters.GetValueOrDefault("opportunityId");
        var customer = request.Filters.GetValueOrDefault("customerId");
        var status = request.Filters.GetValueOrDefault("status");
        var quoteDate = request.Ranges.GetValueOrDefault("quoteDate");
        var matches = ListPaging.Keep<SalesQuoteListRow>(request);
        var checks = ListKeys.SearchText(request.Search).Length > 0 || request.Ranges.ContainsKey("validUntil");
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company), request.Sort ?? new QuerySort("quoteDate", true), "quoteDate", quoteDate, checks, r => matches(QuoteRow((SalesQuoteState)r.State)),
            ("opportunity", opportunity), ("customer", customer), ("status", status));
        return (await scope.PageAsync(request, QuoteIndex, scan, cancellationToken).ConfigureAwait(false)).ToQueryPage(r => QuoteRow((SalesQuoteState)r.State));
    }

    private static SalesQuoteListRow QuoteRow(SalesQuoteState q) => new(
        q.QuoteId.ToString("D"),
        Number(q),
        q.CustomerId.ToString("D"),
        q.CustomerName,
        q.OpportunityId?.ToString("D"),
        q.QuoteDate,
        q.ValidUntil,
        q.Currency,
        q.Total,
        Status(q.Status),
        q.InvoiceNo);

    /// <summary>True when the contact's name, e-mail or company contact's name matches the search (LU10).</summary>
    private static async ValueTask<bool> SearchContactAsync(ReadScope scope, ContactState c, string? search, Dictionary<Guid, string?> names, CancellationToken cancellationToken) =>
        ListKeys.SearchMatches(search, c.Name, c.Email)
        || (c.CompanyContactId is { } company && ListKeys.SearchMatches(search, await ContactNameAsync(scope, company, names, cancellationToken).ConfigureAwait(false)));

    /// <summary>True when the opportunity's name or its contact's name matches the search (LU10).</summary>
    private static async ValueTask<bool> SearchOpportunityAsync(ReadScope scope, OpportunityState o, string? search, Dictionary<Guid, string?> names, CancellationToken cancellationToken) =>
        ListKeys.SearchMatches(search, o.Name)
        || (await ContactNameAsync(scope, o.ContactId, names, cancellationToken).ConfigureAwait(false) is { } contact && ListKeys.SearchMatches(search, contact));

    /// <summary>A contact's name, read once per page read.</summary>
    private static async Task<string?> ContactNameAsync(ReadScope scope, Guid contactId, Dictionary<Guid, string?> names, CancellationToken cancellationToken)
    {
        if (!names.TryGetValue(contactId, out var name))
        {
            name = (await StateAsync<ContactState>(scope, CrmStreams.Contact(scope.Company, contactId), cancellationToken).ConfigureAwait(false))?.State.Name;
            names[contactId] = name;
        }

        return name;
    }

    /// <summary>
    /// A page of a CRM list: the partition of the first filter given (the filters are in narrowest-first order), the
    /// other filters checked on each row (spec open question 5); the company's whole list with none.
    /// </summary>
    private static Task<ListIndexPage> PageAsync(
        ReadScope scope, QueryRequest request, string index, bool descending, CancellationToken cancellationToken, params (string Filter, string Partition)[] filters)
    {
        var company = ListKeys.Company(scope.Company);
        var given = filters
            .Select(f => (f.Partition, Value: request.Filters.GetValueOrDefault(f.Filter)))
            .Where(f => f.Value is not null)
            .Select(f => ListKeys.Filter(company, f.Partition, f.Value!))
            .ToArray();
        if (given.Length == 0)
        {
            return scope.PageAsync(request, index, company, descending, cancellationToken: cancellationToken);
        }

        Func<StateRow, bool>? keep = null;
        if (given.Length > 1)
        {
            var others = given[1..];
            keep = r => others.All(p => EntriesOf(index, r).Contains(p, StringComparer.Ordinal));
        }

        return scope.PageAsync(request, index, given[0], descending, keep, cancellationToken);
    }

    /// <summary>The partitions a listed state is in, as its index entries name them.</summary>
    private static IEnumerable<string> EntriesOf(string index, StateRow row) => (index, row.State) switch
    {
        (InteractionIndex, InteractionState i) => Entries(row.Stream, "", ("contact", i.ContactId?.ToString("D")), ("opportunity", i.OpportunityId?.ToString("D"))).Select(e => e.Partition),
        _ => [],
    };

    /// <summary>A state's list entries at <paramref name="key"/>: the company's list and one partition per filter value it has.</summary>
    private static IReadOnlyList<ListIndexEntry> Entries(StreamId stream, string key, params (string Filter, string? Value)[] filters)
    {
        var company = ListKeys.Company(stream);
        return [new(company, key), .. filters.Where(f => !string.IsNullOrEmpty(f.Value)).Select(f => new ListIndexEntry(ListKeys.Filter(company, f.Filter, f.Value!), key))];
    }

    private static string OpportunityKey(OpportunityState o, TextCollation collation) => ListKeys.Join(ListKeys.DateDescending(o.ExpectedCloseDate), ListKeys.Text(o.Name, collation));

    /// <summary>When an interaction happened, or (a task) is due at the start of its day; neither sorts oldest.</summary>
    private static string InteractionKey(InteractionState i) =>
        ListKeys.Moment(i.OccurredAt ?? (i.DueDate is { } due ? new DateTimeOffset(due.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : DateTimeOffset.MinValue));

    private static string QuoteKey(SalesQuoteState q) => ListKeys.Join(ListKeys.Date(q.QuoteDate), QuoteNumberKey(q));

    /// <summary>
    /// A quote's number in number order: the series text, the number numerically, then the revision (SQ-1, SQ-1/2, SQ-2,
    /// … SQ-10); a draft without a number before every number (review M2 of #364).
    /// </summary>
    private static string QuoteNumberKey(SalesQuoteState q) => ListKeys.Join(ListKeys.Number(q.No), q.Revision.ToString("D5", CultureInfo.InvariantCulture));

    /// <summary>The names of the contacts on a page, one read per contact.</summary>
    private static Task<Dictionary<Guid, string>> NamesAsync(ReadScope scope, IEnumerable<Guid?> contacts, CancellationToken cancellationToken) =>
        NamesAsync(scope, contacts, new Dictionary<Guid, string?>(), cancellationToken);

    /// <summary>The names of the contacts on a page, one read per contact not already in <paramref name="known"/> (which the search of the same read filled).</summary>
    private static async Task<Dictionary<Guid, string>> NamesAsync(ReadScope scope, IEnumerable<Guid?> contacts, Dictionary<Guid, string?> known, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var id in contacts.OfType<Guid>().Distinct())
        {
            if (await ContactNameAsync(scope, id, known, cancellationToken).ConfigureAwait(false) is { } name)
            {
                names[id] = name;
            }
        }

        return names;
    }

    // --- lookups ---------------------------------------------------------------------------------

    /// <summary>Contacts by name; a person shows its company contact, which the search does not match (it is another record).</summary>
    private static async Task<IReadOnlyList<LookupOption>> ContactLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        var collation = await scope.CollationAsync(cancellationToken).ConfigureAwait(false);
        var found = await scope.PersonalLookupRowsAsync(
            ContactLookupIndex,
            text,
            limit,
            r => r.State is ContactState c ? ContactOption(c) : null,
            r => ListKeys.PersonalText(((ContactState)r.State).Name, collation),
            cancellationToken).ConfigureAwait(false);
        var names = await NamesAsync(scope, found.Select(f => ((ContactState)f.Row.State).CompanyContactId), cancellationToken).ConfigureAwait(false);
        return [.. found.Select(f => ((ContactState)f.Row.State).CompanyContactId is { } k && names.TryGetValue(k, out var company) ? f.Option with { Detail = company } : f.Option)];
    }

    private static async Task<IReadOnlyList<LookupOption>> OpportunityLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        var collation = await scope.CollationAsync(cancellationToken).ConfigureAwait(false);
        return await scope.LookupAsync(
            OpportunityLookupIndex,
            text,
            limit,
            r => r.State is OpportunityState o ? OpportunityOption(o) : null,
            r => OpportunityLookupKey((OpportunityState)r.State, collation),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<LookupOption>> InteractionLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        var collation = await scope.CollationAsync(cancellationToken).ConfigureAwait(false);
        return await scope.LookupAsync(
            InteractionLookupIndex,
            text,
            limit,
            r => r.State is InteractionState i ? InteractionOption(i) : null,
            r => InteractionLookupKey((InteractionState)r.State, collation),
            cancellationToken).ConfigureAwait(false);
    }

    private static Task<IReadOnlyList<LookupOption>> QuoteLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        scope.PersonalLookupAsync(
            QuoteLookupIndex,
            text,
            limit,
            r => r.State is SalesQuoteState q ? QuoteOption(q) : null,
            r => QuoteLookupKey((SalesQuoteState)r.State),
            cancellationToken);

    private static LookupOption ContactOption(ContactState c) => new(c.ContactId.ToString("D"), c.Name, c.RegistrationNumber ?? c.Email);

    private static LookupOption OpportunityOption(OpportunityState o) => new(o.OpportunityId.ToString("D"), o.Name, o.Stage);

    private static LookupOption InteractionOption(InteractionState i) => new(i.InteractionId.ToString("D"), i.Subject, Kind(i.Kind));

    private static LookupOption QuoteOption(SalesQuoteState q) => new(q.QuoteId.ToString("D"), Number(q) ?? q.CustomerName, Number(q) is null ? Status(q.Status) : q.CustomerName);

    /// <summary>Open opportunities first (by status), then by name.</summary>
    private static string OpportunityLookupKey(OpportunityState o, TextCollation collation) => ListKeys.Join(((int)o.Status).ToString("D3", CultureInfo.InvariantCulture), ListKeys.Text(o.Name, collation));

    /// <summary>Open tasks first, then by subject.</summary>
    private static string InteractionLookupKey(InteractionState i, TextCollation collation) => ListKeys.Join(InteractionStatus(i) == Open ? "0" : "1", ListKeys.Text(i.Subject, collation));

    /// <summary>By number (drafts, without one, first), then revision.</summary>
    private static string QuoteLookupKey(SalesQuoteState q) => ListKeys.Join(ListKeys.Number(q.No), q.Revision.ToString("D5", CultureInfo.InvariantCulture));

    private static async Task<IReadOnlyList<LookupOption>> StageLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await PipelineAsync(scope, cancellationToken).ConfigureAwait(false)).Stages
                .Select(s => new LookupOption(s.Code, s.Name, string.Create(CultureInfo.InvariantCulture, $"{s.Code} · {s.Probability} %"))),
            text,
            limit);

    // --- helpers ---------------------------------------------------------------------------------

    private static async Task<(TState State, long Version)?> StateAsync<TState>(ReadScope scope, StreamId stream, CancellationToken cancellationToken)
        where TState : class =>
        await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: TState state } row
            ? (state, row.Version)
            : null;

    private static async Task<PipelineState> PipelineAsync(ReadScope scope, CancellationToken cancellationToken) =>
        (await StateAsync<PipelineState>(scope, CrmStreams.Pipeline(scope.Company), cancellationToken).ConfigureAwait(false))?.State ?? CrmDefaults.Pipeline;

    private static async Task<RecordRef?> ContactRefAsync(ReadScope scope, Guid contactId, CancellationToken cancellationToken) =>
        await StateAsync<ContactState>(scope, CrmStreams.Contact(scope.Company, contactId), cancellationToken).ConfigureAwait(false) is { } contact
            ? new RecordRef(contactId.ToString("D"), contact.State.Name)
            : new RecordRef(contactId.ToString("D"), contactId.ToString("D"));

    private static string? Number(SalesQuoteState q) => q.No is { } no ? SalesQuotes.DisplayNo(no, q.Revision) : null;

    private static string Status(QuoteStatus status) => QuoteHandlers.Status(status);

    private static string Status(OpportunityStatus status) => status.ToString().ToLowerInvariant();

    private static string Kind(ContactKind kind) => kind.ToString().ToLowerInvariant();

    private static string Kind(InteractionKind kind) => kind.ToString().ToLowerInvariant();

    private static string InteractionStatus(InteractionState i) => i.Kind == InteractionKind.Task && i.CompletedAt is null ? Open : Done;

    private static string? Iso(DateTimeOffset? at) => at?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };
}
