using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Platform;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NewDay.Host.Identity;

/// <summary>
/// At startup, before the server accepts requests: creates the <c>identity</c> schema when it is
/// missing and, in development, seeds the dev tenant, its users, roles and OAuth clients. Runs under a
/// PostgreSQL advisory lock so several instances starting together do not race.
/// </summary>
internal sealed partial class IdentityStartup(
    IServiceScopeFactory scopes,
    IdentityRuntime runtime,
    ISecretStore secrets,
    TimeProvider time,
    ScopeCatalog catalog,
    TenancyGuard guard,
    IHostEnvironment environment,
    IHostApplicationLifetime lifetime,
    ILogger<IdentityStartup> logger) : IHostedService, IDisposable
{
    // Any constant shared by every instance of the server; "nd-id" in ASCII.
    internal const long SchemaLock = 0x6E642D6964;

    private readonly CancellationTokenSource _stopping = new();
    private Task _retry = Task.CompletedTask;

    /// <summary>
    /// Prepares the store before the server takes requests. When the database cannot be reached the
    /// server still starts (readiness reports the database as unhealthy) and keeps retrying in the
    /// background, so sign-in works as soon as the database is back.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!runtime.HasDatabase)
        {
            LogNoDatabase(logger);
            return;
        }

        try
        {
            await PrepareAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (IsUnreachable(e) && !cancellationToken.IsCancellationRequested)
        {
            LogUnreachable(logger, e);
            _retry = RetryAsync(_stopping.Token);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        await _retry.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _stopping.Dispose();

    /// <summary>True for connection failures; false for errors the server reported (a wrong schema is not fixed by waiting).</summary>
    private static bool IsUnreachable(Exception e) =>
        e is not Npgsql.PostgresException && (e is Npgsql.NpgsqlException or TimeoutException || (e.InnerException is { } inner && IsUnreachable(inner)));

    private async Task RetryAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), time, stopping).ConfigureAwait(false);
                await PrepareAsync(stopping).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (IsUnreachable(e))
            {
                LogUnreachable(logger, e);
            }
            catch (OneTenantPerDatabaseException e)
            {
                // The database came back holding more than one tenant (#449): the host must not run, as at startup.
                LogFailed(logger, e);
                lifetime.StopApplication();
                return;
            }
            catch (Exception e)
            {
                LogFailed(logger, e);
                return;
            }
        }
    }

    private async Task PrepareAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({SchemaLock})", cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!await EnsureSchemaAsync(db, runtime.CreateSchema, cancellationToken).ConfigureAwait(false))
                    {
                        LogNoSchema(logger);
                    }
                    else
                    {
                        // The first-party clients (web app, MCP) are part of the product in every environment, so a
                        // production host that signs in only through Entra ID has them too.
                        await RegisterClientsAsync(db, scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
                        // One tenant per kernel database outside Development and Testing (#449): refuse to start, before
                        // the dev seed (counting the dev tenant it would add) and again after it.
                        if (runtime.SeedDevTenant)
                        {
                            await guard.CheckAtStartupAsync(db, DevTenantRecord, cancellationToken).ConfigureAwait(false);
                            await SeedDevTenantAsync(db, scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
                        }

                        await guard.CheckAtStartupAsync(db, null, cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({SchemaLock})", CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Creates the tables of the model when the schema does not exist yet. Slice 1 has no schema
    /// migrations for identity: a changed model needs a migration tool before it ships (ADR 0003).
    /// With <c>Database:MigrateOnStartup</c> off the tables must exist (NewDayDatabase.MigrateAsync).
    /// </summary>
    /// <returns>False when the tables are missing and may not be created here.</returns>
    internal static async Task<bool> EnsureSchemaAsync(IdentityDbContext db, bool create, CancellationToken cancellationToken)
    {
        var exists = await db.Database
            .SqlQuery<bool>($"SELECT to_regclass('identity.tenants') IS NOT NULL AS \"Value\"")
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        if (exists)
        {
            return true;
        }

        if (!create)
        {
            return false;
        }

        await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The dev tenant's row as the seed adds it (a new instance each time: EF tracks what it adds).</summary>
    private static TenantRecord DevTenantRecord => new() { Id = DevTenant.TenantId, Slug = DevTenant.Slug, Name = "Dev tenant" };

    private async Task SeedDevTenantAsync(IdentityDbContext db, IServiceProvider services, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var tenant = DevTenant.TenantId;

        await AddMissingAsync(db.Tenants, t => t.Id == tenant, DevTenantRecord, cancellationToken).ConfigureAwait(false);

        // Permission sets, roles and the dev users' memberships go through identity commands, as the system actor
        // "seed" (#196): records with history and audit, projected into the tables in the commit transaction.
        if (services.GetRequiredService<IKernel>() is NewDay.Kernel.Postgres.PostgresKernel)
        {
            await SeedIdentityRecordsAsync(db, services, today, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // A substitute kernel (a test's spy or in-memory kernel) does not project identity records into these
            // tables, so the dev users are written straight into them, as before #196.
            await SeedTablesDirectlyAsync(db, today, cancellationToken).ConfigureAwait(false);
        }

        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        await AddMissingAsync(db.AgentPrincipals, a => a.Id == DevTenant.McpAgentId,
            new AgentPrincipalRecord
            {
                Id = DevTenant.McpAgentId,
                TenantId = tenant,
                ClientId = DevTenant.McpClientId,
                OwnerPersonId = DevTenant.AccountantPersonId,
                DisplayName = "MCP client for Dev Accountant",
                Commands = [.. SeededAgentCommands],
                Active = true,
            },
            cancellationToken).ConfigureAwait(false);

        // The demo data generator's agent (docs/specs/demo-data.md 1.5): only where the host is a development host, never
        // in Staging (even with Seed:DemoData) or Production. Read first, so a restart adds nothing.
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            await UpsertApplicationAsync(applications, DemoDataClient(), cancellationToken).ConfigureAwait(false);
            await AddMissingAsync(db.Clients, c => c.ClientId == DevTenant.DemoDataClientId,
                new ClientRecord { ClientId = DevTenant.DemoDataClientId, Kind = ClientKind.Agent, DisplayName = DevTenant.DemoDataClientId },
                cancellationToken).ConfigureAwait(false);
            await AddMissingAsync(db.AgentPrincipals, a => a.Id == DevTenant.DemoDataAgentId,
                new AgentPrincipalRecord
                {
                    Id = DevTenant.DemoDataAgentId,
                    TenantId = tenant,
                    ClientId = DevTenant.DemoDataClientId,
                    OwnerPersonId = DevTenant.AccountantPersonId,
                    DisplayName = DevTenant.DemoDataClientId,
                    Commands = [.. SeededDemoDataAgentCommands],
                    Active = true,
                },
                cancellationToken).ConfigureAwait(false);
        }

        // The old seed gave the agent everything ([*]); no admin chose that, so it becomes the current seed. A list an
        // admin changed is kept (spec internal-commands IC21).
        if (await db.AgentPrincipals.SingleAsync(a => a.Id == DevTenant.McpAgentId, cancellationToken).ConfigureAwait(false) is
            { Commands: [CommandPattern.All] } oldSeed)
        {
            oldSeed.Commands = [.. SeededAgentCommands];
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        // The demo data agent's ceiling follows the seed as the actor table grows: a list that is an earlier seed (or [*])
        // becomes the current one; a list an admin changed is kept, as for the MCP agent.
        if ((environment.IsDevelopment() || environment.IsEnvironment("Testing"))
            && await db.AgentPrincipals.SingleOrDefaultAsync(a => a.Id == DevTenant.DemoDataAgentId, cancellationToken).ConfigureAwait(false) is { } demoAgent
            && IsEarlierDemoDataSeed(demoAgent.Commands))
        {
            demoAgent.Commands = [.. SeededDemoDataAgentCommands];
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (await secrets.GetSecretAsync(DevTenant.ServiceClientSecretName, cancellationToken).ConfigureAwait(false) is { Length: > 0 } secret)
        {
            await UpsertApplicationAsync(applications, Service(secret), cancellationToken).ConfigureAwait(false);
            await AddMissingAsync(db.Clients, c => c.ClientId == DevTenant.ServiceClientId,
                new ClientRecord
                {
                    ClientId = DevTenant.ServiceClientId,
                    Kind = ClientKind.Service,
                    DisplayName = "Dev integration",
                    TenantId = tenant,
                    PrincipalId = DevTenant.ServicePrincipalId,
                },
                cancellationToken).ConfigureAwait(false);
            await db.Clients.Where(c => c.ClientId == DevTenant.ServiceClientId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Active, true), cancellationToken).ConfigureAwait(false);
            await AssignAsync(db, DevTenant.ServicePrincipalId, "Accountant", [DevTenant.DemoCompanyId], today, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // No secret configured: the client must not keep working with an old one.
            if (await applications.FindByClientIdAsync(DevTenant.ServiceClientId, cancellationToken).ConfigureAwait(false) is { } stale)
            {
                await applications.DeleteAsync(stale, cancellationToken).ConfigureAwait(false);
            }

            await db.Clients.Where(c => c.ClientId == DevTenant.ServiceClientId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Active, false), cancellationToken).ConfigureAwait(false);
            LogNoServiceSecret(logger, DevTenant.ServiceClientId, DevTenant.ServiceClientSecretName);
        }

        LogSeeded(logger, DevTenant.Slug);
    }

    /// <summary>The seeded permission sets: name and patterns (Bookkeeping as on main since the purchases, CRM and payments streams, plus the services commands of spec J62, month-end's journal.* and revaluation.*, contract.*, email.send, reporting.read, the bank and e-invoicing commands of spec internal-commands IC10, the bank imports of spec inbox-hand-on IN105, the approval commands of spec policy-engine decision 13, the exact pattern cost.adjust of spec costing, #481, and the exact pattern documents.preview of spec mcp-parity M1, #632).</summary>
    internal static readonly (string Name, string[] Commands)[] SeededPermissionSets =
    [
        ("Everything", [CommandPattern.All]),
        ("Bookkeeping",
        [
            "customer.*", "sales.*", "vendor.*", "purchase.*", "contact.*", "crm.*", "payment.*", "settlement.*", "journal.*", "revaluation.*",

            // Spec services J62: the services commands one by one; calendar.* and project.set-posting-setup stay setup.admin.
            "resource.create", "resource.update", "resource.set-price",
            "project.create", "project.update", "project.complete-milestone",
            "project.invoice-time-and-expenses", "project.invoice-billing-plan", "project.post-wip",
            "project-entry.record-time", "project-entry.record-expense", "project-entry.approve", "project-entry.reject", "project-entry.reverse",

            // Spec contracts C38: recurring contracts and their billing.
            "contract.*",

            // Spec email E46: a person of the books sends documents by email.
            "email.send",

            // Spec reporting R80, R86: reading reports.
            "reporting.read",

            // Spec internal-commands IC10 (#288): every bank command is payment.post; e-invoicing one by one, because
            // e-invoice.* would also cover e-invoice.set-up (setup.admin) and the internal e-invoice.record-* commands.
            // Spec inbox-hand-on IN105: the pending bank imports a person confirms or rejects (payment.post too).
            "bank-statement.*", "bank-entry.*", "payment-file.*",
            "bank-import.confirm", "bank-import.reject",
            "e-invoice.send", "e-invoice.assign-vendor", "e-invoice.propose-purchase-invoice",
            "e-invoice.discard-inbound", "e-invoice.reopen-inbound", "e-invoice.accept-duplicate",

            // Spec policy-engine decision 13: every person role approves and rejects what waits for a person (approval.decide).
            "approval.approve", "approval.reject", "notice.dismiss",

            // Spec sales-assistant "Changes to other specs": the scope crm.manage (sales accounts, the follow-up list
            // for every salesperson), and the follow-up feedback commands crm.write gained (crm.* does not cover them).
            "sales-account.*", "follow-up.record", "follow-up.manage-all",
            "follow-up.complete", "follow-up.snooze", "follow-up.dismiss", "follow-up.reopen", "follow-up.preview",

            // Spec mcp-parity decision 6, M1 (Villem, 9 Dec 2026, option a): the accountant previews documents as before the
            // preview route was declared with this operation; the exact pattern only, so documents.* is not granted with it.
            "documents.preview",

            // Spec costing (#481): the accountant runs the cost adjustment that clears the cost.pending close blocker;
            // the exact pattern only, so a later cost.* command is not granted with it. period.close stays setup.admin.
            "cost.adjust",
        ]),
    ];

    /// <summary>
    /// The dev MCP agent's allow-list (spec internal-commands IC20): the Bookkeeping patterns without <c>payment-file.*</c>,
    /// since agents never handle payment files in the dev tenant.
    /// </summary>
    internal static readonly string[] SeededAgentCommands =
        [.. SeededPermissionSets.Single(s => s.Name == "Bookkeeping").Commands.Where(p => p != "payment-file.*")];

    /// <summary>The demo data agent's ceiling of D1 (#406, #506): the list before decision 23 added the order commands.</summary>
    private static readonly string[] D1DemoDataAgentCommands =
    [
        "customer.create", "vendor.create", "vendor.request-bank-account-change", "contact.create", "contact.link-party", "crm.*",
        "sales.create-quote", "sales.issue-quote", "sales.accept-quote", "sales.decline-quote", "sales.expire-quote",
        "project.create", "project.update", "project.complete-milestone", "project.invoice-time-and-expenses",
        "project.invoice-billing-plan", "project.post-wip", "project-entry.record-time", "project-entry.record-expense",
        "contract.create", "contract.run-billing", "purchase.post-invoice", "bank-statement.import",
        "payment.record-received", "payment.record-made", "bank-entry.post-to-account", "settlement.write-off",
        "revaluation.post",
    ];

    /// <summary>
    /// The demo data agent's ceiling (docs/specs/demo-data.md 1.4, 1.5): exactly the bookkeeping agent's commands of the
    /// actor table, and <c>crm.*</c>; no person-only or setup command. Since D2 (#583, decision 23, approved by Villem on 7 Dec
    /// 2026) also the seven order commands of the routine order flow; item, location, stock-document and production commands
    /// stay off it.
    /// </summary>
    internal static readonly string[] SeededDemoDataAgentCommands =
    [
        .. D1DemoDataAgentCommands,
        "purchase.create-order", "purchase.issue-order", "purchase.post-receipt", "sales.create-order", "sales.release-order",
        "sales.post-shipment", "sales.post-invoice",
    ];

    /// <summary>
    /// The demo data agent's earlier seeded ceilings, oldest first. When <see cref="SeededDemoDataAgentCommands"/> changes,
    /// its previous value is added here, so a development database seeded before is brought up to date at start-up.
    /// </summary>
    internal static readonly string[][] EarlierDemoDataAgentSeeds = [[CommandPattern.All], D1DemoDataAgentCommands];

    /// <summary>True when the stored ceiling is an earlier seed (as a set), not the current one and not an admin's list.</summary>
    /// <param name="commands">The stored ceiling.</param>
    internal static bool IsEarlierDemoDataSeed(IReadOnlyCollection<string> commands)
    {
        var stored = new HashSet<string>(commands, StringComparer.Ordinal);
        return !stored.SetEquals(SeededDemoDataAgentCommands) && EarlierDemoDataAgentSeeds.Any(stored.SetEquals);
    }

    private static readonly (string Name, string[] PermissionSets)[] SeededRoles = [("Admin", ["Everything"]), ("Accountant", ["Bookkeeping"])];

    /// <summary>
    /// Brings the dev tenant's identity records to the seed: each permission set gains the seeded patterns it lacks (in
    /// the seed's order, after its own; none is removed, spec I49; a table row the record does not have yet is adopted), missing roles are defined, and a dev user without a
    /// membership record is invited and accepts at once with the dev identity and the fixed person id. Reads first,
    /// so a restart issues no command at all (spec I33); an admin's later changes to roles and members are kept.
    /// </summary>
    private static async Task SeedIdentityRecordsAsync(IdentityDbContext db, IServiceProvider services, DateOnly today, CancellationToken cancellationToken)
    {
        var kernel = services.GetRequiredService<IKernel>();
        var state = kernel as IStateStore ?? throw new InvalidOperationException("The kernel cannot read records, so the dev seed cannot run.");
        var tenant = new TenantId(DevTenant.TenantId);
        var context = new CommandContext(tenant, new CompanyId(Guid.Empty), new Actor("seed", ActorKind.System));

        async Task<T?> ReadAsync<T>(StreamId record)
            where T : class =>
            (await state.GetStateAsync(tenant, record, cancellationToken).ConfigureAwait(false))?.State as T;

        async Task RunAsync(params Command[] commands)
        {
            var result = await kernel.ExecuteAsync(context, new CommandPlan(commands[0].CommandId, commands), cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"The dev seed's {string.Join(", ", commands.Select(c => c.GetType().Name))} was refused: {string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Field}: {e.Message}"))}");
            }
        }

        foreach (var (name, commands) in SeededPermissionSets)
        {
            // The base is what the token service enforces now: the table's row (a Slice 1 database, or rows written
            // before identity commands existed, are adopted into the record), else the record.
            var current = await ReadAsync<PermissionSetState>(IdentityStreams.PermissionSet(name)).ConfigureAwait(false);
            var row = await db.PermissionSets.AsNoTracking()
                .SingleOrDefaultAsync(p => p.TenantId == DevTenant.TenantId && p.Name == name, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<string> existing = row?.Commands ?? current?.Commands ?? [];
            string[] merged = [.. existing, .. commands.Except(existing, StringComparer.Ordinal)];
            if (current is null || !current.Commands.SequenceEqual(merged, StringComparer.Ordinal))
            {
                await RunAsync(new DefinePermissionSet(Guid.CreateVersion7(), name, merged)).ConfigureAwait(false);
            }
        }

        foreach (var (name, sets) in SeededRoles)
        {
            if (await ReadAsync<RoleState>(IdentityStreams.Role(name)).ConfigureAwait(false) is null)
            {
                await RunAsync(new DefineRole(Guid.CreateVersion7(), name, sets)).ConfigureAwait(false);
            }
        }

        (Guid Person, string User, string Name, RoleGrant Role)[] users =
        [
            (DevTenant.AdminPersonId, DevTenant.Admin, "Dev Admin", new RoleGrant("Admin")),
            (DevTenant.AccountantPersonId, DevTenant.Accountant, "Dev Accountant", new RoleGrant("Accountant", [DevTenant.DemoCompanyId])),
        ];
        foreach (var (person, user, name, role) in users)
        {
            if (await ReadAsync<MembershipState>(IdentityStreams.Membership(person)).ConfigureAwait(false) is not null)
            {
                continue;
            }

            var invitation = Guid.CreateVersion7();
            await RunAsync(
                new InvitePerson(Guid.CreateVersion7(), invitation, user, today.AddDays(7), [role], name),
                new AcceptInvitation(Guid.CreateVersion7(), invitation, person, DevTenant.DevIssuer, user, user, EmailVerified: true, today, name)).ConfigureAwait(false);
        }
    }

    private async Task RegisterClientsAsync(IdentityDbContext db, IServiceProvider services, CancellationToken cancellationToken)
    {
        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        await UpsertApplicationAsync(applications, Web(), cancellationToken).ConfigureAwait(false);
        await AddMissingAsync(db.Clients, c => c.ClientId == DevTenant.WebClientId,
            new ClientRecord { ClientId = DevTenant.WebClientId, Kind = ClientKind.Web, DisplayName = "New Day web app" }, cancellationToken).ConfigureAwait(false);

        await UpsertApplicationAsync(applications, Mcp(), cancellationToken).ConfigureAwait(false);
        await AddMissingAsync(db.Clients, c => c.ClientId == DevTenant.McpClientId,
            new ClientRecord { ClientId = DevTenant.McpClientId, Kind = ClientKind.Agent, DisplayName = "MCP client" }, cancellationToken).ConfigureAwait(false);
    }

    private OpenIddictApplicationDescriptor Web()
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = DevTenant.WebClientId,
            ClientType = ClientTypes.Public,
            ApplicationType = ApplicationTypes.Web,
            ConsentType = ConsentTypes.Implicit,
            DisplayName = "New Day web app",
            Requirements = { Requirements.Features.ProofKeyForCodeExchange },
        };
        AddCodeFlowPermissions(descriptor);
        descriptor.Permissions.UnionWith([Permissions.Endpoints.EndSession, Permissions.Endpoints.Revocation]);
        foreach (var uri in runtime.WebRedirectUris.Distinct(StringComparer.Ordinal))
        {
            var redirect = new Uri(uri, UriKind.Absolute);
            descriptor.RedirectUris.Add(redirect);

            // Sign-out comes back to the web app's site root (#235, spec form-usability F1, F4); nothing else is
            // allowed, so the end-session endpoint is no open redirect (F5).
            descriptor.PostLogoutRedirectUris.Add(new Uri(redirect, "/"));
        }

        return descriptor;
    }

    private OpenIddictApplicationDescriptor Mcp()
    {
        // Native: loopback redirect URIs without a port match any port (RFC 8252), as MCP clients pick one.
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = DevTenant.McpClientId,
            ClientType = ClientTypes.Public,
            ApplicationType = ApplicationTypes.Native,
            ConsentType = ConsentTypes.Explicit,
            DisplayName = "MCP client",
            Requirements = { Requirements.Features.ProofKeyForCodeExchange },
        };
        AddCodeFlowPermissions(descriptor);
        foreach (var uri in runtime.McpRedirectUris.Distinct(StringComparer.Ordinal))
        {
            descriptor.RedirectUris.Add(new Uri(uri, UriKind.Absolute));
        }

        return descriptor;
    }

    private OpenIddictApplicationDescriptor DemoDataClient()
    {
        // As the MCP client: native, loopback redirect URIs of any port (RFC 8252), consent on first sign-in.
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = DevTenant.DemoDataClientId,
            ClientType = ClientTypes.Public,
            ApplicationType = ApplicationTypes.Native,
            ConsentType = ConsentTypes.Explicit,
            DisplayName = DevTenant.DemoDataClientId,
            Requirements = { Requirements.Features.ProofKeyForCodeExchange },
        };
        AddCodeFlowPermissions(descriptor);
        foreach (var uri in runtime.McpRedirectUris.Distinct(StringComparer.Ordinal))
        {
            descriptor.RedirectUris.Add(new Uri(uri, UriKind.Absolute));
        }

        return descriptor;
    }

    private OpenIddictApplicationDescriptor Service(string secret)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = DevTenant.ServiceClientId,
            ClientSecret = secret,
            ClientType = ClientTypes.Confidential,
            DisplayName = "Dev integration",
            Permissions = { Permissions.Endpoints.Token, Permissions.GrantTypes.ClientCredentials },
        };
        AddScopePermissions(descriptor);
        return descriptor;
    }

    private void AddCodeFlowPermissions(OpenIddictApplicationDescriptor descriptor)
    {
        descriptor.Permissions.UnionWith(
        [
            Permissions.Endpoints.Authorization,
            Permissions.Endpoints.Token,
            Permissions.GrantTypes.AuthorizationCode,
            Permissions.GrantTypes.RefreshToken,
            Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + Scopes.Profile,
        ]);
        AddScopePermissions(descriptor);
    }

    // The same catalogue the token service registers and advertises in discovery (NewDayIdentity, scopes_supported), so a
    // client may ask for every advertised scope (spec ui-permissions U86, U90).
    private void AddScopePermissions(OpenIddictApplicationDescriptor descriptor) =>
        descriptor.Permissions.UnionWith(catalog.Scopes.Select(s => Permissions.Prefixes.Scope + s.Name));

    private static async Task UpsertApplicationAsync(IOpenIddictApplicationManager applications, OpenIddictApplicationDescriptor descriptor, CancellationToken cancellationToken)
    {
        if (await applications.FindByClientIdAsync(descriptor.ClientId!, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            await applications.UpdateAsync(existing, descriptor, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await applications.CreateAsync(descriptor, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task SeedTablesDirectlyAsync(IdentityDbContext db, DateOnly today, CancellationToken cancellationToken)
    {
        await AddPersonAsync(db, DevTenant.AdminPersonId, DevTenant.Admin, "Dev Admin", today, cancellationToken).ConfigureAwait(false);
        await AddPersonAsync(db, DevTenant.AccountantPersonId, DevTenant.Accountant, "Dev Accountant", today, cancellationToken).ConfigureAwait(false);
        foreach (var (name, commands) in SeededPermissionSets)
        {
            await AddPermissionSetAsync(db, name, [.. commands], cancellationToken).ConfigureAwait(false);
        }

        foreach (var (name, sets) in SeededRoles)
        {
            await AddMissingAsync(db.Roles, r => r.TenantId == DevTenant.TenantId && r.Name == name,
                new RoleRecord { Id = Guid.CreateVersion7(), TenantId = DevTenant.TenantId, Name = name, PermissionSets = [.. sets] }, cancellationToken).ConfigureAwait(false);
        }

        await AssignAsync(db, DevTenant.AdminPersonId, "Admin", null, today, cancellationToken).ConfigureAwait(false);
        await AssignAsync(db, DevTenant.AccountantPersonId, "Accountant", [DevTenant.DemoCompanyId], today, cancellationToken).ConfigureAwait(false);
    }

    private static async Task AddPersonAsync(IdentityDbContext db, Guid id, string email, string name, DateOnly today, CancellationToken cancellationToken)
    {
        await AddMissingAsync(db.Persons, p => p.Id == id,
            new PersonRecord { Id = id, Issuer = DevTenant.DevIssuer, Subject = email, Email = email, DisplayName = name }, cancellationToken).ConfigureAwait(false);
        await AddMissingAsync(db.Memberships, m => m.TenantId == DevTenant.TenantId && m.PersonId == id,
            new MembershipRecord
            {
                Id = Guid.CreateVersion7(),
                TenantId = DevTenant.TenantId,
                PersonId = id,
                Status = MembershipStatus.Active,
                ValidFrom = today.AddDays(-1),
                GrantedBy = "dev seed",
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task AddPermissionSetAsync(IdentityDbContext db, string name, List<string> commands, CancellationToken cancellationToken)
    {
        var existing = await db.PermissionSets.SingleOrDefaultAsync(p => p.TenantId == DevTenant.TenantId && p.Name == name, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            db.PermissionSets.Add(new PermissionSetRecord { Id = Guid.CreateVersion7(), TenantId = DevTenant.TenantId, Name = name, Commands = commands });
        }
        else if (commands.Except(existing.Commands, StringComparer.Ordinal).ToList() is { Count: > 0 } missing)
        {
            existing.Commands = [.. existing.Commands, .. missing];
        }
        else
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Task AssignAsync(IdentityDbContext db, Guid principal, string role, List<Guid>? companies, DateOnly today, CancellationToken cancellationToken) =>
        AddMissingAsync(db.RoleAssignments, a => a.TenantId == DevTenant.TenantId && a.PrincipalId == principal && a.Role == role,
            new RoleAssignmentRecord
            {
                Id = Guid.CreateVersion7(),
                TenantId = DevTenant.TenantId,
                PrincipalId = principal,
                Role = role,
                Companies = companies,
                ValidFrom = today.AddDays(-1),
            },
            cancellationToken);

    private static async Task AddMissingAsync<T>(DbSet<T> set, System.Linq.Expressions.Expression<Func<T, bool>> exists, T row, CancellationToken cancellationToken)
        where T : class
    {
        if (!await set.AnyAsync(exists, cancellationToken).ConfigureAwait(false))
        {
            set.Add(row);
            await set.GetService<ICurrentDbContext>().Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 4613, Level = LogLevel.Error, Message = "The identity store is unreachable; retrying in the background. Sign-in fails until it is back.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4614, Level = LogLevel.Critical, Message = "Preparing the identity store failed; sign-in will not work until the server restarts.")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4615, Level = LogLevel.Critical, Message = "The identity tables do not exist and Database:MigrateOnStartup is off: run the migrations (NewDay.Server migrate), then restart. Sign-in fails until then.")]
    private static partial void LogNoSchema(ILogger logger);

    [LoggerMessage(EventId = 4610, Level = LogLevel.Warning, Message = "No database configured: the token service cannot sign anyone in.")]
    private static partial void LogNoDatabase(ILogger logger);

    [LoggerMessage(EventId = 4611, Level = LogLevel.Information, Message = "Seeded the dev tenant '{Tenant}'.")]
    private static partial void LogSeeded(ILogger logger, string tenant);

    [LoggerMessage(EventId = 4612, Level = LogLevel.Information, Message = "Service client {Client} not seeded: set the secret '{Secret}' (dotnet user-secrets) to enable it.")]
    private static partial void LogNoServiceSecret(ILogger logger, string client, string secret);
}
