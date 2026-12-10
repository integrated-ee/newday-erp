using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// The generated REST endpoints, through the real host under TestServer. Every route goes through the
/// same kernel API (design rule 3: simulate and execute on one path; simulate writes nothing).
/// </summary>
public sealed class RestCommandTests
{
    [Fact]
    public async Task Executing_a_command_commits_it_and_returns_its_events_and_journal_lines()
    {
        // [SCENARIO] A deposit of 100.00 to A-1 posts debit cash 1000 / credit customer deposits 2000
        // with A-1 as global dimension 1; the result mirrors exactly what the kernel committed.
        var kernel = ToyKernel();
        var log = kernel.Log.Count;
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        var id = Guid.NewGuid();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(id, "A-1", 100.00m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await ResultAsync(response);
        Assert.Equal(id, result.PlanId);
        Assert.Equal(ExecutionMode.Execute, result.Mode);
        Assert.True(result.Committed, "An accepted execution commits.");
        Assert.False(result.Duplicate, "A first execution is not a duplicate.");
        Assert.True(result.Succeeded);
        Assert.Empty(result.Errors);
        var step = Assert.Single(result.Steps);
        Assert.Equal("toy.deposit", step.Command);
        Assert.Equal(id, step.CommandId);
        var deposited = Assert.Single(step.Events);
        Assert.Equal("toy.account/A-1", deposited.Stream);
        Assert.Equal("toy.deposited", deposited.Type);
        Assert.Equal(100.00m, deposited.Data.GetProperty("amount").GetDecimal());
        Assert.Equal("A-1", deposited.Data.GetProperty("accountNo").GetString());
        var entry = Assert.Single(step.JournalEntries);
        Assert.Equal(ToyModule.DepositDate, entry.PostingDate);
        Assert.Equal("EUR", entry.Currency);
        Assert.Equal(new[] { ("1000", 100.00m), ("2000", -100.00m) }, entry.Lines.Select(l => (l.Account, l.Amount)).ToArray());
        Assert.Equal("A-1", entry.Lines[1].Dimensions.Global1);
        Assert.Equal(log + 1, kernel.Log.Count);
        Assert.Single(kernel.Journal);
        Assert.Equal(100.00m, kernel.State<ToyAccount>(ToyModule.Account("A-1"))!.Balance);
    }

    [Fact]
    public async Task A_command_can_be_addressed_by_its_tool_name()
    {
        // [SCENARIO] "name = contract or tool name": a client that learned the name from MCP can use REST.
        var kernel = ToyKernel();
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy_deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("toy.deposit", Assert.Single((await ResultAsync(response)).Steps).Command);
    }

    [Fact]
    public async Task Simulating_writes_nothing_and_shows_the_number_the_execution_then_gets()
    {
        // [SCENARIO] Design rule 3: simulate and execute run one path, so the simulated events, journal
        // lines and invoice number equal the executed ones; the simulation consumes no number and
        // writes no event or entry. Total 2 × 50.00 + 1.5 × 33.33 = 149.995 -> 150.00.
        var kernel = ToyKernel();
        var log = kernel.Log.Count;
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        var id = Guid.NewGuid();

        using var simulatedResponse = await PostAsync(client, "/commands/toy.issue-invoice/simulate", Payloads.Invoice(id, "A-1"));

        Assert.Equal(HttpStatusCode.OK, simulatedResponse.StatusCode);
        var simulated = await ResultAsync(simulatedResponse);
        Assert.Equal(ExecutionMode.Simulate, simulated.Mode);
        Assert.False(simulated.Committed, "A simulation never commits.");
        Assert.True(simulated.Succeeded);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Empty(kernel.Journal);
        Assert.Equal(0L, kernel.NumberSeries()[ToyModule.InvoiceSeries]);
        var simulatedStep = Assert.Single(simulated.Steps);
        Assert.Equal(new DrawnNumber(ToyModule.InvoiceSeries, 1, "INV-0001"), Assert.Single(simulatedStep.Numbers));
        var entry = Assert.Single(simulatedStep.JournalEntries);
        Assert.Equal("INV-0001", entry.DocumentNo);
        Assert.Equal(new DateOnly(2026, 11, 30), entry.PostingDate);
        Assert.Equal(new[] { ("3000", -150.00m), ("1100", 150.00m) }, entry.Lines.Select(l => (l.Account, l.Amount)).ToArray());

        using var executedResponse = await PostAsync(client, "/commands/toy.issue-invoice", Payloads.Invoice(id, "A-1"));

        Assert.Equal(HttpStatusCode.OK, executedResponse.StatusCode);
        var executedStep = Assert.Single((await ResultAsync(executedResponse)).Steps);
        Assert.Equal(Wire(simulatedStep.Events), Wire(executedStep.Events));
        Assert.Equal(Wire(simulatedStep.JournalEntries), Wire(executedStep.JournalEntries));
        Assert.Equal(Wire(simulatedStep.Numbers), Wire(executedStep.Numbers));
        Assert.Equal(1L, kernel.NumberSeries()[ToyModule.InvoiceSeries]);
        Assert.Equal("INV-0001", Assert.Single(kernel.Journal).Entry.DocumentNo);
    }

    [Fact]
    public async Task A_refused_command_returns_422_with_the_typed_error_and_commits_nothing()
    {
        // [SCENARIO] A refusal is a business outcome, not a server error: 422 with the module's code,
        // field, rule and suggested next command, so an agent can open the account and retry.
        var kernel = ToyKernel();
        var log = kernel.Log.Count;
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "NOPE", 10m));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var result = await ResultAsync(response);
        Assert.False(result.Succeeded);
        Assert.False(result.Committed, "A refused command commits nothing.");
        var error = Assert.Single(result.Errors);
        Assert.Equal("toy.account-not-found", error.Code);
        Assert.Equal("accountNo", error.Field);
        Assert.Equal("account-exists", error.Rule);
        Assert.Equal("toy.open-account", error.Suggestion?.Command);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Empty(kernel.Journal);
    }

    [Fact]
    public async Task The_wire_uses_camel_case_kebab_enums_and_the_typed_error_shape()
    {
        // [SCENARIO] Pin the JSON spelling external clients parse: "mode": "execute", camelCase members
        // and suggestion { command, reason }.
        await using var app = await StartAsync(ToyKernel());
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "NOPE", 10m));
        var body = await BodyAsync(response);

        Assert.Equal("execute", Str(body["mode"]));
        Assert.False(Bool(body["committed"]));
        var error = Obj(Arr(body["errors"])[0]);
        Assert.Equal("toy.account-not-found", Str(error["code"]));
        Assert.Equal("accountNo", Str(error["field"]));
        Assert.Equal("account-exists", Str(error["rule"]));
        Assert.Equal("toy.open-account", Str(Obj(error["suggestion"])["command"]));
        Assert.Equal("Open the account first.", Str(Obj(error["suggestion"])["reason"]));
        Assert.Equal("toy.deposit", Str(Obj(Arr(body["steps"])[0])["command"]));
    }

    [Fact]
    public async Task Simulate_route_says_simulate_on_the_wire()
    {
        // [SCENARIO] "mode" is "simulate" for a simulation, so a UI can never mistake it for a commit.
        await using var app = await StartAsync(ToyKernel());
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit/simulate", Payloads.Deposit(Guid.NewGuid(), "A-1", 10m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("simulate", Str((await BodyAsync(response))["mode"]));
    }

    [Fact]
    public async Task Retrying_the_same_command_returns_the_stored_result_marked_duplicate_and_commits_once()
    {
        // [SCENARIO] Clients retry on timeouts with the same command id; the deposit must be booked
        // once (one event, one entry, balance 25.00), the retry answered 200 with duplicate true.
        var kernel = ToyKernel();
        var log = kernel.Log.Count;
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        var id = Guid.NewGuid();

        using var first = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(id, "A-1", 25.00m));
        using var retry = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(id, "A-1", 25.00m));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var result = await ResultAsync(retry);
        Assert.True(result.Duplicate, "A retry with the same command id is a duplicate.");
        Assert.True(result.Committed);
        Assert.Equal(log + 1, kernel.Log.Count);
        Assert.Single(kernel.Journal);
        Assert.Equal(25.00m, kernel.State<ToyAccount>(ToyModule.Account("A-1"))!.Balance);
    }

    [Fact]
    public async Task An_unknown_command_is_404_with_the_unknown_command_code()
    {
        // [SCENARIO] A wrong name is a client error the caller can fix, with a stable code.
        var kernel = ToyKernel();
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.withdraw", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ContractErrorCodes.UnknownCommand, (await SingleErrorAsync(response)).Code);
    }

    [Fact]
    public async Task A_number_sent_as_a_string_is_400_naming_the_field_and_nothing_runs()
    {
        // [SCENARIO] Schema violations stop before the kernel: 400 contract.invalid-payload with the
        // field, so the agent knows exactly what to fix.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        var payload = Payloads.Deposit(Guid.NewGuid(), "A-1", 5m);
        payload["amount"] = "5";

        using var response = await PostAsync(client, "/commands/toy.deposit", payload);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await SingleErrorAsync(response);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.Equal("amount", error.Field);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task Malformed_json_and_unknown_members_are_400_invalid_payload()
    {
        // [SCENARIO] Neither broken JSON nor a misspelt member may reach the kernel or become a 500.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        var misspelt = Payloads.Deposit(Guid.NewGuid(), "A-1", 5m);
        misspelt["ammount"] = 5;

        using var malformed = await PostRawAsync(client, "/commands/toy.deposit", "{\"commandId\":");
        using var unknown = await PostAsync(client, "/commands/toy.deposit", misspelt);

        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal(ContractErrorCodes.InvalidPayload, (await SingleErrorAsync(malformed)).Code);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(ContractErrorCodes.InvalidPayload, (await SingleErrorAsync(unknown)).Code);
        Assert.Empty(kernel.Calls);
    }
}

