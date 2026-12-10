// Local development topology. Run with `aspire run` or `dotnet run --project src/NewDay.AppHost`.
// Everything runs in Docker on the developer's machine; nothing here needs an Azure account.
var builder = DistributedApplication.CreateBuilder(args);

// PostgreSQL 17, as in production. The password is generated once and kept in this project's user secrets.
var postgres = builder.AddPostgres("postgres")
    .WithImageTag("17")
    .WithDataVolume("newday-postgres-data");
var database = postgres.AddDatabase("newday");

// Gotenberg renders HTML to PDF/A (invoices, credit memos). Templates are data: no JavaScript, and Chromium may
// only load the files of the request (/tmp), so a template can never make the renderer call anything else.
var gotenberg = builder.AddContainer("gotenberg", "gotenberg/gotenberg", "8")
    .WithArgs("gotenberg", "--chromium-disable-javascript=true", "--chromium-allow-list=^file:///tmp/.*")
    .WithHttpEndpoint(targetPort: 3000, name: "http");

// Mailpit (MIT) catches every email the server sends: SMTP on 1025 without TLS, its web UI on 8025. Nothing leaves
// the machine. Production points Email:Smtp at a real server with STARTTLS (the default).
var mailpit = builder.AddContainer("mailpit", "axllent/mailpit", "v1")
    .WithEndpoint(targetPort: 1025, name: "smtp", scheme: "tcp")
    .WithHttpEndpoint(targetPort: 8025, name: "http");
var smtp = mailpit.GetEndpoint("smtp");

var server = builder.AddProject<Projects.NewDay_Server>("server")
    .WithReference(database)
    .WaitFor(database)
    .WithEnvironment("Gotenberg__Url", gotenberg.GetEndpoint("http"))
    .WithEnvironment("Email__Smtp__Host", smtp.Property(EndpointProperty.Host))
    .WithEnvironment("Email__Smtp__Port", smtp.Property(EndpointProperty.Port))
    .WithEnvironment("Email__Smtp__Security", "None")
    .WithEnvironment("Email__From", "invoices@newday.test")

    // Local first: e-invoices go through the local stand-in of the e-invoice operator (no network, no credentials).
    .WithEnvironment("EInvoicing__UseLocalOperator", "true")
    .WithHttpHealthCheck("/health");

// The web app (web/, Vite dev server; Aspire runs npm install first). Its /api calls are proxied to the
// server, and it signs in with the server's token service (Slice 1 runs end to end on the real server).
// Set Web:UseMock to true to serve the web app's own mock API with dev sign-in instead; the mock is for
// local runs only and a published build refuses it. Port 5173 is fixed because the token service
// registers http://localhost:5173/signin-callback as the web client's redirect.
var useMockApi = builder.ExecutionContext.IsRunMode
    && string.Equals(builder.Configuration["Web:UseMock"], "true", StringComparison.OrdinalIgnoreCase);
builder.AddViteApp("web", "../../web")
    .WithEndpoint("http", endpoint => endpoint.Port = 5173)
    .WithReference(server)
    .WaitFor(server)
    .WithEnvironment("NEWDAY_MOCK", useMockApi ? "1" : "0");

await builder.Build().RunAsync().ConfigureAwait(false);
