using NewDay.Server;
using Testcontainers.PostgreSql;

// The end-to-end host: the shipped server (ServerApp, the same as `aspire run` starts) on a fresh
// PostgreSQL 17 in Docker, in the Testing environment, so the dev tenant, its users, the demo company
// and its demo data are seeded on start. Playwright starts it (web/playwright.real.config.ts) and stops
// it when the tests end; Testcontainers removes the database container with it. Nothing is shared with
// a developer's local database.
//
//   dotnet run --project tools/NewDay.E2EHost -- --urls http://localhost:5181 --web-origin http://localhost:5174
//
// --urls        where the server listens (default http://localhost:5181)
// --web-origin  the web app's origin; its /signin-callback is registered for the web client (default http://localhost:5174)

var urls = Option(args, "--urls") ?? "http://localhost:5181";
var webOrigin = (Option(args, "--web-origin") ?? "http://localhost:5174").TrimEnd('/');

await using var postgres = new PostgreSqlBuilder("postgres:17").Build();
Console.WriteLine("E2E host: starting PostgreSQL 17 in Docker…");
await postgres.StartAsync();

var app = ServerApp.Build(
[
    "--environment=Testing",
    $"--urls={urls}",
    $"--ConnectionStrings:newday={postgres.GetConnectionString()}",
    $"--Identity:WebRedirectUris:0={webOrigin}/signin-callback",

    // No network in the end-to-end run: the fixed local rates, recorded as "fixed" (currencies spec X57).
    "--ExchangeRates:UseFixed=true",
]);
Console.WriteLine($"E2E host: server on {urls}, web app on {webOrigin}");
await app.RunAsync();

static string? Option(string[] args, string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
