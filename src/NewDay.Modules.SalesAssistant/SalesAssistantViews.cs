namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// The sales assistant's views (docs/specs/sales-assistant.md SA83, SA85), served by <c>GET /views</c>: the app page
/// "Follow-ups" in the CRM section and the generated settings form.
/// </summary>
internal static class SalesAssistantViews
{
    /// <summary>The app page <c>follow-ups</c> (<c>/crm/follow-ups</c>) in the CRM section (SA83).</summary>
    internal const string FollowUps = """
        {
          "id": "follow-up.list",
          "version": 1,
          "kind": "page",
          "title": { "en": "Follow-ups", "et": "Järelkontaktid" },
          "page": "follow-ups",
          "section": { "id": "crm", "title": { "en": "CRM", "et": "Kliendisuhted" }, "order": 50 },
          "navOrder": 5,
          "keywords": {
            "en": ["follow-ups", "who to call", "sales assistant", "today"],
            "et": ["järelkontaktid", "kellele helistada", "müügiabi", "täna"]
          }
        }
        """;

    /// <summary>The settings form: the generated form of <c>follow-up.set-settings</c> (SA85).</summary>
    internal const string Settings = """
        {
          "id": "follow-up.settings",
          "version": 1,
          "kind": "form",
          "title": { "en": "Sales assistant settings", "et": "Müügiabi seaded" },
          "command": "follow-up.set-settings",
          "keywords": {
            "en": ["sales assistant", "follow-up settings"],
            "et": ["müügiabi", "järelkontaktide seaded"]
          }
        }
        """;

    /// <summary>Every view, in the order the module registers them.</summary>
    internal static IReadOnlyList<string> All { get; } = [FollowUps, Settings];
}
