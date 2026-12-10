using NewDay.Host;
using NewDay.Server;
using Npgsql;

// `NewDay.Server migrate`: the deployment step that runs as the database owner before the server starts
// (the dev environment's `migrate` job). It needs ConnectionStrings:newday (the owner) and, to create or
// update the role the server runs as, Database:AppRole and Secrets:db-app-password.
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
    await using var owner = NpgsqlDataSource.Create(connectionString);

    // The database may have just been started (office-hours schedule): wait up to about three minutes for it.
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await using var probe = await owner.OpenConnectionAsync().ConfigureAwait(false);
            break;
        }
        // Unreachable, or reachable but still starting up or recovering (57P03).
        catch (NpgsqlException e) when (attempt < 36 && e is not PostgresException { SqlState: not PostgresErrorCodes.CannotConnectNow })
        {
            Console.WriteLine($"Database not reachable yet ({e.Message}); retrying.");
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
    }

    await NewDayDatabase.MigrateAsync(owner, appRole).ConfigureAwait(false);
    Console.WriteLine(appRole is null ? "Migrated." : $"Migrated; role {appRole.Name} is up to date.");
    return;
}

// The composition root: the modules this distribution ships (see Distribution), in hook order.
var app = ServerApp.Build(args);
await app.RunAsync().ConfigureAwait(false);
