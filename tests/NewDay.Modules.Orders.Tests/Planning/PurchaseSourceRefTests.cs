using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.Planning;

/// <summary>
/// docs/specs/planning.md "Changes to other specs", orders.md (P3): <c>purchase.create-order</c> gains <c>sourceRef</c>
/// (display text, at most 50 characters, e.g. <c>PLN-1</c>), kept on the order and shown on its record; no read looks an
/// order up by it. Tests first (#492).
/// </summary>
public sealed class PurchaseSourceRefTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static async Task<JsonObject> RecordAsync(InMemoryKernel k, string orderNo)
    {
        var read = k.Catalog.RecordReads.Single(r => r.Entity == OrderReadNames.PurchaseOrder);
        var snapshot = await read.Read(Scope(k), orderNo, Ct);
        return JsonSerializer.SerializeToNode(snapshot!.Values, snapshot.Values.GetType(), Web)!.AsObject();
    }

    [Fact]
    public async Task MRP73c_a_purchase_order_created_with_a_sourceRef_keeps_it_in_its_state_event_and_record()
    {
        // [SCENARIO] MRP73c (Orders part): the acceptance's purchase.create-order carries sourceRef PLN-n.
        var k = NewKernel();

        var result = Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m)) with { SourceRef = "PLN-1" });

        var no = No(result);
        Assert.Equal("PLN-1", Assert.Single(Emitted<PurchaseOrderCreated>(result)).SourceRef);
        Assert.Equal("PLN-1", k.State<PurchaseOrderState>(OrderStreams.PurchaseOrder(Company, no))!.SourceRef);
        Assert.Equal("PLN-1", (await RecordAsync(k, no))["sourceRef"]?.GetValue<string>());
    }

    [Fact]
    public void A_purchase_order_without_a_sourceRef_has_none()
    {
        // [SCENARIO] Changes to other specs: sourceRef is optional; every existing order has none.
        var k = NewKernel();

        var no = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m))));

        Assert.Null(k.State<PurchaseOrderState>(OrderStreams.PurchaseOrder(Company, no))!.SourceRef);
    }

    [Fact]
    public void PE33_a_sourceRef_over_50_characters_is_source_ref_invalid_and_50_is_valid()
    {
        // [SCENARIO] Erratum PE33 (coordinator ruling): the handler refuses purchase.source-ref-invalid (field sourceRef, rule
        // max-length, arg max 50); the gateway does not check payloads against the schema's maxLength.
        var k = NewKernel();

        var error = Error(Refuse(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m)) with { SourceRef = new string('P', 51) }), "purchase.source-ref-invalid", "sourceRef");

        Assert.Equal(("max-length", "50"), (error.Rule, Arg(error, "max")));
        var no = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m)) with { SourceRef = new string('P', 50) }));
        Assert.Equal(new string('P', 50), k.State<PurchaseOrderState>(OrderStreams.PurchaseOrder(Company, no))!.SourceRef);
    }
}
