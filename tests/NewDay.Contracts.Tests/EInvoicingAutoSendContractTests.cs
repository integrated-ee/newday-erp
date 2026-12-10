using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>Spec e-invoicing N104 with N77: the auto-send marker is a shipped event contract with an Estonian label.</summary>
public sealed class EInvoicingAutoSendContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Fact]
    public void N104_the_auto_send_marker_is_in_the_contracts()
    {
        // [SCENARIO] N104 / N77
        var marker = Assert.Single(Arr(Shipped().ToUiMetadata()["events"]), e => Str(Obj(e)["name"]) == "e-invoice.auto-send-requested");

        Assert.Equal("e-invoicing", Str(Obj(marker)["module"]));
        Assert.Equal("Elektroonilise arve automaatne saatmine tellitud", Str(Obj(Obj(marker)["labels"])["et"]));
        Assert.Equal(["documentType", "documentNo", "setupVersion"], Obj(Obj(Obj(marker)["schema"])["properties"]).Select(p => p.Key).ToArray());
    }
}