/// <summary>Plans over REST: several commands that commit together or not at all.</summary>
public sealed class RestPlanTests
{
    [Fact]
    public async Task A_plan_executes_atomically_and_a_later_step_sees_an_earlier_one()
    {
        // [SCENARIO] "Open account B-2, then deposit 50.00 to it" works as one plan because step 2 sees
        // step 1; the plan id defaults to the first command's id. Step 2 is addressed by tool name.
        var kernel = ToyKernel();
        var log = kernel.Log.Count;
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        var open = Guid.NewGuid();

        using var response = await PostAsync(client, "/plans", Payloads.Plan(
            Payloads.Step("toy.open-account", Payloads.OpenAccount(open, "B-2", "Bob")),
            Payloads.Step("toy_deposit", Payloads.Deposit(Guid.NewGuid(), "B-2", 50.00m))));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await ResultAsync(response);
        Assert.Equal(open, result.PlanId);
        Assert.True(result.Committed);
        Assert.Equal(new[] { "toy.open-account", "toy.deposit" }, result.Steps.Select(s => s.Command).ToArray());
        Assert.All(result.Steps, s => Assert.True(s.Succeeded));
        Assert.Equal(log + 2, kernel.Log.Count);
        Assert.Equal(new ToyAccount("B-2", "Bob", AccountKind.SavingsPlus, 50.00m), kernel.State<ToyAccount>(ToyModule.Account("B-2")));
    }

