using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// The demo company of the dev tenant on the real host (identity, PostgreSQL kernel, the slice's modules) and the
/// accountant's token, for tests that write through <c>POST /commands/{name}</c>. Each test uses its own ids.
/// </summary>
public sealed class DemoCompanyWriteHost : IAsyncLifetime
{
    private readonly Postgres _postgres = new();
    private IdentityTestHost? _host;

    internal IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    /// <summary>accountant@dev: customer.write and sales.post in the demo company.</summary>
    public string Accountant => _accountant?.Value ?? throw new InvalidOperationException("The fixture has not signed in.");

    private FixtureToken? _accountant;

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(await _postgres.CreateDatabaseAsync(), modules: SalesModules());
        await GivenAsync(KernelOf(_host), Demo, EstonianDemoCompany.Plan(Demo, 2026));
        _accountant = await FixtureToken.SignInAsync(_host, DevTenant.Accountant, AccountantScopes);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }
}

/// <summary>
/// ADR 0009 items 6 and 7 over REST through the real host: an empty payment terms field on customer.create means
/// the default 14 days, and an empty required value (a JSON null or a left-out member) is refused readably - the
/// member path as the field, rule "required", "{path} is required." - instead of the serializer's message with
/// .NET type names. Needs Docker.
/// </summary>
public sealed class RestPayloadDefaultsTests(DemoCompanyWriteHost fixture) : IClassFixture<DemoCompanyWriteHost>
{
    private IdentityTestHost Host => fixture.Host;

    private static JsonObject NewCustomer(Guid id, string name) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["customerId"] = id,
        ["name"] = name,
        ["postingGroup"] = EstonianPostingGroups.Domestic,
        ["vatTreatment"] = "domestic", // required on create (spec vat-from-item decision 5, 30 Nov)
    };

    /// <summary>A sales invoice body of one services line at the standard rate, as the web form sends it.</summary>
    private static JsonObject InvoiceBody() => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["customerId"] = Guid.NewGuid(),
        ["postingDate"] = "2026-11-05",
        ["lines"] = new JsonArray(new JsonObject
        {
            ["description"] = "Consulting",
            ["quantity"] = 1m,
            ["unitPrice"] = 100.00m,
            ["productGroup"] = EstonianPostingGroups.Services,
            ["taxCategory"] = EstonianTaxCategories.Standard,
        }),
    };

    private async Task<HttpResponseMessage> PostRawAsync(string contractName, JsonObject body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + contractName)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fixture.Accountant);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await Host.Client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_customer_created_with_null_payment_terms_has_14_days_on_its_record()
    {
        // [SCENARIO] ADR 0009 item 6: the web form sends a cleared number field as JSON null. That used to be a
        // contract.invalid-payload with .NET type names; now the customer is created with 14 days, the usual
        // Estonian term, and its record shows them.
        var id = Guid.NewGuid();
        var body = NewCustomer(id, "Null Terms OÜ");
        body["paymentTermsDays"] = null;

        await PostCommandAsync(Host, fixture.Accountant, "customer.create", body, DemoId);

        var values = Obj(Obj(await OkAsync(Host, "/records/customer/" + id.ToString("D"), fixture.Accountant, DemoId))["values"]);
        Assert.Equal(14, values["paymentTermsDays"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_customer_created_without_the_payment_terms_member_has_14_days_on_its_record()
    {
        // [SCENARIO] ADR 0009 item 6: leaving the member out is the same as null - not 0, which would make every
        // invoice to the customer due on its date.
        var id = Guid.NewGuid();

        await PostCommandAsync(Host, fixture.Accountant, "customer.create", NewCustomer(id, "No Terms OÜ"), DemoId);

        var values = Obj(Obj(await OkAsync(Host, "/records/customer/" + id.ToString("D"), fixture.Accountant, DemoId))["values"]);
        Assert.Equal(14, values["paymentTermsDays"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_customer_created_with_zero_payment_terms_keeps_zero()
    {
        // [SCENARIO] ADR 0009 item 6: an explicit 0 is a choice (due on the document date), not "empty".
        var id = Guid.NewGuid();
        var body = NewCustomer(id, "Cash Terms OÜ");
        body["paymentTermsDays"] = 0;

        await PostCommandAsync(Host, fixture.Accountant, "customer.create", body, DemoId);

        var values = Obj(Obj(await OkAsync(Host, "/records/customer/" + id.ToString("D"), fixture.Accountant, DemoId))["values"]);
        Assert.Equal(0, values["paymentTermsDays"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("quantity", true)]
    [InlineData("quantity", false)]
    [InlineData("unitPrice", true)]
    [InlineData("unitPrice", false)]
    public async Task An_empty_line_value_is_refused_as_required_on_its_path_without_type_names(string member, bool sendNull)
    {
        // [SCENARIO] ADR 0009 item 7: an empty quantity (JSON null, or the member left out) is 400
        // contract.invalid-payload with field "lines[0].quantity", rule "required" and the message
        // "lines[0].quantity is required." - which the web form shows on the field. The old message named
        // NewDay.Modules.Sales.SalesLine and a LineNumber, meaningless to a person and noise to an agent.
        var body = InvoiceBody();
        var line = Obj(Arr(body["lines"])[0]);
        if (sendNull)
        {
            line[member] = null;
        }
        else
        {
            line.Remove(member);
        }

        using var response = await PostRawAsync("sales.post-invoice", body);
        var error = await ErrorAsync(response, HttpStatusCode.BadRequest);

        var field = "lines[0]." + member;
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.Equal(field, error.Field);
        Assert.Equal("required", error.Rule);
        Assert.Equal(field + " is required.", error.Message);
        Assert.DoesNotContain("NewDay.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("LineNumber", error.Message, StringComparison.Ordinal);
    }
}
