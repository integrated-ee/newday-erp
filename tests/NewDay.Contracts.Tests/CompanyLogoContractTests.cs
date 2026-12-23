using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Documents;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> increment B (#503) on what the server ships: the two routes, the
/// allow-list, the commands, the snapshot event and the texts of the new error codes. No Docker.
/// </summary>
public sealed class CompanyLogoContractTests
{
    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Shipped = new(() => ContractSet.Generate(Catalog.Value));

    private static EndpointContract Route(string method) =>
        Assert.Single(Catalog.Value.Endpoints, e => e.Contract.Method == method && e.Contract.Path == "/documents/logo").Contract;

    [Theory]
    [InlineData("company-logo.no-file", "Choose an image file.", "Vali pildifail.")]
    [InlineData("company-logo.empty", "The file is empty.", "Fail on tühi.")]
    [InlineData("company-logo.too-large", "The logo can be at most 256 KB.", "Logo võib olla kuni 256 KB.")]
    [InlineData("company-logo.type-not-allowed", "The logo must be a PNG or an RGB or grey JPEG image.", "Logo peab olema PNG-pilt või RGB- või hallskaalas JPEG-pilt.")]
    [InlineData("company-logo.unreadable", "The image is damaged, incomplete or has extra data after the picture. Save it as a new file and upload that.", "Pilt on vigane, poolik või on faili lõpus liigseid andmeid. Salvesta pilt uue failina ja laadi see üles.")]
    [InlineData("company-logo.dimensions-invalid", "The logo can be at most 2,000 pixels wide and high.", "Logo võib olla kuni 2000 pikslit lai ja kõrge.")]
    [InlineData("company-logo.needs-person", "Only a person can change the logo.", "Logo saab muuta ainult inimene.")]
    [InlineData("company-logo.content-damaged", "The stored copy of this image cannot be read. Save the picture as a new file and upload that.", "Selle pildi salvestatud koopiat ei saa lugeda. Salvesta pilt uue failina ja laadi see üles.")]
    [InlineData("company-logo.not-set", "The company has no logo.", "Ettevõttel pole logo.")]
    [InlineData("document.logo-unavailable", "The logo this document was issued with cannot be read.", "Logo, millega dokument väljastati, ei ole loetav.")]
    public void Each_new_refusal_has_its_texts_in_english_and_estonian(string code, string en, string et)
    {
        var errors = Obj(Obj(Shipped.Value.ToUiMetadata()["messages"])["errors"]);
        Assert.True(errors.ContainsKey(code), $"{code} has no texts.");
        var message = Obj(Obj(errors[code])["message"]);

        Assert.Equal((en, et), ((string?)message["en"], (string?)message["et"]));
    }

    [Fact]
    public void The_upload_route_is_declared_as_the_spec_says()
    {
        var route = Route("POST");

        Assert.Equal("documents.upload-logo", route.Operation);
        Assert.Equal(NewDayScopes.DocumentsAdmin, ScopeCatalog.Default.ScopeFor(route.Operation!));
        Assert.Equal(("file", CompanyLogoImages.MaxBytes, typeof(UploadReasonForm)), (route.Upload?.Field, route.Upload?.MaxBytes, route.Upload?.Form));
        Assert.Equal((typeof(LogoUploadQuery), typeof(CompanyLogoUploaded)), (route.Query, route.Response));
        Assert.False(route.AgentReadable || route.AgentWritable);
        Assert.Contains("202", route.ResponseDescription, StringComparison.Ordinal);
        Assert.Superset(new HashSet<int> { 400, 401, 403, 413, 415, 422, 500 }, route.Refusals.Select(r => r.Status).ToHashSet());
    }

    [Fact]
    public void The_read_route_is_declared_as_the_spec_says()
    {
        var route = Route("GET");

        Assert.Equal("documents.read", route.Operation);
        Assert.Equal(["image/jpeg", "image/png"], route.Binary!.MediaTypes.Order(StringComparer.Ordinal));
        Assert.False(route.AgentReadable || route.AgentWritable);
        Assert.Superset(new HashSet<int> { 401, 403, 404, 500 }, route.Refusals.Select(r => r.Status).ToHashSet());
    }

    [Theory]
    [InlineData("POST", "Person-only by rule: the logo printed on documents is seller data")]
    [InlineData("GET", "Untrusted content: always refused to MCP callers (agent-redaction decision 9)")]
    public void CL15c_both_routes_are_on_the_allow_list_with_their_reasons(string method, string reason)
    {
        // [SCENARIO] CL15c
        var entry = Assert.Single(McpParity.AllowList, e => e.Method == method && e.Path == "/documents/logo");

        Assert.Equal((McpParityHost.Always, reason), (entry.MappedIn, entry.Reason.TrimEnd('.')));
    }

    [Fact]
    public void CL44_the_read_of_a_waiting_logo_is_declared_for_persons_only()
    {
        // [SCENARIO] CL44 (#920): checked as the upload is, a picture, no tool, and on the allow-list as the read of the logo in use.
        const string Path = "/documents/logo/approvals/{approvalId}";
        var routes = Catalog.Value.Endpoints.Where(e => e.Contract.Path == Path).Select(e => e.Contract).ToArray();
        Assert.True(routes.Length == 1, $"GET {Path} must be declared once; found {routes.Length}.");
        var route = routes[0];

        Assert.Equal(("GET", "documents.upload-logo"), (route.Method, route.Operation));
        Assert.Equal(["image/jpeg", "image/png"], route.Binary!.MediaTypes.Order(StringComparer.Ordinal));
        Assert.False(route.AgentReadable || route.AgentWritable);
        Assert.Superset(new HashSet<int> { 401, 403, 404, 500 }, route.Refusals.Select(r => r.Status).ToHashSet());
        var entry = Assert.Single(McpParity.AllowList, e => e.Method == "GET" && e.Path == Path);
        Assert.Equal((McpParityHost.Always, "Untrusted content: always refused to MCP callers (agent-redaction decision 9)"), (entry.MappedIn, entry.Reason.TrimEnd('.')));
    }

    [Fact]
    public void CL16_the_set_command_is_internal_and_the_clear_command_is_listed_with_its_labels()
    {
        // [SCENARIO] CL16, and "documents.clear-company-logo stays a listed command".
        Assert.True(Shipped.Value.FindCommand("documents.set-company-logo")?.Internal);
        var commands = Arr(Shipped.Value.ToUiMetadata()["commands"]).Select(Obj).ToArray();
        Assert.DoesNotContain(commands, c => Str(c["name"]) == "documents.set-company-logo");

        var clear = Assert.Single(commands, c => Str(c["name"]) == "documents.clear-company-logo");

        Assert.Equal(("Remove company logo", "Eemalda ettevõtte logo"), ((string?)clear["labels"]?["en"], (string?)clear["labels"]?["et"]));
    }

    [Fact]
    public void CL34_the_page_is_shipped_as_a_view_for_documents_admin()
    {
        // [SCENARIO] CL34: page views are what Ctrl+K and the menu offer; the web test uses this view.
        var view = Assert.Single(Catalog.Value.Views.Select(v => Obj(JsonNode.Parse(v))), v => (string?)v["page"] == "company-logo");

        Assert.Equal(("page", "documents.admin"), ((string?)view["kind"], (string?)view["scope"]));
        Assert.Equal(("Company logo", "Ettevõtte logo"), ((string?)view["title"]?["en"], (string?)view["title"]?["et"]));
    }

    [Fact]
    public void CL21_the_snapshots_logo_is_a_reference_and_never_the_picture()
    {
        // [SCENARIO] CL21, decision 4: hash, length and media type only.
        var schema = Obj(Obj(Arr(Shipped.Value.ToUiMetadata()["events"]).Select(Obj).Single(e => Str(e["name"]) == "documents.document-issued"))["schema"]);

        Assert.Equal(new[] { "length", "mediaType", "sha256" }, Keys(Obj(Obj(schema["properties"])["logo"])["properties"]));
        Assert.DoesNotContain("logo", (schema["required"] as JsonArray)?.Select(n => (string?)n) ?? []);
    }
}
