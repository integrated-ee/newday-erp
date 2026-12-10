using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Crm;

/// <summary>
/// Handlers and projection of sales quotes (spec R27–R36), and the CRM module's hooks on
/// <c>sales.post-invoice</c> for an invoice made from a quote (R37–R43, open question 1). A quote is
/// calculated exactly like a sales invoice (line amount rounded half away from zero to the currency's
/// precision, tax per line by the finance tax engine with the quote date as the tax point) and never posts.
/// </summary>
internal static class QuoteHandlers
{
    private const int UnitDecimals = 6;

    /// <summary>Quantities and unit prices stay below this, as on an invoice.</summary>
    private const decimal MaxMagnitude = 1_000_000_000_000m;

    public static Decision Create(CreateSalesQuote c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (c.QuoteId == Guid.Empty)
        {
            errors.Add(new TypedError(CrmErrors.QuoteIdRequired, "The new quote needs an id.", "quoteId", "id-required"));
        }

        var customer = CrmRules.Customer(c.CustomerId, reads);
        if (customer is null)
        {
            errors.Add(CrmRules.CustomerNotFound(c.CustomerId, "customerId"));
        }

        var content = Content(
            new QuoteInput(c.QuoteDate, c.ValidUntil, c.Lines, c.Currency, Id(c.ContactId), Id(c.OpportunityId), c.CustomerId, customer),
            checkContact: true,
            checkOpportunity: true,
            reads,
            errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = CrmStreams.Quote(reads.Context.Company, c.QuoteId);
        if (reads.Get<SalesQuoteState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                CrmErrors.QuoteExists,
                $"Quote {c.QuoteId:D} already exists.",
                "quoteId",
                "quote-unique",
                new SuggestedCommand(CrmRules.Name<UpdateSalesQuote>(), "Change the existing quote instead.")));
        }

