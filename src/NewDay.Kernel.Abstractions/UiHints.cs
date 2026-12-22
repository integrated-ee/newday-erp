using System.Text.RegularExpressions;

namespace NewDay.Kernel;

// UI hints of command forms, read from the command records into the generated contracts (spec
// docs/specs/slice-4/ui-hints.md, #199): the web app renders what the record says and guesses nothing.
// Reused from the read surface: MoneyAttribute, ImportanceAttribute, HiddenAttribute, ReferenceAttribute.

/// <summary>
/// The group (form section) of a top-level command member, e.g. <c>[FieldGroup("payment")]</c>. The record declares
/// each group's label with <see cref="GroupLabelAttribute"/>. Generated as <c>x-ui.group</c> and the field's <c>ui.group</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class FieldGroupAttribute : Attribute
{
    /// <summary>Declares the member's group.</summary>
    /// <param name="id">The group id: lowercase kebab case, e.g. <c>payment-terms</c>.</param>
    /// <exception cref="ArgumentException">The id is not lowercase kebab case.</exception>
    public FieldGroupAttribute(string id) => Id = UiHintText.CheckGroupId(id);

    /// <summary>The group id.</summary>
    public string Id { get; }
}

/// <summary>
/// The label of one of the record's field groups in one language, e.g. <c>[GroupLabel("payment", "en", "Payment")]</c>.
/// Every group a member uses needs an English label. Generated into the command's <c>groups</c> and <c>x-groups</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class GroupLabelAttribute : Attribute
{
    /// <summary>Declares a group's label.</summary>
    /// <param name="id">The group id: lowercase kebab case.</param>
    /// <param name="language">An ISO 639 language code.</param>
    /// <param name="text">The label.</param>
    /// <exception cref="ArgumentException">A malformed id or language code, or a blank text.</exception>
    public GroupLabelAttribute(string id, string language, string text)
    {
        Id = UiHintText.CheckGroupId(id);
        Language = ContractText.CheckLanguage(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Text = text;
    }

    /// <summary>The group id.</summary>
    public string Id { get; }

    /// <summary>The language code.</summary>
    public string Language { get; }

    /// <summary>The label.</summary>
    public string Text { get; }
}

/// <summary>The field widgets a command member may prefer (the web widget catalog's field widgets).</summary>
public enum FieldWidget
{
    /// <summary>A text box; any member but a list.</summary>
    Text,

    /// <summary>A number box; an integer or decimal.</summary>
    Number,

    /// <summary>An amount with its currency; a decimal.</summary>
    Money,

    /// <summary>A date picker; a <see cref="DateOnly"/>.</summary>
    Date,

    /// <summary>A picker; a member with <see cref="ReferenceAttribute"/>, an enum or a bool.</summary>
    Lookup,

    /// <summary>A table of lines; a list.</summary>
    Grid,
}

/// <summary>The widget a command member prefers, e.g. <c>[Widget(FieldWidget.Lookup)]</c>. Generated as <c>x-ui.widget</c>.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class WidgetAttribute : Attribute
{
    /// <summary>Declares the preferred widget.</summary>
    /// <param name="widget">The widget.</param>
    /// <exception cref="ArgumentOutOfRangeException">Not a defined <see cref="FieldWidget"/>.</exception>
    public WidgetAttribute(FieldWidget widget)
    {
        if (!Enum.IsDefined(widget))
        {
            throw new ArgumentOutOfRangeException(nameof(widget), widget, "Not a defined field widget.");
        }

        Widget = widget;
    }

    /// <summary>The widget.</summary>
    public FieldWidget Widget { get; }
}

/// <summary>
/// The <see cref="Guid"/> member is the id of the record the command creates: the client draws a new one per intent,
/// like the command id, and never shows it. Generated as <c>x-new-id</c> and the field's <c>newId</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class NewIdAttribute : Attribute;

/// <summary>
/// The member is optional in the contract but must be filled while none of the named members of the same record has a
/// value, e.g. a purchase line's account unless the line names a receipt, a return or a charge (#468):
/// <c>[RequiredUnless(nameof(ReceiptNo), nameof(ReceiptLineNo))]</c>. The handler enforces the rule; this states it to
/// forms, which mark the member required on each record (line) that lacks the others. Generated as
/// <c>x-required-unless</c> (the members' JSON names) and the field's <c>requiredUnless</c>. Naming a member the record
/// does not have, or using it on a member the contract requires, is a generation problem.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class RequiredUnlessAttribute : Attribute
{
    /// <summary>Declares the members whose value lifts the requirement.</summary>
    /// <param name="members">The C# names of members of the same record (use <c>nameof</c>); at least one.</param>
    /// <exception cref="ArgumentException">No member, or a blank name.</exception>
    public RequiredUnlessAttribute(params string[] members)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (members.Length == 0 || members.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Name at least one member, none blank.", nameof(members));
        }

        Members = members;
    }

    /// <summary>The C# names of the members whose value lifts the requirement.</summary>
    public IReadOnlyList<string> Members { get; }
}

/// <summary>
/// Hides members of the items of this list in this command's forms, as <see cref="HiddenAttribute"/> hides a member:
/// for a record shared by commands (a purchase line) whose member one of them always refuses, e.g. the receipt reference
/// of a standalone purchase credit memo (#468): <c>[HiddenItemMembers(nameof(PurchaseLine.ReceiptNo))]</c>. The contract
/// keeps the members (an API caller still gets the typed refusal); the fields get <c>x-ui.hidden</c> in this command only.
/// Naming a member the items do not have, a member the contract requires, or using it on a member that is not a list of
/// records is a generation problem.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class HiddenItemMembersAttribute : Attribute
{
    /// <summary>Declares the item members to hide.</summary>
    /// <param name="members">The C# names of members of the list's item record (use <c>nameof</c>); at least one.</param>
    /// <exception cref="ArgumentException">No member, or a blank name.</exception>
    public HiddenItemMembersAttribute(params string[] members)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (members.Length == 0 || members.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Name at least one member, none blank.", nameof(members));
        }

        Members = members;
    }

    /// <summary>The C# names of the item members to hide.</summary>
    public IReadOnlyList<string> Members { get; }
}

/// <summary>Checks shared by the UI hint attributes.</summary>
internal static partial class UiHintText
{
    internal static string CheckGroupId(string id) =>
        id is not null && GroupIdPattern().IsMatch(id)
            ? id
            : throw new ArgumentException($"Group id '{id}' must be lowercase kebab case, e.g. 'payment-terms'.", nameof(id));

    [GeneratedRegex("^[a-z][a-z0-9-]*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex GroupIdPattern();
}