    [Fact]
    public async Task A_given_plan_id_is_used()
    {
        // [SCENARIO] The plan id is the idempotency key of the whole plan; a client that sets it gets it back.
        await using var app = await StartAsync(ToyKernel());
        using var client = app.GetTestClient();
        var planId = Guid.NewGuid();
        var plan = Payloads.Plan(Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 1m)));
        plan["planId"] = planId;

        using var response = await PostAsync(client, "/plans", plan);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(planId, (await ResultAsync(response)).PlanId);
    }

    [Fact]
    public async Task A_plan_with_a_refused_step_is_422_and_commits_none_of_its_steps()
    {
        // [SCENARIO] Atomic: the account C-3 opened in step 1 must not exist after step 2 is refused.
        var kernel = ToyKernel();
        var log = kernel.Log.Count;
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/plans", Payloads.Plan(
            Payloads.Step("toy.open-account", Payloads.OpenAccount(Guid.NewGuid(), "C-3", "Carol")),
            Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "NOPE", 50m))));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var result = await ResultAsync(response);
        Assert.False(result.Committed);
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "toy.account-not-found");
        Assert.Equal(log, kernel.Log.Count);
        Assert.Null(kernel.State<ToyAccount>(ToyModule.Account("C-3")));
    }

    [Fact]
    public async Task Simulating_a_plan_shows_every_step_and_writes_nothing()
    {
        // [SCENARIO] An agent previews "open, then deposit" before asking for approval; the preview
        // already sees step 1 in step 2 but leaves the books untouched.
        var kernel = ToyKernel();
        var log = kernel.Log.Count;
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/simulate", Payloads.Plan(
            Payloads.Step("toy.open-account", Payloads.OpenAccount(Guid.NewGuid(), "D-4", "Dan")),
            Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "D-4", 70m))));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await ResultAsync(response);
        Assert.Equal(ExecutionMode.Simulate, result.Mode);
        Assert.False(result.Committed);
        Assert.Equal(2, result.Steps.Count);
        Assert.All(result.Steps, s => Assert.True(s.Succeeded));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Null(kernel.State<ToyAccount>(ToyModule.Account("D-4")));
    }

    [Fact]
    public async Task An_unknown_command_in_a_plan_is_400_naming_the_step()
    {
        // [SCENARIO] In a plan the bad name is a payload problem located at steps[i].command.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/plans", Payloads.Plan(
            Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 1m)),
            Payloads.Step("toy.withdraw", Payloads.Deposit(Guid.NewGuid(), "A-1", 1m))));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await SingleErrorAsync(response);
        Assert.Equal(ContractErrorCodes.UnknownCommand, error.Code);
        Assert.Equal("steps[1].command", error.Field);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task An_invalid_step_input_is_400_with_the_field_prefixed_by_the_step()
    {
        // [SCENARIO] "steps[1].input.amount" tells the agent which step and which member to fix.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        var bad = Payloads.Deposit(Guid.NewGuid(), "A-1", 1m);
        bad["amount"] = "1";

        using var response = await PostAsync(client, "/simulate", Payloads.Plan(
            Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 1m)),
            Payloads.Step("toy.deposit", bad)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await SingleErrorAsync(response);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.Equal("steps[1].input.amount", error.Field);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task A_plan_step_the_policy_refuses_is_403_and_nothing_runs()
    {
        // [SCENARIO] Scopes apply per command, also inside a plan: one forbidden step stops the plan.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["toy.deposit"])));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/plans", Payloads.Plan(
            Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 1m)),
            Payloads.Step("toy.issue-invoice", Payloads.Invoice(Guid.NewGuid(), "A-1"))));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(AllowOnlyPolicy.Code, (await SingleErrorAsync(response)).Code);
        Assert.Empty(kernel.Calls);
    }
}

