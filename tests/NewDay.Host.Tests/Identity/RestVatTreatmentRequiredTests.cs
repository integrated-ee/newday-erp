using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec vat-from-item decision 5 / T34 over REST through the real host (#268 review, minor 5): <c>customer.create</c>
/// without <c>vatTreatment</c> passes the reader (the C# member is optional) and is refused by the handler, 422
/// <c>customer.vat-treatment-required</c> on the field, never stored as domestic. Needs Docker.
/// </summary>
public sealed class RestVatTreatmentRequiredTests(DemoCompanyWriteHost fixture) : IClassFixture<DemoCompanyWriteHost>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_customer_create_without_a_vat_treatment_is_422_on_the_field(bool sendNull)
    {
        var id = Guid.NewGuid();
        var body = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["customerId"] = id,
            ["name"] = "No Treatment OÜ",
            ["postingGroup"] = EstonianPostingGroups.Domestic,
        };
        if (sendNull)
        {
            body["vatTreatment"] = null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/customer.create")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fixture.Accountant);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await fixture.Host.Client.SendAsync(request, Ct);

        // A kernel refusal answers 422 with the execution result, nothing committed.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var result = Obj(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)));
        Assert.False(result["committed"]!.GetValue<bool>());
        var error = Obj(Assert.Single(Arr(result["errors"])));
        Assert.Equal(
            ("customer.vat-treatment-required", "vatTreatment", "vat-treatment-required", "customer.create"),
            (error["code"]!.GetValue<string>(), error["field"]!.GetValue<string>(), error["rule"]!.GetValue<string>(), Obj(error["suggestion"])["command"]!.GetValue<string>()));
    }
}
