using NewDay.Host;
using NewDay.Server;
using Npgsql;

// `NewDay.Server migrate`: the deployment step that runs as the database owner before the server starts
// (the dev environment's `migrate` job). It needs ConnectionStrings:newday (the owner) and, to create or
// update the role the server runs as, Database:AppRole and Secrets:db-app-password. The personal-data key store is
// migrated too: Migrate:KeysConnectionString is the owner's connection to the key database (the job's own key, never the
// server's PersonalData:KeysConnectionString, which signs in as the app role); empty means {database}_keys on the owner's
// server (docs/specs/migration-off.md decision 7). Database:MaxTransactionCatchUp limits how far the kernel's migration
// moves the database server's transaction counter after a restore onto another server (#430).
if (args is ["migrate", ..])
{
    var configuration = new ConfigurationBuilder()
        .AddEnvironmentVariables()
        .AddCommandLine(args[1..])
        .Build();
    var connectionString = configuration.GetConnectionString(NewDayHost.DatabaseName)
        ?? throw new InvalidOperationException($"migrate needs ConnectionStrings:{NewDayHost.DatabaseName} (the owner role).");
    DatabaseAppRole? appRole = configuration["Database:AppRole"] is { Length: > 0 } role
        ? new DatabaseAppRole(role, configuration["Secrets:db-app-password"]
            ?? throw new InvalidOperationException("migrate needs Secrets:db-app-password for Database:AppRole."))
        : null;
    var keysConnectionString = configuration["Migrate:KeysConnectionString"] is { Length: > 0 } keys ? keys : null;
    if (keysConnectionString is not null && string.IsNullOrEmpty(new NpgsqlConnectionStringBuilder(keysConnectionString).Username))
    {
        throw new InvalidOperationException("migrate refuses: Migrate:KeysConnectionString names no user; name the owner role explicitly.");
    }

    if (keysConnectionString is not null
        && configuration["Database:AppRole"] is { Length: > 0 } appRoleName
        && string.Equals(new NpgsqlConnectionStringBuilder(keysConnectionString).Username, appRoleName, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "migrate refuses: Migrate:KeysConnectionString signs in as Database:AppRole. It must be the owner's connection to the key database (the server's PersonalData:KeysConnectionString is the app role's).");
    }

    var maxTransactionCatchUp = NewDayHost.MaxTransactionCatchUp(configuration);
    await using var owner = NpgsqlDataSource.Create(connectionString);

    await NewDayDatabase.WaitUntilReachableAsync(owner, Console.Out).ConfigureAwait(false);
    await NewDayDatabase.MigrateAsync(owner, appRole, keysConnectionString, maxTransactionCatchUp).ConfigureAwait(false);
    Console.WriteLine(appRole is null ? "Migrated." : $"Migrated; role {appRole.Name} is up to date.");
    return;
}

// `NewDay.Server check-new-projections` and `NewDay.Server rebuild-projections` (#826, see ProjectionModes): whether
// starting this version would build a projection the old server does not keep, which a release asks before it lets the two
// run side by side, and the rebuild an operator runs by hand. Both sign in as the server's role (ConnectionStrings:newday).
if (args is [ProjectionModes.Check or ProjectionModes.Rebuild, ..])
{
    var configuration = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args[1..]).Build();
    Environment.ExitCode = await ProjectionModes.RunAsync(args[0], configuration, Distribution.Modules(), Console.Out, Console.Error).ConfigureAwait(false);
    return;
}

// The composition root: the modules this distribution ships (see Distribution), in hook order.
var app = ServerApp.Build(args);
await app.RunAsync().ConfigureAwait(false);
