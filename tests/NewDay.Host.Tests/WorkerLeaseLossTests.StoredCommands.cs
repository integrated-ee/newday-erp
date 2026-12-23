using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Tests.Identity.InviteLinks;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "Whose event it is" (#998), WL28 for the eight workers that have a unit
/// of work here, and for a command that is not there also the ninth and the upgrade of seller details. It is about no lease; it needs
/// the same servers and the same units. Written with the code.
/// </summary>
public sealed partial class WorkerLeaseLossTests
{
    /// <summary>How each of the nine workers begins when it says that nothing tells whose event it has.</summary>
    private static readonly string[] AskedInVain =
    [
        "Costing: no audit record for ",
        "Production costing: no audit record for ",
        "Number series index: no audit record for ",
        "Documents: no audit record for ",
        "Email: no audit record for ",
        $"Inbox hand-on {Workers.BankInbox}: no audit record for ",
        $"Inbox hand-on {Workers.EInvoiceInbox}: no audit record for ",
        "Tax filing: no audit record for ",
        "E-invoicing: no audit record for ",
    ];

    [Fact]
    public async Task WL28_every_worker_does_its_work_although_no_stored_command_can_be_restored()
    {
        // [SCENARIO] WL28: that is so from the first command on, so each worker comes across such events in the seed already.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        await UnreadableCommands.FromNowOnAsync(server.App.Services.GetRequiredService<NpgsqlDataSource>());
        await world.SeedAsync(server);

        await world.AddAsync();
        await world.AddAsync();

        await world.UntilDoneAsync();
        await world.AssertOnceAsync();
    }

    [Fact]
    public async Task WL28_an_event_or_a_company_whose_command_is_not_there_is_left_out_with_a_warning()
    {
        // [SCENARIO] WL28: a unit of work for each worker whose commands have no audit record, two new companies among them.
        await using var world = await World.CreateAsync(postgres);
        using var logs = new CapturedLogs();
        var server = await world.StartAsync("a", logs);
        await world.SeedAsync(server);
        var calls = Calls(server);
        await UnreadableCommands.MissingFromNowOnAsync(server.App.Services.GetRequiredService<NpgsqlDataSource>());

        await world.AddAsync();

        await UntilAsync(
            () => Task.FromResult(AskedInVain.All(begins => Warns(logs, begins))),
            () => "a warning of every worker; still without: " + string.Join(", ", AskedInVain.Where(begins => !Warns(logs, begins))));
        Assert.Equal(calls, Calls(server));

        // The upgrade of seller details goes over the companies when a server starts.
        using var next = new CapturedLogs();
        await world.StartAsync("b", next);
        Assert.Equal(2, next.Messages.Count(m => IsWarning(m, "Seller details upgrade: nothing tells the tenant of company ")));
    }

    /// <summary>The calls to somebody outside, for each worker that makes them.</summary>
    private static int[] Calls(Server server) => [server.Fakes.Count(Workers.Render), server.Fakes.Count(Workers.Email), server.Fakes.Count(Workers.TaxFiling)];

    private static bool Warns(CapturedLogs logs, string begins) => logs.Messages.Any(m => IsWarning(m, begins));

    private static bool IsWarning(string message, string begins) =>
        message.StartsWith("[Warning ", StringComparison.Ordinal) && message.Contains("] " + begins, StringComparison.Ordinal);
}