        var (lines, currency) = content!.Value;
        return Decision.Emit(stream, new SalesQuoteCreated(
            c.QuoteId,
            customer!.CustomerId,
            customer.Name,
            c.QuoteDate,
            c.ValidUntil,
            currency.Code,
            CrmRules.Text(c.Reference),
            Id(c.ContactId),
            Id(c.OpportunityId),
            lines,
            lines.Sum(l => l.Amount),
            lines.Sum(l => l.TaxAmount),
            lines.Sum(l => l.Amount + l.TaxAmount)));
    }

    public static Decision Update(UpdateSalesQuote c, IReadContext reads)
    {
        if (Find(c.QuoteId, reads) is not { } found)
        {
            return Decision.Refuse(NotFoundOrNoCompany(c.QuoteId, reads));
        }

        var (stream, state) = found;
        if (state.Status != QuoteStatus.Draft)
        {
            return Decision.Refuse(NotDraft(state));
        }

        var errors = new List<TypedError>();
        var customerName = state.CustomerName;

        // The customer the quote is to after the update defaults its lines (spec vat-from-item T24, T36, T38) and
        // decides their sales accounts (R28a).
        CustomerState? customer;
        if (c.CustomerId is { } customerId && customerId != state.CustomerId)
        {
            customer = CrmRules.Customer(customerId, reads);
            if (customer is not null)
            {
                customerName = customer.Name;
            }
            else
            {
                errors.Add(CrmRules.CustomerNotFound(customerId, "customerId"));
            }
        }
        else
        {
            customer = CrmRules.Customer(state.CustomerId, reads);
        }

        var contact = c.ContactId is { } k ? Id(k) : state.ContactId;
        var opportunity = c.OpportunityId is { } o ? Id(o) : state.OpportunityId;
        var input = new QuoteInput(
            c.QuoteDate ?? state.QuoteDate,
            c.ValidUntil ?? state.ValidUntil,
            c.Lines ?? SourceLines(state.Lines),
            c.Currency ?? state.Currency,
            contact,
            opportunity,
            c.CustomerId ?? state.CustomerId,
            customer);
        var content = Content(input, checkContact: contact != state.ContactId, checkOpportunity: opportunity != state.OpportunityId, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var (lines, currency) = content!.Value;
        var updated = new SalesQuoteUpdated(
            state.QuoteId,
            c.CustomerId ?? state.CustomerId,
            customerName,
            input.QuoteDate,
            input.ValidUntil,
            currency.Code,
            c.Reference is null ? state.Reference : CrmRules.Text(c.Reference),
            contact,
            opportunity,
            lines,
            lines.Sum(l => l.Amount),
            lines.Sum(l => l.TaxAmount),
            lines.Sum(l => l.Amount + l.TaxAmount));
        var current = new SalesQuoteUpdated(
            state.QuoteId, state.CustomerId, state.CustomerName, state.QuoteDate, state.ValidUntil, state.Currency, state.Reference,
            state.ContactId, state.OpportunityId, state.Lines, state.Net, state.Tax, state.Total);
        return SameContent(updated, current) ? Decision.None : Decision.Emit(stream, updated);
    }

    public static Decision Issue(IssueSalesQuote c, IReadContext reads)
    {
        if (Find(c.QuoteId, reads) is not { } found)
        {
            return Decision.Refuse(NotFoundOrNoCompany(c.QuoteId, reads));
        }

        var (stream, state) = found;
        if (state.Status != QuoteStatus.Draft)
        {
            return Decision.Refuse(NotDraft(state));
        }

        // Issue checks again what the invoice will (spec R28b, R28c, open questions 14, 15): the setup may have changed
        // since the draft, and a quote that could never be invoiced is not sent. The lines are the ones the invoice
        // from it gets (SourceLines). A refusal draws no number.
        var errors = new List<TypedError>();
        var content = Content(
            new QuoteInput(
                state.QuoteDate,
                state.ValidUntil,
                SourceLines(state.Lines),
                state.Currency,
                state.ContactId,
                state.OpportunityId,
                state.CustomerId,
                CrmRules.Customer(state.CustomerId, reads)),
            checkContact: false,
            checkOpportunity: false,
            reads,
            errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The recalculated lines are what the invoice will carry; when they differ from the draft the customer would be
        // sent other categories or totals than the invoice will have, so issue refuses until an update recalculates
        // them (spec R28g, open question 16). The category counts even on a zero line: the quote prints it.
        var current = content!.Value.Lines;
        if (current.Length != state.Lines.Count || current.Zip(state.Lines).Any(p => !SameCalculation(p.First, p.Second)))
        {
            return Decision.Refuse(new TypedError(
                CrmErrors.QuoteLinesOutdated,
                "The setup changed since the draft, so its lines would be calculated differently on the invoice.",
                "lines",
                "lines-current",
                new SuggestedCommand(CrmRules.Name<UpdateSalesQuote>(), "Change the quote to recalculate its lines, check the totals, then issue it.")));
        }

        if (current.All(l => l.Amount == 0m))
        {
            return Decision.Refuse(new TypedError(
                CrmErrors.QuoteNothingToInvoice,
                "Every line of the quote amounts to zero, so it could never be invoiced.",
                "lines",
                "amount-not-zero",
                new SuggestedCommand(CrmRules.Name<UpdateSalesQuote>(), "Give the lines their prices, then issue the quote.")));
        }

        // The number is drawn at the first issue and kept by every revision (spec R32, R36, open question 5).
        return state.No is { } no
            ? Decision.Emit(stream, new SalesQuoteIssued(state.QuoteId, no, state.Revision))
            : Decision.WithNumber(
                reads.SeriesFor(new NumberSeriesRequest(
                    reads.Context.Company,
                    CrmNumberSeries.QuoteKind,
                    CrmNumberSeries.Quote,
                    CrmRules.Name<IssueSalesQuote>(),
                    state.QuoteDate,
                    null,
                    SalesStreams.Party(state.CustomerId),
                    null,
                    state.Currency)),
                drawn => Decision.Emit(stream, new SalesQuoteIssued(state.QuoteId, drawn.Value, state.Revision)));
    }

    public static Decision Accept(AcceptSalesQuote c, IReadContext reads)
    {
        if (Sent(c.QuoteId, reads, out var stream, out var state) is { } refused)
        {
            return refused;
        }

        if (c.AcceptedOn < state.QuoteDate)
        {
            return Decision.Refuse(new TypedError(
                CrmErrors.QuoteAcceptedBeforeQuoteDate,
                FormattableString.Invariant($"The quote is dated {state.QuoteDate:yyyy-MM-dd}; it cannot be accepted before that."),
                "acceptedOn",
                "accepted-on-or-after-quote-date"));
        }

        if (c.AcceptedOn > state.ValidUntil)
        {
            return Decision.Refuse(new TypedError(
                CrmErrors.QuoteValidityPassed,
                FormattableString.Invariant($"The quote was valid until {state.ValidUntil:yyyy-MM-dd}."),
                "acceptedOn",
                "accepted-within-validity",
                new SuggestedCommand(CrmRules.Name<ReviseSalesQuote>(), "Revise the quote with a new validity and issue it again.")));
        }

        return Decision.Emit(stream, new SalesQuoteAccepted(state.QuoteId, c.AcceptedOn));
    }

    public static Decision Decline(DeclineSalesQuote c, IReadContext reads) =>
        Sent(c.QuoteId, reads, out var stream, out var state) is { } refused
            ? refused
            : Decision.Emit(stream, new SalesQuoteDeclined(state.QuoteId, c.DeclinedOn, CrmRules.Text(c.Reason)));

    public static Decision Expire(ExpireSalesQuote c, IReadContext reads)
    {
        if (Sent(c.QuoteId, reads, out var stream, out var state) is { } refused)
        {
            return refused;
        }

        return c.AsOf <= state.ValidUntil
            ? Decision.Refuse(new TypedError(
                CrmErrors.QuoteStillValid,
                FormattableString.Invariant($"The quote is valid until {state.ValidUntil:yyyy-MM-dd}; it expires after that day."),
                "asOf",
                "expire-after-validity"))
            : Decision.Emit(stream, new SalesQuoteExpired(state.QuoteId, c.AsOf));
    }

    public static Decision Revise(ReviseSalesQuote c, IReadContext reads)
    {
        if (Find(c.QuoteId, reads) is not { } found)
        {
            return Decision.Refuse(NotFoundOrNoCompany(c.QuoteId, reads));
        }

        var (stream, state) = found;
        return state.Status is QuoteStatus.Sent or QuoteStatus.Declined or QuoteStatus.Expired
            ? Decision.Emit(stream, new SalesQuoteRevised(state.QuoteId, state.Revision + 1))
            : Decision.Refuse(new TypedError(
                CrmErrors.QuoteNotRevisable,
                $"Quote {Shown(state)} is {Status(state.Status)}; only a sent, declined or expired quote is revised.",
                "quoteId",
                "revise-sent-declined-or-expired"));
    }

    public static SalesQuoteState? Apply(SalesQuoteState? state, Event e) => e switch
    {
        SalesQuoteCreated q => new SalesQuoteState(
            q.QuoteId, QuoteStatus.Draft, null, 1, q.CustomerId, q.CustomerName, q.QuoteDate, q.ValidUntil, q.Currency, q.Reference,
            q.ContactId, q.OpportunityId, q.Lines, q.Net, q.Tax, q.Total, null, null, null),
        SalesQuoteUpdated u when state is not null => state with
        {
            CustomerId = u.CustomerId,
            CustomerName = u.CustomerName,
            QuoteDate = u.QuoteDate,
            ValidUntil = u.ValidUntil,
            Currency = u.Currency,
            Reference = u.Reference,
            ContactId = u.ContactId,
            OpportunityId = u.OpportunityId,
            Lines = u.Lines,
            Net = u.Net,
            Tax = u.Tax,
            Total = u.Total,
        },
        SalesQuoteIssued i when state is not null => state with { Status = QuoteStatus.Sent, No = i.No, Revision = i.Revision },
        SalesQuoteAccepted a when state is not null => state with { Status = QuoteStatus.Accepted, AnsweredOn = a.AcceptedOn },
        SalesQuoteDeclined d when state is not null => state with { Status = QuoteStatus.Declined, AnsweredOn = d.DeclinedOn, DeclineReason = d.Reason },
        SalesQuoteExpired when state is not null => state with { Status = QuoteStatus.Expired },
        SalesQuoteRevised r when state is not null => state with { Status = QuoteStatus.Draft, Revision = r.Revision, AnsweredOn = null, DeclineReason = null },
        SalesQuoteInvoiced v when state is not null => state with { InvoiceNo = v.InvoiceNo },
        _ => state,
    };

    /// <summary>
    /// A quote's lines as the sales lines they were made from: what an invoice from it posts (spec R37). A line whose
    /// category was defaulted is given without one, so the invoice defaults it again and records the source (spec
    /// vat-from-item T25); a category the quote was given stays.
    /// </summary>
    internal static SalesLine[] SourceLines(IReadOnlyList<QuotedLine> lines) =>
        [.. lines.Select(l => new SalesLine(l.Description, l.Quantity, l.UnitPrice, l.ProductGroup, l.TaxDefault is null ? l.TaxCategory : null, l.Dimensions))];

    /// <summary>The status as the read surface and messages show it: <c>draft</c>, <c>sent</c>, …</summary>
    internal static string Status(QuoteStatus status) => status.ToString().ToLowerInvariant();

    /// <summary>
    /// Fills an invoice made from a quote (spec R37, R40): its lines, currency and reference from the quote where
    /// the caller left them empty. A value entered beats a default, so given lines win over the quote's. The
    /// supply date is not filled (open question 13): the invoice's tax point is its own.
    /// </summary>
    internal sealed class InvoiceDefaulter : ICommandDefaulter<PostSalesInvoice>
    {
        public PostSalesInvoice Default(PostSalesInvoice command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            if (command.QuoteId is not { } quoteId || Find(quoteId, reads) is not { } found)
            {
                return command;
            }

            var quote = found.State;
            return command with
            {
                Lines = command.Lines is { Count: > 0 } ? command.Lines : SourceLines(quote.Lines),
                Currency = string.IsNullOrWhiteSpace(command.Currency) ? quote.Currency : command.Currency,
                Reference = string.IsNullOrWhiteSpace(command.Reference) ? quote.Reference : command.Reference,
            };
        }
    }

    /// <summary>Refuses an invoice the quote does not allow (spec R39): not accepted, already invoiced, another customer or currency.</summary>
    internal sealed class InvoiceValidator : ICommandValidator<PostSalesInvoice>
    {
        public IEnumerable<TypedError> Validate(PostSalesInvoice command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            if (command.QuoteId is not { } quoteId || !CrmRules.CompanyExists(reads))
            {
                return [];
            }

            if (Find(quoteId, reads) is not { } found)
            {
                return [new TypedError(CrmErrors.QuoteNotFound, $"Quote {quoteId:D} does not exist.", "quoteId", "quote-exists")];
            }

            var quote = found.State;
            if (quote.InvoiceNo is { } invoiced)
            {
                return [new TypedError(CrmErrors.QuoteAlreadyInvoiced, $"Quote {Shown(quote)} is already invoiced by {invoiced}.", "quoteId", "invoice-once")];
            }

            if (quote.Status != QuoteStatus.Accepted)
            {
                return
                [
                    new TypedError(
                        CrmErrors.QuoteNotAccepted,
                        $"Quote {Shown(quote)} is {Status(quote.Status)}; only an accepted quote is invoiced.",
                        "quoteId",
                        "quote-accepted",
                        new SuggestedCommand(CrmRules.Name<AcceptSalesQuote>(), "Record the customer's acceptance first.")),
                ];
            }

            var errors = new List<TypedError>();
            if (command.CustomerId != quote.CustomerId)
            {
                errors.Add(new TypedError(
                    CrmErrors.QuoteCustomerMismatch,
                    $"Quote {Shown(quote)} is to {quote.CustomerName}, not to customer {command.CustomerId:D}.",
                    "customerId",
                    "quote-customer"));
            }

            var baseCurrency = reads.Use<CompanyState, string?>(FinanceStreams.Company(reads.Context.Company), s => s?.BaseCurrency);
            var currency = string.IsNullOrWhiteSpace(command.Currency) ? baseCurrency : command.Currency;
            if (!string.Equals(currency, quote.Currency, StringComparison.Ordinal))
            {
                errors.Add(new TypedError(
                    CrmErrors.QuoteCurrencyMismatch,
                    $"Quote {Shown(quote)} is in {quote.Currency}, not {currency}.",
                    "currency",
                    "quote-currency"));
            }

            return errors;
        }
    }

    /// <summary>Links the quote to the invoice in the same commit (spec R37): <c>sales.quote-invoiced</c> in the quote's stream.</summary>
    internal sealed class InvoiceContributor : IContributor<PostSalesInvoice>
    {
        public Contribution Contribute(PostSalesInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            if (command.QuoteId is not { } quoteId || decision.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().FirstOrDefault() is not { } posted)
            {
                return Contribution.None;
            }

            var stream = CrmStreams.Quote(reads.Context.Company, quoteId);
            return new Contribution([new EmittedEvent(stream, new SalesQuoteInvoiced(quoteId, posted.No))], [], []);
        }
    }

    /// <summary>
    /// The quote's lines and currency, checked and calculated; null with <paramref name="errors"/> when something is wrong.
    /// Every line passes the checks of an invoice line (<see cref="SalesLineChecks"/>: sales account, tax category, tax,
    /// dimensions; spec R28a, R28d) with the invoice's codes on the same fields, so a quote never holds a line its invoice
    /// would refuse. Unlike the invoice, a line's setup is checked even when another line or field of the quote is wrong,
    /// so every line error comes at once (R28a); a line whose own fields are wrong is not looked up.
    /// </summary>
    private static (QuotedLine[] Lines, Currency Currency)? Content(QuoteInput input, bool checkContact, bool checkOpportunity, IReadContext reads, List<TypedError> errors)
    {
        var company = reads.Context.Company;
        var wellFormed = new List<int>();
        if (input.Lines is null || input.Lines.Count == 0)
        {
            errors.Add(new TypedError(CrmErrors.QuoteNoLines, "The quote has no lines.", "lines", "lines-required"));
        }
        else
        {
            for (var i = 0; i < input.Lines.Count; i++)
            {
                var before = errors.Count;
                CheckLine(input.Lines[i], i, errors);
                if (errors.Count == before)
                {
                    wellFormed.Add(i);
                }
            }
        }

        if (input.ValidUntil < input.QuoteDate)
        {
            errors.Add(new TypedError(
                CrmErrors.QuoteValidUntilBeforeQuoteDate,
                FormattableString.Invariant($"The quote cannot be valid until {input.ValidUntil:yyyy-MM-dd}, before its date {input.QuoteDate:yyyy-MM-dd}."),
                "validUntil",
                "valid-until-on-or-after-quote-date"));
        }

        var (currency, currencyError) = CrmRules.Currency(company, input.Currency, "currency", reads);
        if (currencyError is not null)
        {
            errors.Add(currencyError);
        }

        if (checkContact && input.ContactId is { } contact && CrmRules.Contact(contact, reads) is null)
        {
            errors.Add(CrmRules.ContactNotFound(contact, "contactId"));
        }

        if (checkOpportunity && input.OpportunityId is { } opportunity && CrmRules.Opportunity(opportunity, reads) is null)
        {
            errors.Add(CrmRules.OpportunityNotFound(opportunity, "opportunityId"));
        }

        // Setup lookups need the currency and the customer (its posting group and tax view); without them they would
        // only add noise. Without the customer there is no tax view (refused by the caller in practice, never guessed).
        if (currencyError is not null)
        {
            return null;
        }

        if (input.Customer is not { } customer)
        {
            if (!errors.Exists(e => e.Code == SalesErrors.CustomerNotFound))
            {
                errors.Add(CrmRules.CustomerNotFound(input.CustomerId, "customerId"));
            }

            return null;
        }

        // The quote date is the tax point (spec R27, R54): the rates valid on it, as an invoice of that date gets.
        var facts = new TaxPointFacts(input.QuoteDate);
        var lines = new List<QuotedLine>();
        foreach (var i in wellFormed)
        {
            var line = input.Lines![i];
            var check = SalesLineChecks.Check(company, customer, line, i, currency, facts, reads);
            errors.AddRange(check.Errors);
            if (check.Succeeded)
            {
                var calculation = check.Calculation!;
                var dimensions = line.Dimensions is { Count: > 0 } values ? values : null;
                lines.Add(new QuotedLine(
                    i + 1,
                    line.Description,
                    line.Quantity,
                    line.UnitPrice,
                    check.Amount,
                    line.ProductGroup,
                    calculation.Category,
                    calculation.Rate,
                    calculation.ChargedAmount,
                    dimensions is null ? null : [.. dimensions],
                    check.Category.Default));
            }
        }

        return errors.Count > 0 ? null : ([.. lines], currency);
    }

    private static void CheckLine(SalesLine? line, int index, List<TypedError> errors)
    {
        var at = string.Create(CultureInfo.InvariantCulture, $"lines[{index}]");
        if (line is null)
        {
            errors.Add(new TypedError(CrmErrors.QuoteLineRequired, "A line is missing.", at, "line-required"));
            return;
        }

        if (string.IsNullOrWhiteSpace(line.Description))
        {
            errors.Add(new TypedError(CrmErrors.QuoteDescriptionRequired, "Every line needs a description.", at + ".description", "description-required"));
        }

        // A quote is an offer, not an accounting document: nothing justifies keeping a person's name with a document key
        // (spec invoice-line-person-names decision 9, M6).
        if (line.PersonText is not null)
        {
            errors.Add(new TypedError(CrmErrors.QuotePersonTextNotAllowed, "A quote line cannot carry a person's name text.", at + ".personText", "quote-no-person-text"));
        }

        if (line.Quantity <= 0m || line.Quantity >= MaxMagnitude || decimal.Round(line.Quantity, UnitDecimals) != line.Quantity)
        {
            errors.Add(new TypedError(
                CrmErrors.QuoteQuantityInvalid,
                FormattableString.Invariant($"The quantity must be greater than 0 and below {MaxMagnitude} with at most {UnitDecimals} decimals; got {line.Quantity}."),
                at + ".quantity",
                "quantity-positive"));
        }

        if (line.UnitPrice < 0m || line.UnitPrice >= MaxMagnitude || decimal.Round(line.UnitPrice, UnitDecimals) != line.UnitPrice)
        {
            errors.Add(new TypedError(
                CrmErrors.QuoteUnitPriceInvalid,
                FormattableString.Invariant($"The unit price must be 0 or more and below {MaxMagnitude} with at most {UnitDecimals} decimals; got {line.UnitPrice}."),
                at + ".unitPrice",
                "unit-price-not-negative"));
        }

        // A quote ships nothing: the shipment of a line is named on the invoice (docs/specs/orders.md S2), never on a
        // quote, whose lines share the invoice's line record.
        if (line.ShipmentNo is not null || line.ShipmentLineNo is not null)
        {
            errors.Add(new TypedError(
                SalesErrors.ShipmentMatchingUnavailable,
                "A quote line cannot name a shipment; name it on the invoice.",
                at + ".shipmentNo",
                "shipment-matching-available"));
        }
    }

    /// <summary>The quote of the context's company and its stream, or null (also when the company does not exist).</summary>
    private static (StreamId Stream, SalesQuoteState State)? Find(Guid quoteId, IReadContext reads)
    {
        if (quoteId == Guid.Empty || !CrmRules.CompanyExists(reads))
        {
            return null;
        }

        var stream = CrmStreams.Quote(reads.Context.Company, quoteId);
        return reads.Get<SalesQuoteState>(stream) is { } state ? (stream, state) : null;
    }

    private static TypedError NotFoundOrNoCompany(Guid quoteId, IReadContext reads) =>
        CrmRules.CompanyExists(reads)
            ? new TypedError(CrmErrors.QuoteNotFound, $"Quote {quoteId:D} does not exist.", "quoteId", "quote-exists")
            : CrmRules.CompanyNotFound();

    /// <summary>Null when the quote is sent (its stream and state are set); otherwise the refusal.</summary>
    private static Decision? Sent(Guid quoteId, IReadContext reads, out StreamId stream, out SalesQuoteState state)
    {
        stream = default;
        state = null!;
        if (Find(quoteId, reads) is not { } found)
        {
            return Decision.Refuse(NotFoundOrNoCompany(quoteId, reads));
        }

        (stream, state) = found;
        return state.Status == QuoteStatus.Sent
            ? null
            : Decision.Refuse(new TypedError(
                CrmErrors.QuoteNotSent,
                $"Quote {Shown(state)} is {Status(state.Status)}; only a sent quote is accepted, declined or expired.",
                "quoteId",
                "quote-sent"));
    }

    private static TypedError NotDraft(SalesQuoteState state) => new(
        CrmErrors.QuoteNotDraft,
        $"Quote {Shown(state)} is {Status(state.Status)}; only a draft is changed or issued.",
        "quoteId",
        "quote-draft",
        state.Status is QuoteStatus.Sent or QuoteStatus.Declined or QuoteStatus.Expired
            ? new SuggestedCommand(CrmRules.Name<ReviseSalesQuote>(), "Revise the quote to change it.")
            : null);

    /// <summary>How a quote is named in messages: its display number, or its id while a first draft.</summary>
    private static string Shown(SalesQuoteState state) => state.No is { } no ? SalesQuotes.DisplayNo(no, state.Revision) : state.QuoteId.ToString("D");

    private static Guid? Id(Guid? id) => id is { } value && value != Guid.Empty ? value : null;

    /// <summary>True when a recalculated line has the stored line's amount, tax category, rate and tax (spec R28g).</summary>
    private static bool SameCalculation(QuotedLine recalculated, QuotedLine stored) =>
        recalculated.Amount == stored.Amount
        && string.Equals(recalculated.TaxCategory, stored.TaxCategory, StringComparison.Ordinal)
        && recalculated.TaxRate == stored.TaxRate
        && recalculated.TaxAmount == stored.TaxAmount;

    private static bool SameContent(SalesQuoteUpdated a, SalesQuoteUpdated b) =>
        a with { Lines = b.Lines } == b
        && a.Lines.Count == b.Lines.Count
        && a.Lines.Zip(b.Lines).All(p => p.First with { Dimensions = p.Second.Dimensions } == p.Second && CrmRules.Same(p.First.Dimensions, p.Second.Dimensions));

    /// <summary>What a quote's content is calculated from.</summary>
    private sealed record QuoteInput(DateOnly QuoteDate, DateOnly ValidUntil, IReadOnlyList<SalesLine>? Lines, string? Currency, Guid? ContactId, Guid? OpportunityId, Guid CustomerId, CustomerState? Customer);
}
