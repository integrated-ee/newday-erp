using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.ToyHost;
using KernelExplainService = NewDay.Kernel.IExplainService;

namespace NewDay.Contracts.Tests;

/// <summary>
/// <c>POST /explain</c> and <c>GET /history/…</c> ask <see cref="IReadAccessPolicy"/> before reading anything
/// (#119). Identity resolves the company from a header but checks membership only per command, so without
/// this seam an authenticated user could read another company's books by changing the header.
/// </summary>
public sealed class ExplainReadAccessTests
{
    /// <summary>A code no product policy uses, to prove the endpoint answers the policy's own error.</summary>
    private const string RefusalCode = "test.read-refused";

    private const string HistoryOfA1 = "/history/toy.account/A-1";

    [Fact]
    public async Task A_refused_read_is_403_with_the_policys_error_and_explain_is_not_called()
    {
        // [SCENARIO] #119 item 1: a refusal is final. The endpoint answers the policy's single error with 403
        // and never reaches the explain service - an explanation names entries, commands and actors, so even
        // computing it for a caller outside the company would be the leak the policy exists to stop.
        var explain = new RecordingKernelExplainService();
        var policy = RecordingReadPolicy.Refusing(new TypedError(RefusalCode, "Refused by the test policy.", rule: "test"));
        await using var app = await StartWithPolicyAsync(ExplainBooks.PersonCaller, policy, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(RefusalCode, (await SingleErrorAsync(response)).Code);
        Assert.Empty(explain.Calls);
        AssertAskedOnceWith(policy, ExplainBooks.PersonCaller);
    }

    [Fact]
    public async Task A_read_refused_for_a_missing_company_is_400_and_explain_is_not_called()
    {
        // [SCENARIO] #119 item 1: auth.company-required is the caller's mistake (it named no company and has
        // more than one), not a lack of rights, so it is 400 like the same refusal on commands - the client
        // fixes it by sending X-Company-Id, not by asking for access.
        var explain = new RecordingKernelExplainService();
        var policy = RecordingReadPolicy.Refusing(new TypedError(AccessErrorCodes.CompanyRequired, "Name the company.", "companyId", "company-required"));
        await using var app = await StartWithPolicyAsync(ExplainBooks.PersonCaller, policy, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AccessErrorCodes.CompanyRequired, (await SingleErrorAsync(response)).Code);
        Assert.Empty(explain.Calls);
    }

    [Theory]
    [InlineData("text/plain", "{\"target\":{\"kind\":\"document\",\"documentNo\":\"INV-0001\"}}")]
    [InlineData("application/json", "{ not json")]
    [InlineData("application/json", "{\"target\":{\"kind\":\"no-such-kind\"}}")]
    public async Task The_read_policy_decides_before_the_body_is_read(string mediaType, string body)
    {
        // [SCENARIO] #119 item 1: the policy runs right after the caller is resolved, before the body is read.
        // A caller with no right to read must get the refusal, not 415 or 400 - otherwise the endpoint parses
        // (and answers about) requests from callers it should have turned away at the door.
        var explain = new RecordingKernelExplainService();
        var policy = RecordingReadPolicy.Refusing(new TypedError(RefusalCode, "Refused by the test policy.", rule: "test"));
        await using var app = await StartWithPolicyAsync(ExplainBooks.PersonCaller, policy, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();
        using var content = new StringContent(body, Encoding.UTF8, mediaType);

        using var response = await client.PostAsync(ContractEndpoints.ExplainPath, content, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(RefusalCode, (await SingleErrorAsync(response)).Code);
        Assert.Empty(explain.Calls);
    }

    [Fact]
    public async Task Without_a_caller_explain_is_401_and_the_read_policy_is_not_asked()
    {
        // [SCENARIO] #119 item 1: the read check comes after the 401 check. Nobody signed in is
        // unauthenticated (401, sign in), not forbidden (403); the policy has no caller to decide about.
        var policy = RecordingReadPolicy.Refusing(new TypedError(RefusalCode, "Refused by the test policy.", rule: "test"));
        await using var app = await StartWithPolicyAsync(caller: null, policy);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ContractErrorCodes.Unauthenticated, (await SingleErrorAsync(response)).Code);
        Assert.Empty(policy.Asked);
    }

    [Fact]
    public async Task An_allowed_read_asks_the_policy_with_the_resolved_caller_then_explains()
    {
        // [SCENARIO] #119 items 1 and 2: a registered policy replaces the stand-in and is asked about the very
        // caller the request resolved to (its tenant, company and actor) - the company it checks must be the
        // company the kernel then reads, or the check guards nothing.
        var explain = new RecordingKernelExplainService();
        var policy = RecordingReadPolicy.Allowing();
        await using var app = await StartWithPolicyAsync(ExplainBooks.PersonCaller, policy, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("X-1"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertAskedOnceWith(policy, ExplainBooks.PersonCaller);
        var call = Assert.Single(explain.Calls);
        Assert.Equal(ExplainBooks.PersonCaller.Context.Company, call.Context.Company);
    }

    [Fact]
    public async Task A_refused_history_read_is_403_with_the_policys_error_and_the_history_is_not_read()
    {
        // [SCENARIO] #119 item 1: a record's history shows every value it held and who changed it; a caller the
        // policy refuses gets the policy's 403 and the history service is never asked.
        var history = new RecordingRecordHistory();
        var policy = RecordingReadPolicy.Refusing(new TypedError(RefusalCode, "Refused by the test policy.", rule: "test"));
        await using var app = await StartWithPolicyAsync(ExplainBooks.PersonCaller, policy, s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(HistoryOfA1, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(RefusalCode, (await SingleErrorAsync(response)).Code);
        Assert.Empty(history.Calls);
        AssertAskedOnceWith(policy, ExplainBooks.PersonCaller);
    }

    [Fact]
    public async Task A_history_read_refused_for_a_missing_company_is_400_and_the_history_is_not_read()
    {
        // [SCENARIO] #119 item 1: same mapping as explain - auth.company-required is 400, the client must name
        // the company; the history is not read for a company nobody chose.
        var history = new RecordingRecordHistory();
        var policy = RecordingReadPolicy.Refusing(new TypedError(AccessErrorCodes.CompanyRequired, "Name the company.", "companyId", "company-required"));
        await using var app = await StartWithPolicyAsync(ExplainBooks.PersonCaller, policy, s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(HistoryOfA1, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AccessErrorCodes.CompanyRequired, (await SingleErrorAsync(response)).Code);
        Assert.Empty(history.Calls);
    }

    [Fact]
    public async Task Without_a_caller_history_is_401_and_the_read_policy_is_not_asked()
    {
        // [SCENARIO] #119 item 1: 401 comes first on history too; the read policy only decides for a caller.
        var policy = RecordingReadPolicy.Refusing(new TypedError(RefusalCode, "Refused by the test policy.", rule: "test"));
        await using var app = await StartWithPolicyAsync(caller: null, policy);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(HistoryOfA1, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ContractErrorCodes.Unauthenticated, (await SingleErrorAsync(response)).Code);
        Assert.Empty(policy.Asked);
    }

    [Fact]
    public async Task An_allowed_history_read_asks_the_policy_with_the_resolved_caller_then_reads()
    {
        // [SCENARIO] #119 items 1 and 2: the registered policy, not the stand-in, decides history reads, about
        // the caller the request resolved to.
        var history = new RecordingRecordHistory();
        var policy = RecordingReadPolicy.Allowing();
        await using var app = await StartWithPolicyAsync(ExplainBooks.PersonCaller, policy, s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/fake.doc/X-1", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertAskedOnceWith(policy, ExplainBooks.PersonCaller);
        var call = Assert.Single(history.Calls);
        Assert.Equal(ExplainBooks.PersonCaller.Context.Company, call.Context.Company);
    }

    [Fact]
    public async Task Outside_development_a_real_caller_without_a_read_policy_is_refused_and_nothing_is_read()
    {
        // [SCENARIO] #119 item 3 (fail closed): a production server that installed a caller context but no read
        // policy must refuse every read with 403 auth.no-access-policy. Falling back to "allow" would turn a
        // forgotten registration into every user reading every company's books.
        var explain = new RecordingKernelExplainService();
        var history = new RecordingRecordHistory();
        await using var app = await StartAsync(
            ExplainBooks.Posted().Kernel,
            s =>
            {
                s.AddSingleton<ICallerContext>(new FakeCallerContext(_ => ExplainBooks.PersonCaller));
                s.AddSingleton<KernelExplainService>(explain);
                s.AddSingleton<IRecordHistory>(history);
            },
            environment: "Production");
        using var client = app.GetTestClient();

        using (var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(ContractErrorCodes.NoAccessPolicy, (await SingleErrorAsync(response)).Code);
        }

        using (var response = await client.GetAsync(HistoryOfA1, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(ContractErrorCodes.NoAccessPolicy, (await SingleErrorAsync(response)).Code);
        }

        Assert.Empty(explain.Calls);
        Assert.Empty(history.Calls);
    }

    [Fact]
    public async Task Outside_development_a_registered_read_policy_replaces_the_stand_in()
    {
        // [SCENARIO] #119 item 2: the stand-in is registered with TryAdd, so a real policy (identity's) takes its
        // place. In Production the stand-in refuses everything; reads succeeding here prove the registered
        // policy decided, not the stand-in.
        var explain = new RecordingKernelExplainService();
        var history = new RecordingRecordHistory();
        var policy = RecordingReadPolicy.Allowing();
        await using var app = await StartAsync(
            ExplainBooks.Posted().Kernel,
            s =>
            {
                s.AddSingleton<ICallerContext>(new FakeCallerContext(_ => ExplainBooks.PersonCaller));
                s.AddSingleton<IReadAccessPolicy>(policy);
                s.AddSingleton<KernelExplainService>(explain);
                s.AddSingleton<IRecordHistory>(history);
            },
            environment: "Production");
        using var client = app.GetTestClient();

        using (var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("X-1")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using (var response = await client.GetAsync("/history/fake.doc/X-1", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Single(explain.Calls);
        Assert.Single(history.Calls);
        Assert.Equal(2, policy.Asked.Count);
    }

    private static Task<WebApplication> StartWithPolicyAsync(Caller? caller, RecordingReadPolicy policy, Action<IServiceCollection>? services = null) =>
        ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, caller, s =>
        {
            s.AddSingleton<IReadAccessPolicy>(policy);
            services?.Invoke(s);
        });

    private static void AssertAskedOnceWith(RecordingReadPolicy policy, Caller expected)
    {
        var asked = Assert.Single(policy.Asked);
        Assert.Equal(expected.Context.Tenant, asked.Context.Tenant);
        Assert.Equal(expected.Context.Company, asked.Context.Company);
        Assert.Equal(expected.Context.Actor, asked.Context.Actor);
        Assert.Equal(expected.OnBehalfOf, asked.OnBehalfOf);
    }
}

/// <summary>A read policy that answers a fixed decision and records every caller it was asked about.</summary>
internal sealed class RecordingReadPolicy(TypedError? decision) : IReadAccessPolicy
{
    private readonly ConcurrentQueue<Caller> _asked = new();

    public IReadOnlyList<Caller> Asked => [.. _asked];

    public static RecordingReadPolicy Allowing() => new(null);

    public static RecordingReadPolicy Refusing(TypedError error) => new(error);

    public TypedError? CheckRead(Caller caller)
    {
        _asked.Enqueue(caller);
        return decision;
    }
}
