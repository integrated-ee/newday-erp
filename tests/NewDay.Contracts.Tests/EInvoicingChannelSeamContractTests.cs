using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, "New error codes": the codes of a send that waits or needs a person and of a
/// receiver list that was not taken have the approved texts in both languages, so every client shows them from the contracts.
/// </summary>
public sealed class EInvoicingChannelSeamContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Theory]
    [InlineData(
        "e-invoice.buyer-country-missing",
        "The customer has no country, and the registration number may belong to a company in another country. Check who the customer is before you send it yourself.",
        "Kliendil puudub riik ja registrikood võib kuuluda mõne teise riigi ettevõttele. Kontrolli enne ise saatmist, kes klient on.")]
    [InlineData(
        "e-invoice.receiver-check-unavailable",
        "The operator's receiver list could not be read for 24 hours, so the invoice was not sent automatically.",
        "Operaatori vastuvõtjate nimekirja ei saanud 24 tunni jooksul lugeda, seetõttu arvet automaatselt ei saadetud.")]
    [InlineData(
        "e-invoice.register-empty",
        "The channel's receiver list was empty; the earlier list is kept.",
        "Kanali vastuvõtjate nimekiri oli tühi; varasem nimekiri jäi alles.")]
    [InlineData(
        "e-invoice.register-incomplete",
        "The channel's receiver list was less than half of the earlier one; the earlier list is kept.",
        "Kanali vastuvõtjate nimekiri oli alla poole varasemast; varasem nimekiri jäi alles.")]
    public void The_new_codes_have_the_approved_texts(string code, string english, string estonian)
    {
        // [SCENARIO] "New error codes"
        var errors = Obj(Obj(Shipped().ToUiMetadata()["messages"])["errors"]);

        Assert.True(errors.ContainsKey(code), $"{code} has no message in the contracts.");
        var message = Obj(Obj(errors[code])["message"]);
        Assert.Equal((english, estonian), (Str(message["en"]), Str(message["et"])));
    }
}
