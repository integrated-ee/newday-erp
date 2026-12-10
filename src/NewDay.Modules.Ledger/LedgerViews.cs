namespace NewDay.Modules.Ledger;

/// <summary>
/// The ledger module's views (docs/specs/general-journal-ui.md GJU30, GJU60), served by <c>GET /views</c>: data the web
/// app checks against the generated contracts (<c>validateView</c>) before it uses them.
/// </summary>
internal static class LedgerViews
{
    /// <summary>
    /// The designed general journal form on <c>journal.post</c> (GJU30): today's posting date, the simulate preview, and
    /// the line's signed amount entered as Debit and Credit (<c>debitCredit</c>), with a running difference under the grid.
    /// </summary>
    internal const string GeneralJournal = """
        {
          "id": "journal.general",
          "version": 1,
          "kind": "form",
          "title": { "en": "New general journal", "et": "Uus pearaamatu kanne" },
          "command": "journal.post",
          "preview": "journal-lines",
          "defaults": { "postingDate": "$today" },
          "keywords": { "en": ["general journal", "manual entry"], "et": ["žurnaal", "pearaamatu kanne", "käsitsi kanne"] },
          "fieldHints": { "lines[].amount": { "debitCredit": true } },
          "sections": [
            { "id": "header", "columns": 3, "fields": [{ "field": "postingDate" }, { "field": "reverseOn" }, { "field": "description", "wide": true }] },
            { "id": "lines", "title": { "en": "Journal lines", "et": "Kanderead" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>
    /// The list of posted general journals (GJU60): main navigation in the Finance section at navOrder 20 (spec
    /// reports-and-navigation-ui RN60), every user; New opens the designed form.
    /// </summary>
    internal const string JournalList = """
        {
          "id": "journal.list",
          "version": 1,
          "kind": "grid",
          "title": { "en": "General journals", "et": "Pearaamatu kanded" },
          "query": "journal.list",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 20,
          "create": { "view": "journal.general" },
          "keywords": { "en": ["general journal", "manual journal"], "et": ["žurnaal", "pearaamat"] },
          "columns": [
            { "field": "number" },
            { "field": "postingDate" },
            { "field": "description" },
            { "field": "total" },
            { "field": "status" },
            { "field": "reverseOn" },
            { "field": "reversedOn" }
          ],
          "filters": [{ "field": "status" }, { "field": "postingDate" }]
        }
        """;

    /// <summary>
    /// The designed form that creates a recurring journal template (docs/specs/recurring-journal-ui.md §4.1, RJ40): code,
    /// description and the reversal flag, and the lines with Debit and Credit (<c>debitCredit</c>) as the general journal.
    /// </summary>
    internal const string RecurringJournal = """
        {
          "id": "journal.recurring",
          "version": 1,
          "kind": "form",
          "title": { "en": "New recurring journal", "et": "Uus korduv kanne" },
          "command": "journal.create-recurring",
          "keywords": { "en": ["recurring journal", "standard journal"], "et": ["korduv kanne", "püsikanne"] },
          "fieldHints": { "lines[].amount": { "debitCredit": true } },
          "sections": [
            { "id": "header", "columns": 3, "fields": [{ "field": "code" }, { "field": "description", "wide": true }, { "field": "reverseNextDay" }] },
            { "id": "lines", "title": { "en": "Journal lines", "et": "Kanderead" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>
    /// The designed form that changes a template (§4.2, RJ40): the create form's sections; the record's Edit prefills it
    /// with the template as it is (RJ48).
    /// </summary>
    internal const string UpdateRecurringJournal = """
        {
          "id": "journal.update-recurring",
          "version": 1,
          "kind": "form",
          "title": { "en": "Change recurring journal", "et": "Muuda korduvat kannet" },
          "command": "journal.update-recurring",
          "fieldHints": { "lines[].amount": { "debitCredit": true } },
          "sections": [
            { "id": "header", "columns": 3, "fields": [{ "field": "code" }, { "field": "description", "wide": true }, { "field": "reverseNextDay" }] },
            { "id": "lines", "title": { "en": "Journal lines", "et": "Kanderead" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>
    /// The designed form that posts a template now (§4.3, RJ40, RJ60): the code and today's posting date, with the
    /// simulated journal shown before anything posts.
    /// </summary>
    internal const string PostRecurringJournal = """
        {
          "id": "journal.post-recurring",
          "version": 1,
          "kind": "form",
          "title": { "en": "Post recurring journal", "et": "Kirjenda korduv kanne" },
          "command": "journal.post-recurring",
          "preview": "journal-lines",
          "defaults": { "postingDate": "$today" },
          "sections": [
            { "id": "header", "columns": 2, "fields": [{ "field": "code" }, { "field": "postingDate" }] }
          ]
        }
        """;

    /// <summary>
    /// The list of recurring journal templates (§6, RJ70): Finance at navOrder 25, right after General journals; every
    /// user reads it; New opens the create form.
    /// </summary>
    internal const string RecurringJournalList = """
        {
          "id": "journal.recurring-list",
          "version": 1,
          "kind": "grid",
          "title": { "en": "Recurring journals", "et": "Korduvad kanded" },
          "query": "journal.recurring-list",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 25,
          "create": { "view": "journal.recurring" },
          "keywords": { "en": ["recurring journal", "standard journal"], "et": ["korduv kanne", "püsikanne"] },
          "columns": [
            { "field": "code" },
            { "field": "description" },
            { "field": "total" },
            { "field": "reverseNextDay" }
          ]
        }
        """;
}
