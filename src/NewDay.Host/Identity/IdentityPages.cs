using System.Text;
using System.Text.Encodings.Web;

namespace NewDay.Host.Identity;

/// <summary>The token service's small HTML pages: sign-in, agent consent, and the outcomes of an upstream sign-in. Plain HTML, no script.</summary>
internal static class IdentityPages
{
    private const string Style =
        "body{font-family:system-ui,sans-serif;max-width:32rem;margin:4rem auto;padding:0 1rem;color:#1f2328}"
        + "h1{font-size:1.25rem}button{display:block;width:100%;margin:.5rem 0;padding:.6rem;font-size:1rem;cursor:pointer}"
        + "li{margin:.25rem 0}.note{color:#59636e;font-size:.875rem}";

    public static string SignIn(string antiforgeryToken, string returnUrl, IReadOnlyList<PersonRecord> users, string? microsoft = null)
    {
        var html = new StringBuilder();
        Open(html, "Sign in (development)");
        html.Append("<h1>Sign in to New Day (development)</h1>");
        Microsoft(html, microsoft);
        html.Append("<p class=\"note\">Development sign-in: pick a seeded user. There is no password; this page does not exist outside development.</p>")
            .Append("<form method=\"post\" action=\"").Append(Encode(IdentityPaths.SignIn)).Append("\">");
        Hidden(html, "__RequestVerificationToken", antiforgeryToken);
        Hidden(html, "returnUrl", returnUrl);
        foreach (var user in users)
        {
            html.Append("<button type=\"submit\" name=\"user\" value=\"").Append(Encode(user.Subject)).Append("\">")
                .Append(Encode(user.DisplayName)).Append(" (").Append(Encode(user.Subject)).Append(")</button>");
        }

        html.Append("</form>");
        return Close(html);
    }

    /// <summary>Sign-in with a dev user's password (dev environment in Azure). Lists no users.</summary>
    public static string PasswordSignIn(string antiforgeryToken, string returnUrl, string? microsoft = null)
    {
        var html = new StringBuilder();
        Open(html, "Sign in (dev environment)");
        html.Append("<h1>Sign in to New Day (dev environment)</h1>");
        Microsoft(html, microsoft);
        html.Append("<p class=\"note\">Seeded dev users only. The passwords are in the dev environment's Key Vault.</p>");

        html.Append("<form method=\"post\" action=\"").Append(Encode(IdentityPaths.SignIn)).Append("\">");
        Hidden(html, "__RequestVerificationToken", antiforgeryToken);
        Hidden(html, "returnUrl", returnUrl);
        html.Append("<p><label>User<br><input type=\"text\" name=\"user\" autocomplete=\"username\" required></label></p>")
            .Append("<p><label>Password<br><input type=\"password\" name=\"password\" autocomplete=\"current-password\" required></label></p>")
            .Append("<button type=\"submit\">Sign in</button></form>");
        return Close(html);
    }

    /// <summary>The sign-in page when Entra ID is the only way in (production): one link, no users, no passwords.</summary>
    /// <param name="microsoft">Where "Sign in with Microsoft" goes.</param>
    public static string MicrosoftOnly(string microsoft)
    {
        var html = new StringBuilder();
        Open(html, "Sign in");
        html.Append("<h1>Sign in to New Day</h1>");
        Microsoft(html, microsoft);
        html.Append("<p class=\"note\">Use your work or school account. You need an invitation from your organisation's administrator.</p>");
        return Close(html);
    }

    /// <summary>A refused upstream sign-in or invite link: names the code, says what to do, and holds no session.</summary>
    /// <param name="code">The error code, e.g. <c>identity.not-invited</c>.</param>
    /// <param name="email">The email the provider reported, shown for <c>identity.not-invited</c>; otherwise null.</param>
    public static string Refused(string code, string? email = null)
    {
        var html = new StringBuilder();
        Open(html, "Sign-in refused");
        html.Append("<h1>You cannot sign in</h1><p role=\"alert\">").Append(Encode(RefusalText(code, email))).Append("</p>")
            .Append("<p class=\"note\">Code: <code>").Append(Encode(code)).Append("</code></p>")
            .Append("<p><a href=\"").Append(Encode(IdentityPaths.SignIn)).Append("\">Back to sign-in</a></p>");
        return Close(html);
    }

    /// <summary>An invite link was accepted: the person is a member of the tenant now and signed in.</summary>
    /// <param name="tenant">The tenant's name.</param>
    public static string Joined(string tenant)
    {
        var html = new StringBuilder();
        Open(html, "Invitation accepted");
        html.Append("<h1>Welcome to ").Append(Encode(tenant)).Append("</h1>")
            .Append("<p>You accepted the invitation and are signed in. Open New Day to start.</p>");
        return Close(html);
    }