/// <summary>Who may call, and what happens when something is missing. Check order: caller, name, policy, payload, kernel.</summary>
public sealed class RestAccessTests
{
    [Fact]
    public async Task Without_a_caller_the_request_is_401_and_the_kernel_is_not_called()
    {
        // [SCENARIO] Identity returns null for an unauthenticated request; nothing may run in nobody's name.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(FakeCallerContext.Anonymous()));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ContractErrorCodes.Unauthenticated, (await SingleErrorAsync(response)).Code);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task The_caller_is_checked_before_the_command_name()
    {
        // [SCENARIO] An anonymous client must not learn which command names exist (401, not 404).
        await using var app = await StartAsync(ToyKernel(), s => s.AddSingleton<ICallerContext>(FakeCallerContext.Anonymous()));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.withdraw", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_policy_refusal_is_403_with_exactly_the_policy_error_and_nothing_executes()
    {
        // [SCENARIO] The access policy (identity, #46/#47) decides; the API passes its typed error on
        // unchanged so the caller sees which scope is missing.
        var inner = ToyKernel();
        var log = inner.Log.Count;
        var kernel = new SpyKernel(inner);
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["toy.open-account"])));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var error = await SingleErrorAsync(response);
        var expected = AllowOnlyPolicy.Refusal("toy.deposit");
        Assert.Equal((expected.Code, expected.Message, expected.Rule), (error.Code, error.Message, error.Rule));
        Assert.Empty(kernel.Calls);
        Assert.Equal(log, inner.Log.Count);
    }

    [Fact]
    public async Task The_policy_is_checked_before_the_payload()
    {
        // [SCENARIO] A caller without the scope gets 403 whatever it sends; payload details come after.
        await using var app = await StartAsync(ToyKernel(), s => s.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy([])));
        using var client = app.GetTestClient();

        using var response = await PostRawAsync(client, "/commands/toy.deposit", "{\"commandId\":");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_kernel_a_valid_command_is_503()
    {
        // [SCENARIO] The host can run without a database (local dev, #157); commands then fail with a
        // clear, retryable status instead of a 500.
        await using var app = await StartAsync(kernel: null);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(ContractErrorCodes.KernelUnavailable, (await SingleErrorAsync(response)).Code);
    }

    [Fact]
    public async Task Without_a_kernel_name_and_payload_are_still_checked_first()
    {
        // [SCENARIO] Check order: name (404) and payload (400) come before the kernel (503), so a
        // client can validate its requests against a host without a database.
        await using var app = await StartAsync(kernel: null);
        using var client = app.GetTestClient();
        var bad = Payloads.Deposit(Guid.NewGuid(), "A-1", 5m);
        bad["amount"] = "5";

        using var unknown = await PostAsync(client, "/commands/toy.withdraw", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));
        using var invalid = await PostAsync(client, "/commands/toy.deposit", bad);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Outside_development_and_testing_the_dev_caller_does_not_authenticate_anyone()
    {
        // [SCENARIO] The dev stub must never let anonymous requests through in production: until
        // identity (#46) is registered, every command call there is 401.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, environment: "Production");
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task Rest_runs_the_command_as_the_person_the_caller_context_names()
    {
        // [SCENARIO] M3 counterpart: over REST the same identity resolves to the person, and the
        // kernel receives that person and their tenant and company.
        var kernel = new SpyKernel(ToyKernel());
        var callers = FakeCallerContext.AgentForPerson();
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(callers));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(kernel.Calls);
        Assert.Equal(ExecutionMode.Execute, call.Mode);
        Assert.Equal(new Actor("person-3", ActorKind.Person), call.Context.Actor);
        Assert.Equal(FakeCallerContext.Tenant, call.Context.Tenant);
        Assert.Equal(FakeCallerContext.Company, call.Context.Company);
        Assert.Equal(new[] { ApiSurface.Rest }, callers.Surfaces.Distinct().ToArray());
    }

    [Fact]
    public async Task In_testing_the_dev_caller_runs_rest_commands_as_the_dev_person()
    {
        // [SCENARIO] Local development works without identity: REST calls run as "dev-user" in the
        // fixed dev tenant and company.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(kernel.Calls);
        Assert.Equal(new Actor(DevelopmentCallerContext.PersonId, ActorKind.Person), call.Context.Actor);
        Assert.Equal(DevelopmentCallerContext.Tenant, call.Context.Tenant);
        Assert.Equal(DevelopmentCallerContext.Company, call.Context.Company);
    }
}

