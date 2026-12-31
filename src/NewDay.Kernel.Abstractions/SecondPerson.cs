namespace NewDay.Kernel;

/// <summary>
/// Says whether the company needs a second person (spec docs/specs/second-person-setting.md, #1107): a new version of
/// <see cref="SecondPerson.Record"/>. Only a person signed in within the last 15 minutes may send it, with a reason, and it
/// runs alone in its plan. The value the company already has saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Required">False when one person may approve their own requests and confirm a vendor's bank account alone.</param>
[ContractName("policy.set-second-person")]
[RequiresReason]
[RequiresRecentSignIn]
[RequiresSignedInPerson(PolicyErrorCodes.PersonRequired, "person-required")]
[Label("en", "Change second person")]
[Label("et", "Muuda teise inimese nõuet")]
public sealed record SetSecondPerson(
    Guid CommandId,
    [Label("en", "Second person required"), Label("et", "Teine inimene on nõutav")] bool Required) : Command(CommandId);

/// <summary>The state of a company's second-person record.</summary>
/// <param name="Required">Whether a second person is needed.</param>
[Label("en", "Second person"), Label("et", "Teine inimene")]
public sealed record SecondPersonState(bool Required);

/// <summary>Whether a company needs a second person (spec second-person-setting decision 2). No record means it does.</summary>
public static class SecondPerson
{
    /// <summary>The record category.</summary>
    public const string Category = "second-person";

    /// <summary>The record of a company: <c>second-person/{company}</c>.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Record(CompanyId company) => StreamId.For(Category, company.ToString());

    /// <summary>
    /// Whether the company needs a second person; true when it has no record. A value read, also of a record that does not
    /// exist, so a setting committed meanwhile, the first one included, makes the kernel decide again (decision 5).
    /// </summary>
    /// <param name="reads">The read context.</param>
    /// <param name="company">The company.</param>
    public static bool IsRequired(IReadContext reads, CompanyId company)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return reads.Use<SecondPersonState, bool>(Record(company), IsRequired);
    }

    /// <summary>What a company's record says; true for no record.</summary>
    /// <param name="state">The record's state, or null.</param>
    public static bool IsRequired(SecondPersonState? state) => state?.Required ?? true;
}