    private static string RefusalText(string code, string? email) => code switch
    {
        IdentityErrors.NotInvited => $"There is no invitation for {(string.IsNullOrEmpty(email) ? "this account" : email)}. Ask an administrator to invite you.",
        IdentityErrors.UnknownTenant => "Accounts of your organisation's directory cannot sign in here. Ask an administrator.",
        IdentityErrors.ProviderRefused => "Microsoft refused the sign-in (for example, the account is disabled). Contact your organisation's IT.",
        IdentityErrors.SignInFailed => "The sign-in could not be verified. Start it again from the sign-in page.",
        IdentityErrors.InvitationExpired => "The invitation has expired. Ask an administrator for a new one.",
        IdentityErrors.InvitationNotPending => "The invitation was used or cancelled already. Ask an administrator for a new one.",
        IdentityErrors.InvitationMismatch => "The invitation is for another account, or the invite link is not valid.",
        IdentityErrors.InvitationNotFound => "The invitation does not exist. Ask an administrator for a new one.",
        IdentityErrors.IdentityLinked => "This account belongs to another person here. Ask an administrator.",
        Kernel.AccessErrorCodes.NoMembership => "Your account no longer has access here. Ask an administrator to invite you again.",
        _ => "The sign-in was refused.",
    };

    private static void Microsoft(StringBuilder html, string? href)
    {
        if (href is not null)
        {
            html.Append("<p><a class=\"microsoft\" href=\"").Append(Encode(href)).Append("\">Sign in with Microsoft</a></p>");
        }
    }

    /// <summary>The one answer to every failed password sign-in, whatever the reason (no user enumeration).</summary>
    public static string SignInFailed()
    {
        var html = new StringBuilder();
        Open(html, "Sign-in failed");
        html.Append("<h1>Sign-in failed</h1><p role=\"alert\">Wrong user or password.</p>")
            .Append("<p class=\"note\">Go back and try again.</p>");
        return Close(html);
    }

    public static string Consent(string client, string person, string tenant, IReadOnlyList<string> scopes, IEnumerable<(string Name, string Value)> fields)
    {
        var html = new StringBuilder();
        Open(html, "Allow access");
        html.Append("<h1>Allow ").Append(Encode(client)).Append(" to act for you?</h1>")
            .Append("<p>").Append(Encode(client)).Append(" will act as an agent for ").Append(Encode(person))
            .Append(" in ").Append(Encode(tenant)).Append(". Everything it does is recorded as the agent, acting for you. It may:</p><ul>");
        foreach (var scope in scopes)
        {
            html.Append("<li>").Append(Encode(scope)).Append("</li>");
        }

        if (scopes.Count == 0)
        {
            html.Append("<li>sign in only (no commands)</li>");
        }

        html.Append("</ul><form method=\"post\" action=\"").Append(Encode(IdentityPaths.Authorize)).Append("\">");
        foreach (var (name, value) in fields)
        {
            Hidden(html, name, value);
        }

        html.Append("<button type=\"submit\" name=\"decision\" value=\"accept\">Allow</button>")
            .Append("<button type=\"submit\" name=\"decision\" value=\"deny\">Deny</button></form>");
        return Close(html);
    }

    /// <summary>The question shown when an end-session request does not name the session (no id_token_hint).</summary>
    public static string ConfirmSignOut(IEnumerable<(string Name, string Value)> fields)
    {
        var html = new StringBuilder();
        Open(html, "Sign out");
        html.Append("<h1>Sign out of New Day?</h1>")
            .Append("<form method=\"post\" action=\"").Append(Encode(IdentityPaths.EndSession)).Append("\">");
        foreach (var (name, value) in fields)
        {
            Hidden(html, name, value);
        }

        html.Append("<button type=\"submit\" name=\"decision\" value=\"signout\">Sign out</button>")
            .Append("<button type=\"submit\" name=\"decision\" value=\"stay\">Stay signed in</button></form>");
        return Close(html);
    }

    /// <summary>After "Stay signed in" on the sign-out question.</summary>
    public static string StillSignedIn()
    {
        var html = new StringBuilder();
        Open(html, "Signed in");
        html.Append("<h1>You are still signed in</h1><p class=\"note\">You can close this page.</p>");
        return Close(html);
    }

    private static void Open(StringBuilder html, string title) =>
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\">")
            .Append("<title>").Append(Encode(title)).Append(" · New Day</title><style>").Append(Style).Append("</style></head><body>");

    private static string Close(StringBuilder html) => html.Append("</body></html>").ToString();

    private static void Hidden(StringBuilder html, string name, string value) =>
        html.Append("<input type=\"hidden\" name=\"").Append(Encode(name)).Append("\" value=\"").Append(Encode(value)).Append("\">");

    private static string Encode(string value) => HtmlEncoder.Default.Encode(value);
}
