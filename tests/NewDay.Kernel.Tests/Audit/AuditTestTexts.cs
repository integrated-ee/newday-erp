namespace NewDay.Kernel.Tests.Audit;

/// <summary>The catalogue texts of the audit fixture's refusals that suggest a command (#281).</summary>
public static class AuditTestTexts
{
    [Text("en", "The customer does not exist.")]
    [Text("et", "Klienti pole.")]
    [NextStep("en", "Create the customer first.")]
    [NextStep("et", "Loo esmalt klient.")]
    public const string CustomerNotFound = "sales.customer-not-found";
}