/// <summary>The contract documents served by the host.</summary>
public sealed class RestContractDocumentTests
{
    [Fact]
    public async Task Get_contracts_returns_the_ui_metadata_of_the_installed_modules()
    {
        // [SCENARIO] The UI builds its forms from GET /contracts; it must be the generated metadata, as the caller's tenant
        // sees it (spec feature-flags FF30: no feature enabled, ring general, so the toy contracts plus those two members).
        await using var app = await StartAsync(ToyKernel());
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(ContractEndpoints.ContractsPath, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.True(
            JsonNode.DeepEquals(ToyContracts().ForTenant([], ReleaseRing.General).ToUiMetadata(), body),
            "GET /contracts must return the tenant's ToUiMetadata() of the installed modules.");
    }

    [Fact]
    public async Task Get_contracts_goes_through_the_tenant_overlay()
    {
        // [SCENARIO] Custom fields (#36) extend contracts per tenant; GET /contracts must show the
        // overlay's result, not the static set.
        var replacement = ContractSet.Generate(ModuleCatalog.Build([new VersionModule<RenameV2>()]));
        await using var app = await StartAsync(ToyKernel(), s => s.AddSingleton<ITenantContractOverlay>(new ReplacingOverlay(replacement)));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(ContractEndpoints.ContractsPath, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal(replacement.Version, Str(body["version"]));
        Assert.Equal(new[] { "ver.rename" }, Arr(body["commands"]).Select(c => Str(Obj(c)["name"])).ToArray());
    }

    [Fact]
    public async Task Get_openapi_returns_the_generated_document_even_without_a_caller()
    {
        // [SCENARIO] The API description is public (anonymous), so clients can be generated before
        // anyone signs in.
        await using var app = await StartAsync(ToyKernel(), s => s.AddSingleton<ICallerContext>(FakeCallerContext.Anonymous()));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(ContractEndpoints.OpenApiPath, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.True(JsonNode.DeepEquals(ToyContracts().ToOpenApi(), body), "GET /openapi/v1.json must return ToOpenApi().");
    }
}

/// <summary>The wire result is built from the kernel's result, not computed a second time.</summary>
public sealed class CommandResultMappingTests
{
    [Fact]
    public void CommandResult_From_maps_every_step_with_contract_names_streams_amounts_and_errors()
    {
        // [SCENARIO] Events are named by their contract name and stream "category/key"; amounts keep
        // the debit-positive sign; Errors collects every step's errors.
        var kernel = ToyKernel();
        var ok = Guid.NewGuid();
        var result = kernel.Simulate(TestContexts.Default, CommandPlan.Of(
            new Deposit(ok, "A-1", 12.34m),
            new Deposit(Guid.NewGuid(), "NOPE", 1m)));

        var wire = CommandResult.From(result, kernel.Catalog);

        Assert.Equal(ok, wire.PlanId);
        Assert.Equal(ExecutionMode.Simulate, wire.Mode);
        Assert.False(wire.Succeeded);
        Assert.Equal(new[] { "toy.deposit", "toy.deposit" }, wire.Steps.Select(s => s.Command).ToArray());
        Assert.True(wire.Steps[0].Succeeded);
        var deposited = Assert.Single(wire.Steps[0].Events);
        Assert.Equal(("toy.account/A-1", "toy.deposited"), (deposited.Stream, deposited.Type));
        Assert.Equal(12.34m, deposited.Data.GetProperty("amount").GetDecimal());
        Assert.Equal(new[] { ("1000", 12.34m), ("2000", -12.34m) }, Assert.Single(wire.Steps[0].JournalEntries).Lines.Select(l => (l.Account, l.Amount)).ToArray());
        Assert.Equal("toy.account-not-found", Assert.Single(wire.Errors).Code);
        Assert.Equal("toy.account-not-found", Assert.Single(wire.Steps[1].Errors).Code);
    }
}
