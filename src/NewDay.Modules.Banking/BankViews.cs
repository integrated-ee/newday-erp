namespace NewDay.Modules.Banking;

/// <summary>
/// The bank module's views (spec docs/specs/bank-web.md BW82): the grids of bank accounts, entries, proposals, statements
/// and payment files and the statement upload page, all in the navigation section <c>banking</c> after the inbox; and the
/// form that posts an entry to accounts, with the journal lines as its live preview. They name only fields of the
/// generated contracts; each grid's filter bar shows the option filters and ranges the spec stars.
/// </summary>
internal static class BankViews
{
    private const string Section = """{ "id": "banking", "title": { "en": "Banking and inbox", "et": "Pank ja sisendkaust" }, "order": 60 }""";

    internal const string Accounts = """
        {
          "id": "bank-account.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Pangakontod", "en": "Bank accounts" },
          "query": "bank-account.list",
          "section":
        """ + Section + """
        ,
          "navOrder": 20,
          "columns": [
            { "field": "code" },
            { "field": "name" },
            { "field": "iban" },
            { "field": "currency" },
            { "field": "statementDate" },
            { "field": "statementBalance" },
            { "field": "ledgerBalance" },
            { "field": "difference" },
            { "field": "unclearedEntries" },
            { "field": "blocked" }
          ],
          "filters": [
            { "field": "blocked" }
          ]
        }
        """;

    internal const string Entries = """
        {
          "id": "bank-entry.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Pangakanded", "en": "Bank entries" },
          "query": "bank-entry.list",
          "section":
        """ + Section + """
        ,
          "navOrder": 30,
          "columns": [
            { "field": "bookingDate" },
            { "field": "bankAccount" },
            { "field": "amount" },
            { "field": "currency" },
            { "field": "counterpartyName" },
            { "field": "reference" },
            { "field": "remittanceText" },
            { "field": "status" },
            { "field": "clearedBy" }
          ],
          "filters": [
            { "field": "status" },
            { "field": "bookingDate" },
            { "field": "amount" }
          ]
        }
        """;

    internal const string Proposals = """
        {
          "id": "bank-entry.proposals",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Sobitamise ettepanekud", "en": "Match proposals" },
          "query": "bank-proposal.list",
          "section":
        """ + Section + """
        ,
          "navOrder": 40,
          "columns": [
            { "field": "bookingDate" },
            { "field": "bankAccount" },
            { "field": "amount" },
            { "field": "currency" },
            { "field": "counterpartyName" },
            { "field": "rule" },
            { "field": "kind" },
            { "field": "partyName" },
            { "field": "paymentNo" },
            { "field": "applications" }
          ],
          "filters": [
            { "field": "rule" },
            { "field": "bookingDate" }
          ]
        }
        """;

    internal const string Statements = """
        {
          "id": "bank-statement.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Pangaväljavõtted", "en": "Bank statements" },
          "query": "bank-statement.list",
          "section":
        """ + Section + """
        ,
          "navOrder": 50,
          "columns": [
            { "field": "bankAccount" },
            { "field": "statementId" },
            { "field": "fromDate" },
            { "field": "toDate" },
            { "field": "currency" },
            { "field": "openingBalance" },
            { "field": "closingBalance" },
            { "field": "lineCount" },
            { "field": "unclearedEntries" },
            { "field": "status" }
          ],
          "filters": [
            { "field": "status" },
            { "field": "toDate" }
          ]
        }
        """;

    internal const string Upload = """
        {
          "id": "bank.statement-upload",
          "version": 1,
          "kind": "page",
          "title": { "et": "Laadi üles pangaväljavõte", "en": "Upload bank statement" },
          "page": "bank-statement-upload",
          "section":
        """ + Section + """
        ,
          "navOrder": 60,
          "keywords": {
            "en": ["bank statement", "camt.053", "upload", "import"],
            "et": ["pangaväljavõte", "camt.053", "üleslaadimine", "import"]
          }
        }
        """;

    internal const string PaymentFiles = """
        {
          "id": "payment-file.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Maksefailid", "en": "Payment files" },
          "query": "payment-file.list",
          "section":
        """ + Section + """
        ,
          "navOrder": 70,
          "columns": [
            { "field": "messageId" },
            { "field": "bankAccount" },
            { "field": "executionDate" },
            { "field": "currency" },
            { "field": "transactionCount" },
            { "field": "controlSum" },
            { "field": "status" },
            { "field": "version" }
          ],
          "filters": [
            { "field": "status" },
            { "field": "executionDate" }
          ]
        }
        """;

    /// <summary>Post a bank entry to G/L accounts (BW2–BW19); the live simulation shows the journal lines.</summary>
    internal const string PostToAccount = """
        {
          "id": "bank-entry.post-to-account",
          "version": 1,
          "kind": "form",
          "title": { "et": "Kirjenda pangakanne kontole", "en": "Post bank entry to account" },
          "command": "bank-entry.post-to-account",
          "preview": "journal-lines",
          "sections": [
            {
              "id": "header",
              "columns": 2,
              "fields": [
                { "field": "entryId" },
                { "field": "currency" },
                { "field": "customerId" },
                { "field": "vendorId" },
                { "field": "vendorDocumentNo" }
              ]
            },
            { "id": "lines", "title": { "et": "Read", "en": "Lines" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>
    /// Propose the match of an open bank entry (docs/specs/ui-polish.md U39e, #267). It posts nothing, so no preview; the
    /// *Applies to* picker offers only the proposed party's open items.
    /// </summary>
    internal const string Propose = """
        {
          "id": "bank-entry.propose",
          "version": 1,
          "kind": "form",
          "title": { "et": "Tee sobitamise ettepanek", "en": "Propose match" },
          "command": "bank-entry.propose",
          "fieldHints": {
            "applications[].documentNo": { "lookupFilter": { "partyId": "$partyId" } }
          },
          "sections": [
            {
              "id": "header",
              "columns": 2,
              "fields": [
                { "field": "entryId" },
                { "field": "kind" },
                { "field": "partyId" },
                { "field": "paymentNo" },
                { "field": "source" },
                { "field": "externalRef" }
              ]
            },
            { "id": "applications", "title": { "et": "Seotud dokumendid", "en": "Applies to" }, "columns": 1, "fields": [{ "field": "applications" }] }
          ]
        }
        """;

    /// <summary>Every view, in navigation order, then the forms.</summary>
    internal static IReadOnlyList<string> All { get; } = [Accounts, Entries, Proposals, Statements, Upload, PaymentFiles, PostToAccount, Propose];
}
